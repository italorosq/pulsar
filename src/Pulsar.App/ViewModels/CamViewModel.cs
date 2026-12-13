using System.Collections.ObjectModel;
using System.Globalization;
using System.IO;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Win32;
using Pulsar.Core.Cam;
using Pulsar.Core.Import;
using Pulsar.Core.Jobs;

namespace Pulsar.App.ViewModels;

/// <summary>A role as the operator reads it in the layer list.</summary>
public sealed record RoleOption(LayerRole Role, string Label)
{
    public override string ToString() => Label;

    public static IReadOnlyList<RoleOption> All { get; } = new[]
    {
        new RoleOption(LayerRole.Isolation, "Isolar (cima)"),
        new RoleOption(LayerRole.IsolationBottom, "Isolar (baixo, espelhado)"),
        new RoleOption(LayerRole.Drilling, "Furar"),
        new RoleOption(LayerRole.Cutout, "Recortar"),
        new RoleOption(LayerRole.Ignore, "Ignorar"),
    };
}

/// <summary>One file of the imported board, with the role the operator confirms in one click.</summary>
public partial class LayerItem : ObservableObject
{
    public LayerItem(LayerFile file, Action changed)
    {
        File = file;
        _changed = changed;
        selectedRole = RoleOption.All.First(r => r.Role == file.Role);
    }

    private readonly Action _changed;

    public LayerFile File { get; }

    public string FileName => File.FileName;

    public string Detected => File.Layer switch
    {
        BoardLayer.CopperTop => "cobre de cima",
        BoardLayer.CopperBottom => "cobre de baixo",
        BoardLayer.EdgeCuts => "contorno",
        BoardLayer.DrillPlated => "furos (PTH)",
        BoardLayer.DrillNonPlated => "furos (NPTH)",
        BoardLayer.MaskTop or BoardLayer.MaskBottom => "máscara",
        BoardLayer.SilkTop or BoardLayer.SilkBottom => "serigrafia",
        _ => "não reconhecida",
    };

    public IReadOnlyList<RoleOption> Roles => RoleOption.All;

    [ObservableProperty] private RoleOption selectedRole;

    partial void OnSelectedRoleChanged(RoleOption value)
    {
        File.Role = value.Role;
        OnPropertyChanged(nameof(RoleTag));
        _changed();
    }

    /// <summary>Short tag the list uses to colour the row (isolar, baixo, furar, recortar, ignorar).</summary>
    public string RoleTag => SelectedRole.Role switch
    {
        LayerRole.Isolation => "iso",
        LayerRole.IsolationBottom => "bottom",
        LayerRole.Drilling => "drill",
        LayerRole.Cutout => "cut",
        _ => "ignore",
    };

    public bool Unrecognised => File.Layer == BoardLayer.Unknown;
}

public sealed record CamFileItem(int Step, string Name, string Path, string Summary);

/// <summary>
/// Import → layers → CAM in one screen: Gerber/Excellon files (loose, a folder or a .zip) are
/// recognised, the operator confirms each layer's job, picks a profile per job and generates one
/// G-code file per step of the sequence. The CAM is Pulsar's own (ADR 0003).
/// </summary>
public partial class CamViewModel : ObservableObject
{
    private static readonly CultureInfo PtBr = CultureInfo.GetCultureInfo("pt-BR");

    public static string ToolsPath { get; } = System.IO.Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Pulsar", "tools.json");

    public CamViewModel()
    {
        Catalog = ToolCatalog.LoadOrDefault(ToolsPath);
        if (!System.IO.File.Exists(ToolsPath))
        {
            try { Catalog.Save(ToolsPath); } catch (IOException) { /* read-only profile: keep defaults in memory */ }
        }

        LoadProfiles();
    }

    public ToolCatalog Catalog { get; }

    public BoardImport? Board { get; private set; }

    public ObservableCollection<LayerItem> Layers { get; } = new();
    public ObservableCollection<CamFileItem> Outputs { get; } = new();
    public ObservableCollection<string> DrillGroups { get; } = new();

    public ObservableCollection<CamProfile> IsolationProfiles { get; } = new();
    public ObservableCollection<CamProfile> BottomProfiles { get; } = new();
    public ObservableCollection<CamProfile> DrillingProfiles { get; } = new();
    public ObservableCollection<CamProfile> CutoutProfiles { get; } = new();

    [ObservableProperty] private CamProfile? isolationProfile;
    [ObservableProperty] private CamProfile? bottomProfile;
    [ObservableProperty] private CamProfile? drillingProfile;
    [ObservableProperty] private CamProfile? cutoutProfile;
    [ObservableProperty] private double boardThicknessMm = 1.6;
    [ObservableProperty] private bool doubleSided;
    [ObservableProperty] private string boardName = "";
    [ObservableProperty] private string summary = "Nenhuma placa importada. Arraste ou abra os Gerbers e a furação (arquivos soltos, pasta ou .zip).";
    [ObservableProperty] private string isolationInfo = "";
    [ObservableProperty] private string warnings = "";
    [ObservableProperty] private bool hasBoard;
    [ObservableProperty] private string cutWidthText = "—";
    [ObservableProperty] private string minGapText = "—";
    [ObservableProperty] private string isolationWarning = "";
    [ObservableProperty] private string boardSizeText = "";
    [ObservableProperty] private string outputFolder = "";

    public bool HasOutputs => Outputs.Count > 0;

    /// <summary>The 2D preview must redraw (layers or roles changed).</summary>
    public event Action? PreviewChanged;

    /// <summary>A generated file to open as the current job.</summary>
    public event Action<string>? OpenRequested;

    partial void OnBoardThicknessMmChanged(double value) => LoadProfiles();
    partial void OnIsolationProfileChanged(CamProfile? value) => UpdateIsolationInfo();

    private void LoadProfiles()
    {
        var keep = (IsolationProfile?.Name, BottomProfile?.Name, DrillingProfile?.Name, CutoutProfile?.Name);
        var all = CamProfile.Defaults(Math.Max(0.2, BoardThicknessMm));

        void Fill(ObservableCollection<CamProfile> list, LayerRole role) {
            list.Clear();
            foreach (var p in all.Where(p => p.Role == role)) list.Add(p);
        }

        Fill(IsolationProfiles, LayerRole.Isolation);
        Fill(BottomProfiles, LayerRole.IsolationBottom);
        Fill(DrillingProfiles, LayerRole.Drilling);
        Fill(CutoutProfiles, LayerRole.Cutout);

        IsolationProfile = IsolationProfiles.FirstOrDefault(p => p.Name == keep.Item1) ?? IsolationProfiles.FirstOrDefault();
        BottomProfile = BottomProfiles.FirstOrDefault(p => p.Name == keep.Item2) ?? BottomProfiles.FirstOrDefault();
        DrillingProfile = DrillingProfiles.FirstOrDefault(p => p.Name == keep.Item3) ?? DrillingProfiles.FirstOrDefault();
        CutoutProfile = CutoutProfiles.FirstOrDefault(p => p.Name == keep.Item4) ?? CutoutProfiles.FirstOrDefault();
    }

    [RelayCommand]
    private void ImportFiles()
    {
        var dialog = new OpenFileDialog
        {
            Multiselect = true,
            Filter = "Gerber, furação ou .zip|*.gbr;*.ger;*.gtl;*.gbl;*.gko;*.gm1;*.gts;*.gbs;*.gto;*.gbo;*.drl;*.xln;*.txt;*.zip|Todos (*.*)|*.*",
        };
        if (dialog.ShowDialog() == true) Import(dialog.FileNames);
    }

    [RelayCommand]
    private void ImportFolder()
    {
        var dialog = new OpenFolderDialog { Title = "Pasta com os Gerbers e a furação" };
        if (dialog.ShowDialog() == true) Import(new[] { dialog.FolderName });
    }

    /// <summary>Imports files, folders or one .zip (also used by drag and drop).</summary>
    public void Import(IReadOnlyList<string> paths)
    {
        try
        {
            var board = BoardImport.FromPaths(paths);
            Board = board;
            BoardName = string.IsNullOrWhiteSpace(board.Name) ? "placa" : board.Name;
            Layers.Clear();
            foreach (var layer in board.Layers) Layers.Add(new LayerItem(layer, OnRolesChanged));
            DoubleSided = board.Layers.Any(l => l.Role == LayerRole.IsolationBottom);
            HasBoard = board.Layers.Count > 0;
            Outputs.Clear();
            BoardSizeText = board.Layers.Count == 0 ? "" : string.Format(PtBr, "{0:0.0} × {1:0.0} mm", board.BoardBounds.Width, board.BoardBounds.Height);
            OnPropertyChanged(nameof(HasOutputs));
            Summary = board.Layers.Count == 0
                ? "Nenhum Gerber ou Excellon reconhecido nesses arquivos."
                : string.Format(PtBr, "{0}: {1} arquivo(s), placa {2:0.0} × {3:0.0} mm. Confira a função de cada arquivo.",
                    BoardName, board.Layers.Count, board.BoardBounds.Width, board.BoardBounds.Height);
            Warnings = board.Diagnostics.Count == 0 ? "" : string.Join(Environment.NewLine, board.Diagnostics.Select(d => "• " + d));
            UpdateIsolationInfo();
            PreviewChanged?.Invoke();
        }
        catch (Exception ex)
        {
            Summary = "Falha ao importar: " + ex.Message;
        }
    }

    private void OnRolesChanged()
    {
        DoubleSided = Layers.Any(l => l.File.Role == LayerRole.IsolationBottom);
        UpdateIsolationInfo();
        PreviewChanged?.Invoke();
    }

    private void UpdateIsolationInfo()
    {
        CutWidthText = MinGapText = "—";
        IsolationWarning = "";
        if (Board is null || IsolationProfile is null)
        {
            IsolationInfo = "";
            return;
        }

        var tool = Catalog.Find(IsolationProfile.ToolName ?? "");
        var layer = Board.WithRole(LayerRole.Isolation).FirstOrDefault(l => l.Gerber is not null);
        if (tool is null || layer?.Gerber is null)
        {
            IsolationInfo = tool is null ? "A fresa do perfil não está na biblioteca." : "Nenhuma camada marcada para isolar.";
            return;
        }

        var copper = Pulsar.Core.Gerber.GerberGeometryBuilder.Build(layer.Gerber);
        var report = IsolationCheck.Check(copper, tool, IsolationProfile.DepthMm);
        CutWidthText = report.CutWidthMm.ToString("0.000", PtBr);
        MinGapText = report.MinGapMm is double gap ? gap.ToString("0.000", PtBr) : "—";
        IsolationWarning = report.Warning ?? "";
        IsolationInfo = string.Format(PtBr, "{0} · {1:0.000} mm de profundidade · {2} passada(s)",
            tool.Name, IsolationProfile.DepthMm, IsolationProfile.Passes);
    }

    [RelayCommand]
    private void Generate()
    {
        if (Board is null || IsolationProfile is null || DrillingProfile is null || CutoutProfile is null)
        {
            Summary = "Importe uma placa antes de gerar.";
            return;
        }

        try
        {
            var plan = CamPlan.Build(Board, new CamSelection
            {
                Isolation = IsolationProfile,
                IsolationBottom = DoubleSided ? BottomProfile : null,
                Drilling = DrillingProfile,
                Cutout = CutoutProfile,
                BoardThicknessMm = BoardThicknessMm,
                AlignmentHoles = DoubleSided,
            }, Catalog);

            string folder = System.IO.Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "Pulsar", BoardName);
            var paths = plan.WriteTo(folder, BoardName);

            Outputs.Clear();
            for (int i = 0; i < paths.Count; i++)
            {
                Outputs.Add(new CamFileItem(i + 1, System.IO.Path.GetFileName(paths[i]), paths[i], plan.Outputs[i].Summary));
            }

            OutputFolder = folder;
            OnPropertyChanged(nameof(HasOutputs));

            DrillGroups.Clear();
            foreach (var g in plan.DrillGroups)
            {
                DrillGroups.Add(string.Format(PtBr, "{0} → furos de {1} mm ({2})", g.Bit.Name,
                    string.Join(", ", g.HoleDiametersMm.Select(d => d.ToString("0.###", PtBr))), g.Hits + g.Slots));
            }

            Warnings = plan.Warnings.Count == 0 ? "" : string.Join(Environment.NewLine, plan.Warnings.Select(w => "• " + w));
            Summary = paths.Count == 0
                ? "Nada gerado: marque ao menos uma camada."
                : $"{paths.Count} arquivo(s) em {folder}. Abra o primeiro (isolamento) e siga a sequência.";
        }
        catch (Exception ex)
        {
            Summary = "Falha ao gerar o CAM: " + ex.Message;
        }
    }

    [RelayCommand]
    private void Open(CamFileItem? item)
    {
        if (item is not null) OpenRequested?.Invoke(item.Path);
    }

    [RelayCommand]
    private void OpenOutputFolder()
    {
        if (System.IO.Directory.Exists(OutputFolder))
        {
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(OutputFolder) { UseShellExecute = true });
        }
    }
}
