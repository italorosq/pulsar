namespace Pulsar.Core.Probing;

/// <summary>The end of a guarded routine: its value, or why it stopped.</summary>
public sealed record GuardedResult<T>(T? Value, string? Error, bool Aborted)
{
    public bool Ok => Error is null;
}

/// <summary>
/// Runs a probing routine so that a fault always ends the same way: feed hold + soft reset, and a
/// message for the operator. A cancellation (the operator pressed Stop) is treated the same way.
/// </summary>
public static class ProbeGuard
{
    public static async Task<GuardedResult<T>> RunAsync<T>(
        IProbeMachine machine, Func<CancellationToken, Task<T>> routine, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(machine);
        ArgumentNullException.ThrowIfNull(routine);

        try
        {
            return new GuardedResult<T>(await routine(ct).ConfigureAwait(false), null, false);
        }
        catch (RoutineRefusedException ex)
        {
            return new GuardedResult<T>(default, ex.Message, false);
        }
        catch (MachineFaultException ex)
        {
            SafeAbort(machine);
            return new GuardedResult<T>(default, ex.Message + " Rotina abortada: faça homing antes de continuar.", true);
        }
        catch (OperationCanceledException)
        {
            SafeAbort(machine);
            return new GuardedResult<T>(default, "Rotina interrompida pelo operador.", true);
        }
        catch (TimeoutException ex)
        {
            SafeAbort(machine);
            return new GuardedResult<T>(default, ex.Message + " Rotina abortada.", true);
        }
    }

    private static void SafeAbort(IProbeMachine machine)
    {
        try
        {
            machine.Abort();
        }
        catch (Exception)
        {
            // The link may already be gone; nothing else can be done from here.
        }
    }
}
