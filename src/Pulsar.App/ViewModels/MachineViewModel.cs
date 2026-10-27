using System.Collections.ObjectModel;
using System.IO.Ports;
using System.Windows;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Pulsar.App.Services;
using Pulsar.Core.Safety;
using coppercli.Core.Controllers;
using coppercli.Core.GCode;
using coppercli.Core.Util;
using GrblVector3 = coppercli.Core.Util.Vector3;

namespace Pulsar.App.ViewModels;

public partial class MachineViewModel : ObservableObject
{
    private readonly MachineService _service = AppServices.Machine;
    private readonly Action<string> _status;
    private GCodeFile? _file;
    private IReadOnlyList<string>? _lines;
    private JobTimeline? _timeline;
    private JobPosition _jobPosition;
    private GrblVector3? _timelineTopSpeeds;
    private bool _heightMapApplied;

    public ObservableCollection<string> Ports { get; } = new();

    [ObservableProperty] private string? selectedPort;
    [ObservableProperty] private int baud = 115200;
    [ObservableProperty] private bool connected;
    [ObservableProperty] private string status = "Desconectado";
    [ObservableProperty] private string position = "X 0.000   Y 0.000   Z 0.000";
    [ObservableProperty] private double jogStep = 1;
    [ObservableProperty] private double jogFeed = 1000;
    [ObservableProperty] private double probeDepth = 3;
    [ObservableProperty] private double probeFeed = 50;
    [ObservableProperty] private string log = "";
    [ObservableProperty] private string jobInfo = "Nenhum G-code carregado.";
    [ObservableProperty] private string probeState = "Probe: aberto";
    [ObservableProperty] private string preflightMessage = "";
    [ObservableProperty] private double posX;
    [ObservableProperty] private double posY;
    [ObservableProperty] private double posZ;
    [ObservableProperty] private double machinePosX;
    [ObservableProperty] private double machinePosY;
    [ObservableProperty] private double machinePosZ;
    [ObservableProperty] private double feedRate;
    [ObservableProperty] private double spindleSpeed;
    [ObservableProperty] private int lineCurrent;
    [ObservableProperty] private int lineTotal;
    [ObservableProperty] private bool isHomed;
    [ObservableProperty] private bool isZeroX;
    [ObservableProperty] private bool isZeroY;
    [ObservableProperty] private bool isZeroZ;
    [ObservableProperty] private bool hasHeightMap;
    [ObservableProperty] private int feedOverride = 100;
    [ObservableProperty] private int rapidOverride = 100;
    [ObservableProperty] private int spindleOverride = 100;
    [ObservableProperty] private double jobProgress;
    [ObservableProperty] private int previewLine;
    [ObservableProperty] private bool previewActive;
    [ObservableProperty] private bool progressActive;
    [ObservableProperty] private bool useMachineCoordinates;
    [ObservableProperty] private string etaText = "—";

    public IReadOnlyList<int> BaudRates { get; } = new[] { 9600, 19200, 38400, 57600, 115200, 230400, 250000 };
    public IReadOnlyList<double> StepPresets { get; } = new[] { 0.05, 0.1, 0.5, 1.0, 5.0, 10.0 };

    public bool CanPreview => !Connected && _lines is { Count: > 0 };
    public int VisualLine => Connected ? (ProgressActive ? LineCurrent : -1) : (PreviewActive ? PreviewLine : -1);
    public int DisplayLine => Connected
        ? ProgressActive ? LineCurrent + 1 : 0
        : PreviewActive ? PreviewLine + 1 : 0;
    public string PositionModeLabel => UseMachineCoordinates ? "MPos" : "WPos";
    public double DroX => UseMachineCoordinates ? MachinePosX : PosX;
    public double DroY => UseMachineCoordinates ? MachinePosY : PosY;
    public double DroZ => UseMachineCoordinates ? MachinePosZ : PosZ;
    public bool PreflightBlocked => !string.IsNullOrEmpty(PreflightMessage);

    public bool IsZeroAll => IsZeroX && IsZeroY && IsZeroZ;

    partial void OnPreflightMessageChanged(string value) => OnPropertyChanged(nameof(PreflightBlocked));

    partial void OnConnectedChanged(bool value)
    {
        OnPropertyChanged(nameof(CanPreview));
        OnPropertyChanged(nameof(VisualLine));
        OnPropertyChanged(nameof(DisplayLine));
        UpdateEstimate();
    }

    partial void OnUseMachineCoordinatesChanged(bool value)
    {
        OnPropertyChanged(nameof(PositionModeLabel));
        OnPropertyChanged(nameof(DroX));
        OnPropertyChanged(nameof(DroY));
        OnPropertyChanged(nameof(DroZ));
    }

    partial void OnPosXChanged(double value) { if (!UseMachineCoordinates) OnPropertyChanged(nameof(DroX)); }
    partial void OnPosYChanged(double value) { if (!UseMachineCoordinates) OnPropertyChanged(nameof(DroY)); }
    partial void OnPosZChanged(double value) { if (!UseMachineCoordinates) OnPropertyChanged(nameof(DroZ)); }
    partial void OnMachinePosXChanged(double value) { if (UseMachineCoordinates) OnPropertyChanged(nameof(DroX)); }
    partial void OnMachinePosYChanged(double value) { if (UseMachineCoordinates) OnPropertyChanged(nameof(DroY)); }
    partial void OnMachinePosZChanged(double value) { if (UseMachineCoordinates) OnPropertyChanged(nameof(DroZ)); }

    partial void OnLineCurrentChanged(int value)
    {
        OnPropertyChanged(nameof(VisualLine));
        OnPropertyChanged(nameof(DisplayLine));
        UpdateEstimate();
    }

    partial void OnPreviewLineChanged(int value)
    {
        int clamped = Math.Clamp(value, 0, Math.Max(0, LineTotal));
        if (clamped != value)
        {
            PreviewLine = clamped;
            return;
        }

        if (!Connected) PreviewActive = true;
        OnPropertyChanged(nameof(VisualLine));
        OnPropertyChanged(nameof(DisplayLine));
        UpdateEstimate();
    }

    partial void OnPreviewActiveChanged(bool value)
    {
        OnPropertyChanged(nameof(VisualLine));
        OnPropertyChanged(nameof(DisplayLine));
        UpdateEstimate();
    }

    partial void OnProgressActiveChanged(bool value) => OnPropertyChanged(nameof(VisualLine));

    partial void OnIsZeroXChanged(bool value) => OnPropertyChanged(nameof(IsZeroAll));
    partial void OnIsZeroYChanged(bool value) => OnPropertyChanged(nameof(IsZeroAll));
    partial void OnIsZeroZChanged(bool value) => OnPropertyChanged(nameof(IsZeroAll));

    public MachineViewModel(Action<string> status)
    {
        _status = status;
        _service.Changed += OnChanged;
        _service.Message += AppendLog;
        RefreshPorts();
    }

    private void OnChanged()
    {
        var dispatcher = Application.Current?.Dispatcher;
        if (dispatcher is null) return;

        dispatcher.BeginInvoke(() =>
        {
            var machine = _service.Machine;
            Connected = machine?.Connected == true;

            IsZeroX = _service.ZeroXSet;
            IsZeroY = _service.ZeroYSet;
            IsZeroZ = _service.ZeroZSet;
            FeedOverride = _service.FeedOverride;
            RapidOverride = _service.RapidOverride;
            SpindleOverride = _service.SpindleOverride;

            if (machine is null || !machine.Connected)
            {
                Status = "Desconectado";
                IsHomed = false;
                ProgressActive = false;
                UpdateEstimate();
                return;
            }

            Status = machine.Status;
            var p = machine.WorkPosition;
            PosX = p.X;
            PosY = p.Y;
            PosZ = p.Z;
            var m = machine.MachinePosition;
            MachinePosX = m.X;
            MachinePosY = m.Y;
            MachinePosZ = m.Z;
            Position = $"X {p.X,9:0.000}    Y {p.Y,9:0.000}    Z {p.Z,9:0.000}";
            FeedRate = machine.FeedRateRealtime;
            SpindleSpeed = machine.SpindleSpeedRealtime;
            LineTotal = _lines?.Count ?? machine.File.Count;
            ProgressActive = MachineWait.GetActivity(machine) is MachineActivity.Running or MachineActivity.Hold
                || machine.FilePosition > 0;

            if (_lines is not null && _timeline is not null)
            {
                if (machine.TopSpeeds != _timelineTopSpeeds)
                {
                    _timelineTopSpeeds = machine.TopSpeeds;
                    _timeline = JobTimeline.Of(_lines, _timelineTopSpeeds);
                }

                _jobPosition = _timeline.Locate(new GrblVector3(p.X, p.Y, p.Z), _jobPosition, machine.FilePosition);
                LineCurrent = Math.Clamp(_jobPosition.Line, 0, LineTotal);
                JobProgress = _timeline.FractionDone(_jobPosition);
            }
            else
            {
                LineCurrent = machine.FilePosition;
                JobProgress = machine.File.Count == 0
                    ? 0
                    : Math.Clamp((double)machine.FilePosition / machine.File.Count, 0, 1);
            }

            IsHomed = machine.IsHomed;
            ProbeState = machine.PinStateProbe ? "Probe: fechado (encostado)" : "Probe: aberto";
            UpdateEstimate();
        });
    }

    private void AppendLog(string message)
    {
        var dispatcher = Application.Current?.Dispatcher;
        if (dispatcher is null) return;

        dispatcher.BeginInvoke(() =>
        {
            Log = message + Environment.NewLine + Log;
            if (Log.Length > 8000) Log = Log[..8000];
        });
    }

    [RelayCommand]
    private void RefreshPorts()
    {
        Ports.Clear();
        foreach (var port in SerialPort.GetPortNames().OrderBy(p => p)) Ports.Add(port);
        SelectedPort ??= Ports.FirstOrDefault();
    }

    [RelayCommand]
    private void Connect()
    {
        if (string.IsNullOrWhiteSpace(SelectedPort))
        {
            _status("Escolha uma porta serial.");
            return;
        }

        try
        {
            _service.Connect(SelectedPort!, Baud);
            _status($"Conectado em {SelectedPort}.");
        }
        catch (Exception ex)
        {
            _status("Falha ao conectar: " + ex.Message);
        }
    }

    [RelayCommand]
    private void Disconnect()
    {
        _service.Disconnect();
        _status("Desconectado.");
    }

    [RelayCommand]
    private async Task Home()
    {
        _status("Fazendo homing...");
        var outcome = await _service.HomeAsync();
        _status(outcome.Success ? "Homing concluído." : outcome.FailureMessage ?? "Homing não concluído.");
    }

    [RelayCommand] private void Unlock() => _service.Send("$X");

    [RelayCommand] private Task ZeroAll() => ZeroAxes(true, true, true);
    [RelayCommand] private Task ZeroXY() => ZeroAxes(true, true, false);
    [RelayCommand] private Task ZeroZ() => ZeroAxes(false, false, true);

    private async Task ZeroAxes(bool x, bool y, bool z)
    {
        string? error = await _service.ZeroAsync(x, y, z);
        _status(error ?? "Zero de trabalho definido.");
    }

    [RelayCommand]
    private void SetStep(double value)
    {
        if (value > 0) JogStep = value;
    }

    [RelayCommand] private void JogX(string direction) => Jog('X', direction);
    [RelayCommand] private void JogY(string direction) => Jog('Y', direction);
    [RelayCommand] private void JogZ(string direction) => Jog('Z', direction);

    private void Jog(char axis, string direction)
    {
        double sign = direction == "-" ? -1 : 1;
        _service.Jog(axis, sign * JogStep, JogFeed);
    }

    [RelayCommand]
    private async Task ProbeZ()
    {
        _status("Sondando Z...");
        string? error = await _service.ProbeZAsync(ProbeDepth, ProbeFeed);
        _status(error ?? "Probe tocou a placa; Z zerado no contato.");
    }

    /// <param name="heightMapApplied">
    /// True when the lines come from <see cref="GCodeFile.ApplyProbeGrid"/>. That path only runs on a
    /// complete grid, so the applied map is complete by construction.
    /// </param>
    public void SetFile(GCodeFile file, bool heightMapApplied = false)
    {
        _file = file;
        _lines = file.GetGCode();
        _timelineTopSpeeds = _service.Machine?.TopSpeeds;
        _timeline = JobTimeline.Of(_lines, _timelineTopSpeeds);
        _jobPosition = new JobPosition(0, 0);
        _heightMapApplied = heightMapApplied;
        HasHeightMap = heightMapApplied;
        JobInfo = $"{file.FileName} · {file.Toolpath.Count} comandos · {file.TotalTime:hh\\:mm}";
        LineCurrent = 0;
        LineTotal = _lines.Count;
        PreviewLine = 0;
        PreviewActive = false;
        ProgressActive = false;
        JobProgress = 0;
        OnPropertyChanged(nameof(CanPreview));
        OnPropertyChanged(nameof(VisualLine));
        OnPropertyChanged(nameof(DisplayLine));
        UpdateEstimate();
        PreflightMessage = "";
    }

    private void UpdateEstimate()
    {
        if (_timeline is null)
        {
            EtaText = "—";
            return;
        }

        JobPosition at = Connected
            ? _jobPosition
            : PreviewActive ? new JobPosition(PreviewLine, 0) : new JobPosition(0, 0);
        int feed = Connected ? FeedOverride : 100;
        int rapid = Connected ? RapidOverride : 100;
        TimeSpan remaining = _timeline.TimeLeft(at, feed, rapid);
        string prefix = _timelineTopSpeeds is null ? "≈ " : "";
        EtaText = prefix + (remaining.TotalHours >= 1
            ? remaining.ToString("h\\:mm\\:ss")
            : remaining.ToString("m\\:ss"));
    }

    [RelayCommand]
    private void Run()
    {
        if (_file is null || _lines is null)
        {
            _status("Abra um G-code primeiro.");
            return;
        }

        var facts = _service.Facts(_heightMapApplied, heightMapComplete: _heightMapApplied);
        var extents = BuildExtents(_file, _lines);
        var result = JobPreflight.Check(facts, _service.Limits, extents);

        if (!result.CanRun)
        {
            PreflightMessage = string.Join(Environment.NewLine, result.Blocks.Select(b => "• " + b));
            _status("Job bloqueado: " + result.Blocks[0]);
            return;
        }

        if (result.NeedsConfirmation)
        {
            string question = "Confirme antes de executar:" + Environment.NewLine + Environment.NewLine
                + string.Join(Environment.NewLine, result.Confirmations.Select(c => "• " + c))
                + Environment.NewLine + Environment.NewLine + "Executar mesmo assim?";

            var answer = MessageBox.Show(question, "Pulsar: confirmar job",
                MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No);

            if (answer != MessageBoxResult.Yes)
            {
                PreflightMessage = "";
                _status("Execução cancelada.");
                return;
            }
        }

        PreflightMessage = "";

        if (_service.RunLines(_lines))
        {
            _status("Executando o G-code.");
        }
        else
        {
            _status("Não foi possível iniciar: verifique a conexão e o arquivo.");
        }
    }

    private static JobExtents BuildExtents(GCodeFile file, IReadOnlyList<string> lines) => new(
        HasMotion: file.ContainsMotion,
        MinX: file.Min.X,
        MinY: file.Min.Y,
        MinZ: file.Min.Z,
        MaxX: file.Max.X,
        MaxY: file.Max.Y,
        MaxZ: file.Max.Z,
        ConfirmableWarnings: file.WarningsToConfirm,
        Lines: lines);

    [RelayCommand] private void Pause() => _service.Pause();
    [RelayCommand] private void Resume() => _service.Resume();

    [RelayCommand] private void FeedUp() => _service.FeedOverrideUp();
    [RelayCommand] private void FeedDown() => _service.FeedOverrideDown();
    [RelayCommand] private void FeedReset() => _service.FeedOverrideReset100();

    [RelayCommand]
    private void ToggleCoordinateMode() => UseMachineCoordinates = !UseMachineCoordinates;

    [RelayCommand]
    private void Stop()
    {
        _service.Stop();
        _status("Job interrompido. Os zeros foram invalidados: faça homing e zere antes do próximo job.");
    }
}
