using Pulsar.Engine;
using Pulsar.Engine.GCode;
using System.IO;
using System.Windows;
using System.Windows.Media.Media3D;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Win32;
using System.Text.RegularExpressions;
using Pulsar.Core.GCode;
using Pulsar.Core.Jobs;




namespace Pulsar.App.ViewModels;

public enum MotionSegmentKind
{
    Rapid,
    Feed,
    Arc,
}

public sealed record MotionSegment(
    Point3D Start,
    Point3D End,
    MotionSegmentKind Kind,
    bool IsCut,
    int SourceLine,
    int Phase,
    double FeedMmMin,
    double LengthMm);

public partial class FileViewModel : ObservableObject
{
    public GCodeProgram? File { get; private set; }

    public event EventHandler<GCodeProgram>? FileChanged;

    [ObservableProperty] private string fileName = "Nenhum arquivo aberto.";
    [ObservableProperty] private string info = "Gere os caminhos no CAM ou abra um .nc de outro programa.";
    [ObservableProperty] private string warnings = "";
    [ObservableProperty] private bool hasFile;
    [ObservableProperty] private IReadOnlyList<MotionSegment> segments = Array.Empty<MotionSegment>();
    [ObservableProperty] private string boundsInfo = "—";
    [ObservableProperty] private string cutLengthInfo = "—";
    [ObservableProperty] private string rapidLengthInfo = "—";
    [ObservableProperty] private string depthInfo = "—";
    [ObservableProperty] private string depthsInfo = "—";
    [ObservableProperty] private string toolsInfo = "Ferramenta não declarada";
    [ObservableProperty] private string phasesInfo = "—";
    [ObservableProperty] private int warningCount;

    [RelayCommand]
    private async Task Open()
    {
        var dialog = new OpenFileDialog
        {
            Title = "Abrir G-code",
            Filter = "G-code (*.nc;*.ngc;*.tap;*.gcode)|*.nc;*.ngc;*.tap;*.gcode|Todos os arquivos (*.*)|*.*",
        };

        if (dialog.ShowDialog() == true) await LoadPathAsync(dialog.FileName);
    }

    /// <summary>
    /// Quando devolve um motivo, a carga é recusada sem tocar no estado atual (T3/V12: nada de
    /// trocar arquivo com um job em curso). A MainViewModel liga isto ao serviço de máquina.
    /// </summary>
    public Func<string?>? LoadGuard { get; set; }

    /// <summary>Nome e motivo quando o arquivo não abre: quem escuta limpa o seu estado (S12).</summary>
    public event Action<string, string>? LoadFailed;

    public void LoadPath(string path)
    {
        if (LoadGuard?.Invoke() is string refused)
        {
            Info = refused;
            return;
        }

        ApplyLoadOutcome(ParseFile(path));
    }

    /// <summary>
    /// SP2 (artifacts/audit/09-perf-review.md): os 3-4 parses do pipeline (sanitize, FromList,
    /// GetGCode e a cópia normalizada) rodavam na thread da UI e travavam a janela em arquivos
    /// grandes. Aqui o trabalho pesado roda no pool; o ParseFile é puro e a aplicação na UI
    /// (propriedades e eventos) fica na thread certa.
    /// </summary>
    public async Task LoadPathAsync(string path)
    {
        if (LoadGuard?.Invoke() is string refused)
        {
            Info = refused;
            return;
        }

        Info = "Carregando " + Path.GetFileName(path) + "...";

        var outcome = await Task.Run(() => ParseFile(path));
        ApplyLoadOutcome(outcome);
    }

    private enum LoadStatus
    {
        Loaded,
        Refused,
        Failed,
    }

    /// <summary>Resultado puro de uma carga; nada aqui toca propriedades observáveis.</summary>
    private sealed record LoadOutcome(
        LoadStatus Status,
        GCodeProgram? File,
        IReadOnlyList<MotionSegment> Segments,
        string FileName,
        string Info,
        string Warnings,
        int WarningCount,
        string BoundsInfo,
        string CutLengthInfo,
        string RapidLengthInfo,
        string DepthInfo,
        string DepthsInfo,
        string ToolsInfo,
        string PhasesInfo,
        string? FailureReason);

    private static LoadOutcome ParseFile(string path)
    {
        string fileName = Path.GetFileName(path);

        try
        {
            // O sanitizador conserta, no arquivo CRU, o que tem uma leitura segura (X.5 escrito à mão,
            // G4 sem P, parêntese aberto) e bloqueia o que o Pulsar não envia (G91, G18, M98...).
            var raw = System.IO.File.ReadAllLines(path);
            var sanitized = GCodeSanitizer.Apply(raw);

            if (sanitized.Blocks.Count > 0)
            {
                return new LoadOutcome(
                    LoadStatus.Refused, null, Array.Empty<MotionSegment>(), fileName,
                    "Arquivo recusado: " + sanitized.Blocks[0],
                    string.Join(" · ", sanitized.Blocks), sanitized.Blocks.Count,
                    "—", "—", "—", "—", "—", "Ferramenta não declarada", "—",
                    FailureReason: null);
            }

            var file = GCodeProgram.Parse(ToolChangeMap.Normalize(sanitized.Lines));
            if (!file.IsValid)
            {
                // O parser é rigoroso: uma palavra que a GRBL recusaria recusa o arquivo, com o motivo.
                return new LoadOutcome(
                    LoadStatus.Refused, null, Array.Empty<MotionSegment>(), fileName,
                    "Arquivo recusado: " + file.Problems[0],
                    string.Join(" · ", file.Problems.Take(5)), file.Problems.Count,
                    "—", "—", "—", "—", "—", "Ferramenta não declarada", "—",
                    FailureReason: null);
            }

            file.FileName = fileName;
            file.FilePath = Path.GetFullPath(path);

            var (min, max) = file.CuttingBounds;
            string info = $"{max.X - min.X:0.##} × {max.Y - min.Y:0.##} mm · " +
                   $"{file.StatementCount} comandos · {file.EstimatedTime:hh\\:mm} · " +
                   $"{file.Phases.Count} fase(s)" +
                   (sanitized.Fixes.Count > 0 ? $" · {sanitized.Fixes.Count} correção(ões)" : "");

            string boundsInfo = $"X {min.X:0.##}…{max.X:0.##} · Y {min.Y:0.##}…{max.Y:0.##} mm";
            string phasesInfo = file.Phases.Count == 1
                ? $"1 operação · {file.EstimatedTime:hh\\:mm} estimado"
                : $"{file.Phases.Count} operações · {file.EstimatedTime:hh\\:mm} estimado";

            var knownMotions = file.Moves.Where(m => m.Known).ToArray();
            double cutLength = knownMotions.Where(m => m.Cuts).Sum(m => m.Length);
            double rapidLength = knownMotions.Where(m => m.IsRapid).Sum(m => m.Length);
            double deepest = Math.Max(0, -file.Min.Z);
            var depthLevels = knownMotions
                .Where(m => m.Cuts)
                .Select(m => Math.Round(Math.Min(m.Start.Z, m.End.Z), 2))
                .Where(z => z < 0)
                .Distinct()
                .OrderBy(z => z)
                .ToArray();

            var toolNumbers = file.Tools.ToArray();

            // O mesmo stream normalizado que o MachineViewModel envia à GRBL: SourceLine casa
            // com a posição do job no motor e com a linha do tempo offline.
            var normalized = GCodeProgram.Parse(file.Normalized);
            var segments = BuildSegments(normalized);

            return new LoadOutcome(
                LoadStatus.Loaded, file, segments, fileName,
                info,
                string.Join(" · ", file.Warnings), file.Warnings.Count,
                boundsInfo,
                $"{cutLength:0.#} mm",
                $"{rapidLength:0.#} mm",
                $"Z −{deepest:0.###} mm",
                depthLevels.Length == 0
                    ? "Sem passadas abaixo de Z0"
                    : "Passadas " + string.Join(" / ", depthLevels.Select(z => $"Z{z:0.##}")) + " mm",
                toolNumbers.Length == 0
                    ? "Ferramenta não declarada"
                    : string.Join(" · ", toolNumbers.Select(number => $"T{number}")),
                phasesInfo,
                FailureReason: null);
        }
        catch (Exception ex)
        {
            // S12: o estado fica coerente (nada do arquivo anterior sobrevive) e o Mill é
            // avisado para esquecer o anterior via LoadFailed.
            return new LoadOutcome(
                LoadStatus.Failed, null, Array.Empty<MotionSegment>(), fileName,
                "Falha ao abrir: " + ex.Message,
                string.Empty, 0,
                "—", "—", "—", "—", "—", "Ferramenta não declarada", "—",
                FailureReason: ex.Message);
        }
    }

    private IReadOnlyList<MotionSegment>? _levelledSegments;

    /// <summary>Compare before/after: show the height-map-corrected G-code instead of the original.</summary>
    [ObservableProperty] private bool showLevelled = true;

    public bool HasLevelled => _levelledSegments is not null;

    /// <summary>What the viewport draws: the corrected program when one exists and is selected.</summary>
    public IReadOnlyList<MotionSegment> DisplaySegments =>
        ShowLevelled && _levelledSegments is not null ? _levelledSegments : Segments;

    partial void OnShowLevelledChanged(bool value) => OnPropertyChanged(nameof(DisplaySegments));

    partial void OnSegmentsChanged(IReadOnlyList<MotionSegment> value)
    {
        _levelledSegments = null;
        OnPropertyChanged(nameof(HasLevelled));
        OnPropertyChanged(nameof(DisplaySegments));
    }

    /// <summary>The corrected program to compare against the original, or null to forget it.</summary>
    public void SetLevelled(GCodeProgram? levelled)
    {
        _levelledSegments = levelled is null ? null : BuildSegments(levelled);
        ShowLevelled = true;
        OnPropertyChanged(nameof(HasLevelled));
        OnPropertyChanged(nameof(DisplaySegments));
    }

    private void ApplyLoadOutcome(LoadOutcome outcome)
    {
        File = outcome.File;
        Segments = outcome.Segments;
        HasFile = outcome.Status == LoadStatus.Loaded;
        FileName = outcome.FileName;
        Info = outcome.Info;
        Warnings = outcome.Warnings;
        WarningCount = outcome.WarningCount;
        BoundsInfo = outcome.BoundsInfo;
        CutLengthInfo = outcome.CutLengthInfo;
        RapidLengthInfo = outcome.RapidLengthInfo;
        DepthInfo = outcome.DepthInfo;
        DepthsInfo = outcome.DepthsInfo;
        ToolsInfo = outcome.ToolsInfo;
        PhasesInfo = outcome.PhasesInfo;

        if (outcome.Status == LoadStatus.Loaded && outcome.File is not null)
        {
            FileChanged?.Invoke(this, outcome.File);
        }
        else if (outcome.Status == LoadStatus.Failed && outcome.FailureReason is not null)
        {
            LoadFailed?.Invoke(outcome.FileName, outcome.FailureReason);
        }
    }

    private static IReadOnlyList<MotionSegment> BuildSegments(GCodeProgram file)
    {
        var segments = new List<MotionSegment>();

        for (int index = 0; index < file.Moves.Count; index++)
        {
            var motion = file.Moves[index];

            // A move before the position is known on all three axes has no start to draw.
            if (!motion.Known) continue;

            int sourceLine = motion.LineIndex;
            int phase = file.PhaseOf(index);

            if (motion.IsArc)
            {
                // The viewport is a preview, not the machine stream. One-millimetre chords
                // keep dense isolation files responsive while remaining visually smooth at UI scale.
                foreach (var part in motion.Split(1.0))
                {
                    Add(part, MotionSegmentKind.Arc, sourceLine, phase, segments);
                }

                continue;
            }

            var kind = motion.IsRapid
                ? MotionSegmentKind.Rapid
                : MotionSegmentKind.Feed;
            Add(motion, kind, sourceLine, phase, segments);
        }

        return segments;
    }

    private static void Add(
        Move motion,
        MotionSegmentKind kind,
        int sourceLine,
        int phase,
        ICollection<MotionSegment> segments)
    {
        var start = ToPoint(motion.Start);
        var end = ToPoint(motion.End);
        if ((end - start).LengthSquared < 1e-12) return;

        segments.Add(new MotionSegment(
            start,
            end,
            kind,
            kind != MotionSegmentKind.Rapid && motion.Cuts,
            sourceLine,
            phase,
            motion.Feed,
            motion.Length));
    }

    private static Point3D ToPoint(Point3 point) => new(point.X, point.Y, point.Z);

}
