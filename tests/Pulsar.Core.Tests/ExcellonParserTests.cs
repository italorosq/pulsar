using Pulsar.Core.Excellon;
using Xunit;

namespace Pulsar.Core.Tests;

public class ExcellonParserTests
{
    private static string Fixture(string name) =>
        Path.Combine(AppContext.BaseDirectory, "fixtures", "teste-trilhas", name);

    [Fact]
    public void PlatedFile_HasTheToolsAndHitsKiCadWrote()
    {
        var program = ExcellonParser.ParseFile(Fixture("PTH.drl"));

        Assert.True(program.Diagnostics.Count == 0, string.Join(" | ", program.Diagnostics));
        Assert.True(program.Plated);
        Assert.Equal("Plated,1,2,PTH", program.FileFunction);

        Assert.Equal(3, program.Tools.Count);
        Assert.Equal(new[] { 0.8, 1.0, 1.5 }, program.Diameters());

        Assert.Equal(23, program.Hits.Count);
        Assert.Equal(4, program.Hits.Count(h => h.ToolNumber == 1));
        Assert.Equal(16, program.Hits.Count(h => h.ToolNumber == 2));
        Assert.Equal(3, program.Hits.Count(h => h.ToolNumber == 3));
        Assert.Empty(program.Slots);

        var first = program.Hits[0];
        Assert.Equal(1, first.ToolNumber);
        Assert.Equal(124.87, first.At.X, 3);
        Assert.Equal(-71.45, first.At.Y, 3);
    }

    [Fact]
    public void NonPlatedFile_IsEmptyButMarkedNonPlated()
    {
        var program = ExcellonParser.ParseFile(Fixture("NPTH.drl"));

        Assert.False(program.Plated);
        Assert.Empty(program.Tools);
        Assert.Empty(program.Hits);
    }

    [Fact]
    public void Slot_IsRecordedWithItsTwoEnds()
    {
        const string drill = """
            M48
            METRIC
            T1C1.000
            %
            G90
            T1
            X10.0Y10.0G85X20.0Y10.0
            M30
            """;

        var program = ExcellonParser.Parse(drill);

        Assert.True(program.Diagnostics.Count == 0, string.Join(" | ", program.Diagnostics));
        Assert.Empty(program.Hits);
        var slot = Assert.Single(program.Slots);
        Assert.Equal(1, slot.ToolNumber);
        Assert.Equal(10.0, slot.Start.X, 3);
        Assert.Equal(20.0, slot.End.X, 3);
    }

    [Fact]
    public void FixedFormat_WithoutDecimalPoint_IsScaled()
    {
        const string drill = """
            M48
            METRIC,TZ
            T1C0.800
            %
            T1
            X012500Y007500
            M30
            """;

        var program = ExcellonParser.Parse(drill);

        var hit = Assert.Single(program.Hits);
        Assert.Equal(12.5, hit.At.X, 3);
        Assert.Equal(7.5, hit.At.Y, 3);
        Assert.NotEmpty(program.Diagnostics);
    }
}
