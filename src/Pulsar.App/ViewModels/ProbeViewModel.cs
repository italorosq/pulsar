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
using coppercli.Core.GCode;

namespace Pulsar.App.ViewModels;

/// <summary>
/// The height map: measured with the side probe (no tool in the collet) in MACHINE coordinates,
/// relative to a reference point the operator chooses on spare copper. The tool is later zeroed
/// with the touch plate on that same point, so the map holds for every tool.
/// </summary>
public partial class ProbeViewModel : ObservableObject
{
    private static readonly CultureInfo PtBr = CultureInfo.GetCultureInfo("pt-BR");

    private readonly MachineService _service = AppServices.Machine;
    private readonly PauseGate _pause = new();
    private GCodeFile? _file;
    private CancellationTokenSource? _cts;

    /// <summary>The map in machine coordinates (null for a legacy .pgrid).</summary>
    public HeightMap? Map { get; private set; }

    /// <summary>The same values in work coordinates, for the viewport surface, the 2D map and the remill.</summary>
    public ProbeGrid? Grid { get; private set; }

    public event EventHandler<GCodeFile>? Applied;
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
        _service.Changed += OnMachineChanged;
        UpdateWorkflowStatus();
    }

    partial void OnColumnsChanged(int value) => UpdateGridSummary();
    partial void OnRowsChanged(int value) => UpdateGridSummary();
    partial void OnMarginChanged(double value) => UpdateGridSummary();
    partial void OnReferenceXChanged(double? value) => OnPropertyChanged(nameof(ReferenceText));
    partial void OnReferenceYChanged(double? value) => OnPropertyChanged(nameof(ReferenceText));

    partial void OnHasMapChanged(bool value)
    {
        OnPropertyChanged(nameof(CanApplyMap));
        ApplyMapCommand.NotifyCanExecuteChanged();
        UpdateWorkflowStatus();
    }

    partial void OnRunningChanged(bool value)
    {
        ProbeCommand.NotifyCanExecuteChanged();
        UpdateWorkflowStatus();
    }

    private void OnMachineChanged()
    {
        var dispatcher = Application.Current?.Dispatcher;
        if (dispatcher is null || dispatcher.CheckAccess())
        {
            UpdateWorkflowStatus();
            return;
        }

        dispatcher.BeginInvoke(UpdateWorkflowStatus);
    }

    private void OnStopRequested()
    {
        _cts?.Cancel();
        _pause.Resume();
    }

    public void SetFile(GCodeFile file)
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

    private void UpdateWorkflowStatus()
    {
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
                    ? "4. Em Origem, zere X e Y (a origem do G-code). O Z é zerado depois, com a bolacha na referência."
                    : !facts.Idle
                        ? "A máquina precisa estar parada antes de mapear."
                        : HasMap
                            ? "Mapa completo. Zere o Z com a bolacha no ponto de referência e clique em Aplicar."
                            : "5. SEM FRESA NA PINÇA e spindle desligado: deixe o apalpador 2 a 4 mm acima do cobre e clique em Mapear.";
    }

    private bool CanProbe()
    {
        var facts = _service.Facts(false, false);
        return !Running && _file is not null && facts.Connected && facts.Idle
            && facts.Homed && facts.ZeroX && facts.ZeroY;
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
        var machine = _service.Machine;
        var routine = _service.CreateProbeRoutine();
        if (area is null || machine is null || routine is null)
        {
            Status = "Abra um G-code com área de corte e conecte a máquina.";
            return;
        }

        var g54 = machine.WorkOffset;
        var (minX, minY, maxX, maxY) = area.Value;
        double refX = ReferenceX ?? minX;
        double refY = ReferenceY ?? minY;

        HeightMap map;
        try
        {
            map = Map is { IsComplete: false } partial && SameGeometry(partial, minX + g54.X, minY + g54.Y, maxX + g54.X, maxY + g54.Y)
                ? partial
                : HeightMap.CreateByCount(minX + g54.X, minY + g54.Y, maxX + g54.X, maxY + g54.Y, Columns, Rows,
                                          refX + g54.X, refY + g54.Y);
        }
        catch (ArgumentException ex)
        {
            Status = ex.Message;
            return;
        }

        if (!ConfirmNoTool()) return;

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
            sim.SideProbeMounted = true;
            sim.ToolInstalled = false;
            sim.PlateClipped = false;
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
    }

    private bool ConfirmNoTool() => MessageBox.Show(
        "Mapa com o apalpador lateral:" + Environment.NewLine + Environment.NewLine
        + "• SEM fresa na pinça" + Environment.NewLine
        + "• Spindle DESLIGADO" + Environment.NewLine
        + "• Apalpador 2 a 4 mm acima do cobre" + Environment.NewLine
        + "• Bolacha fora da placa" + Environment.NewLine + Environment.NewLine
        + "Começar o mapa?",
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
            if (_service.Machine is not { Connected: true } machine)
            {
                Status = "Conecte a máquina: o mapa está em coordenadas de máquina e precisa do zero X/Y atual.";
                return;
            }

            var g54 = machine.WorkOffset;
            field = map.InWorkCoordinates(g54.X, g54.Y);
            Grid = map.ToProbeGrid(g54.X, g54.Y);
        }
        else if (Grid is { HasCompleteData: true } legacy)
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
            var result = LevelingPipeline.Apply(_file.GetGCode(), field, new LevelingOptions(Math.Max(0.1, MaxSegmentMm)));
            var levelled = GCodeFile.FromList(result.Lines);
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
                var g54 = _service.Machine?.WorkOffset;
                Grid = map.ToProbeGrid(g54?.X ?? 0, g54?.Y ?? 0);
                HasMap = map.IsComplete;
                if (HasMap) ShowRange(map);
                Status = map.IsComplete
                    ? "Mapa carregado (coordenadas de máquina): vale enquanto a placa não sair do lugar."
                    : "Mapa parcial carregado: Mapear mede só o que falta.";
            }
            else
            {
                Map = null;
                Grid = ProbeGrid.Load(path);
                HasMap = Grid.HasCompleteData;
                Range = Grid.HasValidHeights ? $"Z {Grid.MinHeight:0.###} .. {Grid.MaxHeight:0.###} mm" : "";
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
