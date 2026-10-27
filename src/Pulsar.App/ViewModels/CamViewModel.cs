using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Pulsar.Core.Cam;
using Pulsar.Core.GCode;
using Pulsar.Core.Import;
using Pulsar.Core.Jobs;

namespace Pulsar.App.ViewModels;

public sealed record OperationRow(string Name, string Tool, int Paths, double Length, double Depth);

public sealed class JobReadyEventArgs : EventArgs
{
    public required CamJob Job { get; init; }
    public required string GCode { get; init; }
}

public partial class CamViewModel : ObservableObject
{
    private readonly ImportViewModel _import;
    private readonly Action<string> _status;
    private BoardImport? _board;

    public CamJob? Job { get; private set; }
    public string? GCode { get; private set; }

    public event EventHandler<JobReadyEventArgs>? JobReady;

    [ObservableProperty] private double depth = 0.05;
    [ObservableProperty] private int passes = 1;
    [ObservableProperty] private double diameter = 0.1;
    [ObservableProperty] private double angle = 30;
    [ObservableProperty] private double thickness = 1.6;
    [ObservableProperty] private bool tabs = true;
    [ObservableProperty] private string validation = "Importe uma placa e gere o CAM.";
    [ObservableProperty] private bool canGenerate;

    public ObservableCollection<OperationRow> Operations { get; } = new();

    public CamViewModel(ImportViewModel import, Action<string> status)
    {
        _import = import;
        _status = status;

        import.Imported += (_, _) =>
        {
            _board = import.Board;
            CanGenerate = _board is not null;
            Generate();
        };
    }

    [RelayCommand]
    private void Generate()
    {
        if (_board is null)
        {
            _status("Importe uma placa primeiro.");
            return;
        }

        var tool = ToolLibrary.VBit01 with
        {
            DiameterMm = Math.Max(0.01, Diameter),
            AngleDeg = Math.Max(1, Angle),
            Name = $"V-bit {Diameter:0.###}/{Angle:0.#}",
        };

        var settings = new CamSettings
        {
            IsolationTool = tool,
            Isolation = new IsolationOptions
            {
                DepthMm = -Math.Abs(Depth),
                Passes = Math.Max(1, Passes),
            },
            Contour = new ContourOptions { UseTabs = Tabs },
        }.ForThickness(Math.Max(0.2, Thickness));

        var job = CamJob.Build(_board, settings);
        Job = job;
        GCode = job.ToGCode();

        Operations.Clear();
        foreach (var operation in job.Operations)
        {
            Operations.Add(new OperationRow(
                operation.Name, operation.Tool.Name, operation.Paths.Count,
                operation.LengthMm, operation.DepthMm));
        }

        var result = job.Validate(new ValidationContext());
        Validation = result.IsValid
            ? $"Job válido · {job.TotalLengthMm:0} mm de corte" +
              (result.Warnings.Any() ? " · " + string.Join(" · ", result.Warnings.Select(w => w.Message)) : "")
            : string.Join(Environment.NewLine, result.Errors.Select(e => e.Message));

        _status(job.Diagnostics.Count > 0
            ? string.Join(" · ", job.Diagnostics)
            : $"{job.Operations.Count} operações · {job.TotalLengthMm:0} mm de corte.");

        JobReady?.Invoke(this, new JobReadyEventArgs { Job = job, GCode = GCode });
    }
}
