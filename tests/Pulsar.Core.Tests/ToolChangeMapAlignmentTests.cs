using coppercli.Core.GCode;
using Pulsar.Core.Jobs;
using Xunit;

namespace Pulsar.Core.Tests;

/// <summary>
/// O scanner do Pulsar e o parser do core precisam concordar sobre o que é uma linha de M6: se um
/// aceitar e o outro não, a linha ou vai para a GRBL (error:20) ou pausa sem banner.
/// </summary>
public sealed class ToolChangeMapAlignmentTests
{
    [Theory]
    [InlineData("M6")]
    [InlineData("M06")]
    [InlineData("m6")]
    [InlineData("M6 T1")]
    [InlineData("M6T1")]
    [InlineData("T1 M6")]
    [InlineData("G0 X10 M6")]
    [InlineData("M60")]
    [InlineData("M61")]
    [InlineData("M6.1")]
    [InlineData("M 6")]
    [InlineData("M3 S1000")]
    [InlineData("(M6)")]
    [InlineData("; M6")]
    [InlineData("G0 X0")]
    public void IsToolChangeLine_AgreesWithTheCore(string line)
    {
        Assert.Equal(GCodeParser.IsM6Line(line), ToolChangeMap.IsToolChangeLine(line));
    }
}
