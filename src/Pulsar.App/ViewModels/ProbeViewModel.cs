using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Win32;
using Pulsar.App.Services;
using Pulsar.Core.GCode;
using coppercli.Core.GCode;

namespace Pulsar.App.ViewModels;

public partial class ProbeViewModel : ObservableObject
{
    private readonly MachineService _service = AppServices.Machine;
    private GCodeFile? _file;
    private CancellationTokenSource? _cts;

    public ProbeGrid? Grid { get; private set; }

    public event EventHandler<GCodeFile>? Applied;
    public event Action? MapUpdated;

    [ObservableProperty] private int columns = 5;
    [ObservableProperty] private int rows = 5;
    [ObservableProperty] private double margin = 2;
    [ObservableProperty] private double safeZ = 5;
    [ObservableProperty] private double maxDepth = 3;
    [ObservableProperty] private double feed = 50;
    [ObservableProperty] private string status = "Abra um G-code e conecte a máquina.";
    [ObservableProperty] private double progress;
    [ObservableProperty] private bool running;
    [ObservableProperty] private string range = "";
    [ObservableProperty] private string fileLabel = "";
    [ObservableProperty] private bool hasMap;

    /// <summary>Quantos pontos a grade terá e com que passo — o que o operador quer saber antes de sondar.</summary>
    [ObservableProperty] private string gridSummary = "Abra um G-code para calcular a grade.";

    /// <summary>Aplicar/salvar só faz sentido com uma grade medida por inteiro.</summary>
    public bool CanApplyMap => HasMap && Grid?.HasCompleteData == true;

    partial void OnColumnsChanged(int value) => UpdateGridSummary();

    partial void OnRowsChanged(int value) => UpdateGridSummary();

    partial void OnMarginChanged(double value) => UpdateGridSummary();

    partial void OnHasMapChanged(bool value)
    {
        OnPropertyChanged(nameof(CanApplyMap));
        ApplyMapCommand.NotifyCanExecuteChanged();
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

        GridSummary = $"{cols} × {rows} = {cols * rows} pontos · passo {width / (cols - 1):0.#} × {height / (rows - 1):0.#} mm"
                    + $" · área {width:0.#} × {height:0.#} mm";
    }

    public ProbeViewModel()
    {
        // A parada de emergência do cabeçalho tem de encerrar o laço de probe: o token sozinho não
        // interrompe o G38.2 que já está em curso.
        _service.StopRequested += OnStopRequested;
    }

    private void OnStopRequested()
    {
        _cts?.Cancel();
        Running = false;
        Status = "Probe interrompido pela parada de emergência.";
    }

    partial void OnRunningChanged(bool value) => ProbeCommand.NotifyCanExecuteChanged();

    private bool CanProbe() => !Running;

    public void SetFile(GCodeFile file)
    {
        _file = file;
        Grid = null;
        HasMap = false;
        FileLabel = file.FileName;
        Status = "Arquivo carregado. Configure a grade e sonde.";
        Range = "";
        UpdateGridSummary();
        MapUpdated?.Invoke();
    }

    [RelayCommand(CanExecute = nameof(CanProbe))]
    private async Task Probe()
    {
        if (_file is null)
        {
            Status = "Abra um G-code primeiro.";
            return;
        }

        if (_service.Machine?.Connected != true)
        {
            Status = "Conecte a máquina primeiro (aba Máquina).";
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

        double spacing = Math.Max(width / Math.Max(1, Columns - 1), height / Math.Max(1, Rows - 1));

        // A mesma área e o mesmo passo reaproveitam a grade: só os pontos que faltaram são sondados,
        // em vez de medir a placa inteira de novo.
        bool sameGrid = Grid is not null
            && Math.Abs(Grid.Min.X - min.X) < 1e-6 && Math.Abs(Grid.Min.Y - min.Y) < 1e-6
            && Math.Abs(Grid.Max.X - max.X) < 1e-6 && Math.Abs(Grid.Max.Y - max.Y) < 1e-6
            && Math.Abs(Grid.GridX - spacing) < 1e-6 && Math.Abs(Grid.GridY - spacing) < 1e-6;

        var grid = sameGrid ? Grid! : ProbeGrid.ForJob(min, max, Margin, Math.Max(0.5, spacing));

        if (sameGrid)
        {
            grid.RequeueUnmeasuredPoints();
        }

        // O mapa pertence a este arquivo e a este zero de trabalho; sem isso, aplicar mais tarde
        // contra outro zero desloca todos os Z.
        var machinePosition = _service.Machine!.WorkPosition;
        grid.Context = new ProbeContext(_file.FilePath, machinePosition);

        // Every point is checked before the first move: a grid that leaves the work area never starts.
        if (!ValidateGrid(grid, out string reason))
        {
            Status = reason;
            return;
        }

        Grid = grid;
        Columns = grid.SizeX;
        Rows = grid.SizeY;
        Running = true;
        Progress = 0;
        _cts = new CancellationTokenSource();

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
        }
        finally
        {
            Running = false;
            _cts?.Dispose();
            _cts = null;
            MapUpdated?.Invoke();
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

        if (SafeZ <= 0 || SafeZ > limits.ZMm)
        {
            reason = $"Altura segura fora do curso Z (0 a {limits.ZMm:0.###} mm).";
            return false;
        }

        if (MaxDepth <= 0 || MaxDepth > limits.MaxDepthMm)
        {
            reason = $"Profundidade do probe acima do limite de {limits.MaxDepthMm:0.###} mm.";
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
    private void ApplyMap()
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
