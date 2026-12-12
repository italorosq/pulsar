using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Pulsar.App.Services;
using Pulsar.Core.Probing;

namespace Pulsar.App.ViewModels;

/// <summary>
/// Bench tools for the side probe: the repeatability test and the X/Y offset calibration wizard.
/// Every routine goes through <see cref="ProbeGuard"/>, so a fault or the Stop button ends it with a
/// feed hold + soft reset and a message.
/// </summary>
public partial class ProbeSetupViewModel : ObservableObject
{
    private static readonly CultureInfo PtBr = CultureInfo.GetCultureInfo("pt-BR");

    private readonly MachineService _service = AppServices.Machine;
    private readonly SettingsViewModel _settings;
    private CancellationTokenSource? _run;

    public ProbeSetupViewModel(SettingsViewModel settings)
    {
        _settings = settings;
        _service.StopRequested += () => _run?.Cancel();
    }

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(RunRepeatabilityCommand), nameof(MarkWithProbeCommand),
        nameof(GoToPointCommand), nameof(RecordPointCommand))]
    private bool isBusy;

    [ObservableProperty] private int repeatCount = 10;
    [ObservableProperty] private string repeatResult = "Posicione o apalpador sobre o cobre, 2 a 4 mm acima, e clique em Testar.";
    [ObservableProperty] private bool repeatWarning;

    // Calibração do offset: P em coordenadas de máquina (posição do spindle).
    [ObservableProperty] private double? pointX;
    [ObservableProperty] private double? pointY;
    [ObservableProperty] private double holeMinusMarkX;
    [ObservableProperty] private double holeMinusMarkY;
    [ObservableProperty] private string calibrationMessage =
        "1. Leve o centro da pinça até um ponto P sobre o cobre e clique em Gravar P.";

    public string PointText => PointX is double x && PointY is double y
        ? string.Format(PtBr, "P = X{0:0.000}  Y{1:0.000} (MPos)", x, y)
        : "P não gravado";

    partial void OnPointXChanged(double? value) => OnPropertyChanged(nameof(PointText));
    partial void OnPointYChanged(double? value) => OnPropertyChanged(nameof(PointText));

    private bool CanRun() => !IsBusy;

    [RelayCommand(CanExecute = nameof(CanRun))]
    private async Task RunRepeatability()
    {
        var routine = _service.CreateProbeRoutine();
        if (routine is null)
        {
            RepeatResult = "Conecte a máquina (ou o simulador) e faça homing.";
            return;
        }

        var here = _service.MachinePosition;
        int count = Math.Clamp(RepeatCount, 2, 100);
        RepeatWarning = false;
        RepeatResult = $"Tocando {count} vezes no mesmo ponto…";

        var outcome = await RunGuarded(routine, ct =>
            routine.RepeatabilityAsync(here.X, here.Y, here.Z, count, ct,
                new Progress<int>(n => RepeatResult = $"Toque {n} de {count}…")));

        if (!outcome.Ok) return;

        var (stats, failure) = outcome.Value;
        if (failure is not null)
        {
            RepeatResult = failure.Message ?? "O teste não terminou.";
            return;
        }

        RepeatWarning = stats!.ExceedsLimit;
        RepeatResult = stats.Summary + (stats.ExceedsLimit
            ? string.Format(PtBr, Environment.NewLine + "Amplitude acima de {0:0.00} mm: aperte o suporte, limpe a ponta e confira a mola antes de mapear.", stats.LimitMm)
            : Environment.NewLine + "Repetibilidade boa para mapear.");
    }

    [RelayCommand(CanExecute = nameof(CanRun))]
    private void RecordPoint()
    {
        if (!_service.IsConnected || !_service.IsHomed)
        {
            CalibrationMessage = "Conecte e faça homing antes de gravar P (ele é guardado em coordenadas de máquina).";
            return;
        }

        var here = _service.MachinePosition;
        PointX = here.X;
        PointY = here.Y;
        CalibrationMessage = "2. Sem fresa na pinça, clique em Marcar com o apalpador: ele vai tocar P e voltar. Marque o ponto tocado.";
    }

    [RelayCommand(CanExecute = nameof(CanRun))]
    private async Task MarkWithProbe()
    {
        if (PointX is not double px || PointY is not double py)
        {
            CalibrationMessage = "Grave P primeiro.";
            return;
        }

        var routine = _service.CreateProbeRoutine();
        if (routine is null)
        {
            CalibrationMessage = "Conecte a máquina e faça homing.";
            return;
        }

        double travelZ = _service.MachinePosition.Z;
        var (ok, outcome) = await RunGuarded(routine, ct => routine.ProbeSideAsync(px, py, travelZ, ct));
        if (!ok || outcome is null) return;

        CalibrationMessage = outcome.Touched
            ? "3. Prenda a fresa, clique em Ir para P e fure um furo raso em P (desça com o jog). Depois meça o deslocamento furo − marca."
            : outcome.Message ?? "O apalpador não tocou.";
    }

    [RelayCommand(CanExecute = nameof(CanRun))]
    private async Task GoToPoint()
    {
        if (PointX is not double px || PointY is not double py)
        {
            CalibrationMessage = "Grave P primeiro.";
            return;
        }

        var port = _service.CreateProbePort();
        if (port is null || !_service.IsHomed)
        {
            CalibrationMessage = "Conecte a máquina e faça homing.";
            return;
        }

        string? problem = _service.Envelope.Check(new MachinePoint(px, py, port.Position.Z), "P");
        if (problem is not null)
        {
            CalibrationMessage = problem;
            return;
        }

        IsBusy = true;
        try
        {
            _run = new CancellationTokenSource();
            var result = await ProbeGuard.RunAsync(port, async ct =>
            {
                await port.SendAsync(string.Create(CultureInfo.InvariantCulture, $"G53 G0 X{px:0.###} Y{py:0.###}"), ct);
                await port.SyncAsync(ct);
                return true;
            }, _run.Token);

            CalibrationMessage = result.Error
                ?? "Spindle em P, na mesma altura. Fure o furo raso, retire a fresa e meça furo − marca em X e Y.";
        }
        finally
        {
            IsBusy = false;
        }
    }

    [RelayCommand]
    private void ApplyCorrection()
    {
        try
        {
            var corrected = OffsetCalibration.Correct(_settings.EditedProbe(), HoleMinusMarkX, HoleMinusMarkY);
            string? error = SettingsViewModel.SaveProbe(corrected);
            if (error is not null)
            {
                CalibrationMessage = error;
                return;
            }

            _settings.ProbeOffsetX = corrected.OffsetX;
            _settings.ProbeOffsetY = corrected.OffsetY;
            CalibrationMessage = string.Format(PtBr,
                "Offset corrigido e salvo: X{0:0.000}  Y{1:0.000} mm. Repita a marca para conferir.",
                corrected.OffsetX, corrected.OffsetY);
        }
        catch (ArgumentException ex)
        {
            CalibrationMessage = ex.Message;
        }
    }

    private async Task<(bool Ok, T? Value)> RunGuarded<T>(ProbeRoutine routine, Func<CancellationToken, Task<T>> work)
    {
        IsBusy = true;
        _run = new CancellationTokenSource();
        try
        {
            var result = await ProbeGuard.RunAsync(routine.Machine, work, _run.Token);
            if (!result.Ok)
            {
                RepeatResult = CalibrationMessage = result.Error!;
                return (false, default);
            }

            return (true, result.Value);
        }
        finally
        {
            IsBusy = false;
            _run.Dispose();
            _run = null;
        }
    }
}
