using Pulsar.Core.Leveling;
using Pulsar.Core.Probing;
using Pulsar.Sim;

namespace Pulsar.Sim.Tests;

/// <summary>Map measured with the tool itself (clip on the tool, copper on the probe input), ADR 0005.</summary>
public class ToolMapSimTests
{
    private static async Task GoAsync(SimRig rig, string line)
    {
        await rig.Port.SendAsync(line, default);
        await rig.Port.SyncAsync(default);
    }

    private static void ToolOnCopper(SimRig rig, double stickout)
    {
        rig.Sim.SideProbeMounted = false;
        rig.Sim.ToolInstalled = true;
        rig.Sim.ToolStickoutMm = stickout;
        rig.Sim.CopperClipped = true;
        rig.Sim.PlateClipped = false;
    }

    private static ProbeRoutine ToolRoutine(SimRig rig) => new(rig.Port, rig.Settings.For(MapProbe.Tool), rig.Envelope);

    [Fact]
    public void Tool_Settings_Have_No_Offset_And_Slow_Feeds()
    {
        var side = new ProbeSettings { OffsetX = 35, OffsetY = -4, FastFeed = 200, SlowFeed = 30 };
        var tool = side.For(MapProbe.Tool);

        Assert.Equal((0.0, 0.0), (tool.OffsetX, tool.OffsetY));
        Assert.Equal(side.ToolFastFeed, tool.FastFeed);
        Assert.Equal(side.ToolSlowFeed, tool.SlowFeed);
        Assert.True(tool.GridOvershootMm <= 1.0);
        Assert.Same(side, side.For(MapProbe.SideProbe));
        Assert.Empty(tool.Validate());
    }

    [Fact]
    public void The_Tool_Is_The_Default_Map_Probe_Even_For_Old_Settings_Files()
    {
        Assert.Equal(MapProbe.Tool, new ProbeSettings().DefaultMapProbe);

        // settings.json gravado antes do ADR 0005 não tem o campo.
        var old = System.Text.Json.JsonSerializer.Deserialize<ProbeSettings>("{\"OffsetX\":35,\"FastFeed\":200}")!;
        Assert.Equal(MapProbe.Tool, old.DefaultMapProbe);

        var saved = new ProbeSettings { DefaultMapProbe = MapProbe.SideProbe };
        var back = System.Text.Json.JsonSerializer.Deserialize<ProbeSettings>(System.Text.Json.JsonSerializer.Serialize(saved))!;
        Assert.Equal(MapProbe.SideProbe, back.DefaultMapProbe);
    }

    [Theory]
    [InlineData(150, 10)]   // rápida acima do teto: a inércia leva a ponta para dentro do cobre
    [InlineData(60, 40)]    // lenta acima do teto: o toque gravado não para "seco"
    [InlineData(20, 30)]    // lenta maior que a rápida
    public void Fast_Tool_Feeds_Are_Refused(double fast, double slow)
    {
        var settings = new ProbeSettings { ToolFastFeed = fast, ToolSlowFeed = slow };
        Assert.Contains(settings.Validate(), e => e.Contains("com a fresa", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Tool_Map_Zeroes_Z_And_Z0_Plus_Dz_Lands_On_The_Copper()
    {
        var board = new SimWorkpiece { TiltX = 0.004, TiltY = -0.002, BowMm = 0.1 };
        using var rig = new SimRig(board);
        await rig.HomeAsync();
        ToolOnCopper(rig, stickout: 18.7);

        // Operator leaves the tool tip ~2 mm above the copper at the reference.
        double refX = -280, refY = -235;
        await GoAsync(rig, $"G53 G0 X{refX} Y{refY}");
        await GoAsync(rig, "G53 G0 Z-39.3");

        var map = HeightMap.Create(-290, -240, -210, -190, 20, refX, refY);
        map.Probe = MapProbe.Tool;
        var routine = ToolRoutine(rig);
        var mapped = await ProbeGuard.RunAsync(rig.Port, ct => new HeightMapRoutine(routine).RunAsync(map, null, null, ct), default);
        Assert.True(mapped.Ok, mapped.Error);
        Assert.True(mapped.Value!.Complete, mapped.Value.Message);

        // No offset: every descent was over the node itself, at the slow tool feeds.
        Assert.DoesNotContain(rig.Sim.Received, l => l.Contains("G38") && !l.Contains("F60") && !l.Contains("F10"));

        var zero = new ToolZeroRoutine(routine);
        var zeroed = await ProbeGuard.RunAsync(rig.Port, ct => zero.ZeroFromToolMapAsync(map, ct), default);
        Assert.True(zeroed.Value!.Ok, zeroed.Value.Message);
        rig.Sim.CopperClipped = false;

        AssertZ0PlusDzOnCopper(rig, board, map);
        Assert.Empty(rig.Sim.Crashes);
        Assert.True(rig.Sim.MaxToolPressMm < 0.01, $"a fresa entrou {rig.Sim.MaxToolPressMm:0.0000} mm no cobre");
    }

    [Fact]
    public async Task After_A_Tool_Change_A_Copper_Zero_At_The_Reference_Keeps_The_Map_Valid()
    {
        var board = new SimWorkpiece { TiltX = 0.003, TiltY = 0.002, BowMm = 0.08 };
        using var rig = new SimRig(board);
        await rig.HomeAsync();
        ToolOnCopper(rig, stickout: 20);

        double refX = -270, refY = -230;
        await GoAsync(rig, $"G53 G0 X{refX} Y{refY}");
        await GoAsync(rig, "G53 G0 Z-38");
        var map = HeightMap.Create(-290, -240, -220, -195, 15, refX, refY);
        map.Probe = MapProbe.Tool;
        var routine = ToolRoutine(rig);
        var mapped = await ProbeGuard.RunAsync(rig.Port, ct => new HeightMapRoutine(routine).RunAsync(map, null, null, ct), default);
        Assert.True(mapped.Value!.Complete, mapped.Value.Message);

        // New tool, 3.4 mm longer: the map stays, only Z is zeroed again on the copper at the reference.
        rig.Sim.ToolStickoutMm = 23.4;
        var zero = new ToolZeroRoutine(routine);
        var moved = await ProbeGuard.RunAsync(rig.Port, ct => zero.MoveToAsync(refX, refY, -33, ct), default);
        Assert.Null(moved.Value);
        var zeroed = await ProbeGuard.RunAsync(rig.Port, ct => zero.ZeroOnCopperAsync(ct), default);
        Assert.True(zeroed.Value!.Ok, zeroed.Value.Message);
        rig.Sim.CopperClipped = false;

        AssertZ0PlusDzOnCopper(rig, board, map);
        Assert.Empty(rig.Sim.Crashes);
    }

    [Fact]
    public async Task Zero_From_A_Side_Probe_Map_Is_Refused()
    {
        using var rig = new SimRig();
        await rig.HomeAsync();
        var map = HeightMap.Create(-290, -240, -250, -220, 20, -290, -240);
        map.RecordReference(-57);

        var zero = new ToolZeroRoutine(ToolRoutine(rig));
        var result = await ProbeGuard.RunAsync(rig.Port, ct => zero.ZeroFromToolMapAsync(map, ct), default);

        Assert.False(result.Value!.Ok);
        Assert.Contains("bolacha", result.Value.Message);
        Assert.DoesNotContain(rig.Sim.Received, l => l.StartsWith("G10"));
    }

    [Fact]
    public async Task A_Grid_Point_Off_The_Board_Misses_Without_Driving_The_Tool_Into_The_Bed()
    {
        using var rig = new SimRig(new SimWorkpiece { BoardAngleDeg = 0 });
        await rig.HomeAsync();
        ToolOnCopper(rig, stickout: 20);
        await GoAsync(rig, "G53 G0 X-295 Y-245");
        await GoAsync(rig, "G53 G0 Z-38");

        // The grid's right column (X −195) is 5 mm past the board's edge (X −200).
        var map = HeightMap.Create(-295, -245, -195, -225, 25, -295, -245);
        map.Probe = MapProbe.Tool;
        var result = await ProbeGuard.RunAsync(rig.Port,
            ct => new HeightMapRoutine(ToolRoutine(rig)).RunAsync(map, null, null, ct), default);

        Assert.True(result.Ok, result.Error);
        Assert.False(result.Value!.Complete);
        Assert.Contains("sem contato", result.Value.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Empty(rig.Sim.Crashes);
    }

    [Fact]
    public void Probe_Kind_Survives_Save_And_Load()
    {
        var map = HeightMap.Create(0, 0, 10, 10, 5, 0, 0);
        map.Probe = MapProbe.Tool;
        string path = Path.Combine(Path.GetTempPath(), $"pulsar-toolmap-{Guid.NewGuid():N}.pmap");
        try
        {
            map.Save(path);
            Assert.Equal(MapProbe.Tool, HeightMap.Load(path).Probe);
        }
        finally
        {
            File.Delete(path);
        }
    }

    private static void AssertZ0PlusDzOnCopper(SimRig rig, SimWorkpiece board, HeightMap map)
    {
        double wcoZ = rig.Sim.WorkOffset.Z;
        foreach (var (i, j) in map.ZigZagOrder(unmeasuredOnly: false))
        {
            var (x, y) = map.NodePosition(i, j);
            double dz = map.DzAt(x, y, out _);
            double tip = (dz + wcoZ) - rig.Sim.ToolStickoutMm;
            Assert.True(Math.Abs(tip - board.CopperZ(x, y)) < 0.012,
                $"em ({x},{y}) ponta {tip:0.0000} vs cobre {board.CopperZ(x, y):0.0000}");
        }
    }
}
