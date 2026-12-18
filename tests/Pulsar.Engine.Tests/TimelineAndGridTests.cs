using Pulsar.Engine;
using Pulsar.Engine.GCode;

namespace Pulsar.Engine.Tests;

public class TimelineAndGridTests
{
    private static readonly string[] Square =
    {
        "G90 G21",            // 0
        "G0 X0 Y0 Z0",        // 1 (início desconhecido: fora da linha do tempo)
        "G1 X60 F600",        // 2: 6 s
        "G1 Y60",             // 3: 6 s
        "G0 X0",              // 4: 60 mm a 3000 mm/min = 1,2 s
        "G4 P2",              // 5: 2 s
    };

    [Fact]
    public void Total_Adds_Feed_Rapid_And_Dwell()
    {
        var timeline = JobTimeline.Of(Square);
        Assert.Equal(6 + 6 + 1.2 + 2, timeline.Total.TotalSeconds, 3);
    }

    [Fact]
    public void Machine_Rates_Change_The_Rapid_Time()
    {
        var timeline = JobTimeline.Of(Square, new Point3(6000, 6000, 1000));
        Assert.Equal(6 + 6 + 0.6 + 2, timeline.Total.TotalSeconds, 3);
    }

    [Fact]
    public void Locate_Follows_The_Tool_Along_The_Path_And_Never_Goes_Back()
    {
        var timeline = JobTimeline.Of(Square);
        var at = timeline.Locate(new Point3(30, 0, 0), new JobPosition(0, 0), linesSent: 6);
        Assert.Equal(2, at.Line);
        Assert.Equal(0.5, at.Fraction, 3);

        var later = timeline.Locate(new Point3(60, 30, 0), at, 6);
        Assert.Equal(3, later.Line);
        Assert.True(timeline.FractionDone(later) > timeline.FractionDone(at));

        // Uma leitura que cai de volta no primeiro lado não recua a posição.
        Assert.Equal(later, timeline.Locate(new Point3(10, 0, 0), later, 6));

        // Desconhecida: fica onde estava.
        Assert.Equal(later, timeline.Locate(Point3.Unknown, later, 6));
    }

    [Fact]
    public void Locate_Does_Not_Pass_The_Lines_Already_Sent()
    {
        var timeline = JobTimeline.Of(Square);
        var at = timeline.Locate(new Point3(60, 30, 0), new JobPosition(0, 0), linesSent: 3);
        Assert.Equal(2, at.Line);
    }

    [Fact]
    public void Time_Left_Applies_The_Overrides()
    {
        var timeline = JobTimeline.Of(Square);
        var start = new JobPosition(0, 0);
        Assert.Equal(timeline.Total, timeline.TimeLeft(start));
        Assert.Equal(6 + 1.2 + 2, timeline.TimeLeft(start, feedOverridePercent: 200).TotalSeconds, 3);
        Assert.Equal(6 + 6 + 2.4 + 2, timeline.TimeLeft(start, rapidOverridePercent: 50).TotalSeconds, 3);
        Assert.Equal(TimeSpan.Zero, timeline.TimeLeft(new JobPosition(Square.Length, 0)));
    }

    [Fact]
    public void Grid_Interpolates_Bilinearly_And_Clamps_Outside()
    {
        var grid = new ProbeGrid(new Point2(0, 0), new Point2(10, 10), 2, 2);
        grid.Record(0, 0, 0);
        grid.Record(1, 0, 1);
        grid.Record(0, 1, 2);
        grid.Record(1, 1, 3);

        Assert.True(grid.IsComplete);
        Assert.Equal(1.5, grid.InterpolateZ(5, 5), 9);
        Assert.Equal(1, grid.InterpolateZ(10, 0), 9);
        Assert.Equal(3, grid.InterpolateZ(50, 50), 9);
        Assert.Equal(0, grid.MinHeight);
        Assert.Equal(3, grid.MaxHeight);
        Assert.Equal(new Point2(10, 10), grid.Node(1, 1));
    }

    [Fact]
    public void Incomplete_Grid_Refuses_To_Interpolate()
    {
        var grid = new ProbeGrid(new Point2(0, 0), new Point2(10, 10), 3, 3);
        grid.Record(0, 0, 0.1);
        Assert.False(grid.IsComplete);
        Assert.Throws<InvalidOperationException>(() => grid.InterpolateZ(1, 1));
    }

    [Fact]
    public void Cover_Spaces_The_Nodes_At_Most_The_Step_Apart()
    {
        var grid = ProbeGrid.Cover(new Point2(0, 0), new Point2(25, 15), 0, 10);
        Assert.Equal(4, grid.SizeX);
        Assert.Equal(3, grid.SizeY);
        Assert.True(grid.StepX <= 10 && grid.StepY <= 10);
    }

    [Fact]
    public void Grid_File_Round_Trips_And_Reads_The_Saved_Format()
    {
        string path = Path.Combine(Path.GetTempPath(), $"pulsar-grid-{Guid.NewGuid():N}.pgrid");
        try
        {
            File.WriteAllText(path,
                "<?xml version=\"1.0\" encoding=\"utf-8\"?>\n" +
                "<heightmap MinX=\"0\" MinY=\"0\" MaxX=\"80\" MaxY=\"60\" SizeX=\"2\" SizeY=\"2\">\n" +
                "  <point X=\"0\" Y=\"0\">0</point>\n  <point X=\"0\" Y=\"1\">0.1653</point>\n" +
                "  <point X=\"1\" Y=\"0\">-0.2</point>\n  <point X=\"1\" Y=\"1\">0.5</point>\n</heightmap>");

            var grid = ProbeGrid.Load(path);
            Assert.True(grid.IsComplete);
            Assert.Equal(0.1653, grid[0, 1]);
            Assert.Equal(new Point2(80, 60), grid.Max);

            grid.Save(path);
            var again = ProbeGrid.Load(path);
            Assert.Equal(-0.2, again[1, 0]);
            Assert.Equal(grid.InterpolateZ(33, 21), again.InterpolateZ(33, 21), 9);
        }
        finally
        {
            File.Delete(path);
        }
    }
}
