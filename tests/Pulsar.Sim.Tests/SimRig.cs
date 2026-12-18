using Pulsar.Core.Probing;
using Pulsar.Core.Safety;
using Pulsar.Engine;
using Pulsar.Engine.Protocol;
using Pulsar.Sim;

namespace Pulsar.Sim.Tests;

/// <summary>A simulated GRBL, the Pulsar engine connected to it, and the probe port over both.</summary>
public sealed class SimRig : IDisposable
{
    public SimRig(SimWorkpiece? workpiece = null, double timeScale = 0, int seed = 1234)
    {
        Sim = new SimulatedGrbl(workpiece, seed) { TimeScale = timeScale, HomingMs = 0 };

        Machine = new GrblEngine(Sim.ConnectionSettings(), new EngineOptions { StatusIntervalMs = 15 });
        Assert.True(Machine.Connect(out var error), error);
        WaitUntil(() => Machine.Snapshot.StatusCount > 2, "the engine to talk to the simulator");

        Port = new GrblProbePort(Machine);
        Envelope = MachineEnvelope.FromTravel(Sim.TravelX, Sim.TravelY, Sim.TravelZ);
    }

    public SimulatedGrbl Sim { get; }

    public GrblEngine Machine { get; }

    public GrblProbePort Port { get; }

    public MachineEnvelope Envelope { get; }

    public ProbeSettings Settings { get; set; } = new()
    {
        OffsetX = 35,
        OffsetY = 0,
        MaxSearchMm = 10,
        ClearanceMm = 2,
    };

    public ProbeRoutine Routine() => new(Port, Settings, Envelope);

    public async Task HomeAsync()
    {
        var reply = await Machine.HomeAsync();
        Assert.True(reply.Ran, reply.Describe());
        WaitUntil(() => Machine.Snapshot.Grbl == GrblState.Idle && Machine.Snapshot.IsHomed, "homing to finish");
    }

    public static void WaitUntil(Func<bool> condition, string what, int timeoutMs = 8000)
    {
        var deadline = Environment.TickCount64 + timeoutMs;
        while (!condition())
        {
            if (Environment.TickCount64 > deadline) throw new TimeoutException("Timed out waiting for " + what);
            Thread.Sleep(5);
        }
    }

    public void Dispose()
    {
        try { Machine.Dispose(); } catch { /* closing */ }
        Sim.Dispose();
    }
}
