using System.Windows;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Win32;
using Pulsar.App.Services;
using Pulsar.Core.GCode;
using Pulsar.Core.Safety;
using coppercli.Core.GCode;

namespace Pulsar.App.ViewModels;

public partial class ProbeViewModel : ObservableObject
{
    private readonly MachineService _service = AppServices.Machine;
    private GCodeFile? _file;
    private readonly object _returnGate = new();
    private CancellationTokenSource? _cts;
    private CancellationTokenSource? _returnCts;
    private volatile bool _emergencyStop;

    public ProbeGrid? Grid { get; private set; }

    public event EventHandler<GCodeFile>? Applied;
    public event Action? MapUpdated;

    [ObservableProperty] private int columns = 5;
    [ObservableProperty] private int rows = 5;
    [ObservableProperty] private double margin = 2;
    [ObservableProperty] private double safeZ = 5;
    [ObservableProperty] private double maxDepth = SettingsViewModel.LoadOrDefault().ProbeMaxDepthMm;
    [ObservableProperty] private double feed = 50;
    [ObservableProperty] private string status = "Abra um G-code e conecte a máquina.";
    [ObservableProperty] private double progress;
    [ObservableProperty] private bool running;
    [ObservableProperty] private string range = "";
    [ObservableProperty] private string fileLabel = "";
    [ObservableProperty] private bool hasMap;
    [ObservableProperty] private string workflowStatus = "1. Abra um G-code. 2. Faça homing. 3. Zere X, Y e Z. 4. Sonde. 5. Aplique o mapa.";

    /// <summary>Quantos pontos a grade terá e com que passo — o que o operador quer saber antes de sondar.</summary>
    [ObservableProperty] private string gridSummary = "Abra um G-code para calcular a grade.";

    /// <summary>Aplicar/salvar só faz sentido com uma grade medida por inteiro.</summary>
    public bool CanApplyMap => HasMap && Grid?.HasCompleteData == true;

    partial void OnColumnsChanged(int value)
    {
        UpdateGridSummary();
        UpdatePreviewGrid();
    }

    partial void OnRowsChanged(int value)
    {
        UpdateGridSummary();
        UpdatePreviewGrid();
    }

    partial void OnMarginChanged(double value)
    {
        UpdateGridSummary();
        UpdatePreviewGrid();
    }

    [RelayCommand]
    private void FitToFile()
    {
        if (_file is null)
        {
            Status = "Abra um G-code antes de ajustar a grade.";
            return;
        }

        Margin = 0;
        Status = "Grade ajustada aos limites de corte do G-code.";
        UpdateGridSummary();
        UpdatePreviewGrid();
    }

    partial void OnHasMapChanged(bool value)
    {
        OnPropertyChanged(nameof(CanApplyMap));
        ApplyMapCommand.NotifyCanExecuteChanged();
        UpdateWorkflowStatus();
    }

    private void UpdateGridSummary()
    {
        if (_file is null)
        {
            GridSummary = "Abra um G-code para calcular a grade.";
            return;
        }

        var (min, max) = _file.CuttingBounds;
        if (max.X - min.X < 0.001 && max.Y - min.Y < 0.001)
        {
            GridSummary = "O arquivo não tem movimento para sondar.";
            return;
        }

        int cols = Math.Max(2, Columns);
        int rows = Math.Max(2, Rows);
        double width = max.X - min.X + 2 * Math.Max(0, Margin);
        double height = max.Y - min.Y + 2 * Math.Max(0, Margin);
        double spacing = Math.Max(width / (cols - 1), height / (rows - 1));
        var grid = ProbeGrid.ForJob(min, max, Math.Max(0, Margin), Math.Max(0.5, spacing));

        GridSummary = $"{grid.SizeX} × {grid.SizeY} = {grid.TotalPoints} pontos · passo {grid.GridX:0.#} × {grid.GridY:0.#} mm"
                    + $" · área {width:0.#} × {height:0.#} mm";
    }

    private void UpdatePreviewGrid()
    {
        if (_file is null || Running || Grid?.Progress > 0) return;

        var (min, max) = _file.CuttingBounds;
        if (max.X - min.X <= 0 || max.Y - min.Y <= 0) return;

        int cols = Math.Max(2, Columns);
        int rows = Math.Max(2, Rows);
        double width = max.X - min.X + 2 * Math.Max(0, Margin);
        double height = max.Y - min.Y + 2 * Math.Max(0, Margin);
        double spacing = Math.Max(width / (cols - 1), height / (rows - 1));

        Grid = ProbeGrid.ForJob(min, max, Math.Max(0, Margin), Math.Max(0.5, spacing));
        HasMap = false;
        Range = "";
        MapUpdated?.Invoke();
    }

    public ProbeViewModel()
    {
        // A parada de emergência do cabeçalho tem de encerrar o laço de probe: o token sozinho não
        // interrompe o G38.2 que já está em curso.
        _service.StopRequested += OnStopRequested;
        _service.Changed += OnMachineChanged;
    }

    public bool IsProbeReady => CanProbe();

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
                ? "3. Faça homing antes de mover ou sondar."
                : !facts.ZeroX || !facts.ZeroY || !facts.ZeroZ
                    ? "4. Em Origem, zere X, Y e Z na posição da placa."
                    : !facts.Idle
                        ? "A máquina precisa estar parada antes de iniciar o probe."
                        : HasMap
                            ? "Mapa completo. 5. Confira os pontos e clique em Aplicar para nivelar o G-code."
                            : "5. Confira a grade e clique em Sondar a grade.";
    }

    private void OnStopRequested()
    {
        _emergencyStop = true;
        _cts?.Cancel();
        lock (_returnGate)
        {
            _returnCts?.Cancel();
        }

        Running = false;
        Status = "Probe interrompido pela parada de emergência.";
    }

    partial void OnRunningChanged(bool value)
    {
        OnPropertyChanged(nameof(IsProbeReady));
        ProbeCommand.NotifyCanExecuteChanged();
        UpdateWorkflowStatus();
    }

    private bool CanProbe()
    {
        var facts = _service.Facts(false, false);
        return !Running && _file is not null && facts.Connected && facts.Idle
            && facts.Homed && facts.ZeroX && facts.ZeroY && facts.ZeroZ;
    }

    public void SetFile(GCodeFile file)
    {
        _file = file;
        Grid = null;
        HasMap = false;
        FileLabel = file.FileName;
        Status = "Arquivo carregado. Configure a grade e sonde.";
        Range = "";
        UpdateGridSummary();
        UpdatePreviewGrid();
        UpdateWorkflowStatus();
        MapUpdated?.Invoke();
    }

    [RelayCommand(CanExecute = nameof(CanProbe))]
    private async Task Probe()
    {
        _emergencyStop = false;

        if (_file is null)
        {
            Status = "Abra um G-code primeiro.";
            return;
        }

        if (!CanProbe())
        {
            UpdateWorkflowStatus();
            Status = WorkflowStatus;
            return;
        }

        var (min, max) = _file.CuttingBounds;
        double width = max.X - min.X;
        double height = max.Y - min.Y;

        if (width <= 0 || height <= 0)
        {
            Status = "O arquivo não tem área de corte.";
            return;
        }

        double probeWidth = width + 2 * Math.Max(0, Margin);
        double probeHeight = height + 2 * Math.Max(0, Margin);
        double spacing = Math.Max(probeWidth / Math.Max(1, Columns - 1),
                                  probeHeight / Math.Max(1, Rows - 1));

        // A mesma área e o mesmo passo reaproveitam a grade: só os pontos que faltaram são sondados,
        // em vez de medir a placa inteira de novo.
        double expectedMinX = min.X - Math.Max(0, Margin);
        double expectedMinY = min.Y - Math.Max(0, Margin);
        double expectedMaxX = max.X + Math.Max(0, Margin);
        double expectedMaxY = max.Y + Math.Max(0, Margin);
        bool sameGrid = !HasMap && Grid is not null
            && Math.Abs(Grid.Min.X - expectedMinX) < 1e-6 && Math.Abs(Grid.Min.Y - expectedMinY) < 1e-6
            && Math.Abs(Grid.Max.X - expectedMaxX) < 1e-6 && Math.Abs(Grid.Max.Y - expectedMaxY) < 1e-6
            && Math.Abs(Grid.GridX - spacing) < 1e-6 && Math.Abs(Grid.GridY - spacing) < 1e-6;

        var grid = sameGrid ? Grid! : ProbeGrid.ForJob(min, max, Margin, Math.Max(0.5, spacing));

        if (sameGrid)
        {
            grid.RequeueUnmeasuredPoints();
        }

        string? coordinateError = await _service.SelectWorkCoordinatesAsync();
        if (coordinateError is not null)
        {
            Status = coordinateError;
            return;
        }

        // O mapa pertence a este arquivo e a este zero de trabalho; sem isso, aplicar mais tarde
        // contra outro zero desloca todos os Z.
        var machinePosition = _service.WorkPosition;
        grid.Context = new ProbeContext(_file.FilePath, machinePosition);

        // Every point is checked before the first move: a grid that leaves the work area never starts.
        if (!ValidateGrid(grid, out string reason))
        {
            Status = reason;
            return;
        }

        var start = _service.WorkPosition;
        double returnSafeZ = SafeZ;
        bool hasReturnPoint = double.IsFinite(start.X) && double.IsFinite(start.Y)
            && _service.Limits.ContainsXY(start.X, start.Y);
        bool returnToStart = false;

        // V2 (auditoria 06): Running/Progress/_cts ANTES de Grid/Columns/Rows. Os setters de
        // Columns/Rows chamam UpdatePreviewGrid, cujo guarda lê Running; na ordem antiga, numa
        // placa não-quadrada o Rows mudava (ceil menor que o preset) ANTES do guarda fechar e
        // a Grid medida era trocada por uma gêmea vazia — Aplicar/Salvar mortos, mapa salvo
        // vazio, SurfaceOffset do re-mill quebrado.
        Running = true;
        Progress = 0;
        _cts = new CancellationTokenSource();

        Grid = grid;
        Columns = grid.SizeX;
        Rows = grid.SizeY;

        int total = grid.TotalPoints;
        int done = 0;
        int failed = 0;

        try
        {
            while (grid.TryPeekNext(out var point))
            {
                _cts.Token.ThrowIfCancellationRequested();

                var coordinate = grid.GetCoordinates(point.X, point.Y);
                Status = $"Sondando {done + 1}/{total} — X {coordinate.X:0.##} Y {coordinate.Y:0.##}";

                var (touched, z) = await _service.ProbeAtAsync(coordinate.X, coordinate.Y, SafeZ, MaxDepth, Feed, _cts.Token);

                if (touched)
                {
                    grid.RecordMeasurement(point.X, point.Y, z);
                }
                else
                {
                    grid.SkipPoint(point.X, point.Y);
                    failed++;
                    returnToStart = true;

                    if (!_service.IsConnected || !_service.IsHomed) break;
                }

                done++;
                Progress = total == 0 ? 0 : (double)done / total;
                MapUpdated?.Invoke();
            }

            if (grid.HasCompleteData)
            {
                HasMap = true;
                Range = $"Z {grid.MinHeight:0.###} .. {grid.MaxHeight:0.###} mm";
                Status = $"Probe completo: {total} pontos.";
            }
            else
            {
                Status = $"Probe incompleto: {failed} ponto(s) falharam. Sonde de novo para medir só o que falta.";
            }
        }
        catch (OperationCanceledException)
        {
            Status = "Probe interrompido.";
            returnToStart = true;
        }
        catch (Exception ex)
        {
            Status = "Falha durante o probe: " + ex.Message;
            returnToStart = true;
            MessageBox.Show(
                "A sondagem foi interrompida.\n\n" + ex.Message,
                "Falha no probe",
                MessageBoxButton.OK,
                MessageBoxImage.Error);
        }
        finally
        {
            _cts?.Dispose();
            _cts = null;

            try
            {
                if (returnToStart && hasReturnPoint && !_emergencyStop)
                {
                    var returnCts = new CancellationTokenSource();

                    lock (_returnGate)
                    {
                        _returnCts = returnCts;
                        if (_emergencyStop) returnCts.Cancel();
                    }

                    try
                    {
                        string? returnError = await _service.ReturnToWorkXYAsync(
                            start.X, start.Y, returnSafeZ, returnCts.Token);

                        if (returnError is not null)
                        {
                            Status = returnError;
                        }
                        else if (!string.IsNullOrEmpty(Status))
                        {
                            Status += " A máquina voltou ao XY de início.";
                        }
                    }
                    catch (Exception ex)
                    {
                        Status = "Falha ao voltar ao XY: " + ex.Message;
                    }
                    finally
                    {
                        lock (_returnGate)
                        {
                            if (ReferenceEquals(_returnCts, returnCts)) _returnCts = null;
                        }

                        returnCts.Dispose();
                    }
                }
            }
            finally
            {
                Running = false;
                MapUpdated?.Invoke();
            }
        }
    }

    private bool ValidateGrid(ProbeGrid grid, out string reason)
    {
        var limits = _service.Limits;

        if (!limits.IsUsable)
        {
            reason = "Perfil da máquina inválido (aba Configurações).";
            return false;
        }

        var facts = _service.Facts(false, false);
        if (!facts.Connected || !facts.Homed || !facts.ZeroX || !facts.ZeroY || !facts.ZeroZ || !facts.Idle)
        {
            reason = WorkflowStatus;
            return false;
        }

        if (!double.IsFinite(SafeZ) || SafeZ <= 0 || SafeZ > limits.ZMm)
        {
            reason = $"Altura segura fora do curso Z (0 a {limits.ZMm:0.###} mm).";
            return false;
        }

        if (!double.IsFinite(Feed) || Feed <= 0)
        {
            reason = "Avanço do probe inválido.";
            return false;
        }

        if (!limits.AcceptsProbeDepth(MaxDepth))
        {
            reason = $"A busca do probe deve ser maior que {MachineLimits.MinimumProbeDepthMm:0.###} mm e no máximo {limits.ProbeMaxDepthMm:0.###} mm.";
            return false;
        }

        for (int x = 0; x < grid.SizeX; x++)
        {
            for (int y = 0; y < grid.SizeY; y++)
            {
                var point = grid.GetCoordinates(x, y);
                if (limits.ContainsXY(point.X, point.Y)) continue;

                reason = $"O ponto X{point.X:0.##} Y{point.Y:0.##} sai da área da máquina. Aumente a margem ou reduza a grade.";
                return false;
            }
        }

        reason = "";
        return true;
    }

    [RelayCommand]
    private void Stop()
    {
        // Cancelar o token não para o G38.2 já enviado: a parada de emergência do serviço é o que
        // interrompe o movimento, e ela também invalida o laço por StopRequested.
        _service.Stop();
        _cts?.Cancel();
        Status = "Probe interrompido. Faça homing e zere antes do próximo job.";
    }

    [RelayCommand(CanExecute = nameof(CanApplyMap))]
    private async Task ApplyMap()
    {
        if (_file is null || Grid is null) return;

        if (!Grid.HasCompleteData)
        {
            Status = "A grade está incompleta; não dá para aplicar.";
            return;
        }

        // Um mapa medido noutro zero (ou noutro arquivo) desloca todos os Z do job.
        if (_service.Machine is { Connected: true } machine)
        {
            string? coordinateError = await _service.SelectWorkCoordinatesAsync();
            if (coordinateError is not null)
            {
                Status = coordinateError;
                return;
            }

            var applicability = Grid.GetApplicability(_file.FilePath, machine.WorkPosition);

            if (applicability is ProbeApplicability.OriginMoved or ProbeApplicability.DifferentFile)
            {
                Status = applicability == ProbeApplicability.OriginMoved
                    ? "O zero de trabalho mudou desde o probe. Sonde de novo antes de aplicar."
                    : "Este mapa foi medido para outro arquivo. Sonde de novo.";
                return;
            }
        }

        try
        {
            // O aplicador do core soma o mapa a TODO G1, inclusive deslocamento (H1 do relatório do
            // parser): `G1 Z0.5` numa região de −1 mm virava Z−0,5 e passava a cortar. O
            // LevelingTransform do Pulsar só desloca o que corta e recusa o que não sabe tratar.
            var levelledLines = LevelingTransform.Apply(_file.GetGCode(), Grid);
            var levelled = GCodeFile.FromList(levelledLines);
            Applied?.Invoke(this, levelled);
            Status = "Height map aplicado ao G-code.";
        }
        catch (InvalidOperationException ex)
        {
            Status = "Não foi possível nivelar: " + ex.Message;
        }
        catch (Exception ex)
        {
            Status = "Falha ao aplicar o mapa: " + ex.Message;
        }
    }

    [RelayCommand]
    private void SaveMap()
    {
        if (Grid is null) return;

        var dialog = new SaveFileDialog { Filter = "Height map (*.pgrid)|*.pgrid" };
        if (dialog.ShowDialog() != true) return;

        Grid.Save(dialog.FileName);
        Status = "Mapa salvo em " + dialog.FileName;
    }

    [RelayCommand]
    private void LoadMap()
    {
        var dialog = new OpenFileDialog { Filter = "Height map (*.pgrid)|*.pgrid|Todos (*.*)|*.*" };
        if (dialog.ShowDialog() != true) return;

        LoadMapPath(dialog.FileName);
    }

    /// <summary>Loads a saved height map. Shared by the dialog and the layout-audit hook.</summary>
    public void LoadMapPath(string path)
    {
        try
        {
            Grid = ProbeGrid.Load(path);
            HasMap = Grid.HasCompleteData;
            Range = Grid.HasValidHeights ? $"Z {Grid.MinHeight:0.###} .. {Grid.MaxHeight:0.###} mm" : "";
            Status = "Mapa carregado.";
            MapUpdated?.Invoke();
        }
        catch (Exception ex)
        {
            Status = "Falha ao carregar o mapa: " + ex.Message;
        }
    }
}
