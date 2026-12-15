using Pulsar.Engine.Transport;
using Pulsar.Sim;

namespace Pulsar.App.Tests;

/// <summary>Um GRBL simulado em TCP local para o <c>MachineService</c> conectar como a uma máquina real.</summary>
public sealed class SimHost : IDisposable
{
    public SimHost(double timeScale = 0)
    {
        Sim = new SimulatedGrbl { TimeScale = timeScale, HomingMs = 0, ResetAfterAlarm = true };
    }

    public SimulatedGrbl Sim { get; }

    public LinkSettings Loopback() => Sim.ConnectionSettings();

    public static void WaitUntil(Func<bool> condition, string what, int timeoutMs = 8000)
    {
        var deadline = Environment.TickCount64 + timeoutMs;
        while (!condition())
        {
            if (Environment.TickCount64 > deadline) throw new TimeoutException("Timed out waiting for " + what);
            Thread.Sleep(5);
        }
    }

    public void Dispose() => Sim.Dispose();
}
