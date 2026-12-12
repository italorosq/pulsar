using Pulsar.Core.Leveling;
using Pulsar.Core.Probing;
using Pulsar.Sim;

namespace Pulsar.Sim.Tests;

public class ToolZeroSimTests
{
    private static async Task GoAsync(SimRig rig, string line)
    {
        await rig.Port.SendAsync(line, default);
        await rig.Port.SyncAsync(default);
    }

    [Fact]
    public async Task Plate_Zero_Sets_Work_Z_To_The_Plate_Thickness_At_Contact()
    {
        using var rig = new SimRig();
        rig.Settings = rig.Settings with { PlateThicknessMm = 1.5 };
        await rig.HomeAsync();
        rig.Sim.ToolInstalled = true;
        rig.Sim.PlateClipped = true;
        rig.Sim.PlateThicknessMm = 1.5;
        rig.Sim.ToolStickoutMm = 20;

        await GoAsync(rig, "G53 G0 Z-35");
        await GoAsync(rig, "G53 G0 X-260 Y-220");

        var zero = new ToolZeroRoutine(rig.Routine());
        var result = await ProbeGuard.RunAsync(rig.Port, ct => zero.ZeroOnPlateAsync(ct), default);

        Assert.True(result.Ok, result.Error);
        Assert.True(result.Value!.Ok, result.Value.Message);
        Assert.Contains("RETIRE A BOLACHA", result.Value.Message);

        // Contact at spindle Z = copper -60 + plate 1.5 + stickout 20 = -38.5 → WCO.Z = -38.5 - 1.5.
        Assert.Equal(-40, rig.Sim.WorkOffset.Z, 3);
        Assert.Equal(-35, rig.Sim.MachinePosition.Z, 3);
    }

    [Fact]
    public async Task Missing_Plate_Thickness_Refuses_Without_Moving()
    {
        using var rig = new SimRig();
        await rig.HomeAsync();
        var zero = new ToolZeroRoutine(rig.Routine());

        var result = await ProbeGuard.RunAsync(rig.Port, ct => zero.ZeroOnPlateAsync(ct), default);

        Assert.False(result.Value!.Ok);
        Assert.Contains("espessura da bolacha", result.Value.Message);
        Assert.DoesNotContain(rig.Sim.Received, l => l.Contains("G38"));
    }

    [Fact]
    public async Task Map_Then_Plate_Zero_Puts_Z0_Plus_Dz_On_The_Copper_Everywhere()
    {
        var board = new SimWorkpiece { TiltX = 0.004, TiltY = 0.002, BowMm = 0.12 };
        using var rig = new SimRig(board);
        rig.Settings = rig.Settings with { PlateThicknessMm = 1.2 };
        await rig.HomeAsync();

        // 1. Map with the side probe, no tool.
        double refX = -280, refY = -235;
        var map = HeightMap.Create(-290, -240, -210, -190, 20, refX, refY);
        await GoAsync(rig, "G53 G0 Z-52");
        var mapping = new HeightMapRoutine(rig.Routine());
        var mapped = await ProbeGuard.RunAsync(rig.Port, ct => mapping.RunAsync(map, null, null, ct), default);
        Assert.True(mapped.Value!.Complete, mapped.Value.Message);

        // 2. Tool in, plate on the reference point (tool XY = reference, no offset).
        rig.Sim.ToolInstalled = true;
        rig.Sim.ToolStickoutMm = 17.3;
        rig.Sim.PlateThicknessMm = 1.2;
        rig.Sim.PlateClipped = true;
        var zero = new ToolZeroRoutine(rig.Routine());
        var moved = await ProbeGuard.RunAsync(rig.Port, ct => zero.MoveToAsync(refX, refY, -38, ct), default);
        Assert.Null(moved.Value);
        var zeroed = await ProbeGuard.RunAsync(rig.Port, ct => zero.ZeroOnPlateAsync(ct), default);
        Assert.True(zeroed.Value!.Ok, zeroed.Value.Message);
        rig.Sim.PlateClipped = false;

        // 3. For any point, the tool tip at work Z = dz(P) is on the copper.
        double wcoZ = rig.Sim.WorkOffset.Z;
        foreach (var (x, y) in new[] { (-290.0, -240.0), (-250.0, -215.0), (-210.0, -190.0), (-233.3, -201.7) })
        {
            double dz = map.DzAt(x, y, out _);
            double toolTipAtWorkDz = (dz + wcoZ) - rig.Sim.ToolStickoutMm;
            Assert.True(Math.Abs(toolTipAtWorkDz - board.CopperZ(x, y)) < 0.012,
                $"at ({x},{y}) tip {toolTipAtWorkDz:0.0000} vs copper {board.CopperZ(x, y):0.0000}");
        }

        Assert.Empty(rig.Sim.Crashes);
    }

    [Fact]
    public async Task Tool_Change_Position_Is_Reached_From_The_Top()
    {
        using var rig = new SimRig();
        rig.Settings = rig.Settings with { ToolChangePosition = new MachinePoint(-20, -300, -10) };
        await rig.HomeAsync();
        await GoAsync(rig, "G53 G0 X-250 Y-220 Z-50");

        var zero = new ToolZeroRoutine(rig.Routine());
        var result = await ProbeGuard.RunAsync(rig.Port, ct => zero.MoveToToolChangeAsync(ct), default);

        Assert.Null(result.Value);
        var p = rig.Sim.MachinePosition;
        Assert.Equal((-20.0, -300.0, -10.0), (Math.Round(p.X, 3), Math.Round(p.Y, 3), Math.Round(p.Z, 3)));
        int up = rig.Sim.Received.ToList().FindIndex(l => l == "G53 G0 Z-1");
        int over = rig.Sim.Received.ToList().FindIndex(l => l.StartsWith("G53 G0 X-20"));
        Assert.True(up >= 0 && up < over, "sobe antes de andar em XY");
    }
}
