using coppercli.Core.Communication;
using coppercli.Core.Settings;
using coppercli.Core.Util;

namespace Pulsar.App.Services;

/// <summary>
/// Thin wrapper over the vendored coppercli machine: connection, jog, zero, a single Z probe
/// and file streaming. The UI never sends a line the core would not send.
/// </summary>
public sealed class MachineService : IDisposable
{
    private Machine? _machine;

    public Machine? Machine => _machine;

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

        machine.Connect();
        _machine = machine;
        Changed?.Invoke();
        return machine.Connected;
    }

    public void Disconnect()
    {
        try { _machine?.Disconnect(); } catch (Exception) { /* closing */ }
        _machine = null;
        Changed?.Invoke();
    }

    public void Send(string line) => _machine?.SendLine(line);

    public void Jog(char axis, double distance, double feed) => _machine?.Jog(axis, distance, feed);

    /// <summary>A single slow Z probe, then zero at the contact point and lift two millimetres.</summary>
    public async Task<bool> ProbeZAsync(double maxDepth, double feed)
    {
        if (_machine is null || !_machine.Connected) return false;

        var completion = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);

        void OnProbe(Vector3 position, bool success) => completion.TrySetResult(success);

        _machine.ProbeFinished += OnProbe;

        try
        {
            if (!_machine.ProbeStart()) return false;

            _machine.SendLine($"G21 G91 G38.2 Z-{maxDepth:0.###} F{feed:0.###}");

            var finished = await Task.WhenAny(completion.Task, Task.Delay(TimeSpan.FromSeconds(25))) == completion.Task;
            bool touched = finished && completion.Task.Result;

            _machine.SendLine("G90");

            if (touched)
            {
                _machine.SendLine("G92 Z0");
                _machine.SendLine("G0 Z2");
            }

            return touched;
        }
        finally
        {
            _machine.ProbeFinished -= OnProbe;
            _machine.EnsureManualMode();
        }
    }

    public bool Run(string gcode)
    {
        if (_machine is null || !_machine.Connected) return false;

        var lines = gcode
            .Split('\n')
            .Select(l => l.Trim())
            .Where(l => l.Length > 0 && !l.StartsWith(';'))
            .ToList();

        if (!_machine.SetFile(lines)) return false;
        return _machine.FileStart();
    }

    public void Pause() => _machine?.FeedHold();

    public void Resume() => _machine?.CycleStart();

    public void Stop() => _machine?.SoftReset();

    public void Dispose() => Disconnect();
}
