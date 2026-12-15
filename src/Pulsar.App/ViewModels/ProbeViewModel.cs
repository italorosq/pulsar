using Pulsar.Engine;
using Pulsar.Engine.GCode;
using System.Collections.ObjectModel;
using System.Globalization;
using System.IO;
using System.Windows;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Win32;
using Pulsar.App.Services;
using Pulsar.Core.GCode;
using Pulsar.Core.Leveling;
using Pulsar.Core.Probing;
using File = System.IO.File;


namespace Pulsar.App.ViewModels;

/// <summary>
/// The height map: measured with the side probe (no tool in the collet) in MACHINE coordinates,
/// relative to a reference point the operator chooses on spare copper. The tool is later zeroed
/// with the touch plate on that same point, so the map holds for every tool.
/// </summary>
/// <summary>One sub-step of "Placa &amp; mapa", shown as done / current / pending.</summary>
public partial class SubStepItem : ObservableObject
{
    public required int Number { get; init; }
    private string _title = "";
    private string _hint = "";

    /// <summary>Settable: the texts follow the chosen map probe (side probe or tool).</summary>
    public required string Title { get => _title; set => SetProperty(ref _title, value); }
    public required string Hint { get => _hint; set => SetProperty(ref _hint, value); }

    [ObservableProperty] private bool isDone;
    [ObservableProperty] private bool isCurrent;
}

public partial class ProbeViewModel : ObservableObject
{
    private static readonly CultureInfo PtBr = CultureInfo.GetCultureInfo("pt-BR");

    private readonly MachineService _service = AppServices.Machine;
    private readonly PauseGate _pause = new();
    private GCodeProgram? _file;
    private CancellationTokenSource? _cts;

    /// <summary>The map in machine coordinates (null for a legacy .pgrid).</summary>
    public HeightMap? Map { get; private set; }

    /// <summary>The same values in work coordinates, for the viewport surface, the 2D map and the remill.</summary>
    public ProbeGrid? Grid { get; private set; }

    public event EventHandler<GCodeProgram>? Applied;

    /// <summary>A placed program was written to this path; the shell loads it as the current file.</summary>
    public event Action<string>? PlacedFileReady;

    /// <summary>The board found by the side probe, in machine coordinates.</summary>
    public BoardRect? LocatedBoard { get; private set; }

    [ObservableProperty] private string boardSummary = "Nenhuma placa localizada — posicione o apalpador sobre o cobre e clique em Localizar.";
    [ObservableProperty] private bool hasBoard;

    /// <summary>Margin between the drawing and the board edges when placing (mm).</summary>
    [ObservableProperty] private double placementMargin = 3;

    /// <summary>Map the located board (inset by the margin) instead of the G-code area.</summary>
    [ObservableProperty] private bool mapOverBoard;

    /// <summary>
    /// "Localizar a placa" is an optional feature still in development: it needs the side probe, which
    /// is not built on the machine yet. Off by default; X/Y is zeroed by hand in Origem.
    /// </summary>
    [ObservableProperty] private bool boardLocatorEnabled;

    partial void OnBoardLocatorEnabledChanged(bool value)
    {
        if (!value) MapOverBoard = false;
        RefreshSubSteps();
    }

    /// <summary>Board corners in WORK coordinates, for the viewport.</summary>
    public IReadOnlyList<(double X, double Y)>? LocatedBoardWork =>
        LocatedBoard is { } b && _service.Engine is { } m
            ? b.Corners().Select(c => (c.X - m.Snapshot.Wco.X, c.Y - m.Snapshot.Wco.Y)).ToList()
            : null;

    /// <summary>The reference point in WORK coordinates, for the viewport.</summary>
    public (double X, double Y)? ReferenceWork =>
        Map is { } map && _service.Engine is { } m
            ? (map.ReferenceX - m.Snapshot.Wco.X, map.ReferenceY - m.Snapshot.Wco.Y)
            : ReferenceX is double rx && ReferenceY is double ry ? (rx, ry) : null;
    public event Action? MapUpdated;

    [ObservableProperty] private int columns = 5;
    [ObservableProperty] private int rows = 5;
    [ObservableProperty] private double margin = 2;

    /// <summary>Longest straight piece of the corrected program (mm).</summary>
    [ObservableProperty] private double maxSegmentMm = 1.0;

    /// <summary>Reference point in WORK coordinates; null = lower-left corner of the area.</summary>
    [ObservableProperty] private double? referenceX;
    [ObservableProperty] private double? referenceY;

    [ObservableProperty] private string status = "Abra um G-code e conecte a máquina.";
    [ObservableProperty] private double progress;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsProbeReady))]
    private bool running;

    [ObservableProperty] private bool paused;
    [ObservableProperty] private string range = "";
    [ObservableProperty] private string fileLabel = "";
    [ObservableProperty] private bool hasMap;
    [ObservableProperty] private string levelingSummary = "";
    [ObservableProperty] private string workflowStatus = "";
    [ObservableProperty] private string gridSummary = "Abra um G-code para calcular a grade.";

    /// <summary>
    /// What touches the copper for the map (ADR 0005): the tool (default, the side probe is not built
    /// yet) or the side probe. Starts from the saved choice.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsToolProbe), nameof(IsSideProbe), nameof(MapProbeReminder), nameof(ToolStepReminder))]
    private MapProbe mapProbe = AppServices.Machine.ProbeSettings.DefaultMapProbe;

    /// <summary>Two-way for the radio buttons; the operator's choice is saved as the new default.</summary>
    public bool IsToolProbe
    {
        get => MapProbe == MapProbe.Tool;
        set { if (value) ChooseMapProbe(MapProbe.Tool); }
    }

    public bool IsSideProbe
    {
        get => MapProbe == MapProbe.SideProbe;
        set { if (value) ChooseMapProbe(MapProbe.SideProbe); }
    }

    private void ChooseMapProbe(MapProbe probe)
    {
        MapProbe = probe;
        if (_service.ProbeSettings.DefaultMapProbe == probe) return;

        // Saving never blocks the choice: an invalid saved profile only keeps the old default on disk.
        string? error = SettingsViewModel.SaveProbe(_service.ProbeSettings with { DefaultMapProbe = probe });
        if (error is not null)
        {
            _service.ProbeSettings = _service.ProbeSettings with { DefaultMapProbe = probe };
            Status = "A escolha do apalpador vale nesta sessão, mas não foi salva: " + error;
        }
    }

    /// <summary>The amber reminder above "Mapear".</summary>
    public string MapProbeReminder => MapProbe == MapProbe.Tool
        ? string.Format(PtBr, "Spindle desligado · garra na fresa/pinça e cobre na entrada de probe · descida lenta {0:0}/{1:0} mm/min (fresa V é frágil) · a grade inteira dentro da placa",
            _service.ProbeSettings.ToolFastFeed, _service.ProbeSettings.ToolSlowFeed)
        : "Spindle desligado · sem fresa na pinça · bolacha fora da placa";

    /// <summary>The amber reminder of the last step (zero + apply).</summary>
    public string ToolStepReminder => MapProbe == MapProbe.Tool
        ? "O mapa com a fresa já zera o Z dela. Trocou a fresa? Ir para a referência → Zerar no cobre (ou com a bolacha); o mapa continua valendo."
        : "Spindle desligado · garra conectada na fresa · bolacha no ponto de referência";

    partial void OnMapProbeChanged(MapProbe value)
    {
        UpdateWorkflowStatus();
    }

    // Kept for the old bindings of the screen; the probe parameters live in Configurações now.
    public double MaxDepth { get; set; } = 10;

    public bool CanApplyMap => HasMap;

    public bool IsProbeReady => CanProbe();

    public string ReferenceText => ReferenceX is not double rx || ReferenceY is not double ry
        ? "Referência: canto inferior esquerdo da área (padrão)"
        : string.Format(PtBr, "Referência: X{0:0.###}  Y{1:0.###} (trabalho)", rx, ry);

    public ProbeViewModel()
    {
        _service.StopRequested += OnStopRequested;
        _machineChanged = new UiCoalescer(UpdateWorkflowStatus);
        _service.Changed += _machineChanged.Request;
        SubSteps.Add(new SubStepItem { Number = 1, Title = "Homing", Hint = "Máquina → Homing. As posições são guardadas em coordenadas de máquina." });
        SubSteps.Add(new SubStepItem { Number = 2, Title = "Localizar a placa", Hint = "Sem fresa, apalpador 2–4 mm acima do cobre perto do centro → Localizar. Ou zere X/Y à mão em Origem." });
        SubSteps.Add(new SubStepItem { Number = 3, Title = "Ponto de referência", Hint = "Uma sobra de cobre dentro da área: é ali que a bolacha vai ficar." });
        SubSteps.Add(new SubStepItem { Number = 4, Title = "Mapear (sem fresa)", Hint = "Spindle desligado, sem fresa na pinça → Mapear." });
        SubSteps.Add(new SubStepItem { Number = 5, Title = "Fresa + bolacha", Hint = "Prenda a fresa, bolacha na referência, garra conectada → Zerar com a bolacha → Aplicar." });
        UpdateWorkflowStatus();
    }

    public ObservableCollection<SubStepItem> SubSteps { get; } = new();

    /// <summary>The machine commands this screen uses (homing, plate zero, go to reference).</summary>
    public MachineViewModel? Machine
    {
        get => _machine;
        set
        {
            if (_machine is not null) _machine.PropertyChanged -= OnMachinePropertyChanged;
            _machine = value;
            if (_machine is not null) _machine.PropertyChanged += OnMachinePropertyChanged;
            OnPropertyChanged();
            RefreshSubSteps();
        }
    }

    private MachineViewModel? _machine;

    private void OnMachinePropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(MachineViewModel.IsZeroZ) or nameof(MachineViewModel.HasHeightMap)
            or nameof(MachineViewModel.IsHomed) or nameof(MachineViewModel.IsZeroX))
        {
            RefreshSubSteps();
        }
    }

    [ObservableProperty] private string currentSubStepHint = "";

    private void RefreshSubSteps()
    {
        if (SubSteps.Count < 5) return;
        ApplySubStepTexts();
        var facts = _service.Facts(false, false);
        bool[] done =
        {
            facts.Homed,
            HasBoard || (facts.ZeroX && facts.ZeroY),
            ReferenceX is not null || Map is not null,
            HasMap,
            HasMap && facts.ZeroZ && (_machine?.HasHeightMap ?? false),
        };

        int current = Array.FindIndex(done, d => !d);
        for (int i = 0; i < SubSteps.Count; i++)
        {
            SubSteps[i].IsDone = done[i];
            SubSteps[i].IsCurrent = i == current;
        }

        CurrentSubStepHint = current < 0
            ? "Pronto para fresar: avance para Fresar."
            : $"{current + 1}. {SubSteps[current].Hint}";
    }

    /// <summary>Sub-step texts for the chosen probe; the constructor's are the side-probe ones.</summary>
    private void ApplySubStepTexts()
    {
        bool tool = MapProbe == MapProbe.Tool;
        // Localizar a placa é opcional e experimental (precisa do apalpador lateral): o caminho
        // normal é zerar X/Y à mão em Origem.
        SubSteps[1].Title = "Origem X/Y";
        SubSteps[1].Hint = BoardLocatorEnabled && !tool
            ? "Zere X/Y à mão em Origem, ou (experimental) apalpador 2–4 mm acima do cobre perto do centro → Localizar."
            : "Em Origem, leve a fresa ao canto da placa e zere X e Y à mão.";
        SubSteps[2].Hint = tool
            ? "Uma sobra de cobre limpo dentro da área: é ali que a fresa toca primeiro e onde o Z é zerado."
            : "Uma sobra de cobre dentro da área: é ali que a bolacha vai ficar.";
        SubSteps[3].Title = tool ? "Mapear com a fresa" : "Mapear (sem fresa)";
        SubSteps[3].Hint = tool
            ? "Spindle desligado, garra na fresa e cobre na entrada de probe, ponta 1–3 mm acima da referência → Mapear."
            : "Spindle desligado, sem fresa na pinça → Mapear.";
        SubSteps[4].Title = tool ? "Zero de Z + aplicar" : "Fresa + bolacha";
        SubSteps[4].Hint = tool
            ? "O toque da referência já zerou o Z desta fresa: retire a garra → Aplicar. Trocou a fresa? Ir para a referência → Zerar no cobre."
            : "Prenda a fresa, bolacha na referência, garra conectada → Zerar com a bolacha → Aplicar.";
    }

    partial void OnColumnsChanged(int value) => UpdateGridSummary();
    partial void OnRowsChanged(int value) => UpdateGridSummary();
    partial void OnMarginChanged(double value) => UpdateGridSummary();
    partial void OnMapOverBoardChanged(bool value) => UpdateGridSummary();
    partial void OnReferenceXChanged(double? value)
    {
        OnPropertyChanged(nameof(ReferenceText));
        RefreshSubSteps();
    }
    partial void OnReferenceYChanged(double? value) => OnPropertyChanged(nameof(ReferenceText));

    partial void OnHasMapChanged(bool value)
    {
        OnPropertyChanged(nameof(CanApplyMap));
        ApplyMapCommand.NotifyCanExecuteChanged();
        UpdateWorkflowStatus();
    }

    /// <summary>The probe choice is locked while a routine runs.</summary>
    public bool CanChooseProbe => !Running;

    partial void OnRunningChanged(bool value)
    {
        OnPropertyChanged(nameof(CanChooseProbe));
        ProbeCommand.NotifyCanExecuteChanged();
        UpdateWorkflowStatus();
    }

    /// <summary>O Changed do serviço chega a cada "ok" do stream: um refresh pendente por vez.</summary>
    private readonly UiCoalescer _machineChanged;

    private void OnStopRequested()
    {
        _cts?.Cancel();
        _pause.Resume();
    }

    public void SetFile(GCodeProgram file)
    {
        _file = file;
        Map = null;
        Grid = null;
        HasMap = false;
        LevelingSummary = "";
        FileLabel = file.FileName;
        Status = "Arquivo carregado. Escolha o ponto de referência e mapeie.";
        Range = "";
        UpdateGridSummary();
        UpdateWorkflowStatus();
        MapUpdated?.Invoke();
    }

    private (double MinX, double MinY, double MaxX, double MaxY)? WorkArea()
    {
        if (MapOverBoard && LocatedBoard is { } board && _service.Engine is { } machine)
        {
            // The largest axis-aligned rectangle well inside the (slightly rotated) board.
            double inset = Math.Max(1, PlacementMargin);
            var inner = new[] { board.FromBoard(inset, inset), board.FromBoard(board.Width - inset, inset),
                                board.FromBoard(board.Width - inset, board.Height - inset), board.FromBoard(inset, board.Height - inset) };
            double minX = Math.Max(inner[0].X, inner[3].X), maxX = Math.Min(inner[1].X, inner[2].X);
            double minY = Math.Max(inner[0].Y, inner[1].Y), maxY = Math.Min(inner[2].Y, inner[3].Y);
            var g54 = machine.Snapshot.Wco;
            return maxX - minX > 1 && maxY - minY > 1
                ? (minX - g54.X, minY - g54.Y, maxX - g54.X, maxY - g54.Y)
                : null;
        }

        if (_file is null) return null;
        var (min, max) = _file.CuttingBounds;
        if (max.X - min.X < 0.001 && max.Y - min.Y < 0.001) return null;
        double m = Math.Max(0, Margin);
        return (min.X - m, min.Y - m, max.X + m, max.Y + m);
    }

    private void UpdateGridSummary()
    {
        var area = WorkArea();
        if (area is null)
        {
            GridSummary = _file is null ? "Abra um G-code para calcular a grade." : "O arquivo não tem movimento para mapear.";
            return;
        }

        var (minX, minY, maxX, maxY) = area.Value;
        try
        {
            var preview = HeightMap.CreateByCount(minX, minY, maxX, maxY, Columns, Rows, minX, minY);
            GridSummary = string.Format(PtBr, "{0} × {1} = {2} pontos · passo {3:0.#} mm · área {4:0.#} × {5:0.#} mm",
                preview.Columns, preview.Rows, preview.TotalPoints, preview.Step, maxX - minX, maxY - minY);
        }
        catch (ArgumentException ex)
        {
            GridSummary = ex.Message;
        }
    }

    partial void OnHasBoardChanged(bool value) => RefreshSubSteps();

    private void UpdateWorkflowStatus()
    {
        RefreshSubSteps();
        OnPropertyChanged(nameof(IsProbeReady));
        ProbeCommand.NotifyCanExecuteChanged();

        if (_file is null)
        {
            WorkflowStatus = "1. Abra um G-code para definir a área da placa.";
            return;
        }

        var facts = _service.Facts(false, false);
        WorkflowStatus = !facts.Connected
            ? "2. Conecte a máquina."
            : !facts.Homed
                ? "3. Faça homing: o mapa é guardado em coordenadas de máquina."
                : !facts.ZeroX || !facts.ZeroY
                    ? MapProbe == MapProbe.Tool
                        ? "4. Em Origem, zere X e Y (a origem do G-code). O Z sai do toque da fresa na referência."
                        : "4. Em Origem, zere X e Y (a origem do G-code). O Z é zerado depois, com a bolacha na referência."
                    : !facts.Idle
                        ? "A máquina precisa estar parada antes de mapear."
                        : MapProbe == MapProbe.Tool
                            ? HasMap
                                ? "Mapa completo com a fresa. Retire a garra e clique em Aplicar. Se trocar a fresa, zere de novo no cobre ou com a bolacha."
                                : "5. FRESA NA PINÇA, spindle desligado, garra na fresa e cobre ligado ao probe: ponta 1 a 3 mm acima do ponto de referência e clique em Mapear."
                            : HasMap
                                ? "Mapa completo. Zere o Z com a bolacha no ponto de referência e clique em Aplicar."
                                : "5. SEM FRESA NA PINÇA e spindle desligado: deixe o apalpador 2 a 4 mm acima do cobre e clique em Mapear.";
    }

    private bool CanProbe()
    {
        var facts = _service.Facts(false, false);
        return !Running && (_file is not null || (MapOverBoard && LocatedBoard is not null))
            && facts.Connected && facts.Idle && facts.Homed && facts.ZeroX && facts.ZeroY;
    }

    // ============================ Localização da placa ============================

    [RelayCommand]
    private async Task LocateBoard()
    {
        var routine = _service.CreateProbeRoutine();
        if (routine is null || Running)
        {
            Status = "Conecte a máquina (ou o simulador) e faça homing.";
            return;
        }

        if (!BoardLocatorEnabled)
        {
            Status = "Localizar a placa é opcional e está em desenvolvimento (precisa do apalpador lateral). Zere X/Y à mão em Origem.";
            return;
        }

        if (MapProbe == MapProbe.Tool)
        {
            Status = "Localizar a placa usa o apalpador lateral (tem mola). Com a fresa, um passo fora da placa desceria até a mesa e quebraria a ponta: zere X/Y à mão em Origem.";
            return;
        }

        if (!ConfirmNoTool("Localizar a placa com o apalpador")) return;

        if (_service.Simulator is { } sim)
        {
            sim.SideProbeMounted = true;
            sim.ToolInstalled = false;
            sim.PlateClipped = false;
        }

        var here = _service.MachinePosition;
        double startX = here.X + routine.Settings.OffsetX, startY = here.Y + routine.Settings.OffsetY;
        var locator = new BoardLocator(BoardLocator.FromRoutine(routine), routine.Settings);
        locator.Progress += message => Application.Current?.Dispatcher.BeginInvoke(() => Status = message);

        Running = true;
        _cts = new CancellationTokenSource();
        try
        {
            var result = await ProbeGuard.RunAsync(routine.Machine, ct => locator.LocateAsync(startX, startY, ct), _cts.Token);
            if (!result.Ok)
            {
                Status = result.Error!;
                return;
            }

            var (board, message) = result.Value;
            Status = message;
            if (board is null)
            {
                BoardSummary = message;
                return;
            }

            LocatedBoard = board;
            HasBoard = true;
            BoardSummary = board.ToString();
            OnPropertyChanged(nameof(LocatedBoardWork));
            UpdateGridSummary();
            MapUpdated?.Invoke();
        }
        finally
        {
            _cts.Dispose();
            _cts = null;
            Running = false;
        }
    }

    /// <summary>
    /// Rotates and moves the program onto the located board: the work zero XY goes to the board
    /// corner plus the margin (G10 L2 P1) and the rotated program is loaded as the current file.
    /// </summary>
    [RelayCommand]
    private async Task PlaceOnBoard()
    {
        if (_file is null || LocatedBoard is null)
        {
            Status = "Abra um G-code e localize a placa antes de posicionar.";
            return;
        }

        var (min, max) = _file.CuttingBounds;
        Placement placement;
        try
        {
            placement = PlacementTransform.Place(_file.Normalized, LocatedBoard, Math.Max(0, PlacementMargin),
                min.X, min.Y, max.X, max.Y);
        }
        catch (InvalidOperationException ex)
        {
            Status = "Não foi possível posicionar: " + ex.Message;
            return;
        }

        if (!placement.Ok)
        {
            Status = placement.Problem!;
            return;
        }

        string? zero = await _service.SetWorkXYMachineAsync(placement.G54X, placement.G54Y);
        if (zero is not null)
        {
            Status = zero;
            return;
        }

        string name = Path.GetFileNameWithoutExtension(_file.FileName);
        string path = Path.Combine(Path.GetTempPath(), "Pulsar", $"{name}-na-placa.nc");
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllLines(path, placement.Lines);

        Status = string.Format(PtBr, "G-code rotacionado {0:+0.00;-0.00}° e posicionado com margem de {1:0.#} mm; zero X/Y no canto da placa.",
            placement.AngleDeg, PlacementMargin);
        PlacedFileReady?.Invoke(path);
    }

    /// <summary>The spindle (tool) position becomes the reference: jog there over spare copper.</summary>
    [RelayCommand]
    private void UseCurrentAsReference()
    {
        var p = _service.WorkPosition;
        if (!double.IsFinite(p.X) || !double.IsFinite(p.Y))
        {
            Status = "Conecte a máquina para usar a posição atual.";
            return;
        }

        ReferenceX = Math.Round(p.X, 3);
        ReferenceY = Math.Round(p.Y, 3);
        Status = "Referência gravada na posição atual da ferramenta. É aqui que a bolacha vai ficar.";
    }

    [RelayCommand(CanExecute = nameof(CanProbe))]
    private async Task Probe()
    {
        if (!CanProbe())
        {
            UpdateWorkflowStatus();
            Status = WorkflowStatus;
            return;
        }

        var area = WorkArea();
        var machine = _service.Engine;
        var probe = MapProbe;
        var routine = _service.CreateProbeRoutine(probe);
        if (area is null || machine is null || routine is null)
        {
            Status = "Abra um G-code com área de corte e conecte a máquina.";
            return;
        }

        var g54 = machine.Snapshot.Wco;
        var (minX, minY, maxX, maxY) = area.Value;
        double refX = ReferenceX ?? minX;
        double refY = ReferenceY ?? minY;

        HeightMap map;
        try
        {
            // A partial map resumes only with the same probe: the two record different spindle heights.
            map = Map is { IsComplete: false } partial && partial.Probe == probe && SameGeometry(partial, minX + g54.X, minY + g54.Y, maxX + g54.X, maxY + g54.Y)
                ? partial
                : HeightMap.CreateByCount(minX + g54.X, minY + g54.Y, maxX + g54.X, maxY + g54.Y, Columns, Rows,
                                          refX + g54.X, refY + g54.Y);
        }
        catch (ArgumentException ex)
        {
            Status = ex.Message;
            return;
        }

        if (probe == MapProbe.Tool ? !ConfirmToolProbe() : !ConfirmNoTool()) return;

        map.Probe = probe;
        map.WorkOffsetX = g54.X;
        map.WorkOffsetY = g54.Y;
        Map = map;
        Grid = map.ToProbeGrid(g54.X, g54.Y);
        HasMap = false;
        Running = true;
        Paused = false;
        Progress = 0;
        _cts = new CancellationTokenSource();
        MapUpdated?.Invoke();

        // The simulator plays the same accessory the flow is using.
        if (_service.Simulator is { } sim)
        {
            sim.SideProbeMounted = probe == MapProbe.SideProbe;
            sim.ToolInstalled = probe == MapProbe.Tool;
            sim.PlateClipped = false;
            sim.CopperClipped = probe == MapProbe.Tool;
        }

        var progress = new Progress<HeightMapProgress>(p =>
        {
            Status = p.Message;
            Progress = p.Total == 0 ? 0 : (double)p.Done / p.Total;
            Grid = map.ToProbeGrid(g54.X, g54.Y);
            MapUpdated?.Invoke();
        });

        try
        {
            var mapping = new HeightMapRoutine(routine);
            var result = await ProbeGuard.RunAsync(routine.Machine, ct => mapping.RunAsync(map, _pause, progress, ct), _cts.Token);

            Grid = map.ToProbeGrid(g54.X, g54.Y);
            if (!result.Ok)
            {
                Status = result.Error!;
                if (result.Aborted)
                {
                    MessageBox.Show("O mapa foi interrompido.\n\n" + result.Error, "Pulsar: mapa de altura",
                        MessageBoxButton.OK, MessageBoxImage.Warning);
                }
            }
            else
            {
                Status = result.Value!.Message;
                HasMap = map.IsComplete;
                if (HasMap) ShowRange(map);
            }
        }
        finally
        {
            _cts.Dispose();
            _cts = null;
            Running = false;
            Paused = false;
            MapUpdated?.Invoke();
        }

        // With the tool, the reference contact is this tool's Z zero (nothing moves).
        if (probe == MapProbe.Tool && map.IsComplete)
        {
            string mapMessage = Status;
            string? zero = Machine is { } m
                ? await m.ZeroFromToolMapAsync(map)
                : "Sem a tela da máquina: zere o Z no cobre ou com a bolacha antes de aplicar.";
            Status = zero is null
                ? mapMessage + " Z zerado pelo toque na referência: RETIRE A GARRA e clique em Aplicar."
                : mapMessage + " " + zero;
        }

        if (_service.Simulator is { } done) done.CopperClipped = false;
    }

    private bool ConfirmToolProbe()
    {
        var s = _service.ProbeSettings;
        return MessageBox.Show(
            "Mapa com a própria fresa:" + Environment.NewLine + Environment.NewLine
            + "• Spindle DESLIGADO (a fresa vai tocar o cobre parada)" + Environment.NewLine
            + "• Garra/jacaré na fresa ou na pinça; placa de cobre ligada à entrada de probe" + Environment.NewLine
            + "• Ponta da fresa 1 a 3 mm acima do ponto de referência" + Environment.NewLine
            + string.Format(PtBr, "• Descida lenta: {0:0} e {1:0} mm/min (Configurações). Fresa V é frágil.", s.ToolFastFeed, s.ToolSlowFeed) + Environment.NewLine
            + "• A grade inteira dentro da placa: fora dela a fresa não toca nada" + Environment.NewLine
            + "• Não troque a fresa depois: se trocar, zere o Z de novo (no cobre ou com a bolacha)" + Environment.NewLine + Environment.NewLine
            + "Começar?",
            "Pulsar: mapa com a fresa", MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No)
            == MessageBoxResult.Yes;
    }

    private bool ConfirmNoTool(string title = "Mapa com o apalpador lateral") => MessageBox.Show(
        title + ":" + Environment.NewLine + Environment.NewLine
        + "• SEM fresa na pinça" + Environment.NewLine
        + "• Spindle DESLIGADO" + Environment.NewLine
        + "• Apalpador 2 a 4 mm acima do cobre" + Environment.NewLine
        + "• Bolacha fora da placa" + Environment.NewLine + Environment.NewLine
        + "Começar?",
        "Pulsar: mapa de altura", MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No)
        == MessageBoxResult.Yes;

    private static bool SameGeometry(HeightMap map, double minX, double minY, double maxX, double maxY) =>
        map.Contains(minX, minY) && map.Contains(maxX, maxY);

    private void ShowRange(HeightMap map)
    {
        var (min, max) = map.DzRange();
        Range = string.Format(PtBr, "dz {0:+0.000;-0.000} … {1:+0.000;-0.000} mm · desnível máximo {2:0.000} mm",
            min, max, max - min);
    }

    [RelayCommand]
    private void PauseOrResume()
    {
        if (!Running) return;
        if (_pause.IsPaused)
        {
            _pause.Resume();
            Paused = false;
            Status = "Continuando o mapa…";
        }
        else
        {
            _pause.Pause();
            Paused = true;
            Status = "Pausa pedida: o mapa para depois do ponto atual.";
        }
    }

    [RelayCommand]
    private void Stop()
    {
        _cts?.Cancel();
        _pause.Resume();
        Status = "Mapa interrompido. Os pontos medidos foram mantidos.";
    }

    [RelayCommand(CanExecute = nameof(CanApplyMap))]
    private void ApplyMap()
    {
        if (_file is null) return;

        IHeightField field;
        if (Map is { IsComplete: true } map)
        {
            if (_service.Engine is not { IsConnected: true } machine)
            {
                Status = "Conecte a máquina: o mapa está em coordenadas de máquina e precisa do zero X/Y atual.";
                return;
            }

            var g54 = machine.Snapshot.Wco;
            field = map.InWorkCoordinates(g54.X, g54.Y);
            Grid = map.ToProbeGrid(g54.X, g54.Y);
        }
        else if (Grid is { IsComplete: true } legacy)
        {
            field = new ProbeGridField(legacy);
        }
        else
        {
            Status = "O mapa está incompleto; não dá para aplicar.";
            return;
        }

        try
        {
            var result = LevelingPipeline.Apply(_file.Normalized, field, new LevelingOptions(Math.Max(0.1, MaxSegmentMm)));
            var levelled = GCodeProgram.Parse(result.Lines);
            LevelingSummary = LevelingPipeline.Describe(result);
            Applied?.Invoke(this, levelled);
            Status = "Mapa aplicado ao G-code. " + LevelingSummary;
            MapUpdated?.Invoke();
        }
        catch (InvalidOperationException ex)
        {
            Status = "Não foi possível corrigir: " + ex.Message;
        }
        catch (Exception ex)
        {
            Status = "Falha ao aplicar o mapa: " + ex.Message;
        }
    }

    /// <summary>
    /// The current map applied again to <paramref name="lines"/> (used by "refresar mais fundo"), or
    /// null when there is no complete map to apply.
    /// </summary>
    public IReadOnlyList<string>? Relevel(IReadOnlyList<string> lines)
    {
        IHeightField? field = Map is { IsComplete: true } map && _service.Engine is { } machine
            ? map.InWorkCoordinates(machine.Snapshot.Wco.X, machine.Snapshot.Wco.Y)
            : Grid is { IsComplete: true } legacy ? new ProbeGridField(legacy) : null;
        return field is null ? null : LevelingPipeline.Apply(lines, field, new LevelingOptions(Math.Max(0.1, MaxSegmentMm))).Lines;
    }

    [RelayCommand]
    private void SaveMap()
    {
        if (Map is null && Grid is null) return;

        var dialog = new SaveFileDialog
        {
            Filter = Map is not null ? "Mapa do Pulsar (*.pmap)|*.pmap" : "Height map (*.pgrid)|*.pgrid",
        };
        if (dialog.ShowDialog() != true) return;

        if (Map is not null) Map.Save(dialog.FileName);
        else Grid!.Save(dialog.FileName);
        Status = "Mapa salvo em " + dialog.FileName;
    }

    [RelayCommand]
    private void ExportXyz()
    {
        if (Map is not { IsComplete: true } map)
        {
            Status = "Meça um mapa completo antes de exportar.";
            return;
        }

        var dialog = new SaveFileDialog { Filter = "Pontos X Y Z (*.txt)|*.txt" };
        if (dialog.ShowDialog() != true) return;

        map.ExportXyz(dialog.FileName);
        Status = "Pontos exportados (X Y dz, coordenadas de máquina) em " + dialog.FileName;
    }

    [RelayCommand]
    private void LoadMap()
    {
        var dialog = new OpenFileDialog { Filter = "Mapas (*.pmap;*.pgrid)|*.pmap;*.pgrid|Todos (*.*)|*.*" };
        if (dialog.ShowDialog() != true) return;

        LoadMapPath(dialog.FileName);
    }

    /// <summary>Loads a saved map (.pmap or legacy .pgrid). Shared by the dialog and the layout-audit hook.</summary>
    public void LoadMapPath(string path)
    {
        try
        {
            if (string.Equals(Path.GetExtension(path), ".pmap", StringComparison.OrdinalIgnoreCase))
            {
                var map = HeightMap.Load(path);
                Map = map;
                var g54 = _service.Engine?.Snapshot.Wco;
                Grid = map.ToProbeGrid(g54?.X ?? 0, g54?.Y ?? 0);
                HasMap = map.IsComplete;
                if (HasMap) ShowRange(map);
                MapProbe = map.Probe;
                Status = map.IsComplete
                    ? map.Probe == MapProbe.Tool
                        ? "Mapa medido com a fresa carregado (coordenadas de máquina): vale enquanto a placa não sair do lugar. Zere o Z no cobre (ou com a bolacha) no ponto de referência antes de aplicar."
                        : "Mapa carregado (coordenadas de máquina): vale enquanto a placa não sair do lugar."
                    : "Mapa parcial carregado: Mapear mede só o que falta.";
            }
            else
            {
                Map = null;
                Grid = ProbeGrid.Load(path);
                HasMap = Grid.IsComplete;
                Range = Grid.HasHeights ? $"Z {Grid.MinHeight:0.###} .. {Grid.MaxHeight:0.###} mm" : "";
                Status = "Mapa legado (.pgrid, coordenadas de trabalho) carregado.";
            }

            MapUpdated?.Invoke();
        }
        catch (Exception ex)
        {
            Status = "Falha ao carregar o mapa: " + ex.Message;
        }
    }
}
