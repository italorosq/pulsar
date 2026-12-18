using Pulsar.App.Services;
using Pulsar.Core.Jobs;
using Pulsar.Engine;
using Pulsar.Engine.Protocol;
using Xunit;

namespace Pulsar.App.Tests;

/// <summary>
/// T6 (artifacts/audit/08-click-path.md): parar no meio do corte arma o gate "parou cortando ⇒
/// homing obrigatório", e a parada segura manda o feed hold antes do soft reset.
/// </summary>
public class MachineServiceStopTests : IDisposable
{
    private readonly SimHost _host = new(timeScale: 1);
    private readonly MachineService _service = new();

    public void Dispose()
    {
        _service.Dispose();
        _host.Dispose();
    }

    /// <summary>Um programa de corte longo: o envio precisa estar em curso quando o Stop chegar.</summary>
    private static IReadOnlyList<string> LongCutProgram(int moves = 2000)
    {
        var lines = new List<string> { "G21 G90", "G0 Z1" };
        for (int i = 0; i < moves; i++)
        {
            lines.Add($"G1 X{-(i % 10) - 1} Y-1 Z-0.1 F100");
        }

        return lines;
    }

    private async Task ConnectAndHomeAsync()
    {
        Assert.True(_service.Connect(_host.Loopback()));
        SimHost.WaitUntil(() => _service.Snapshot.StatusCount > 2, "the simulator to answer");
        var homing = await _service.HomeAsync();
        Assert.True(homing.Success, homing.FailureMessage);
        Assert.Null((await _service.ZeroAsync(true, true, false)).Error);
    }

    [Fact]
    public async Task Stop_WhileTheFileIsStreaming_ArmsTheHomingGate()
    {
        await ConnectAndHomeAsync();

        Assert.True(_service.RunLines(LongCutProgram()));
        Assert.True(_service.IsStreaming);
        SimHost.WaitUntil(() => _service.Snapshot.Grbl == GrblState.Run, "the cut to start");

        _service.Stop();
        SimHost.WaitUntil(() => _host.Sim.SoftResetCount >= 1, "the soft reset to reach the simulator");
        await Task.Delay(300);

        Assert.True(_service.Snapshot.StoppedWhileCutting, "o gate foi armado");
        Assert.True(_service.Snapshot.IsHomed, "o hold antes do reset preservou o homing");
        Assert.False(_host.Sim.IsAlarm);
        Assert.True(_service.Facts(heightMapApplied: false, heightMapComplete: false).StoppedWhileCutting);
    }

    [Fact]
    public async Task Stop_OnAnIdleHomedMachine_DoesNotArmTheGate()
    {
        await ConnectAndHomeAsync();

        _service.Stop();
        SimHost.WaitUntil(() => _host.Sim.SoftResetCount >= 1, "the soft reset");

        Assert.False(_service.Facts(heightMapApplied: false, heightMapComplete: false).StoppedWhileCutting);
        Assert.DoesNotContain("!", _host.Sim.RealtimeLog); // parada: nada a segurar
    }

    [Fact]
    public async Task Stop_InTheSimulator_MidRun_ArmsTheGate_AndHomingClearsIt()
    {
        _service.SimulatorTimeScale = 20;
        Assert.True(_service.ConnectSimulator());
        Assert.True((await _service.HomeAsync()).Success);
        Assert.Null((await _service.ZeroAsync(true, true, false)).Error);

        Assert.True(_service.RunLines(LongCutProgram(400)));
        SimHost.WaitUntil(() => _service.Snapshot.Job?.Sent > 0, "the simulated job to start");

        _service.Stop();
        SimHost.WaitUntil(() => _service.Snapshot.StoppedWhileCutting, "the gate");

        var sim = _service.Simulator!;
        SimHost.WaitUntil(() => sim.SoftResetCount >= 1, "the soft reset to reach the simulator");
        SimHost.WaitUntil(() => _service.Snapshot.Grbl is GrblState.Idle or GrblState.Alarm, "the simulator to settle");

        Assert.True((await _service.HomeAsync()).Success);
        Assert.False(_service.Facts(heightMapApplied: false, heightMapComplete: false).StoppedWhileCutting);
    }

    [Fact]
    public async Task Stop_SendsFeedHoldBeforeTheReset_AndNoSpindleCommand()
    {
        await ConnectAndHomeAsync();
        Assert.True(_service.RunLines(LongCutProgram()));
        SimHost.WaitUntil(() => _service.Snapshot.Grbl == GrblState.Run, "the cut to start");

        _service.Stop();
        SimHost.WaitUntil(() => _host.Sim.SoftResetCount >= 1, "the soft reset to reach the simulator");

        var log = _host.Sim.RealtimeLog.ToList();
        int hold = log.IndexOf("!");
        int reset = log.IndexOf("reset");
        Assert.True(hold >= 0 && hold < reset, $"feed hold antes do soft reset: {string.Join(" ", log)}");
        Assert.DoesNotContain(_host.Sim.Received, line => line.StartsWith("M5") || line.StartsWith("M3"));
    }

    [Fact]
    public async Task A_Refused_Line_Mid_Job_Holds_And_Locks_Resume_Until_Stop()
    {
        await ConnectAndHomeAsync();
        string? rejected = null;
        _service.StreamRejected += m => rejected = m;
        _host.Sim.FailNext(l => l.Contains("X-3"), 33);

        Assert.True(_service.RunLines(LongCutProgram()));
        SimHost.WaitUntil(() => rejected is not null, "the rejection");

        Assert.Contains("recusou", rejected);
        Assert.True(_service.ResumeLocked);
        Assert.False(_service.Resume());
        Assert.False(_service.ResumeFile());
        Assert.False(_service.Jog('X', 1, 100));
        Assert.NotNull(_service.SendManual("G0 X0"));
        SimHost.WaitUntil(() => _host.Sim.FeedHoldCount >= 1, "the feed hold");

        _service.Stop();
        SimHost.WaitUntil(() => !_service.ResumeLocked, "the stop to unlock");
    }

    [Fact]
    public async Task RunFrom_TheLineAfterAnM6_DoesNotRaiseAPhantomPause()
    {
        await ConnectAndHomeAsync();

        // M6 na linha 5 (índice 4); a retomada começa exatamente na linha seguinte.
        var lines = new List<string>
        {
            "G21", "G90", "G0 Z5", "G0 X-1 Y-1",
            "M6 T1",
            "G1 X-5 Y-1 Z-0.1 F100",
        };

        var plan = RunFromLinePlanner.Plan(lines, startLine: 5, safeZ: 5);
        Assert.True(plan.CanRun, plan.Problem);

        bool phantomPause = false;
        _service.ToolChangePaused += _ => phantomPause = true;
        _service.ProgramPauseDetected += (_, _) => phantomPause = true;

        string? error = await _service.RunFromAsync(lines, plan);

        Assert.Null(error);
        await Task.Delay(200);
        Assert.False(phantomPause, "começar depois do M6 não pode virar banner de pausa");
        Assert.DoesNotContain(_host.Sim.Received, line => line.StartsWith("M3") || line == "M5" || line.Contains("M6"));

        _service.Stop();
    }

    [Fact]
    public async Task A_Tool_Change_Raises_The_Banner_With_The_Machine_Stopped()
    {
        await ConnectAndHomeAsync();
        var lines = new List<string> { "G21 G90", "G0 Z5", "G0 X-2 Y-2", "T3", "M6", "G0 X-4" };
        _service.SetToolStops(ToolChangeMap.Scan(lines));

        ToolStop? paused = null;
        _service.ToolChangePaused += s => paused = s;
        Assert.True(_service.RunLines(lines));

        SimHost.WaitUntil(() => paused is not null, "the tool-change banner");
        Assert.Equal(3, paused!.ToolNumber);
        Assert.Equal(4, paused.LineIndex);
        Assert.Equal(EngineState.Paused, _service.Snapshot.State);
        Assert.Equal(GrblState.Idle, _service.Snapshot.Grbl);

        Assert.Null(await _service.RepositionForResumeAsync(5));
        Assert.True(_service.ResumeFile());
        SimHost.WaitUntil(() => _service.Snapshot.Job?.Phase == JobPhase.Completed, "the job to finish");
    }
}
