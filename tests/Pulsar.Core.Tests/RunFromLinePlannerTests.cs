using Pulsar.Core.Jobs;
using Xunit;

namespace Pulsar.Core.Tests;

/// <summary>
/// Retomar do meio de um arquivo é a rota de socorro depois de uma falha — se o prólogo estiver
/// errado, a ferramenta entra cortando a partir de onde a máquina estiver parada.
/// </summary>
public sealed class RunFromLinePlannerTests
{
    private static readonly string[] File =
    {
        "G21", "G90", "G0 Z5", "T1", "M6",
        "G0 X10 Y10", "G1 Z-0.1 F120", "G1 X30 Y10", "G1 X30 Y20",
        "G0 Z5", "T2", "M6", "G0 X10 Y40", "G1 Z-0.3", "G1 X12 Y40", "G0 Z5", "M5",
    };

    [Fact]
    public void StartAtZeroIsAPlainRunWithoutPrologue()
    {
        var plan = RunFromLinePlanner.Plan(File, 0, 5);

        Assert.True(plan.CanRun);
        Assert.True(plan.IsPlainRun);
        Assert.Empty(plan.Prologue);
    }

    [Fact]
    public void PrologueRestoresModalsRaisesAndMovesToTheEntryPoint()
    {
        var plan = RunFromLinePlanner.Plan(File, 7, 5);

        Assert.True(plan.CanRun);
        Assert.False(plan.IsPlainRun);
        Assert.Equal("G90 G21 G94", plan.Prologue[0]);
        Assert.Equal("G0 Z5", plan.Prologue[1]);
        Assert.Equal("G0 X10 Y10", plan.Prologue[2]);
        Assert.Equal(10, plan.EntryX);
        Assert.Equal(10, plan.EntryY);
    }

    [Fact]
    public void EntryPointIsTheLastXYBeforeTheLineNotTheNearestCompletePair()
    {
        // Linha 8 é "G1 X30 Y10": o último X/Y antes dela é o par da linha 7 (X30 via G1 X30? não —
        // linha 7 é o mergulho). O que vale é o último valor de cada eixo separado.
        var plan = RunFromLinePlanner.Plan(File, 8, 5);

        Assert.Equal(30, plan.EntryX);
        Assert.Equal(10, plan.EntryY);
    }

    [Fact]
    public void LineWithoutXYBeforeItHasNoMoveInThePrologue()
    {
        var plan = RunFromLinePlanner.Plan(File, 3, 5);

        Assert.True(plan.CanRun);
        Assert.Equal(2, plan.Prologue.Count); // modais + Z seguro, sem G0 X Y
        Assert.Null(plan.EntryX);
        Assert.Null(plan.EntryY);
    }

    [Fact]
    public void CommentsDoNotCountAsPosition()
    {
        var lines = new[] { "(G0 X99 Y99)", "G0 X1 Y1", "G1 X5 F100" };

        var plan = RunFromLinePlanner.Plan(lines, 2, 5);

        Assert.Equal(1, plan.EntryX);
        Assert.Equal(1, plan.EntryY);
    }

    [Fact]
    public void SafeZHasAFloorOfOneMillimeter()
    {
        var plan = RunFromLinePlanner.Plan(File, 7, 0);

        Assert.Contains("G0 Z1", plan.Prologue);
    }

    [Theory]
    [InlineData(-3)]
    [InlineData(17)]
    [InlineData(999)]
    public void OutOfRangeLinesAreRefused(int startLine)
    {
        var plan = RunFromLinePlanner.Plan(File, startLine, 5);

        Assert.False(plan.CanRun);
        Assert.NotNull(plan.Problem);
    }

    [Fact]
    public void EmptyFileIsRefused()
    {
        var plan = RunFromLinePlanner.Plan(Array.Empty<string>(), 0, 5);

        Assert.False(plan.CanRun);
    }
}
