using System.Diagnostics;
using coppercli.Core.Communication;
using coppercli.Core.Controllers;
using coppercli.Core.Settings;
using coppercli.Core.Util;
using Pulsar.App.ViewModels;
using Pulsar.Core.Safety;

namespace Pulsar.App.Services;

/// <summary>
/// Thin wrapper over the vendored coppercli machine: connection, homing, zero, probing and file
/// streaming. The UI never sends a line the core would not send. Every motion that starts here is
/// checked against <see cref="Limits"/> first.
/// </summary>
public sealed class MachineService : IDisposable
{
    private Machine? _machine;
    private bool _zeroX, _zeroY, _zeroZ;

    public Machine? Machine => _machine;

    /// <summary>The work area from the machine profile; refreshed when the settings are saved.</summary>
    public MachineLimits Limits { get; set; } = SettingsViewModel.LoadOrDefault().ToLimits();

    public event Action? Changed;
    public event Action<string>? Message;

    public bool Connect(string port, int baud)
    {
        var settings = new MachineSettings
        {
            ConnectionType = ConnectionType.Serial,
            SerialPortName = port,
            SerialPortBaud = baud,
            SerialPortDTR = false,
        };

        var machine = new Machine(settings);
        machine.StatusChanged += () => Changed?.Invoke();
        machine.PositionUpdateReceived += () => Changed?.Invoke();
        machine.ConnectionStateChanged += () => Changed?.Invoke();
        machine.NonFatalException += m => Message?.Invoke("Grbl: " + m);
        machine.Info += m => Message?.Invoke(m);
        machine.OverrideChanged += () => Changed?.Invoke();
        machine.FilePositionChanged += () => Changed?.Invoke();

        machine.Connect();
        _machine = machine;
        ClearZero();
        Changed?.Invoke();
        return machine.Connected;
    }

    public void Disconnect()
    {
        try { _machine?.Disconnect(); } catch (Exception) { /* closing */ }
        _machine = null;
        ClearZero();
        Changed?.Invoke();
    }

    /// <summary>What the preflight needs to know about the machine right now.</summary>
    public MachineFacts Facts(bool heightMapApplied, bool heightMapComplete)
    {
        var machine = _machine;
        bool connected = machine?.Connected == true;

        return new MachineFacts(
            Connected: connected,
            Idle: connected && MachineWait.IsIdle(machine!),
            Homed: connected && machine!.IsHomed,
            ZeroX: _zeroX,
            ZeroY: _zeroY,
            ZeroZ: _zeroZ,
            HeightMapApplied: heightMapApplied,
            HeightMapComplete: heightMapComplete,
            StoppedWhileCutting: connected && machine!.StoppedWhileCutting);
    }

    public void Send(string line) => _machine?.SendLine(line);

    public void Jog(char axis, double distance, double feed) => _machine?.Jog(axis, distance, feed);

    /// <summary>Homes with the core's cycle, which is the only path that marks the machine homed.</summary>
    public async Task<HomingOutcome> HomeAsync(CancellationToken ct = default)
    {
        if (_machine is null || !_machine.Connected)
        {
            return HomingOutcome.Interrupted("Máquina desconectada.");
        }

        return await MachineWait.HomeAsync(_machine, Constants.HomingTimeoutMs, ct);
    }

    /// <summary>
    /// Writes the work offset for the chosen axes at the current position (G10 L20) and waits for
    /// GRBL's answer. Returns null when it was written, otherwise the reason.
    /// </summary>
    public async Task<string?> ZeroAsync(bool x, bool y, bool z)
    {
        if (_machine is null || !_machine.Connected) return "Máquina desconectada.";
        if (!MachineWait.IsIdle(_machine)) return "A máquina precisa estar parada para zerar.";

        var axes = new List<string>();
        if (x) axes.Add("X0");
        if (y) axes.Add("Y0");
        if (z) axes.Add("Z0");
        if (axes.Count == 0) return null;

        string? error = await MachineWait.ZeroWorkOffsetAsync(_machine, string.Join(" ", axes));
        if (error is not null) return error;

        _zeroX |= x;
        _zeroY |= y;
        _zeroZ |= z;
        Changed?.Invoke();
        return null;
    }

    /// <summary>Moves to X/Y at the safe height, probes down and returns the work Z at contact.</summary>
    public async Task<(bool Touched, double Z)> ProbeAtAsync(double x, double y, double safeZ,
                                                             double maxDepth, double feed,
                                                             CancellationToken ct = default)
    {
        if (_machine is null || !_machine.Connected) return (false, 0);
        if (!ProbeWithinLimits(x, y, safeZ, maxDepth)) return (false, 0);

        _machine.SendLine($"G0 Z{F(safeZ)}");
        if (!await WaitIdleAsync(ct)) return (false, 0);

        _machine.SendLine($"G0 X{F(x)} Y{F(y)}");
        if (!await WaitIdleAsync(ct)) return (false, 0);

        var completion = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);

        void OnProbe(Vector3 position, bool success) => completion.TrySetResult(success);

        _machine.ProbeFinished += OnProbe;

        try
        {
            if (!_machine.ProbeStart()) return (false, 0);

            _machine.SendLine($"G21 G91 G38.2 Z-{F(maxDepth)} F{F(feed)}");

            bool finished = await Task.WhenAny(completion.Task, Task.Delay(TimeSpan.FromSeconds(20), ct)) == completion.Task;
            bool touched = finished && completion.Task.Result;

            _machine.SendLine("G90");

            if (!touched) return (false, 0);

            double z = _machine.WorkPosition.Z;
            _machine.SendLine($"G0 Z{F(safeZ)}");
            return (true, z);
        }
        catch (OperationCanceledException)
        {
            return (false, 0);
        }
        finally
        {
            _machine.ProbeFinished -= OnProbe;
            _machine.EnsureManualMode();
        }
    }

    /// <summary>
    /// A single Z probe where the tool already is. On contact the work offset for Z is written with
    /// G10 L20 (the same offset a job runs in), not G92, so the job cuts at the depth the probe measured.
    /// </summary>
    /// <returns>Null on success, otherwise why it failed.</returns>
    public async Task<string?> ProbeZAsync(double maxDepth, double feed)
    {
        if (_machine is null || !_machine.Connected) return "Máquina desconectada.";
        if (!MachineWait.IsIdle(_machine)) return "A máquina precisa estar parada para sondar.";
        if (maxDepth <= 0 || maxDepth > Limits.MaxDepthMm)
        {
            return $"Profundidade do probe acima do limite de {Limits.MaxDepthMm:0.###} mm.";
        }

        var completion = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        void OnProbe(Vector3 position, bool success) => completion.TrySetResult(success);

        _machine.ProbeFinished += OnProbe;

        try
        {
            if (!_machine.ProbeStart()) return "O ciclo de probe não abriu.";

            _machine.SendLine($"G21 G91 G38.2 Z-{F(maxDepth)} F{F(feed)}");

            bool finished = await Task.WhenAny(completion.Task, Task.Delay(TimeSpan.FromSeconds(25))) == completion.Task;
            bool touched = finished && completion.Task.Result;

            _machine.SendLine("G90");
            _machine.EnsureManualMode();

            if (!touched)
            {
                _machine.SendLine("G0 Z2");
                return "O probe não tocou a placa.";
            }

            // Zero first, then lift: climbing before writing the offset would put Z0 two millimetres
            // above the contact point.
            string? error = await MachineWait.ZeroWorkOffsetAsync(_machine, "Z0");
            if (error is not null) return error;

            _zeroZ = true;
            _machine.SendLine("G0 Z2");
            Changed?.Invoke();
            return null;
        }
        finally
        {
            _machine.ProbeFinished -= OnProbe;
            _machine.EnsureManualMode();
        }
    }

    /// <summary>Queues the lines for streaming. The caller has already passed the preflight.</summary>
    public bool RunLines(IReadOnlyList<string> lines)
    {
        if (_machine is null || !_machine.Connected) return false;
        if (!_machine.SetFile(lines.ToList())) return false;
        return _machine.FileStart();
    }

    public bool ZeroXSet => _zeroX;
    public bool ZeroYSet => _zeroY;
    public bool ZeroZSet => _zeroZ;

    public int FeedOverride => _machine?.FeedOverride ?? 100;
    public int RapidOverride => _machine?.RapidOverride ?? 100;
    public int SpindleOverride => _machine?.SpindleOverride ?? 100;

    public void FeedOverrideUp() => _machine?.FeedOverrideIncrease();
    public void FeedOverrideDown() => _machine?.FeedOverrideDecrease();
    public void FeedOverrideReset100() => _machine?.FeedOverrideReset();

    public void Pause() => _machine?.FeedHold();

    public void Resume() => _machine?.CycleStart();

    /// <summary>Soft reset. The work zero is no longer trusted after it, so every axis must be zeroed again.</summary>
    public void Stop()
    {
        _machine?.SoftReset();
        ClearZero();
        Changed?.Invoke();
    }

    public void Dispose() => Disconnect();

    private void ClearZero()
    {
        _zeroX = false;
        _zeroY = false;
        _zeroZ = false;
    }

    private bool ProbeWithinLimits(double x, double y, double safeZ, double maxDepth)
    {
        var limits = Limits;
        if (!limits.IsUsable) return false;
        if (!limits.ContainsXY(x, y)) return false;
        if (safeZ <= 0 || safeZ > limits.ZMm) return false;
        if (maxDepth <= 0 || maxDepth > limits.MaxDepthMm) return false;
        return true;
    }

    private async Task<bool> WaitIdleAsync(CancellationToken ct)
    {
        var elapsed = Stopwatch.StartNew();

        while (elapsed.ElapsedMilliseconds < 10000)
        {
            ct.ThrowIfCancellationRequested();

            if (_machine is null || !_machine.Connected) return false;
            if (MachineWait.IsIdle(_machine)) return true;

            await Task.Delay(40, ct);
        }

        return false;
    }

    private static string F(double value) => value.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture);
}
