using Pulsar.Engine;
using Pulsar.Engine.Protocol;

namespace Pulsar.Engine.Tests;

/// <summary>O motor contra o <c>Pulsar.Sim</c>: conexão, homing, máquina de estados, job e segurança.</summary>
public class EngineSimTests
{
    private static List<string> Moves(int count, string prefix = "G1")
    {
        var lines = new List<string> { "G90 G21 G94", "G1 F600" };
        for (int i = 0; i < count; i++) lines.Add($"{prefix} X{-10 - i % 50}.25 Y{-10 - i % 30}.5 Z-2");
        return lines;
    }

    [Fact]
    public void Connects_Alarmed_At_Power_Up_And_Reads_Settings_And_Offsets()
    {
        using var rig = new EngineRig();
        EngineRig.WaitUntil(() => rig.S.State == EngineState.Alarm, "the power-up alarm");
        Assert.False(rig.S.IsHomed);
        Assert.Equal(MachineActivity.Alarm, rig.S.Activity);

        EngineRig.WaitUntil(() => rig.S.MaxRates.IsKnown && rig.S.G54.IsKnown, "$$ and $#");
        Assert.Equal(3000, rig.S.MaxRates.X);
        Assert.Equal(1000, rig.S.MaxRates.Z);
        Assert.Equal(Point3.Zero, rig.S.G54);
    }

    [Fact]
    public async Task Homing_Marks_The_Machine_Homed_And_Idle()
    {
        using var rig = new EngineRig();
        await rig.HomeAsync();

        Assert.Equal(EngineState.Idle, rig.S.State);
        Assert.Equal(-1, rig.S.MPos.X, 3);
        Assert.Equal(-1, rig.S.MPos.Z, 3);
        Assert.Equal(rig.S.MPos - rig.S.Wco, rig.S.WPos);
    }

    [Fact]
    public async Task Disconnect_Publishes_The_Disconnected_State()
    {
        var rig = new EngineRig();
        await rig.HomeAsync();
        rig.Engine.Disconnect();

        Assert.Equal(EngineState.Disconnected, rig.S.State);
        Assert.False(rig.S.IsHomed);
        var refused = await rig.Engine.SendAsync("G0 X1");
        Assert.Equal(ReplyKind.NotSent, refused.Kind);
        rig.Dispose();
    }

    [Fact]
    public async Task A_Long_Job_Never_Overflows_The_Rx_Buffer_And_Completes()
    {
        using var rig = new EngineRig();
        await rig.HomeAsync();

        var lines = Moves(400);
        Assert.Null(rig.Engine.StartJob(lines));
        EngineRig.WaitUntil(() => rig.Completed == 1, "the job to complete", 20_000);

        Assert.Equal(0, rig.Sim.RxOverflows);
        Assert.InRange(rig.Sim.RxPeakBytes, 60, 127); // o buffer foi de fato usado, sem passar do limite
        Assert.Equal(EngineState.Idle, rig.S.State);
        Assert.Equal(JobPhase.Completed, rig.S.Job!.Phase);
        Assert.Equal(lines.Count, rig.S.Job.Acked);
        Assert.Equal(lines.Count, rig.Received.Count(l => l.StartsWith("G1 X") || l.StartsWith("G90") || l == "G1 F600"));
    }

    [Fact]
    public async Task Tool_Change_Pauses_With_The_Machine_Stopped_And_Is_Never_Sent()
    {
        using var rig = new EngineRig(timeScale: 1);
        await rig.HomeAsync();

        var lines = new List<string> { "G90 G21", "G0 X-20", "T2 M6", "G0 X-25", "G0 X-30" };
        Assert.Null(rig.Engine.StartJob(lines));

        EngineRig.WaitUntil(() => rig.Pauses.Count == 1, "the tool-change pause");
        rig.Pauses.TryPeek(out var pause);
        Assert.Equal(PauseKind.ToolChange, pause!.Kind);
        Assert.Equal(2, pause.LineIndex);
        Assert.Equal(EngineState.Paused, rig.S.State);
        Assert.Equal(GrblState.Idle, rig.S.Grbl);
        Assert.Equal(-20, rig.S.MPos.X, 3); // a pausa só sai com o G0 anterior executado
        Assert.DoesNotContain(rig.Received, l => l.Contains("M6"));

        // Na pausa o operador pode mexer na máquina.
        Assert.Null(rig.Engine.Jog('Z', 5, 500));
        Assert.True((await rig.Engine.SyncAsync()).Ran);

        Assert.True(rig.Engine.ContinueJob());
        EngineRig.WaitUntil(() => rig.Completed == 1, "the job to complete");
        Assert.Equal(-30, rig.S.MPos.X, 3);
        Assert.Equal(EngineState.Idle, rig.S.State);
    }

    [Fact]
    public async Task Program_Stop_Pauses_But_A_Final_Program_End_Just_Completes()
    {
        using var rig = new EngineRig();
        await rig.HomeAsync();

        Assert.Null(rig.Engine.StartJob(new[] { "G0 X-5", "M0", "G0 X-6", "M30" }));
        EngineRig.WaitUntil(() => rig.Pauses.Count == 1, "the M0 pause");
        rig.Pauses.TryPeek(out var pause);
        Assert.Equal(PauseKind.ProgramStop, pause!.Kind);

        Assert.True(rig.Engine.ContinueJob());
        EngineRig.WaitUntil(() => rig.Completed == 1, "the job to complete");
        Assert.Single(rig.Pauses);
        Assert.DoesNotContain(rig.Received, l => l is "M0" or "M30");
    }

    [Fact]
    public async Task A_Refused_Line_Holds_The_Machine_And_Locks_Resume_Until_Stop()
    {
        using var rig = new EngineRig(timeScale: 1);
        await rig.HomeAsync();
        rig.Sim.FailNext(l => l.Contains("X-33"), 33);

        var lines = new List<string> { "G90 G21 G1 F3000", "G1 X-30", "G1 X-33", "G1 X-200", "G1 X-300" };
        Assert.Null(rig.Engine.StartJob(lines));

        EngineRig.WaitUntil(() => rig.Faults.Count == 1, "the refusal");
        rig.Faults.TryPeek(out var fault);
        Assert.Equal(2, fault!.LineIndex);
        Assert.Equal(33, fault.ErrorCode);
        Assert.Contains("Alvo do movimento inválido", fault.Message);

        EngineRig.WaitUntil(() => rig.Sim.FeedHoldCount >= 1, "the feed hold");
        Assert.Equal(EngineState.Error, rig.S.State);
        Assert.True(rig.S.ResumeLocked);
        Assert.True(rig.S.StoppedWhileCutting);
        Assert.False(rig.Engine.CycleStart());
        Assert.False(rig.Engine.ContinueJob());
        Assert.NotNull(rig.Engine.Jog('X', 1, 100));
        Assert.Equal(ReplyKind.NotSent, (await rig.Engine.SendAsync("G0 X0")).Kind);

        await rig.Engine.StopAsync();
        EngineRig.WaitUntil(() => rig.Sim.SoftResetCount >= 1, "the soft reset");
        EngineRig.WaitUntil(() => rig.S.State == EngineState.Idle, "the stop");
        Assert.False(rig.S.ResumeLocked);
        Assert.False(rig.Sim.IsAlarm); // hold concluído antes do reset: sem ALARM:3
        Assert.True(rig.Sim.MachinePosition.X > -200);
    }

    [Fact]
    public async Task An_Alarm_During_The_Job_Faults_It_And_Drops_Homing()
    {
        using var rig = new EngineRig();
        await rig.HomeAsync();
        rig.Sim.AlarmOn(l => l.Contains("X-40"), 1);

        Assert.Null(rig.Engine.StartJob(new[] { "G90 G1 F1000", "G1 X-20", "G1 X-40", "G1 X-60" }));
        EngineRig.WaitUntil(() => rig.Faults.Count >= 1, "the alarm fault");
        rig.Faults.TryPeek(out var fault);
        Assert.Equal(1, fault!.AlarmCode);

        EngineRig.WaitUntil(() => rig.S.State == EngineState.Alarm, "the alarm state");
        Assert.False(rig.S.IsHomed);
        Assert.True(rig.S.ResumeLocked);
        // O X-60 já estava no buffer da GRBL; o reset do alarme o descartou sem executar.
        Assert.Equal(-20, rig.Sim.MachinePosition.X, 3);
    }

    [Fact]
    public async Task Jog_And_Manual_Commands_Are_Refused_While_Streaming()
    {
        using var rig = new EngineRig(timeScale: 1);
        await rig.HomeAsync();

        Assert.Null(rig.Engine.StartJob(new[] { "G90 G1 F300", "G1 X-30", "G1 X-1" }));
        EngineRig.WaitUntil(() => rig.S.Grbl == GrblState.Run, "the job to move");

        Assert.Equal(EngineState.Sending, rig.S.State);
        Assert.NotNull(rig.Engine.Jog('Y', 10, 1000));
        Assert.Equal(ReplyKind.NotSent, (await rig.Engine.SendAsync("G0 Y-10")).Kind);
        Assert.NotNull(rig.Engine.StartJob(new[] { "G0 X0" }));
        Assert.DoesNotContain(rig.Received, l => l.StartsWith("$J="));

        await rig.Engine.StopAsync();
    }

    [Fact]
    public async Task Feed_Override_Stops_At_The_Ceiling_And_Resets_On_Job_Start()
    {
        using var rig = new EngineRig();
        await rig.HomeAsync();

        Assert.True(rig.Engine.FeedOverrideUp());
        Assert.True(rig.Engine.FeedOverrideUp());
        Assert.False(rig.Engine.FeedOverrideUp()); // 130% passaria do teto de 120%
        EngineRig.WaitUntil(() => rig.S.Overrides.Feed == 120, "the override report");
        Assert.Equal(120, rig.Sim.FeedOverride);

        Assert.Null(rig.Engine.StartJob(new[] { "G0 X-5" }));
        EngineRig.WaitUntil(() => rig.Sim.FeedOverride == 100, "the reset at job start");
        EngineRig.WaitUntil(() => rig.Completed == 1, "the job");
    }

    [Fact]
    public async Task Stop_While_Cutting_Holds_Before_The_Reset_And_Flags_The_Stop()
    {
        using var rig = new EngineRig(timeScale: 1);
        await rig.HomeAsync();

        Assert.Null(rig.Engine.StartJob(new[] { "G90 G1 F600", "G1 X-100", "G1 X-1" }));
        EngineRig.WaitUntil(() => rig.S.Grbl == GrblState.Run, "the cut to start");

        await rig.Engine.StopAsync();
        EngineRig.WaitUntil(() => rig.Sim.SoftResetCount >= 1, "the reset");

        Assert.True(rig.Sim.FeedHoldCount >= 1);
        Assert.False(rig.Sim.IsAlarm);
        Assert.True(rig.S.StoppedWhileCutting);
        Assert.Equal(JobPhase.Stopped, rig.S.Job!.Phase);

        // O homing limpa a marca.
        await rig.HomeAsync();
        Assert.False(rig.S.StoppedWhileCutting);
    }

    [Fact]
    public async Task Probe_Reports_The_Contact_In_Machine_Coordinates()
    {
        using var rig = new EngineRig();
        await rig.HomeAsync();

        Assert.True((await rig.Engine.SendAsync("G90 G0 Z-50")).Ran);
        Assert.True((await rig.Engine.SendAsync("G0 X-285 Y-215")).Ran);
        var outcome = await rig.Engine.ProbeAsync("G38.3 Z-60 F100", 10_000);

        Assert.True(outcome.Reply.Ran, outcome.Reply.Describe());
        Assert.NotNull(outcome.Report);
        Assert.True(outcome.Report!.Value.Touched);
        Assert.Equal(-57, outcome.Report.Value.Position.Z, 2);
    }

    [Fact]
    public async Task Bad_Lines_Refuse_The_Whole_Job_Before_Anything_Is_Sent()
    {
        using var rig = new EngineRig();
        await rig.HomeAsync();
        int before = rig.Received.Count;

        string? problem = rig.Engine.StartJob(new[] { "G0 X-5", "G0 Z1 M6", "G0 X-6" });
        Assert.NotNull(problem);
        Assert.Contains("Linha 2", problem);
        Assert.Null(rig.S.Job);
        Assert.Equal(before, rig.Received.Count);
    }

    [Fact]
    public async Task A_Dropped_Link_Faults_The_Job_And_Reconnects()
    {
        using var rig = new EngineRig(timeScale: 1);
        await rig.HomeAsync();
        Assert.Null(rig.Engine.StartJob(new[] { "G90 G1 F300", "G1 X-50", "G1 X-1" }));
        EngineRig.WaitUntil(() => rig.S.Grbl == GrblState.Run, "the job to move");

        rig.Sim.DropConnection();
        EngineRig.WaitUntil(() => rig.S.State == EngineState.Disconnected, "the drop");
        EngineRig.WaitUntil(() => rig.Faults.Count >= 1, "the fault event"); // os eventos saem na thread própria
        Assert.True(rig.S.StoppedWhileCutting);
        Assert.False(rig.S.IsHomed);

        Assert.True(rig.Engine.Connect(out var error), error);
        EngineRig.WaitUntil(() => rig.S.StatusCount > 2, "the new session");
        Assert.False(rig.S.IsHomed);
    }

    [Fact]
    public async Task Snapshots_Stay_Coherent_While_Read_From_Other_Threads()
    {
        using var rig = new EngineRig(timeScale: 4);
        await rig.HomeAsync();
        Assert.True((await rig.Engine.SendAsync("G10 L20 P1 X5 Y5 Z5")).Ran);
        Assert.Null(rig.Engine.StartJob(Moves(60)));

        int bad = 0;
        var readers = Enumerable.Range(0, 4).Select(_ => Task.Run(() =>
        {
            while (rig.Completed == 0)
            {
                var s = rig.S;
                if (s.MPos.IsKnown && (s.MPos - s.Wco).DistanceTo(s.WPos) > 1e-9) Interlocked.Increment(ref bad);
            }
        })).ToArray();

        EngineRig.WaitUntil(() => rig.Completed == 1, "the job", 30_000);
        await Task.WhenAll(readers);
        Assert.Equal(0, bad);
    }

    [Fact]
    public async Task Send_Waits_For_The_Answer_And_Reports_Errors()
    {
        using var rig = new EngineRig();
        await rig.HomeAsync();

        rig.Sim.FailNext(l => l.Contains("G1"), 22);
        var reply = await rig.Engine.SendAsync("G1 X-2");
        Assert.Equal(ReplyKind.Error, reply.Kind);
        Assert.Equal(22, reply.Code);
        Assert.Equal(EngineState.Idle, rig.S.State); // fora de job, uma recusa não segura a máquina
        Assert.Equal(0, rig.Sim.FeedHoldCount);

        Assert.True(await rig.Engine.RefreshOffsetsAsync());
    }
}
