using Pulsar.Core.Leveling;
using Pulsar.Core.Safety;
using Xunit;

namespace Pulsar.Core.Tests;

public class OfflineLevelingTests
{
    /// <summary>10×10 mm map at machine (100, 200), rising 0.1 mm per 10 mm in X.</summary>
    private static HeightMap Map()
    {
        var map = HeightMap.Create(100, 200, 110, 210, 10, 100, 200);
        foreach (var (i, j) in map.ZigZagOrder())
            map.Record(i, j, -20 + 0.1 * i);
        map.RecordReference(-20);
        return map;
    }

    private static readonly string[] Job =
    {
        "G21", "G90", "G0 Z2", "G0 X0 Y0", "G1 Z-0.05 F60", "G1 X10 Y0 F200", "G0 Z2", "M2",
    };

    [Fact]
    public void Corner_zero_corrects_cuts_by_the_board_slope()
    {
        var field = OfflineLeveling.FieldFrom(Map(), MapZero.LowerLeftCorner);

        Assert.Equal(0.0, field.CorrectionAt(0, 0, out _), 6);
        Assert.Equal(0.1, field.CorrectionAt(10, 0, out _), 6);

        var result = OfflineLeveling.Apply(Job, field);

        Assert.Contains(result.Lines, l => l.Contains("X10") && l.Contains("Z0.05"));
        Assert.Equal(0, result.OutsideGrid);
        Assert.StartsWith("(Pulsar", result.Lines[0]);
    }

    [Fact]
    public void Reference_at_moves_the_map_under_the_gcode()
    {
        var field = OfflineLeveling.FieldFrom(Map(), MapZero.ReferenceAt, 5, 0);

        Assert.Equal(0.0, field.CorrectionAt(5, 0, out _), 6);
        Assert.Equal(0.05, field.CorrectionAt(10, 0, out _), 6);
    }

    [Fact]
    public void Saved_work_zero_survives_the_file_and_is_required_when_asked()
    {
        var map = Map();
        Assert.Throws<InvalidOperationException>(() => OfflineLeveling.FieldFrom(map, MapZero.SavedInMap));

        map.WorkOffsetX = 100;
        map.WorkOffsetY = 200;
        string path = Path.GetTempFileName();
        try
        {
            map.Save(path);
            var field = OfflineLeveling.FieldFrom(HeightMap.Load(path), MapZero.SavedInMap);
            Assert.Equal(0.1, field.CorrectionAt(10, 0, out _), 6);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void Points_off_the_map_are_counted()
    {
        var field = OfflineLeveling.FieldFrom(Map(), MapZero.ReferenceAt, 5, 0);

        Assert.True(OfflineLeveling.Apply(Job, field).OutsideGrid > 0);
    }

    [Fact]
    public void Incremental_file_is_refused()
    {
        var field = OfflineLeveling.FieldFrom(Map(), MapZero.LowerLeftCorner);

        Assert.Throws<InvalidOperationException>(() => OfflineLeveling.Apply(new[] { "G91", "G1 Z-1 F10" }, field));
    }

    [Theory]
    [InlineData("G10 L20 P1 X0", true)]
    [InlineData("g92 z0", true)]
    [InlineData("G55", true)]
    [InlineData("$RST=#", true)]
    [InlineData("G0 X10", false)]
    [InlineData("G1 X5 F100", false)]
    [InlineData("$$", false)]
    public void Manual_commands_that_move_the_zero_are_recognised(string line, bool changes) =>
        Assert.Equal(changes, ManualCommand.ChangesZero(line));

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public void A_missing_map_blocks_or_asks_depending_on_the_path(bool required, bool canRun)
    {
        var facts = new MachineFacts(true, true, true, true, true, true, false, false, MapRequired: required);
        var limits = new MachineLimits(450, 450, 80, 5, 5, 3);
        var job = new JobExtents(true, 0, 0, -0.05, 10, 10, 2, Array.Empty<string>(), Job);

        var result = JobPreflight.Check(facts, limits, job);

        Assert.Equal(canRun, result.CanRun);
        Assert.Equal(canRun, result.NeedsConfirmation);
    }
}
