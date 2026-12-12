using System.Globalization;
using Pulsar.Core.GCode;
using Pulsar.Core.Leveling;
using Xunit;

namespace Pulsar.Core.Tests;

public class BilinearTests
{
    // Plane z = 0.1x + 0.2y sampled on a 3 × 3 grid with step 10: bilinear reproduces it exactly.
    private static double[,] Plane()
    {
        var g = new double[3, 3];
        for (int i = 0; i < 3; i++) for (int j = 0; j < 3; j++) g[i, j] = 0.1 * i * 10 + 0.2 * j * 10;
        return g;
    }

    [Theory]
    [InlineData(0, 0, 0)]
    [InlineData(20, 20, 6)]
    [InlineData(5, 0, 0.5)]
    [InlineData(13, 7, 2.7)]
    public void Reproduces_A_Plane_Inside(double x, double y, double expected)
    {
        Assert.Equal(expected, Bilinear.Interpolate(Plane(), 0, 0, 10, 10, x, y, out bool outside), 9);
        Assert.False(outside);
    }

    [Fact]
    public void Centre_Of_A_Cell_Is_The_Mean_Of_Its_Corners()
    {
        var g = new double[2, 2] { { 0, 1 }, { 2, 5 } };
        Assert.Equal(2.0, Bilinear.Interpolate(g, 0, 0, 1, 1, 0.5, 0.5, out _), 9);
    }

    [Fact]
    public void Outside_Clamps_To_The_Edge_And_Says_So()
    {
        double v = Bilinear.Interpolate(Plane(), 0, 0, 10, 10, -5, 30, out bool outside);
        Assert.True(outside);
        Assert.Equal(Bilinear.Interpolate(Plane(), 0, 0, 10, 10, 0, 20, out _), v, 9);
    }
}

public class SegmentSubdividerTests
{
    [Fact]
    public void Splits_A_Long_Cut_Into_Pieces_Of_At_Most_N_Mm()
    {
        var lines = SegmentSubdivider.Apply(new[] { "G0 X0 Y0 Z1", "G1 Z-0.1 F60", "G1 X10 Y0 F200" }, 1.0);
        Assert.Equal(2 + 10, lines.Count);
        Assert.Equal("G1 X1 Y0 Z-0.1 F200", lines[2]);
        Assert.Equal("G1 X10 Y0 Z-0.1", lines[^1]);
    }

    [Fact]
    public void Rapids_And_Short_Cuts_Are_Kept()
    {
        var input = new[] { "G0 X0 Y0 Z1", "G0 X50 Y0", "G1 Z-0.1", "G1 X50.5 Y0" };
        Assert.Equal(input, SegmentSubdivider.Apply(input, 1.0));
    }

    [Fact]
    public void Pieces_Never_Exceed_The_Limit()
    {
        var lines = SegmentSubdivider.Apply(new[] { "G0 X0 Y0 Z0", "G1 X3.3 Y4.4 Z-0.2 F100" }, 0.7);
        double px = 0, py = 0, pz = 0;
        foreach (var l in lines.Skip(1))
        {
            var p = Parse(l);
            Assert.True(Math.Sqrt((p.X - px) * (p.X - px) + (p.Y - py) * (p.Y - py)) <= 0.7 + 1e-3);
            (px, py, pz) = p;
        }

        Assert.Equal((3.3, 4.4, -0.2), (px, py, pz));
    }

    internal static (double X, double Y, double Z) Parse(string line)
    {
        double Get(char c) => double.Parse(
            line.Split(' ').First(t => t[0] == c)[1..], CultureInfo.InvariantCulture);
        return (Get('X'), Get('Y'), Get('Z'));
    }
}

public class ArcLinearizerTests
{
    [Fact]
    public void Quarter_Circle_With_IJ_Stays_On_The_Circle()
    {
        // CCW quarter from (10,0) to (0,10) about the origin, radius 10.
        var lines = ArcLinearizer.Apply(new[] { "G0 X10 Y0 Z-0.1", "G3 X0 Y10 I-10 J0 F100" }, 1.0, 0.005);
        var chords = lines.Skip(1).Select(SegmentSubdividerTests.Parse).ToList();
        Assert.True(chords.Count >= 16); // 15.7 mm of arc in ≤ 1 mm chords
        foreach (var p in chords) Assert.Equal(10, Math.Sqrt(p.X * p.X + p.Y * p.Y), 3);
        Assert.Equal((0.0, 10.0), (chords[^1].X, chords[^1].Y));
        Assert.Contains("F100", lines[1]);
    }

    [Fact]
    public void Clockwise_Goes_The_Other_Way()
    {
        var lines = ArcLinearizer.Apply(new[] { "G0 X10 Y0 Z0", "G2 X0 Y10 I-10 J0" }, 1.0);
        var first = SegmentSubdividerTests.Parse(lines[1]);
        Assert.True(first.Y < 0, "CW from (10,0) to (0,10) goes through negative Y (270° sweep)");
    }

    [Fact]
    public void R_Word_Picks_The_Short_Arc()
    {
        var lines = ArcLinearizer.Apply(new[] { "G0 X0 Y0 Z0", "G2 X1 Y1 R1" }, 0.2);
        foreach (var p in lines.Skip(1).Select(SegmentSubdividerTests.Parse))
            Assert.Equal(1, Math.Sqrt((p.X - 1) * (p.X - 1) + p.Y * p.Y), 3); // centre (1,0)
    }

    [Fact]
    public void Full_Circle_When_Start_Equals_End()
    {
        var lines = ArcLinearizer.Apply(new[] { "G0 X5 Y0 Z0", "G2 X5 Y0 I-5 J0" }, 1.0);
        Assert.True(lines.Count - 1 >= 31); // 2π·5 ≈ 31.4 mm
    }

    [Fact]
    public void Helix_Moves_Z_Linearly()
    {
        var lines = ArcLinearizer.Apply(new[] { "G0 X10 Y0 Z0", "G3 X-10 Y0 Z-1 I-10 J0" }, 1.0);
        Assert.Equal(-1, SegmentSubdividerTests.Parse(lines[^1]).Z, 9);
        var mid = SegmentSubdividerTests.Parse(lines[lines.Count / 2]);
        Assert.InRange(mid.Z, -0.7, -0.3);
    }

    [Fact]
    public void Straight_Lines_Pass_Through()
    {
        var input = new[] { "G21", "G0 X0 Y0 Z5", "G1 X1 Y1 Z-0.1 F100" };
        Assert.Equal(input, ArcLinearizer.Apply(input));
    }
}

public class HeightMapTests
{
    private static HeightMap Filled(Func<double, double, double> z, double refX = 0, double refY = 0)
    {
        var map = HeightMap.Create(0, 0, 20, 10, 5, refX, refY);
        map.RecordReference(z(refX, refY));
        foreach (var (i, j) in map.ZigZagOrder())
        {
            var (x, y) = map.NodePosition(i, j);
            map.Record(i, j, z(x, y));
        }

        return map;
    }

    [Fact]
    public void Grid_Covers_The_Area_With_Equal_Steps()
    {
        var map = HeightMap.Create(0, 0, 20, 10, 5, 0, 0);
        Assert.Equal(5, map.Columns);
        Assert.Equal(3, map.Rows);
        Assert.Equal(5, map.Step, 9);
    }

    [Fact]
    public void ZigZag_Alternates_Direction_By_Row()
    {
        var map = HeightMap.Create(0, 0, 10, 5, 5, 0, 0);
        var order = map.ZigZagOrder().ToList();
        Assert.Equal(new[] { (0, 0), (1, 0), (2, 0), (2, 1), (1, 1), (0, 1) }, order);
    }

    [Fact]
    public void Dz_Is_Relative_To_The_Reference()
    {
        var map = Filled((x, y) => -50 + 0.01 * x, refX: 10, refY: 5);
        Assert.Equal(0, map.DzAt(10, 5, out _), 9);
        Assert.Equal(0.1, map.DzAt(20, 0, out _), 9);
        Assert.Equal(0.2, map.MaxDeviation, 9);
    }

    [Fact]
    public void Reference_Must_Be_Inside_The_Area()
    {
        Assert.Throws<ArgumentException>(() => HeightMap.Create(0, 0, 20, 10, 5, 30, 0));
    }

    [Fact]
    public void Work_Field_Shifts_By_The_G54_Offset()
    {
        var map = Filled((x, y) => -50 + 0.01 * x);
        // G54 at machine (-300, -200): work X5 is machine X-295 — outside this tiny map;
        // use an offset that maps work (5, 5) to machine (5, 5).
        var field = map.InWorkCoordinates(0, 0);
        Assert.Equal(0.05, field.CorrectionAt(5, 5, out _), 9);
        var shifted = map.InWorkCoordinates(-100, -50);
        Assert.Equal(0.05, shifted.CorrectionAt(105, 55, out bool outside), 9);
        Assert.False(outside);
    }

    [Fact]
    public void Save_And_Load_Round_Trip()
    {
        var map = Filled((x, y) => -50 + 0.003 * x * y, 5, 5);
        map.RecordReferenceAfter(-49.99);
        string path = Path.Combine(Path.GetTempPath(), $"pulsar-{Guid.NewGuid():N}.pmap");
        try
        {
            map.Save(path);
            var back = HeightMap.Load(path);
            Assert.True(back.IsComplete);
            Assert.Equal(map.MaxDeviation, back.MaxDeviation, 9);
            Assert.Equal(map.ReferenceDrift!.Value, back.ReferenceDrift!.Value, 9);
            Assert.Equal((map.ReferenceX, map.ReferenceY), (back.ReferenceX, back.ReferenceY));
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void Xyz_Export_Has_One_Node_Per_Line_With_Dz()
    {
        var map = Filled((x, y) => -50 + 0.01 * x);
        var lines = map.ToXyzText().Split('\n', StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal(map.TotalPoints, lines.Length);
        Assert.Equal("0.0000 0.0000 0.0000", lines[0]);
        Assert.Contains("20.0000 0.0000 0.2000", lines);
    }

    [Fact]
    public void Probe_Grid_Copy_Has_The_Same_Nodes()
    {
        var map = Filled((x, y) => -50 + 0.01 * x);
        var grid = map.ToProbeGrid(0, 0);
        Assert.Equal(map.Columns, grid.SizeX);
        Assert.Equal(map.Rows, grid.SizeY);
        Assert.True(grid.HasCompleteData);
        Assert.Equal(0.15, grid.InterpolateZ(15, 3), 9);
    }

    [Fact]
    public void Load_Refuses_Garbage()
    {
        string path = Path.Combine(Path.GetTempPath(), $"pulsar-{Guid.NewGuid():N}.pmap");
        File.WriteAllText(path, "{ \"Version\": 1 }");
        try
        {
            Assert.Throws<InvalidDataException>(() => HeightMap.Load(path));
        }
        finally
        {
            File.Delete(path);
        }
    }
}

public class LevelingPipelineTests
{
    private sealed class Slope : IHeightField
    {
        public double CorrectionAt(double x, double y, out bool outside)
        {
            outside = x < 0 || x > 10 || y < 0 || y > 10;
            return 0.01 * Math.Clamp(x, 0, 10);
        }
    }

    [Fact]
    public void Long_Cut_Follows_The_Field_Every_Millimetre()
    {
        var result = LevelingPipeline.Apply(
            new[] { "G0 X0 Y0 Z1", "G1 Z-0.1 F60", "G1 X10 Y0 F200", "G0 Z5" }, new Slope());

        var cuts = result.Lines.Where(l => l.StartsWith("G1 X")).Select(SegmentSubdividerTests.Parse).ToList();
        Assert.Equal(10, cuts.Count);
        foreach (var p in cuts) Assert.Equal(-0.1 + 0.01 * p.X, p.Z, 6);
        Assert.Contains("G0 Z5", result.Lines);
        Assert.Equal(0, result.OutsideGrid);
    }

    [Fact]
    public void Arcs_Are_Linearised_Then_Levelled()
    {
        var result = LevelingPipeline.Apply(new[] { "G0 X10 Y5 Z1", "G1 Z-0.1", "G3 X0 Y5 I-5 J0 F100" }, new Slope());
        Assert.DoesNotContain(result.Lines, l => l.StartsWith("G3"));
        var last = SegmentSubdividerTests.Parse(result.Lines[^1]);
        Assert.Equal(-0.1, last.Z, 6);
    }

    [Fact]
    public void Points_Off_The_Grid_Are_Counted_And_Reported()
    {
        var result = LevelingPipeline.Apply(new[] { "G0 X0 Y0 Z1", "G1 Z-0.1", "G1 X15 Y0" }, new Slope());
        Assert.True(result.OutsideGrid > 0);
        Assert.Contains("fora da grade", LevelingPipeline.Describe(result));
    }

    [Fact]
    public void Rapids_Above_The_Surface_Are_Untouched()
    {
        var result = LevelingPipeline.Apply(new[] { "G0 X0 Y0 Z5", "G0 X10 Y0 Z5" }, new Slope());
        Assert.Equal(new[] { "G0 X0 Y0 Z5", "G0 X10 Y0 Z5" }, result.Lines);
    }
}
