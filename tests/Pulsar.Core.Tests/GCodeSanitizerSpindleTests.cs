using Pulsar.Core.GCode;
using Xunit;

namespace Pulsar.Core.Tests;

/// <summary>The spindle is switched by hand: no M3/M4/M5 or S word may reach the machine.</summary>
public class GCodeSanitizerSpindleTests
{
    [Fact]
    public void A_Line_With_Only_Spindle_Words_Disappears()
    {
        var result = GCodeSanitizer.Apply(new[] { "G21", "M3 S12000", "G0 Z5" });
        Assert.Equal(new[] { "G21", "G0 Z5" }, result.Lines);
        Assert.Single(result.Fixes);
        Assert.Contains("M3 S12000", result.Fixes[0]);
        Assert.False(result.HasBlocks);
    }

    [Fact]
    public void Spindle_Words_Are_Cut_Out_Of_Motion_Lines()
    {
        var result = GCodeSanitizer.Apply(new[] { "G1 X1 Y2 Z-0.1 F100 S10000" });
        Assert.Equal("G1 X1 Y2 Z-0.1 F100", Assert.Single(result.Lines));
    }

    [Theory]
    [InlineData("M5")]
    [InlineData("M05")]
    [InlineData("m4 s8000")]
    [InlineData("M3S1000")]
    public void Every_Spindle_Spelling_Is_Removed(string line)
    {
        var result = GCodeSanitizer.Apply(new[] { "G21", line });
        Assert.Equal(new[] { "G21" }, result.Lines);
    }

    [Fact]
    public void Comments_Mentioning_The_Spindle_Are_Kept()
    {
        var result = GCodeSanitizer.Apply(new[] { "G0 Z5 (ligar M3 S12000 manualmente)" });
        Assert.Equal("G0 Z5 (ligar M3 S12000 manualmente)", Assert.Single(result.Lines));
        Assert.Empty(result.Fixes);
    }

    [Fact]
    public void M30_And_M6_Are_Not_Spindle_Words()
    {
        var result = GCodeSanitizer.Apply(new[] { "M6 T1", "M30" });
        Assert.Equal(new[] { "M6 T1", "M30" }, result.Lines);
    }
}
