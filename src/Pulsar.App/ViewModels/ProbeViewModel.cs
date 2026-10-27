using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Win32;
using Pulsar.App.Services;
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

    public void SetFile(GCodeFile file)
    {
        _file = file;
        Grid = null;
        HasMap = false;
        FileLabel = file.FileName;
        Status = "Arquivo carregado. Configure a grade e sonde.";
        Range = "";
        MapUpdated?.Invoke();
    }

    [RelayCommand]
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
        var grid = ProbeGrid.ForJob(min, max, Margin, Math.Max(0.5, spacing));

        // Every point is checked before the first move: a grid that leaves the work area never starts.
        if (!ValidateGrid(grid, out string reason))
        {
            Status = reason;
            return;
        }

        Grid = grid;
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
                Status = $"Probe incompleto: {failed} ponto(s) falharam. Sonde de novo para completar.";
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
    private void Stop() => _cts?.Cancel();

    [RelayCommand]
    private void ApplyMap()
    {
        if (_file is null || Grid is null) return;

        if (!Grid.HasCompleteData)
        {
            Status = "A grade está incompleta; não dá para aplicar.";
            return;
        }

        var levelled = _file.ApplyProbeGrid(Grid);
        Applied?.Invoke(this, levelled);
        Status = "Height map aplicado ao G-code.";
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

        try
        {
            Grid = ProbeGrid.Load(dialog.FileName);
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
