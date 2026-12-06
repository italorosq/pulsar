using Pulsar.Core.Gerber;
using Pulsar.Core.Geometry;
using Xunit;

namespace Pulsar.Core.Tests;

public class GerberParserTests
{
    private static string Fixture(string name) =>
        Path.Combine(AppContext.BaseDirectory, "fixtures", "teste-trilhas", name);

    [Fact]
    public void EdgeCuts_ParsesTheBoardOutline()
    {
        var document = GerberParser.ParseFile(Fixture("Edge_Cuts.gbr"));

        Assert.True(document.Diagnostics.Count == 0, string.Join(" | ", document.Diagnostics));
        Assert.Equal("Profile,NP", document.FileFunction);

        // Gerber draws each edge as its own D01 segment.
        Assert.Equal(4, document.Objects.Count);
        var stroke = Assert.IsType<GerberStroke>(document.Objects[0]);
        Assert.Equal(0.05, stroke.WidthMm, 3);
        Assert.Equal(2, stroke.Points.Count);

        var bounds = document.RawBounds();
        Assert.Equal(107.31, bounds.MinX, 3);
        Assert.Equal(147.31, bounds.MaxX, 3);
        Assert.Equal(-115.47, bounds.MinY, 3);
        Assert.Equal(-65.47, bounds.MaxY, 3);
    }

    [Fact]
    public void CopperLayer_ParsesApertureMacrosAndBuildsGeometry()
    {
        var document = GerberParser.ParseFile(Fixture("F_Cu.gbr"));

        Assert.True(document.Diagnostics.Count == 0, string.Join(" | ", document.Diagnostics));
        Assert.Equal("Copper,L1,Top", document.FileFunction);
        Assert.True(document.Objects.Count > 10);

        var copper = GerberGeometryBuilder.Build(document);

        Assert.False(copper.IsEmpty);
        Assert.True(copper.AreaMm2 > 1);

        // Everything must sit inside the board outline.
        var bounds = copper.Bounds;
        Assert.InRange(bounds.MinX, 107.0, 147.32);
        Assert.InRange(bounds.MaxX, 107.0, 147.32);
        Assert.InRange(bounds.MinY, -115.48, -65.0);
        Assert.InRange(bounds.MaxY, -115.48, -65.0);
    }

    [Fact]
    public void StandardApertures_FlashAsTheirShapes()
    {
        const string gerber = """
            %FSLAX46Y46*%
            %MOMM*%
            %ADD10C,1.000000*%
            %ADD11R,2.000000X4.000000*%
            %ADD12O,3.000000X1.000000*%
            %ADD13P,2.000000X6X0*%
            G01*
            D10*
            X0Y0D03*
            D11*
            X10000000Y0D03*
            D12*
            X20000000Y0D03*
            D13*
            X30000000Y0D03*
            M02*
            """;

        var document = GerberParser.Parse(gerber);
        Assert.Equal(4, document.Objects.Count);

        var geometry = GerberGeometryBuilder.Build(document);

        // Circle r=0.5, 2x4 rect, 3x1 obround and a 6-gon of diameter 2.
        double expected = Math.PI * 0.25 + 8 + (2 * 1 + Math.PI * 0.25) + (6 * 0.5 * Math.Cos(Math.PI / 6) * 1.0);
        Assert.InRange(geometry.AreaMm2, expected * 0.98, expected * 1.02);
    }

    [Fact]
    public void ApertureMacro_RoundRectFlashHasTheRoundedCornerArea()
    {
        const string gerber = """
            %FSLAX46Y46*%
            %MOMM*%
            %AMRoundRect*
            0 Rectangle with rounded corners*
            0 $1 Rounding radius*
            0 $2 $3 $4 $5 $6 $7 $8 $9 X,Y pos of 4 corners*
            4,1,4,$2,$3,$4,$5,$6,$7,$8,$9,$2,$3,0*
            1,1,$1+$1,$2,$3*
            1,1,$1+$1,$4,$5*
            1,1,$1+$1,$6,$7*
            1,1,$1+$1,$8,$9*
            20,1,$1+$1,$2,$3,$4,$5,0*
            20,1,$1+$1,$4,$5,$6,$7,0*
            20,1,$1+$1,$6,$7,$8,$9,0*
            20,1,$1+$1,$8,$9,$2,$3,0*%
            %ADD10RoundRect,0.250000X-0.550000X-0.550000X0.550000X-0.550000X0.550000X0.550000X-0.550000X0.550000X0*%
            G01*
            D10*
            X0Y0D03*
            M02*
            """;

        var document = GerberParser.Parse(gerber);
        Assert.True(document.Diagnostics.Count == 0, string.Join(" | ", document.Diagnostics));

        var geometry = GerberGeometryBuilder.Build(document);

        // Outer square 1.6 x 1.6 with rounded corners of radius 0.25.
        double expected = 1.6 * 1.6 - (4 - Math.PI) * 0.25 * 0.25;
        Assert.InRange(geometry.AreaMm2, expected * 0.98, expected * 1.02);
        Assert.Equal(-0.8, geometry.Bounds.MinX, 2);
        Assert.Equal(0.8, geometry.Bounds.MaxX, 2);
    }

    /// <summary>
    /// C8 (artifacts/audit/05-core-review.md): um índice de variável absurdo estourava o
    /// int.Parse e derrubava o import com exceção crua. Ilegível ou fora do escopo avalia 0.
    /// </summary>
    [Fact]
    public void ApertureMacro_AbsurdVariableIndex_EvaluatesZeroInsteadOfThrowing()
    {
        const string gerber = """
            %FSLAX46Y46*%
            %MOMM*%
            %AMBig*
            1,1,$99999999999999+0.5,0,0*%
            %ADD10Big*%
            G01*
            D10*
            X0Y0D03*
            M02*
            """;

        var document = GerberParser.Parse(gerber);

        Assert.True(document.Objects.Count > 0,
            "o flash ainda é um objeto — diag: " + string.Join(" | ", document.Diagnostics));
    }

    /// <summary>
    /// C8: primitiva degenerada (polígono sem vértices, medida que não é número) não pode
    /// derrubar o import inteiro — ela é ignorada com aviso e o arquivo segue em frente.
    /// </summary>
    [Fact]
    public void ApertureMacro_DegeneratePrimitive_WarnsInsteadOfThrowing()
    {
        const string gerber = """
            %FSLAX46Y46*%
            %MOMM*%
            %AMDegen*
            5,1,0,0,0,1*
            1,1,notanumber,0,0*%
            %ADD10Degen*%
            G01*
            D10*
            X0Y0D03*
            M02*
            """;

        var document = GerberParser.Parse(gerber);

        Assert.True(document.Objects.Count > 0, "o flash ainda é um objeto");
        Assert.NotEmpty(document.Diagnostics);
    }

    [Fact]
    public void Region_IsFilled()
    {
        const string gerber = """
            %FSLAX46Y46*%
            %MOMM*%
            %ADD10C,0.100000*%
            G01*
            G36*
            X0Y0D02*
            X10000000Y0D01*
            X10000000Y10000000D01*
            X0Y10000000D01*
            X0Y0D01*
            G37*
            M02*
            """;

        var document = GerberParser.Parse(gerber);

        var region = Assert.IsType<GerberRegion>(Assert.Single(document.Objects));
        Assert.Single(region.Contours);
        Assert.Equal(100.0, GerberGeometryBuilder.Build(document).AreaMm2, 0.01);
    }

    [Fact]
    public void ClearPolarity_SubtractsFromTheDark()
    {
        const string gerber = """
            %FSLAX46Y46*%
            %MOMM*%
            %ADD10C,2.000000*%
            G01*
            %LPD*%
            D10*
            X0Y0D03*
            %LPC*%
            X0Y0D03*
            M02*
            """;

        var document = GerberParser.Parse(gerber);
        var geometry = GerberGeometryBuilder.Build(document);

        // A 2 mm disc with nothing subtracted leaves pi; here both flashes are 2 mm, so the
        // clear one removes everything.
        Assert.Equal(0.0, geometry.AreaMm2, 0.2);
    }

    [Fact]
    public void Arc_IsSampledIntoTheStroke()
    {
        const string gerber = """
            %FSLAX46Y46*%
            %MOMM*%
            %ADD10C,0.100000*%
            G75*
            G03*
            D10*
            X0Y0D02*
            X10000000Y0I0J-10000000D01*
            M02*
            """;

        var document = GerberParser.Parse(gerber);

        var stroke = Assert.IsType<GerberStroke>(Assert.Single(document.Objects));
        Assert.True(stroke.Points.Count > 8);
        Assert.InRange(stroke.Points.Max(p => p.Y), -0.001, 0.001);
        Assert.InRange(stroke.Points.Min(p => p.X), -10.001, -9.999);
    }
}
