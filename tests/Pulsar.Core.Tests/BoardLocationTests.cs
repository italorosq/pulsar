using Pulsar.Core.GCode;
using Pulsar.Core.Probing;
using Xunit;

namespace Pulsar.Core.Tests;

public class BoardLocatorTests
{
    /// <summary>A board of known geometry: copper at -60 (slightly tilted), the bed 1.6 mm lower.</summary>
    private static BoardLocator.Prober Simulated(BoardRect truth, double shallowSearch = 3.5) =>
        (x, y, referenceZ, ct) =>
        {
            double copper = -60 + 0.002 * (x + 300);
            double bed = -61.6;
            double surface = truth.Contains(x, y) ? copper : bed;
            if (double.IsNaN(referenceZ)) return Task.FromResult(new SurfaceSample(true, surface));
            double travel = referenceZ + 2;
            bool touched = surface >= travel - shallowSearch;
            return Task.FromResult(new SurfaceSample(touched, touched ? surface : travel - shallowSearch));
        };

    [Theory]
    [InlineData(0.0)]
    [InlineData(3.0)]
    [InlineData(-5.0)]
    public async Task Finds_A_Rotated_Board_Within_A_Tenth_Of_A_Millimetre(double angle)
    {
        var truth = new BoardRect(-300, -250, 100, 70, angle);
        var settings = new ProbeSettings();
        var locator = new BoardLocator(Simulated(truth), settings);
        var (cx, cy) = truth.FromBoard(40, 30);

        var (board, message) = await locator.LocateAsync(cx, cy, default);

        Assert.NotNull(board);
        Assert.Equal(truth.AngleDeg, board!.AngleDeg, 1);
        Assert.InRange(board.Width, 99.8, 100.2);
        Assert.InRange(board.Height, 69.8, 70.2);
        foreach (var ((tx, ty), (bx, by)) in truth.Corners().Zip(board.Corners()))
        {
            Assert.True(Math.Abs(tx - bx) < 0.25 && Math.Abs(ty - by) < 0.25,
                $"corner ({bx:0.00},{by:0.00}) vs ({tx:0.00},{ty:0.00}) — {message}");
        }
    }

    [Fact]
    public async Task A_Start_Off_The_Board_Is_Reported()
    {
        var truth = new BoardRect(-300, -250, 100, 70, 0);
        BoardLocator.Prober nothing = (x, y, z, ct) => Task.FromResult(new SurfaceSample(false, 0));
        var (board, message) = await new BoardLocator(nothing, new ProbeSettings()).LocateAsync(-250, -215, default);
        Assert.Null(board);
        Assert.Contains("Posicione", message);
    }

    [Fact]
    public async Task A_Board_Larger_Than_The_Reach_Fails_Cleanly()
    {
        var truth = new BoardRect(-400, -400, 300, 300, 0);
        var settings = new ProbeSettings { EdgeSearchMaxMm = 20 };
        var (board, message) = await new BoardLocator(Simulated(truth), settings).LocateAsync(-250, -250, default);
        Assert.Null(board);
        Assert.Contains("borda", message);
    }

    [Fact]
    public void Fit_Of_Exact_Points_Recovers_The_Rectangle()
    {
        var truth = new BoardRect(10, 20, 50, 30, 2);
        var board = BoardLocator.Fit(
            truth.FromBoard(0, 5), truth.FromBoard(0, 25),
            truth.FromBoard(50, 5), truth.FromBoard(50, 25),
            truth.FromBoard(10, 0), truth.FromBoard(40, 0),
            truth.FromBoard(10, 30), truth.FromBoard(40, 30));
        Assert.Equal(10, board.OriginX, 6);
        Assert.Equal(20, board.OriginY, 6);
        Assert.Equal(50, board.Width, 6);
        Assert.Equal(30, board.Height, 6);
        Assert.Equal(2, board.AngleDeg, 6);
    }
}

public class PlacementTransformTests
{
    [Fact]
    public void Rotation_About_The_Program_Corner()
    {
        var lines = PlacementTransform.Rotate(new[] { "G0 X10 Y5 Z1", "G1 X20 Y5 Z-0.1 F100" }, 90, 10, 5);
        Assert.Equal("G0 X0 Y0 Z1", lines[0]);
        Assert.Equal("G1 X0 Y10 Z-0.1 F100", lines[1]);
    }

    [Fact]
    public void A_Line_Naming_Only_X_Gets_Both_Axes()
    {
        var lines = PlacementTransform.Rotate(new[] { "G0 X0 Y0", "G1 X10" }, 90, 0, 0);
        Assert.Equal("G1 X0 Y10", lines[1]);
    }

    [Fact]
    public void Non_Motion_Lines_Pass_Through()
    {
        var input = new[] { "G21", "G90", "M6 T2", "(comentário X5)" };
        Assert.Equal(input, PlacementTransform.Rotate(input, 30, 0, 0));
    }

    [Fact]
    public void Place_Puts_The_Zero_At_The_Corner_Plus_Margin_Along_The_Board()
    {
        var board = new BoardRect(-300, -250, 100, 70, 90);
        var placement = PlacementTransform.Place(new[] { "G0 X5 Y5 Z1", "G1 X15 Y5 Z-0.1" }, board, 3, 5, 5, 15, 25);
        Assert.True(placement.Ok, placement.Problem);
        Assert.Equal(-303, placement.G54X, 6); // margin along the rotated board: (-v, +u)
        Assert.Equal(-247, placement.G54Y, 6);
        Assert.Equal("G1 X0 Y10 Z-0.1", placement.Lines[1]);
    }

    [Fact]
    public void A_Drawing_That_Does_Not_Fit_Is_Refused()
    {
        var board = new BoardRect(0, 0, 30, 20, 0);
        var placement = PlacementTransform.Place(new[] { "G0 X0 Y0" }, board, 2, 0, 0, 30, 10);
        Assert.False(placement.Ok);
        Assert.Contains("não cabe", placement.Problem);
    }

    [Fact]
    public void Arcs_Are_Linearised_Before_Rotating()
    {
        var board = new BoardRect(0, 0, 100, 100, 10);
        var placement = PlacementTransform.Place(new[] { "G0 X10 Y0 Z0", "G3 X0 Y10 I-10 J0" }, board, 1, 0, 0, 10, 10);
        Assert.True(placement.Ok, placement.Problem);
        Assert.DoesNotContain(placement.Lines, l => l.StartsWith("G3"));
    }
}
