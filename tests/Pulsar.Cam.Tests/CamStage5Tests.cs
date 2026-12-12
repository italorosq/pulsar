using Pulsar.Core.Cam;
using Pulsar.Core.Excellon;
using Pulsar.Core.Geometry;
using Pulsar.Core.Import;
using Pulsar.Core.Jobs;
using Xunit;

namespace Pulsar.Core.Tests;

public class VBitWidthTests
{
    [Theory]
    [InlineData(0.1, 30, 0.05, 0.1 + 2 * 0.05 * 0.2679492)]
    [InlineData(0.2, 60, 0.1, 0.2 + 2 * 0.1 * 0.5773503)]
    [InlineData(0.1, 20, 0.0, 0.1)]
    public void Width_Is_Tip_Plus_Twice_Depth_Times_Tan_Half_Angle(double tip, double angle, double depth, double expected)
    {
        var tool = new Tool { Name = "V", Kind = ToolKind.VBit, DiameterMm = tip, AngleDeg = angle };
        Assert.Equal(expected, IsolationCheck.CutWidth(tool, depth), 6);
        Assert.Equal(expected, IsolationCheck.CutWidth(tool, -depth), 6);
    }

    [Fact]
    public void End_Mill_Cuts_Its_Diameter()
    {
        var tool = new Tool { Name = "E", Kind = ToolKind.EndMill, DiameterMm = 1.0 };
        Assert.Equal(1.0, IsolationCheck.CutWidth(tool, 0.5), 9);
    }
}

public class IsolationCheckTests
{
    private static PolygonSet TwoPads(double gap) => PolygonSet.FromPolygons(new[]
    {
        new[] { new PointMm(0, 0), new PointMm(2, 0), new PointMm(2, 2), new PointMm(0, 2) },
        new[] { new PointMm(2 + gap, 0), new PointMm(4 + gap, 0), new PointMm(4 + gap, 2), new PointMm(2 + gap, 2) },
    });

    [Fact]
    public void Measures_The_Gap_Between_Two_Pads()
    {
        Assert.InRange(IsolationCheck.MinCopperGap(TwoPads(0.3))!.Value, 0.29, 0.31);
    }

    [Fact]
    public void Single_Island_Has_No_Gap()
    {
        Assert.Null(IsolationCheck.MinCopperGap(PolygonSet.Rectangle(5, 5)));
    }

    [Fact]
    public void Warns_When_The_Cut_Is_Wider_Than_The_Gap()
    {
        var vbit = new Tool { Name = "V", Kind = ToolKind.VBit, DiameterMm = 0.1, AngleDeg = 30 };
        var tight = IsolationCheck.Check(TwoPads(0.15), vbit, 0.1); // width ≈ 0.154
        Assert.NotNull(tight.Warning);
        Assert.Contains("maior que o menor espaçamento", tight.Warning);

        var roomy = IsolationCheck.Check(TwoPads(0.3), vbit, 0.05);
        Assert.Null(roomy.Warning);
    }
}

public class DrillGroupingTests
{
    private static DrillProgram Program(params (int Number, double Diameter, int Hits)[] tools)
    {
        var p = new DrillProgram();
        foreach (var (n, d, hits) in tools)
        {
            p.Tools.Add(new DrillTool { Number = n, DiameterMm = d });
            for (int i = 0; i < hits; i++) p.Hits.Add(new DrillHit(n, new PointMm(i, n)));
        }

        return p;
    }

    [Fact]
    public void Sizes_Share_The_Nearest_Bit_And_Get_One_Change_Per_Group()
    {
        var (groups, _) = DrillGrouping.Group(Program((1, 0.75, 4), (2, 0.85, 3), (3, 1.02, 2), (4, 3.2, 1)), ToolCatalog.Default());
        Assert.Equal(3, groups.Count);
        Assert.Equal("Broca 0,8 mm", groups[0].Bit.Name);
        Assert.Equal(7, groups[0].Hits);
        Assert.Equal(new[] { 0.75, 0.85 }, groups[0].HoleDiametersMm);
        Assert.Equal("Broca 1,0 mm", groups[1].Bit.Name);
        Assert.Equal("Broca 3,0 mm", groups[2].Bit.Name);
    }

    [Fact]
    public void A_Large_Mismatch_Is_Reported()
    {
        var (_, problems) = DrillGrouping.Group(Program((1, 2.0, 1)), ToolCatalog.Default());
        Assert.Contains(problems, p => p.Contains("diferença"));
    }

    [Fact]
    public void An_Empty_Catalog_Reports_Every_Size()
    {
        var (groups, problems) = DrillGrouping.Group(Program((1, 0.8, 1)), new ToolCatalog());
        Assert.Empty(groups);
        Assert.Single(problems);
    }
}

public class DoubleSidedTests
{
    [Fact]
    public void Mirror_About_The_Centre_Swaps_Left_And_Right()
    {
        Assert.Equal(8, DoubleSided.Mirror(2, 5), 9);
        var drill = new DrillProgram();
        drill.Tools.Add(new DrillTool { Number = 1, DiameterMm = 1 });
        drill.Hits.Add(new DrillHit(1, new PointMm(1, 3)));
        Assert.Equal(new PointMm(9, 3), DoubleSided.MirrorX(drill, 5).Hits[0].At);
    }

    [Fact]
    public void Mirrored_Copper_Keeps_Its_Area()
    {
        var square = PolygonSet.FromPolygons(new[] { new[] { new PointMm(0, 0), new PointMm(2, 0), new PointMm(2, 2), new PointMm(0, 2) } });
        var mirrored = DoubleSided.MirrorX(square, 10);
        Assert.Equal(square.AreaMm2, mirrored.AreaMm2, 6);
        Assert.Equal(18, mirrored.Bounds.MinX, 6);
    }

    [Fact]
    public void Alignment_Holes_Sit_On_The_Flip_Axis_Outside_The_Board()
    {
        var holes = DoubleSided.AlignmentHoles(new BoundsMm(0, 0, 50, 30), 5);
        Assert.Equal(new[] { new PointMm(25, -5), new PointMm(25, 35) }, holes);
    }
}

public class ToolCatalogTests
{
    [Fact]
    public void Default_Has_Vbits_Drills_And_End_Mills()
    {
        var catalog = ToolCatalog.Default();
        Assert.NotEmpty(catalog.OfKind(ToolKind.VBit));
        Assert.NotEmpty(catalog.OfKind(ToolKind.Drill));
        Assert.NotEmpty(catalog.OfKind(ToolKind.EndMill));
        Assert.All(catalog.Tools, t => Assert.True(t.Rpm > 0 && t.FeedMmMin > 0 && t.PlungeMmMin > 0 && t.DefaultDepthMm > 0));
    }

    [Fact]
    public void Save_And_Load_Round_Trip()
    {
        string path = Path.Combine(Path.GetTempPath(), $"pulsar-tools-{Guid.NewGuid():N}.json");
        try
        {
            var catalog = ToolCatalog.Default();
            catalog.Tools.Add(new Tool { Name = "Broca 0,9 mm", Kind = ToolKind.Drill, DiameterMm = 0.9 });
            catalog.Save(path);
            var back = ToolCatalog.LoadOrDefault(path);
            Assert.Equal(catalog.Tools.Count, back.Tools.Count);
            Assert.Equal(ToolKind.Drill, back.Find("Broca 0,9 mm")!.Kind);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void Profiles_Point_At_Tools_In_The_Default_Library()
    {
        var catalog = ToolCatalog.Default();
        foreach (var profile in CamProfile.Defaults().Where(p => p.ToolName is not null))
        {
            Assert.NotNull(catalog.Find(profile.ToolName!));
        }
    }
}

public class CamPlanTests
{
    private static string Fixture() => Path.Combine(AppContext.BaseDirectory, "fixtures", "teste-trilhas");

    private static CamSelection Selection(bool alignment = false)
    {
        var profiles = CamProfile.Defaults();
        return new CamSelection
        {
            Isolation = profiles.First(p => p.Role == LayerRole.Isolation),
            Drilling = profiles.First(p => p.Role == LayerRole.Drilling),
            Cutout = profiles.First(p => p.Role == LayerRole.Cutout),
            AlignmentHoles = alignment,
        };
    }

    [Fact]
    public void Kicad_Fixture_Gives_Isolation_Drilling_And_Cutout_Files()
    {
        var board = BoardImport.FromFolder(Fixture());
        var plan = CamPlan.Build(board, Selection(), ToolCatalog.Default());

        Assert.Contains(plan.Outputs, o => o.Role == LayerRole.Isolation);
        Assert.Contains(plan.Outputs, o => o.Role == LayerRole.Drilling);
        Assert.Contains(plan.Outputs, o => o.Role == LayerRole.Cutout);
        Assert.NotNull(plan.Isolation);
        Assert.True(plan.Isolation!.CutWidthMm > 0.1);
    }

    [Fact]
    public void Files_Never_Command_The_Spindle()
    {
        var plan = CamPlan.Build(BoardImport.FromFolder(Fixture()), Selection(), ToolCatalog.Default());
        foreach (var output in plan.Outputs)
        {
            var code = output.GCode.Split('\n').Select(l => l.Split(';')[0].Trim());
            Assert.DoesNotContain(code, l => System.Text.RegularExpressions.Regex.IsMatch(l, @"(^|\s)(M0*[345](?![\d.])|S\d)"));
        }
    }

    [Fact]
    public void Drilling_Has_One_Tool_Change_Per_Extra_Group()
    {
        var plan = CamPlan.Build(BoardImport.FromFolder(Fixture()), Selection(alignment: true), ToolCatalog.Default());
        var drilling = plan.Outputs.Single(o => o.Role == LayerRole.Drilling);
        int changes = drilling.GCode.Split('\n').Count(l => l.Contains("M6"));
        Assert.Equal(plan.DrillGroups.Count - 1, changes);
        Assert.Contains(plan.DrillGroups, g => g.Bit.DiameterMm == 3.0); // alignment holes
    }

    [Fact]
    public void Ignored_Layers_Produce_Nothing()
    {
        var board = BoardImport.FromFolder(Fixture());
        foreach (var layer in board.Layers) layer.Role = LayerRole.Ignore;
        var plan = CamPlan.Build(board, Selection(), ToolCatalog.Default());
        Assert.Empty(plan.Outputs);
        Assert.Contains(plan.Warnings, w => w.Contains("Nenhuma camada"));
    }
}
