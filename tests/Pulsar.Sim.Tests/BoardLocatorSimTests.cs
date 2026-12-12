using Pulsar.Core.Probing;
using Pulsar.Sim;

namespace Pulsar.Sim.Tests;

public class BoardLocatorSimTests
{
    [Fact]
    public async Task Locates_The_Simulated_Board_Through_The_Real_Protocol()
    {
        var board = new SimWorkpiece { BoardAngleDeg = 2.5, BoardWidth = 60, BoardHeight = 40, TiltX = 0.002, BowMm = 0.05 };
        using var rig = new SimRig(board);
        rig.Settings = rig.Settings with { EdgeCoarseStepMm = 2 };
        await rig.HomeAsync();

        var (sx, sy) = board.FromLocal(25, 18);
        await rig.Port.SendAsync("G53 G0 Z-52", default);
        await rig.Port.SyncAsync(default);

        var locator = new BoardLocator(BoardLocator.FromRoutine(rig.Routine()), rig.Settings);
        var result = await ProbeGuard.RunAsync(rig.Port, ct => locator.LocateAsync(sx, sy, ct), default);

        Assert.True(result.Ok, result.Error);
        var found = result.Value.Board;
        Assert.NotNull(found);
        Assert.Equal(2.5, found!.AngleDeg, 1);
        Assert.InRange(found.Width, 59.7, 60.3);
        Assert.InRange(found.Height, 39.7, 40.3);
        Assert.True(Math.Abs(found.OriginX - board.BoardX) < 0.3, $"{found}");
        Assert.True(Math.Abs(found.OriginY - board.BoardY) < 0.3, $"{found}");
        Assert.Empty(rig.Sim.Crashes);
    }
}
