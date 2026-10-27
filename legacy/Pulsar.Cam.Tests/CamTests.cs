using Pulsar.Core.Cam;
using Pulsar.Core.GCode;
using Pulsar.Core.Geometry;
using Pulsar.Core.Import;
using Pulsar.Core.Jobs;
using Xunit;

namespace Pulsar.Core.Tests;

public class CamTests
{
    private static PolygonSet Square(double x, double y, double side) =>
        PolygonSet.FromPolygons(new[]
        {
            new[]
            {
                new PointMm(x, y),
                new PointMm(x + side, y),
                new PointMm(x + side, y + side),
                new PointMm(x, y + side),
            },
        });

    private static string FixtureFolder() =>
        Path.Combine(AppContext.BaseDirectory, "fixtures", "teste-trilhas");

    [Fact]
    public void VBit_GetsWiderWithDepth()
    {
        var tool = ToolLibrary.VBit01;

        double width = tool.WidthAtDepth(0.05);

        // 0.1 mm tip + 2 * 0.05 * tan(15 degrees)
        Assert.Equal(0.1 + 0.1 * Math.Tan(15 * Math.PI / 180), width, 6);
        Assert.Equal(0.1, tool.WidthAtDepth(0), 6);
    }

    [Fact]
    public void Isolation_FollowsTheCopperOutline()
    {
        var paths = IsolationPlanner.Plan(Square(0, 0, 10), ToolLibrary.VBit01, new IsolationOptions
        {
            DepthMm = -0.05,
            Passes = 1,
            ClearanceMm = 0,
        });

        var path = Assert.Single(paths);
        Assert.True(path.IsClosed);
        Assert.Equal(-0.05, path.DepthMm, 6);

        double offset = ToolLibrary.VBit01.WidthAtDepth(0.05) / 2;
        Assert.Equal(4 * (10 + 2 * offset), path.LengthMm, 0.2);
    }

    [Fact]
    public void Isolation_MultiplePassesMoveOutward()
    {
        var paths = IsolationPlanner.Plan(Square(0, 0, 10), ToolLibrary.VBit01, new IsolationOptions
        {
            DepthMm = -0.05,
            Passes = 3,
            StepoverRatio = 0.8,
        });

        Assert.Equal(3, paths.Count);
        Assert.All(paths, p => Assert.True(p.IsClosed));
    }

    [Fact]
    public void Contour_LeavesTabsOnTheLastPass()
    {
        var loop = new[]
        {
            new PointMm(0, 0), new PointMm(10, 0), new PointMm(10, 10), new PointMm(0, 10), new PointMm(0, 0),
        };

        var paths = ContourPlanner.Plan(new[] { loop }, ToolLibrary.EndMill20, new ContourOptions
        {
            DepthMm = 1.8,
            MaxDepthPerPassMm = 1.0,
            ClearanceMm = 0.1,
            UseTabs = true,
            TabCount = 4,
            TabWidthMm = 1.5,
        });

        Assert.Contains(paths, p => Math.Abs(p.DepthMm + 0.9) < 0.001);
        Assert.Contains(paths, p => Math.Abs(p.DepthMm + 1.8) < 0.001);

        // The tabbed last pass is cut as several open pieces.
        var lastPass = paths.Where(p => Math.Abs(p.DepthMm + 1.8) < 0.001).ToList();
        Assert.True(lastPass.Count > 1,
            $"depths=[{string.Join(",", paths.Select(p => p.DepthMm))}] points=[{string.Join(",", paths.Select(p => p.Points.Count))}]");
        Assert.DoesNotContain(paths, p => p.DepthMm < -1.8);
    }

    [Fact]
    public void Stitcher_JoinsTheFourEdgeSegmentsIntoOneLoop()
    {
        var segments = new List<IReadOnlyList<PointMm>>
        {
            new[] { new PointMm(0, 0), new PointMm(10, 0) },
            new[] { new PointMm(10, 0), new PointMm(10, 10) },
            new[] { new PointMm(0, 10), new PointMm(0, 0) },
            new[] { new PointMm(10, 10), new PointMm(0, 10) },
        };

        var loops = PolylineStitcher.Stitch(segments);

        var loop = Assert.Single(loops);
        Assert.Equal(5, loop.Count);
        Assert.True(loop[0].DistanceTo(loop[^1]) < 1e-6);
    }

    [Fact]
    public void CamJob_BuildsTheRealBoardEndToEnd()
    {
        var board = BoardImport.FromFolder(FixtureFolder());

        var job = CamJob.Build(board, new CamSettings());

        Assert.True(job.Diagnostics.Count == 0, string.Join(" | ", job.Diagnostics));
        Assert.Equal(0, job.BoardBounds.MinX, 3);
        Assert.Equal(40.0, job.BoardBounds.Width, 3);
        Assert.Equal(50.0, job.BoardBounds.Height, 3);

        // Isolation + three drill sizes + contour.
        Assert.Equal(5, job.Operations.Count);
        Assert.Equal(new[] { 1, 2, 3, 4, 5 }, job.Operations.Select(o => o.Tool.Number));
        Assert.Equal(ToolpathKind.Isolation, job.Operations[0].Kind);
        Assert.Equal(ToolpathKind.Contour, job.Operations[^1].Kind);

        var validation = job.Validate(new ValidationContext());
        Assert.True(validation.IsValid, string.Join(" | ", validation.Errors.Select(e => e.Message)));

        string gcode = job.ToGCode();
        Assert.Contains("G21", gcode);
        Assert.Contains("G90", gcode);
        Assert.Contains("T1 M6", gcode);
        Assert.Contains("M30", gcode);
        Assert.DoesNotContain("X0,", gcode);
        Assert.DoesNotContain("nan", gcode.ToLowerInvariant());
    }

    [Fact]
    public void GCode_IsDeterministic()
    {
        var board = BoardImport.FromFolder(FixtureFolder());
        var job = CamJob.Build(board, new CamSettings());
        var stamp = new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);

        string first = job.ToGCode(generatedAt: stamp);
        string second = job.ToGCode(generatedAt: stamp);

        Assert.Equal(first, second);
        Assert.Contains("; generated 2026-01-01 00:00", first);
    }

    [Fact]
    public void Validator_RejectsAPointOutsideTheMachine()
    {
        var operation = new Operation
        {
            Name = "Fora",
            Tool = ToolLibrary.VBit01.WithNumber(1),
            Kind = ToolpathKind.Isolation,
        };

        operation.Paths.Add(new Toolpath
        {
            Kind = ToolpathKind.Isolation,
            Points = new[] { new PointMm(0, 0), new PointMm(1000, 0) },
            DepthMm = -0.05,
            SafeZMm = 5,
            FeedMmMin = 100,
            PlungeMmMin = 20,
        });

        var result = GCodeValidator.Validate(new[] { operation }, new ValidationContext());

        Assert.False(result.IsValid);
        Assert.Contains(result.Errors, e => e.Message.Contains("fora da"));
    }

    [Fact]
    public void Validator_RejectsATooDeepCut()
    {
        var operation = new Operation
        {
            Name = "Fundo",
            Tool = ToolLibrary.VBit01.WithNumber(1),
            Kind = ToolpathKind.Isolation,
        };

        operation.Paths.Add(new Toolpath
        {
            Kind = ToolpathKind.Isolation,
            Points = new[] { new PointMm(0, 0), new PointMm(1, 0) },
            DepthMm = -10,
            SafeZMm = 5,
            FeedMmMin = 100,
            PlungeMmMin = 20,
        });

        var result = GCodeValidator.Validate(new[] { operation }, new ValidationContext());

        Assert.False(result.IsValid);
    }
}
