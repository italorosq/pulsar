using Pulsar.Engine;
using Pulsar.Engine.Protocol;
using Pulsar.Core.Probing;
using Pulsar.Sim;

namespace Pulsar.Sim.Tests;

public class SimulatedGrblTests
{
    [Fact]
    public void Starts_Alarmed_Until_Homed()
    {
        using var rig = new SimRig();
        SimRig.WaitUntil(() => rig.Machine.Snapshot.IsAlarm, "the alarm state");
        Assert.False(rig.Machine.Snapshot.IsHomed);
    }

    [Fact]
    public async Task Homing_Puts_The_Machine_At_The_Home_Corner()
    {
        using var rig = new SimRig();
        await rig.HomeAsync();

        var p = rig.Port.Position;
        Assert.Equal(-1, p.X, 3);
        Assert.Equal(-1, p.Y, 3);
        Assert.Equal(-1, p.Z, 3);
        Assert.True(rig.Envelope.Contains(p));
    }

    [Fact]
    public async Task Moves_Take_Time_And_Report_Run()
    {
        using var rig = new SimRig(timeScale: 1);
        await rig.HomeAsync();

        await rig.Port.SendAsync("G53 G0 X-51", default); // 50 mm at 3000 mm/min = 1 s
        SimRig.WaitUntil(() => rig.Machine.Snapshot.Grbl == GrblState.Run, "the move to report Run", 2000);
        await rig.Port.SyncAsync(default);
        Assert.Equal(GrblState.Idle, rig.Machine.Snapshot.Grbl);
        Assert.Equal(-51, rig.Port.Position.X, 3);
    }

    [Fact]
    public async Task Reset_While_Moving_Raises_Alarm_3()
    {
        using var rig = new SimRig(timeScale: 1);
        await rig.HomeAsync();

        await rig.Port.SendAsync("G53 G0 X-200", default);
        SimRig.WaitUntil(() => rig.Machine.Snapshot.Grbl == GrblState.Run, "the move to start", 2000);
        rig.Machine.SoftReset();

        SimRig.WaitUntil(() => rig.Sim.IsAlarm, "ALARM:3");
        Assert.InRange(rig.Sim.MachinePosition.X, -199, -1.5);
    }

    [Fact]
    public async Task Feed_Hold_Then_Reset_Keeps_The_Position_Without_An_Alarm()
    {
        using var rig = new SimRig(timeScale: 1);
        await rig.HomeAsync();

        await rig.Port.SendAsync("G53 G0 X-200", default);
        SimRig.WaitUntil(() => rig.Machine.Snapshot.Grbl == GrblState.Run, "the move to start", 2000);

        await rig.Machine.StopAsync();

        SimRig.WaitUntil(() => rig.Sim.SoftResetCount == 1, "the reset");
        Assert.Equal(1, rig.Sim.FeedHoldCount);
        Assert.False(rig.Sim.IsAlarm);
        double x = rig.Sim.MachinePosition.X;
        Thread.Sleep(200);
        Assert.Equal(x, rig.Sim.MachinePosition.X, 6);
    }

    [Fact]
    public void Trigger_Height_Takes_The_Higher_Of_Probe_And_Tool()
    {
        using var sim = new SimulatedGrbl();
        Assert.Equal(-57, sim.TriggerZ(-280, -230)!.Value, 6);

        sim.ToolInstalled = true;
        sim.PlateClipped = true;
        Assert.Equal(-60 + 1.5 + 20, sim.TriggerZ(-280, -230)!.Value, 6);

        sim.SideProbeMounted = false;
        sim.PlateClipped = false;
        Assert.Null(sim.TriggerZ(-280, -230));
    }

    [Fact]
    public void Workpiece_Rotation_Moves_The_Edges()
    {
        var w = new SimWorkpiece { BoardAngleDeg = 90 };
        // Rotated 90° CCW about (-300,-250): the board now extends toward -X and +Y.
        Assert.True(w.IsOnBoard(-310, -200));
        Assert.False(w.IsOnBoard(-290, -200));
        var (x, y) = w.FromLocal(100, 0);
        Assert.Equal(-300, x, 6);
        Assert.Equal(-150, y, 6);
    }
}
