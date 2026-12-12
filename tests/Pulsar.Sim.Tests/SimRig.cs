using coppercli.Core.Communication;
using coppercli.Core.Controllers;
using coppercli.Core.Util;
using Pulsar.Core.Probing;
using Pulsar.Core.Safety;
using Pulsar.Sim;

namespace Pulsar.Sim.Tests;

/// <summary>A simulated GRBL, the real Machine connected to it, and the probe port over both.</summary>
public sealed class SimRig : IDisposable
{
    public SimRig(SimWorkpiece? workpiece = null, double timeScale = 0, int seed = 1234)
    {
        Sim = new SimulatedGrbl(workpiece, seed) { TimeScale = timeScale, HomingMs = 0 };

        var settings = Sim.ConnectionSettings();
        settings.StatusPollInterval = 15;
        Machine = new Machine(settings);
        Machine.Connect();
        WaitUntil(() => Machine.Connected && Machine.StatusReportCount > 2, "the machine to talk to the simulator");

        Port = new GrblProbePort(Machine);
        Envelope = MachineEnvelope.FromTravel(Sim.TravelX, Sim.TravelY, Sim.TravelZ);
    }

    public SimulatedGrbl Sim { get; }

    public Machine Machine { get; }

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
        var outcome = await MachineWait.HomeAsync(Machine, 10_000);
        Assert.True(outcome.Success, outcome.ToString());
        WaitUntil(() => Machine.Status == GrblProtocol.StatusIdle && Machine.IsHomed, "homing to finish");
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
        try { Machine.Disconnect(); } catch { /* closing */ }
        Sim.Dispose();
    }
}
