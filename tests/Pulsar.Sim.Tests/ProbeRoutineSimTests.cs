using Pulsar.Core.Probing;
using Pulsar.Sim;

namespace Pulsar.Sim.Tests;

public class ProbeRoutineSimTests
{
    // Default workpiece: copper at machine Z -60, board from (-300,-250), 100 x 70 mm, flat.
    // Side probe 35 mm to +X of the spindle, tip 3 mm below the nose: contact spindle Z = -57.
    private const double TravelZ = -50;

    [Fact]
    public async Task Two_Stage_Probe_Reports_The_Machine_Z_Of_Contact()
    {
        using var rig = new SimRig();
        await rig.HomeAsync();

        var routine = rig.Routine();
        var result = await ProbeGuard.RunAsync(rig.Port, ct => routine.ProbeAtAsync(-280, -230, TravelZ, ct), default);

        Assert.True(result.Ok, result.Error);
        Assert.Equal(ProbeStatus.Contact, result.Value!.Status);
        Assert.Equal(-57.0, result.Value.Z, 3);

        // The spindle is back at the travel height, and the fast/slow pair was used.
        Assert.Equal(TravelZ, rig.Sim.MachinePosition.Z, 3);
        var probes = rig.Sim.Received.Where(l => l.Contains("G38.3")).ToList();
        Assert.Equal(2, probes.Count);
        Assert.Contains("F200", probes[0]);
        Assert.Contains("F30", probes[1]);
        Assert.Empty(rig.Sim.Crashes);
    }

    [Fact]
    public async Task Side_Probe_Moves_The_Spindle_By_The_Offset()
    {
        var workpiece = new SimWorkpiece { TiltX = 0.01 };
        using var rig = new SimRig(workpiece);
        await rig.HomeAsync();

        var routine = rig.Routine();
        // Workpiece point at u = 50 on the board: copper at -60 + 0.5 = -59.5.
        var result = await ProbeGuard.RunAsync(rig.Port, ct => routine.ProbeSideAsync(-250, -230, TravelZ, ct), default);

        Assert.True(result.Ok, result.Error);
        Assert.Equal(-59.5 + 3, result.Value!.Z, 3);
        Assert.Equal(-250 - 35, result.Value.Contact.X, 3);
    }

    [Fact]
    public async Task A_Miss_Is_Reported_Without_An_Alarm()
    {
        using var rig = new SimRig();
        await rig.HomeAsync();

        var routine = rig.Routine();
        var result = await ProbeGuard.RunAsync(
            rig.Port, ct => routine.ProbeAtAsync(-280, -230, TravelZ, ct, searchMm: 3), default);

        Assert.True(result.Ok, result.Error);
        Assert.Equal(ProbeStatus.NoContact, result.Value!.Status);
        Assert.Contains("Sem contato", result.Value.Message);
        Assert.False(rig.Sim.IsAlarm);
        Assert.Equal(TravelZ, rig.Sim.MachinePosition.Z, 3);
    }

    [Fact]
    public async Task A_Stuck_Probe_Input_Refuses_To_Descend()
    {
        using var rig = new SimRig();
        await rig.HomeAsync();
        rig.Sim.StuckProbe = true;

        var routine = rig.Routine();
        var result = await ProbeGuard.RunAsync(rig.Port, ct => routine.ProbeAtAsync(-280, -230, TravelZ, ct), default);

        Assert.True(result.Ok, result.Error);
        Assert.Equal(ProbeStatus.Refused, result.Value!.Status);
        Assert.Contains("acionado", result.Value.Message);
        Assert.DoesNotContain(rig.Sim.Received, l => l.Contains("G38"));
        Assert.False(rig.Sim.IsAlarm);
    }

    [Fact]
    public async Task Without_Homing_Nothing_Moves()
    {
        using var rig = new SimRig();

        var routine = rig.Routine();
        var result = await ProbeGuard.RunAsync(rig.Port, ct => routine.ProbeAtAsync(-280, -230, TravelZ, ct), default);

        Assert.Equal(ProbeStatus.Refused, result.Value!.Status);
        Assert.Contains("homing", result.Value.Message);
        Assert.DoesNotContain(rig.Sim.Received, l => l.Contains("G53") || l.Contains("G38"));
    }

    [Fact]
    public async Task A_Target_Outside_The_Machine_Is_Refused()
    {
        using var rig = new SimRig();
        await rig.HomeAsync();

        var result = await ProbeGuard.RunAsync(
            rig.Port, ct => rig.Routine().ProbeAtAsync(-600, -230, TravelZ, ct), default);

        Assert.Equal(ProbeStatus.Refused, result.Value!.Status);
        Assert.Contains("fora do curso", result.Value.Message);
    }

    [Fact]
    public async Task An_Alarm_During_The_Probe_Aborts_And_Resets()
    {
        using var rig = new SimRig();
        await rig.HomeAsync();
        rig.Sim.AlarmOn(l => l.Contains("G38.3"), 1);

        var result = await ProbeGuard.RunAsync(
            rig.Port, ct => rig.Routine().ProbeAtAsync(-280, -230, TravelZ, ct), default);

        Assert.False(result.Ok);
        Assert.True(result.Aborted);
        Assert.Contains("Rotina abortada", result.Error);
        SimRig.WaitUntil(() => rig.Sim.SoftResetCount >= 1, "the soft reset to reach GRBL");
    }

    [Fact]
    public async Task A_Refused_Line_Aborts_The_Routine()
    {
        using var rig = new SimRig();
        await rig.HomeAsync();
        rig.Sim.FailNext(l => l.StartsWith("G53 G0 X"), 33);

        var result = await ProbeGuard.RunAsync(
            rig.Port, ct => rig.Routine().ProbeAtAsync(-280, -230, TravelZ, ct), default);

        Assert.True(result.Aborted);
        Assert.Contains("recusou", result.Error);
        Assert.DoesNotContain(rig.Sim.Received, l => l.Contains("G38"));
    }

    [Fact]
    public async Task A_Dropped_Link_Aborts_The_Routine()
    {
        using var rig = new SimRig(timeScale: 1);
        rig.Sim.HomingMs = 0;
        await rig.HomeAsync();

        var routine = rig.Routine();
        var task = ProbeGuard.RunAsync(rig.Port, ct => routine.ProbeAtAsync(-280, -230, TravelZ, ct), default);

        SimRig.WaitUntil(() => rig.Sim.Received.Any(l => l.StartsWith("G53 G0 X")), "the travel to start");
        rig.Sim.DropConnection();

        var result = await task.WaitAsync(TimeSpan.FromSeconds(30));
        Assert.True(result.Aborted);
        Assert.False(result.Ok);
    }

    [Fact]
    public async Task Repeatability_Reports_The_Spread_Of_Noisy_Contacts()
    {
        using var rig = new SimRig();
        rig.Sim.NoiseMm = 0.003;
        await rig.HomeAsync();

        var result = await ProbeGuard.RunAsync(
            rig.Port, ct => rig.Routine().RepeatabilityAsync(-280, -230, TravelZ, 6, ct), default);

        Assert.True(result.Ok, result.Error);
        var stats = result.Value.Stats!;
        Assert.Equal(6, stats.Values.Count);
        Assert.Equal(-57.0, stats.Mean, 1);
        Assert.InRange(stats.StdDev, 0.0001, 0.01);
        Assert.False(stats.ExceedsLimit);
    }

    [Fact]
    public async Task Plate_Probe_Here_Triggers_On_The_Tool_First()
    {
        using var rig = new SimRig();
        await rig.HomeAsync();
        rig.Sim.ToolInstalled = true;
        rig.Sim.PlateClipped = true;
        rig.Sim.ToolStickoutMm = 20;
        rig.Sim.PlateThicknessMm = 1.5;

        // Spindle above the board, low enough for the 10 mm search: tool tip at -38 - 20 = -58,
        // plate top at -58.5.
        await rig.Port.SendAsync("G53 G0 Z-38", default);
        await rig.Port.SendAsync("G53 G0 X-260 Y-220", default);
        await rig.Port.SyncAsync(default);

        var result = await ProbeGuard.RunAsync(rig.Port, ct => rig.Routine().ProbeHereAsync(ct), default);

        Assert.True(result.Ok, result.Error);
        Assert.Equal(-60 + 1.5 + 20, result.Value!.Z, 3);
        Assert.Equal(-38, rig.Sim.MachinePosition.Z, 3);
    }
}
