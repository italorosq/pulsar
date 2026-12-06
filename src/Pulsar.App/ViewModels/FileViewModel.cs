using System.IO;
using System.Windows;
using System.Windows.Media.Media3D;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Win32;
using System.Text.RegularExpressions;
using Pulsar.Core.GCode;
using Pulsar.Core.Jobs;
using coppercli.Core.GCode;
using coppercli.Core.GCode.GCodeCommands;
using coppercli.Core.Util;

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
    public GCodeFile? File { get; private set; }

    public event EventHandler<GCodeFile>? FileChanged;

    [ObservableProperty] private string fileName = "Nenhum arquivo aberto.";
    [ObservableProperty] private string info = "Abra um .nc gerado pelo FlatCAM.";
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
    private void Open()
    {
        var dialog = new OpenFileDialog
        {
            Title = "Abrir G-code",
            Filter = "G-code (*.nc;*.ngc;*.tap;*.gcode)|*.nc;*.ngc;*.tap;*.gcode|Todos os arquivos (*.*)|*.*",
        };

        if (dialog.ShowDialog() == true) LoadPath(dialog.FileName);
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

        try
        {
            // O parser vendorizado perde `X.5`, ignora `G4` sem P e aceita G18/G91 que a GRBL recusa.
            // Sanitizar o arquivo CRU antes do parse é o único ponto em que ainda dá para consertar:
            // depois do parse a geometria perdida não volta.
            var raw = System.IO.File.ReadAllLines(path);
            var sanitized = GCodeSanitizer.Apply(raw);

            if (sanitized.Blocks.Count > 0)
            {
                File = null;
                Segments = Array.Empty<MotionSegment>();
                HasFile = false;
                FileName = Path.GetFileName(path);
                WarningCount = sanitized.Blocks.Count;
                Warnings = string.Join(" · ", sanitized.Blocks);
                Info = "Arquivo recusado: " + sanitized.Blocks[0];
                return;
            }

            var file = GCodeFile.FromList(ToolChangeMap.Normalize(sanitized.Lines));
            file.FileName = Path.GetFileName(path);
            file.FilePath = Path.GetFullPath(path);

            File = file;
            FileName = Path.GetFileName(path);

            var (min, max) = file.CuttingBounds;
            Info = $"{max.X - min.X:0.##} × {max.Y - min.Y:0.##} mm · " +
                   $"{file.Toolpath.Count} comandos · {file.TotalTime:hh\\:mm} · " +
                   $"{file.Phases.Count} fase(s)" +
                   (sanitized.Fixes.Count > 0 ? $" · {sanitized.Fixes.Count} correção(ões)" : "");

            Warnings = string.Join(" · ", file.Warnings);
            WarningCount = file.Warnings.Count;
            BoundsInfo = $"X {min.X:0.##}…{max.X:0.##} · Y {min.Y:0.##}…{max.Y:0.##} mm";
            PhasesInfo = file.Phases.Count == 1
                ? $"1 operação · {file.TotalTime:hh\\:mm} estimado"
                : $"{file.Phases.Count} operações · {file.TotalTime:hh\\:mm} estimado";

            var knownMotions = file.Toolpath.OfType<Motion>().Where(m => m.FullyKnown).ToArray();
            double cutLength = knownMotions
                .Where(m => m is not Line { Rapid: true } && m.CutsTheBoard)
                .Sum(m => m.Length);
            double rapidLength = knownMotions
                .OfType<Line>()
                .Where(line => line.Rapid)
                .Sum(line => line.Length);
            double deepest = Math.Max(0, -file.Min.Z);
            var depthLevels = knownMotions
                .Where(m => m is not Line { Rapid: true } && m.CutsTheBoard)
                .Select(m => Math.Round(Math.Min(m.Start.Z, m.End.Z), 2))
                .Where(z => z < 0)
                .Distinct()
                .OrderBy(z => z)
                .ToArray();

            CutLengthInfo = $"{cutLength:0.#} mm";
            RapidLengthInfo = $"{rapidLength:0.#} mm";
            DepthInfo = $"Z −{deepest:0.###} mm";
            DepthsInfo = depthLevels.Length == 0
                ? "Sem passadas abaixo de Z0"
                : "Passadas " + string.Join(" / ", depthLevels.Select(z => $"Z{z:0.##}")) + " mm";

            var toolNumbers = file.Toolpath.OfType<TCode>()
                .Select(tool => tool.ToolNumber)
                .Distinct()
                .OrderBy(number => number)
                .ToArray();
            ToolsInfo = toolNumbers.Length == 0
                ? "Ferramenta não declarada"
                : string.Join(" · ", toolNumbers.Select(number => $"T{number}"));

            // Use the same normalized stream that MachineViewModel sends to GRBL, so SourceLine
            // aligns with FilePosition and the offline timeline.
            var normalized = GCodeFile.FromList(file.GetGCode());
            Segments = BuildSegments(normalized);
            HasFile = true;
            FileChanged?.Invoke(this, file);
        }
        catch (Exception ex)
        {
            // S12: antes, o File/Segments antigos sobreviviam com HasFile=false — a ficha
            // dizia que não havia arquivo enquanto o Mill continuava com o anterior pronto
            // para Executar. O estado fica coerente e o Mill é avisado para esquecer.
            File = null;
            Segments = Array.Empty<MotionSegment>();
            HasFile = false;
            FileName = Path.GetFileName(path);
            WarningCount = 0;
            Warnings = string.Empty;
            Info = "Falha ao abrir: " + ex.Message;
            LoadFailed?.Invoke(Path.GetFileName(path), ex.Message);
        }
    }

    private static IReadOnlyList<MotionSegment> BuildSegments(GCodeFile file)
    {
        var segments = new List<MotionSegment>();

        for (int index = 0; index < file.Toolpath.Count; index++)
        {
            var command = file.Toolpath[index];

            // A move before the first absolute position has its start at the parser's sentinel;
            // drawing it would stretch the preview to 1e308 and hang the viewport.
            if (command is not Motion { FullyKnown: true } motion) continue;

            int sourceLine = Math.Max(0, motion.LineNumber - 1);
            int phase = file.PhaseOf(index);

            if (motion is Arc arc)
            {
                // The viewport is a preview, not the machine stream. One-millimetre chords
                // keep dense isolation files responsive while remaining visually smooth at UI scale.
                foreach (var part in arc.Split(1.0))
                {
                    Add(part, MotionSegmentKind.Arc, sourceLine, phase, segments);
                }

                continue;
            }

            var kind = motion is Line { Rapid: true }
                ? MotionSegmentKind.Rapid
                : MotionSegmentKind.Feed;
            Add(motion, kind, sourceLine, phase, segments);
        }

        return segments;
    }

    private static void Add(
        Motion motion,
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
            kind != MotionSegmentKind.Rapid && motion.CutsTheBoard,
            sourceLine,
            phase,
            motion.Feed,
            motion.Length));
    }

    private static Point3D ToPoint(Vector3 point) => new(point.X, point.Y, point.Z);

}
