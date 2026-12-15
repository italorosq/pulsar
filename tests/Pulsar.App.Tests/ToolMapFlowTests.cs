using System.Globalization;
using System.Text.RegularExpressions;
using Pulsar.Grbl.Tests;
using Pulsar.App.Services;
using Pulsar.Core.GCode;
using Pulsar.Core.Leveling;
using Pulsar.Core.Probing;
using Pulsar.Core.Safety;
using Xunit;

namespace Pulsar.App.Tests;

/// <summary>
/// ADR 0005, ponta a ponta no "Simular CNC": mapa com a própria fresa → zero de Z pelo toque da
/// referência → mapa aplicado ao G-code → o corte corrigido cai na profundidade certa no cobre.
/// </summary>
public class ToolMapFlowTests : IDisposable
{
    private readonly MachineService _service = new();

    public void Dispose() => _service.Dispose();

    [Fact]
    public void Tool_Routine_Has_No_Offset_And_Uses_The_Tool_Feeds()
    {
        _service.ProbeSettings = new ProbeSettings { OffsetX = 35, FastFeed = 200, SlowFeed = 30 };
        _service.SimulatorTimeScale = 50;
        Assert.True(_service.ConnectSimulator());

        var tool = _service.CreateProbeRoutine(MapProbe.Tool)!;
        var side = _service.CreateProbeRoutine()!;

        Assert.Equal(0, tool.Settings.OffsetX);
        Assert.Equal(_service.ProbeSettings.ToolFastFeed, tool.Settings.FastFeed);
        Assert.Equal(35, side.Settings.OffsetX);
    }

    [Fact]
    public async Task Map_With_The_Tool_Zeroes_Z_And_The_Corrected_Cut_Lands_On_The_Copper()
    {
        _service.ProbeSettings = new ProbeSettings { MaxSearchMm = 6, ClearanceMm = 1.5 };
        _service.SimulatorTimeScale = 50;
        Assert.True(_service.ConnectSimulator());
        var sim = _service.Simulator!;
        _service.Envelope = MachineEnvelope.FromTravel(sim.TravelX, sim.TravelY, sim.TravelZ);
        TestSupport.WaitUntil(() => _service.Machine!.StatusReportCount > 2, "the simulator to answer");
        Assert.True((await _service.HomeAsync()).Success);

        Assert.Null(await _service.SetWorkXYMachineAsync(-290, -240));
        sim.SideProbeMounted = false;
        sim.ToolInstalled = true;
        sim.ToolStickoutMm = 20;
        sim.CopperClipped = true;

        var routine = _service.CreateProbeRoutine(MapProbe.Tool)!;
        var tool = new ToolZeroRoutine(routine);
        double refX = -285, refY = -235;
        var moved = await ProbeGuard.RunAsync(routine.Machine, ct => tool.MoveToAsync(refX, refY, -38, ct), default);
        Assert.Null(moved.Value);

        var map = HeightMap.Create(-290, -240, -230, -200, 15, refX, refY);
        map.Probe = MapProbe.Tool;
        var mapped = await ProbeGuard.RunAsync(routine.Machine,
            ct => new HeightMapRoutine(routine).RunAsync(map, null, null, ct), default);
        Assert.True(mapped.Ok, mapped.Error);
        Assert.True(mapped.Value!.Complete, mapped.Value.Message);

        var zero = await ProbeGuard.RunAsync(routine.Machine, ct => tool.ZeroFromToolMapAsync(map, ct), default);
        Assert.True(zero.Value!.Ok, zero.Value.Message);
        Assert.Null(await _service.AcceptRoutineZeroZAsync());
        Assert.True(_service.ZeroZSet);
        sim.CopperClipped = false;

        // Aplicar: o mesmo caminho do botão "Aplicar o mapa ao G-code".
        var g54 = _service.Machine!.WorkOffset;
        var field = map.InWorkCoordinates(g54.X, g54.Y);
        var program = new[] { "G21", "G90", "G0 Z1", "G0 X0 Y0", "G1 Z-0.05 F100", "G1 X50 Y30 F200" };
        var result = LevelingPipeline.Apply(program, field, new LevelingOptions(1.0));
        Assert.True(result.CorrectedPoints > 0);

        string last = result.Lines.Last(l => l.Contains("X50", StringComparison.Ordinal));
        double z = double.Parse(Regex.Match(last, @"Z(-?[0-9.]+)").Groups[1].Value, CultureInfo.InvariantCulture);
        double copper = sim.Workpiece.CopperZ(-240, -210);
        double tip = z + sim.WorkOffset.Z - sim.ToolStickoutMm;
        Assert.True(Math.Abs(tip - (copper - 0.05)) < 0.015, $"ponta {tip:0.0000} vs cobre−0,05 {copper - 0.05:0.0000}");
        Assert.Empty(sim.Crashes);
    }
}
