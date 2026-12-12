using Pulsar.Core.Leveling;
using Pulsar.Core.Probing;
using Pulsar.Sim;

namespace Pulsar.Sim.Tests;

public class HeightMapSimTests
{
    [Fact]
    public async Task Map_Recovers_The_Known_Surface_Relative_To_The_Reference()
    {
        var board = new SimWorkpiece { TiltX = 0.003, TiltY = -0.002, BowMm = 0.1, BoardAngleDeg = 0 };
        using var rig = new SimRig(board);
        await rig.HomeAsync();

        // Workpiece area well inside the board (u 10..90, v 10..60); reference at the lower-left.
        var map = HeightMap.Create(-290, -240, -210, -190, 20, -290, -240);

        // Operator leaves the probe a few mm above the copper.
        await rig.Port.SendAsync("G53 G0 Z-52", default);
        await rig.Port.SyncAsync(default);

        var routine = new HeightMapRoutine(rig.Routine());
        var result = await ProbeGuard.RunAsync(rig.Port, ct => routine.RunAsync(map, null, null, ct), default);

        Assert.True(result.Ok, result.Error);
        Assert.True(result.Value!.Complete, result.Value.Message);
        Assert.True(map.IsComplete);
        Assert.Empty(rig.Sim.Crashes);

        double refCopper = board.CopperZ(-290, -240);
        foreach (var (i, j) in map.ZigZagOrder(unmeasuredOnly: false))
        {
            var (x, y) = map.NodePosition(i, j);
            double expected = board.CopperZ(x, y) - refCopper;
            Assert.True(Math.Abs(map.Dz(i, j) - expected) < 0.01, $"dz at ({x},{y}) {map.Dz(i, j):0.0000} vs {expected:0.0000}");
        }

        Assert.NotNull(map.ReferenceDrift);
        Assert.True(Math.Abs(map.ReferenceDrift!.Value) < 0.005);
    }

    [Fact]
    public async Task A_Miss_Keeps_The_Measured_Points_And_A_Second_Run_Finishes()
    {
        using var rig = new SimRig();
        await rig.HomeAsync();
        await rig.Port.SendAsync("G53 G0 Z-52", default);
        await rig.Port.SyncAsync(default);

        // The probe "disappears" after a few points (stem knocked off): those points miss.
        var map = HeightMap.Create(-290, -240, -250, -220, 20, -290, -240);
        var routine = new HeightMapRoutine(rig.Routine());

        var progress = new Progress<HeightMapProgress>(p =>
        {
            if (p.Done == 3) rig.Sim.SideProbeMounted = false;
        });

        var first = await ProbeGuard.RunAsync(rig.Port, ct => routine.RunAsync(map, null, progress, ct), default);
        Assert.True(first.Ok, first.Error);
        Assert.False(first.Value!.Complete);
        int measured = map.MeasuredCount;
        Assert.InRange(measured, 1, map.TotalPoints - 1);

        rig.Sim.SideProbeMounted = true;
        var second = await ProbeGuard.RunAsync(rig.Port, ct => routine.RunAsync(map, null, null, ct), default);
        Assert.True(second.Value!.Complete, second.Value.Message);
    }

    [Fact]
    public async Task Cancel_Mid_Map_Aborts_Safely()
    {
        using var rig = new SimRig(timeScale: 5);
        await rig.HomeAsync();
        await rig.Port.SendAsync("G53 G0 Z-52", default);
        await rig.Port.SyncAsync(default);

        var map = HeightMap.Create(-290, -240, -210, -190, 10, -290, -240);
        var routine = new HeightMapRoutine(rig.Routine());
        using var cts = new CancellationTokenSource();

        var task = ProbeGuard.RunAsync(rig.Port, ct => routine.RunAsync(map, null,
            new Progress<HeightMapProgress>(p => { if (p.Done >= 2) cts.Cancel(); }), ct), cts.Token);

        var result = await task.WaitAsync(TimeSpan.FromSeconds(60));
        Assert.True(result.Aborted);
        SimRig.WaitUntil(() => rig.Sim.SoftResetCount >= 1, "the reset after the cancel");
        Assert.Empty(rig.Sim.Crashes);
    }
}
