using System.Diagnostics;
using coppercli.Core.Communication;
using coppercli.Core.Controllers;
using coppercli.Core.Util;

namespace Pulsar.Core.Probing;

/// <summary>
/// <see cref="IProbeMachine"/> over the vendored GRBL connection. Every reply other than <c>ok</c>
/// becomes a <see cref="MachineFaultException"/>, so a routine can never carry on past an
/// <c>error:n</c>, an <c>ALARM</c> or a dropped link.
/// </summary>
/// <remarks>
/// The contact is read from the raw <c>[PRB:…]</c> line, which GRBL reports in machine
/// coordinates. The core's own <c>ProbeFinished</c> event subtracts the work offset and adds the
/// core's probe offset, which Pulsar keeps at zero and never relies on.
/// </remarks>
public sealed class GrblProbePort : IProbeMachine
{
    /// <summary>A motion line is answered once planned; a full planner can delay that a while.</summary>
    private const int MotionAnswerTimeoutMs = 60_000;

    /// <summary>The longest any single wait for a status report may take.</summary>
    private const int StatusTimeoutMs = 3_000;

    private readonly Machine _machine;
    private readonly Action? _abort;

    /// <param name="abort">How to stop the machine; defaults to feed hold + soft reset on the link.</param>
    public GrblProbePort(Machine machine, Action? abort = null)
    {
        _machine = machine ?? throw new ArgumentNullException(nameof(machine));
        _abort = abort;
    }

    public bool IsConnected => _machine.Connected;

    public bool IsHomed => _machine.IsHomed;

    public bool IsAlarm => MachineWait.IsAlarm(_machine);

    public bool ProbePinTriggered => _machine.PinStateProbe;

    public MachinePoint Position
    {
        get
        {
            var p = _machine.MachinePosition;
            return new MachinePoint(p.X, p.Y, p.Z);
        }
    }

    public async Task SendAsync(string line, CancellationToken ct)
    {
        ThrowIfFaulted();
        var reply = await _machine.SendAsync(line, MotionAnswerTimeoutMs, ct).ConfigureAwait(false);
        ThrowUnlessRan(reply, line);
    }

    public async Task SyncAsync(CancellationToken ct)
    {
        // G4 is answered only after every motion before it has finished: GRBL synchronises its
        // planner before a dwell. That ok is the proof the axes stopped, which a status report
        // read right after a move cannot give.
        await SendAsync("G4 P0", ct).ConfigureAwait(false);
        await WaitFreshStatusAsync(ct).ConfigureAwait(false);
        ThrowIfFaulted();
    }

    public async Task<PrbReport> ProbeAsync(string line, TimeSpan timeout, CancellationToken ct)
    {
        ThrowIfFaulted();

        PrbReport? captured = null;
        void OnLine(string received)
        {
            if (PrbReport.TryParse(received, out var report)) captured = report;
        }

        // The core only parses [PRB] (and keeps LastProbePosMachine) while someone listens to it.
        void OnProbe(coppercli.Core.Util.Vector3 position, bool success)
        {
        }

        _machine.LineReceived += OnLine;
        _machine.ProbeFinished += OnProbe;
        bool opened = _machine.ProbeStart();

        try
        {
            if (!opened) throw new MachineFaultException("O ciclo de probe não abriu: a máquina está ocupada.");

            // GRBL runs a G38 cycle to its end before answering, and prints [PRB] before the ok.
            var reply = await _machine.SendAsync(line, (int)timeout.TotalMilliseconds, ct).ConfigureAwait(false);
            ThrowUnlessRan(reply, line);

            if (captured is null)
            {
                throw new MachineFaultException("A GRBL terminou o probe sem informar o contato ([PRB]).");
            }

            return captured.Value;
        }
        finally
        {
            _machine.LineReceived -= OnLine;
            _machine.ProbeFinished -= OnProbe;
            if (_machine.Mode == Machine.OperatingMode.Probe) _machine.ProbeStop();
            _machine.EnsureManualMode();
        }
    }

    public void Abort()
    {
        if (_abort is not null)
        {
            _abort();
            return;
        }

        SafeStop(_machine);
    }

    /// <summary>
    /// Feed hold, a short wait for the axes to come to rest, then soft reset.
    /// </summary>
    /// <remarks>
    /// The core's <c>SoftReset</c> clears its priority queue, so a feed hold queued right before it may
    /// never reach GRBL. Waiting for <c>Hold</c> (or at most <paramref name="holdWaitMs"/>) lets the hold
    /// decelerate the axes first; GRBL then keeps its position through the reset. A machine that is
    /// already idle or alarmed is reset straight away.
    /// </remarks>
    public static void SafeStop(Machine machine, int holdWaitMs = 500)
    {
        ArgumentNullException.ThrowIfNull(machine);
        if (!machine.Connected) return;

        // A file being streamed counts as moving even if the last report said Idle: the next
        // planned block may already be starting.
        bool moving = machine.Mode == Machine.OperatingMode.SendFile
            || (!MachineWait.IsIdle(machine) && !MachineWait.IsAlarm(machine));
        if (moving)
        {
            machine.FeedHold();
            var elapsed = Stopwatch.StartNew();

            // The reset clears the core's priority queue: give the work loop time to put the hold on
            // the wire first, whatever the last status report said.
            Thread.Sleep(Math.Min(60, holdWaitMs));

            while (elapsed.ElapsedMilliseconds < holdWaitMs
                   && machine.Connected
                   && !(MachineWait.IsHold(machine) && machine.StatusSubState == GrblProtocol.HoldSubStateComplete)
                   && !(MachineWait.IsIdle(machine) && machine.Mode != Machine.OperatingMode.SendFile)
                   && !MachineWait.IsAlarm(machine))
            {
                Thread.Sleep(10);
            }
        }

        machine.SoftReset();
    }

    private async Task WaitFreshStatusAsync(CancellationToken ct)
    {
        long before = _machine.StatusReportCount;
        var elapsed = Stopwatch.StartNew();

        // Two reports: the first may have been taken just before the ok arrived.
        while (_machine.StatusReportCount < before + 2)
        {
            ct.ThrowIfCancellationRequested();
            ThrowIfFaulted();
            if (elapsed.ElapsedMilliseconds > StatusTimeoutMs)
            {
                throw new MachineFaultException("A GRBL parou de enviar o status.");
            }

            await Task.Delay(10, ct).ConfigureAwait(false);
        }
    }

    private void ThrowIfFaulted()
    {
        if (!_machine.Connected) throw new MachineFaultException("Conexão com a máquina perdida.");
        if (MachineWait.IsAlarm(_machine)) throw new MachineFaultException("A máquina entrou em alarme.");
    }

    private void ThrowUnlessRan(GrblReply reply, string line)
    {
        switch (reply.Answer)
        {
            case GrblAnswer.Ok:
                return;
            case GrblAnswer.Refused:
                throw new MachineFaultException(
                    $"A GRBL recusou '{line}': {reply.Rejection?.ToString() ?? "erro sem detalhe"}.");
            case GrblAnswer.Abandoned:
                throw new MachineFaultException(
                    _machine.Connected
                        ? $"A GRBL alarmou ou reiniciou durante '{line}'."
                        : "Conexão com a máquina perdida.");
            case GrblAnswer.NoAnswer:
                throw new MachineFaultException($"A GRBL não respondeu a '{line}'.");
            default:
                throw new MachineFaultException(
                    _machine.Connected
                        ? $"'{line}' não foi enviado: a máquina não está em modo manual."
                        : "Conexão com a máquina perdida.");
        }
    }
}
