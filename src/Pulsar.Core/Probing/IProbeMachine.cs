namespace Pulsar.Core.Probing;

/// <summary>
/// The few things a probing routine needs from the machine. The app implements it over the GRBL
/// connection (<see cref="GrblProbePort"/>); tests run it against the simulated GRBL.
/// </summary>
/// <remarks>
/// Every member that talks to the machine throws <see cref="MachineFaultException"/> when GRBL
/// answers <c>error:n</c>, alarms, or the link drops. The routines never catch it: the caller
/// (<see cref="ProbeGuard"/>) stops the machine and reports the reason.
/// </remarks>
public interface IProbeMachine
{
    bool IsConnected { get; }

    /// <summary>Homed since the last connect/reset. No routine runs without it.</summary>
    bool IsHomed { get; }

    bool IsAlarm { get; }

    /// <summary>The probe input as the latest status report shows it (<c>Pn:P</c>).</summary>
    bool ProbePinTriggered { get; }

    /// <summary>Machine position (MPos) from the latest status report.</summary>
    MachinePoint Position { get; }

    /// <summary>Sends one line and waits for GRBL's <c>ok</c>.</summary>
    Task SendAsync(string line, CancellationToken ct);

    /// <summary>
    /// Waits until every motion already sent has finished and a status report taken after that
    /// arrived, so <see cref="Position"/> and <see cref="ProbePinTriggered"/> are current.
    /// </summary>
    Task SyncAsync(CancellationToken ct);

    /// <summary>Sends a probe line (<c>G38.3 …</c>) and returns GRBL's <c>[PRB:…]</c> for it.</summary>
    Task<PrbReport> ProbeAsync(string line, TimeSpan timeout, CancellationToken ct);

    /// <summary>Feed hold followed by soft reset: the safe way to stop whatever is moving.</summary>
    void Abort();
}

/// <summary>The machine refused, alarmed or disconnected: the routine must stop now.</summary>
public sealed class MachineFaultException : Exception
{
    public MachineFaultException(string message) : base(message)
    {
    }
}

/// <summary>A routine refused to go on (a target outside the machine, a stuck probe input). Nothing is
/// moving, so the guard reports it without stopping the machine.</summary>
public sealed class RoutineRefusedException : Exception
{
    public RoutineRefusedException(string message) : base(message)
    {
    }
}
