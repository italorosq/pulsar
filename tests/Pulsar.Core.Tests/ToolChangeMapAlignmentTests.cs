using Pulsar.Core.Jobs;
using Pulsar.Engine;
using Xunit;

namespace Pulsar.Core.Tests;

/// <summary>
/// O scanner do Pulsar e o motor precisam concordar sobre o que é uma linha de M6: se um aceitar e o
/// outro não, a pausa sai sem banner ou o banner pede uma troca que o motor não fez.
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
    public void IsToolChangeLine_AgreesWithTheEngine(string line)
    {
        Assert.Equal(JobLines.ClassifyPause(line) == PauseKind.ToolChange, ToolChangeMap.IsToolChangeLine(line));
    }
}
