using System.Collections.Concurrent;
using Pulsar.Engine;
using Pulsar.Engine.Transport;
using Pulsar.Sim;

namespace Pulsar.Engine.Tests;

/// <summary>Um GRBL simulado e o motor conectado a ele por TCP, com os eventos gravados.</summary>
public sealed class EngineRig : IDisposable
{
    public EngineRig(double timeScale = 0, EngineOptions? options = null, SimWorkpiece? workpiece = null)
    {
        Sim = new SimulatedGrbl(workpiece) { TimeScale = timeScale, HomingMs = 0, ResetAfterAlarm = true };
        Engine = new GrblEngine(LinkSettings.Tcp("127.0.0.1", Sim.Port), options ?? new EngineOptions { StatusIntervalMs = 15 });
        Engine.JobPaused += p => Pauses.Enqueue(p);
        Engine.JobFaulted += f => Faults.Enqueue(f);
        Engine.JobCompleted += () => Interlocked.Increment(ref _completed);
        Engine.LineReceived += l => Lines.Enqueue(l);
        Engine.Message += m => Messages.Enqueue(m);

        Assert.True(Engine.Connect(out var error), error);
        WaitUntil(() => Engine.Snapshot.StatusCount > 2, "the engine to talk to the simulator");
    }

    public SimulatedGrbl Sim { get; }

    public GrblEngine Engine { get; }

    public MachineSnapshot S => Engine.Snapshot;

    public ConcurrentQueue<JobPause> Pauses { get; } = new();

    public ConcurrentQueue<JobFault> Faults { get; } = new();

    public ConcurrentQueue<string> Lines { get; } = new();

    public ConcurrentQueue<EngineMessage> Messages { get; } = new();

    private int _completed;

    public int Completed => Volatile.Read(ref _completed);

    public async Task HomeAsync()
    {
        var reply = await Engine.HomeAsync();
        Assert.True(reply.Ran, reply.Describe());
        WaitUntil(() => S.IsHomed && S.State == EngineState.Idle && S.Grbl == Pulsar.Engine.Protocol.GrblState.Idle,
            "homing to finish");
    }

    /// <summary>As linhas que chegaram ao simulador, sem os comandos de status.</summary>
    public IReadOnlyList<string> Received => Sim.Received;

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
        try { Engine.Dispose(); } catch { /* fechando */ }
        Sim.Dispose();
    }
}
