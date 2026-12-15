using System.Globalization;
using Pulsar.Engine.GCode;
using Pulsar.Core.Jobs;
using Xunit;

namespace Pulsar.Core.Tests;

/// <summary>
/// O re-mill é a operação mais arriscada do app: ela move a fresa de novo sobre uma placa que já
/// tem cobre exposto. Os testes fixam o que o programa gerado pode e não pode conter.
/// </summary>
public class RemillPlannerTests
{
    private static GCodeProgram TwoCuts() => GCodeProgram.Parse(new[]
    {
        "G21", "G90",
        "G0 Z5",
        "G0 X0 Y0",
        "G1 Z-0.1 F100",
        "G1 X10 Y0 F300",
        "G0 Z5",
        "G0 X20 Y0",
        "G1 Z-0.1 F100",
        "G1 X30 Y0 F300",
        "G0 Z5",
        "M5",
    });

    [Fact]
    public void OnlyTheMovesInsideTheAreaAreKept()
    {
        var plan = RemillPlanner.Plan(
            TwoCuts(),
            RemillArea.FromCorners(-1, -1, 12, 1),
            new RemillOptions(SafeZ: 5));

        Assert.True(plan.CanRun, plan.Problem);
        // mergulho (Z só) + o corte em X10 — o segundo corte fica de fora
        Assert.Equal(2, plan.Moves);
        Assert.Contains(plan.Lines, line => line.Contains("X10"));
        Assert.DoesNotContain(plan.Lines, line => line.Contains("X30"));
    }

    [Fact]
    public void TheSecondCutIsSelectedByItsOwnArea()
    {
        var plan = RemillPlanner.Plan(
            TwoCuts(),
            RemillArea.FromCorners(18, -1, 32, 1),
            new RemillOptions(SafeZ: 5));

        Assert.True(plan.CanRun, plan.Problem);
        Assert.Contains(plan.Lines, line => line.Contains("X30"));
        Assert.DoesNotContain(plan.Lines, line => line.Contains("X10"));
    }

    [Fact]
    public void ExtraDepthGoesBelowTheOriginalCut()
    {
        var plan = RemillPlanner.Plan(
            TwoCuts(),
            RemillArea.FromCorners(-1, -1, 12, 1),
            new RemillOptions(SafeZ: 5, ExtraDepth: 0.05));

        Assert.True(plan.CanRun, plan.Problem);
        Assert.Contains(plan.Lines, line => line.StartsWith("G1 Z-0.15", StringComparison.Ordinal));
        Assert.Equal(-0.15, plan.DeepestZ, 3);
    }

    [Fact]
    public void TheHeightMapOffsetsEveryDepth()
    {
        var plan = RemillPlanner.Plan(
            TwoCuts(),
            RemillArea.FromCorners(-1, -1, 12, 1),
            new RemillOptions(SafeZ: 5),
            surfaceOffset: (_, _) => 0.02);

        Assert.True(plan.CanRun, plan.Problem);
        Assert.Contains(plan.Lines, line => line.StartsWith("G1 Z-0.08", StringComparison.Ordinal));
    }

    [Fact]
    public void AnAreaWithNoCutsIsRefused()
    {
        var plan = RemillPlanner.Plan(
            TwoCuts(),
            RemillArea.FromCorners(50, 50, 60, 60),
            new RemillOptions(SafeZ: 5));

        Assert.False(plan.CanRun);
        Assert.NotNull(plan.Problem);
        Assert.Empty(plan.Lines);
    }

    [Fact]
    public void ADegenerateAreaIsRefused()
    {
        var plan = RemillPlanner.Plan(
            TwoCuts(),
            RemillArea.FromCorners(5, 5, 5, 5),
            new RemillOptions(SafeZ: 5));

        Assert.False(plan.CanRun);
        Assert.Contains("degenerada", plan.Problem!);
    }

    [Fact]
    public void TheProgramNeverDivesBeforeReachingTheArea()
    {
        var plan = RemillPlanner.Plan(
            TwoCuts(),
            RemillArea.FromCorners(-1, -1, 12, 1),
            new RemillOptions(SafeZ: 5));

        int plunge = plan.Lines.ToList().FindIndex(line => line.StartsWith("G1 Z", StringComparison.Ordinal));
        int rapidToStart = plan.Lines.ToList().FindLastIndex(
            line => line.StartsWith("G0 X", StringComparison.Ordinal));

        Assert.True(rapidToStart >= 0 && rapidToStart < plunge,
            "o G0 para o início do corte precisa vir antes do mergulho");
        Assert.StartsWith("G0 Z5", plan.Lines[^2], StringComparison.Ordinal);
    }

    [Fact]
    public void NumbersStayInvariantUnderPortugueseCulture()
    {
        var original = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = new CultureInfo("pt-BR");

            var plan = RemillPlanner.Plan(
                TwoCuts(),
                RemillArea.FromCorners(-1, -1, 12, 1),
                new RemillOptions(SafeZ: 5, ExtraDepth: 0.05));

            Assert.True(plan.CanRun, plan.Problem);
            Assert.All(plan.Lines, line => Assert.DoesNotContain(',', line));
            Assert.Contains(plan.Lines, line => line.Contains("-0.15"));
        }
        finally
        {
            CultureInfo.CurrentCulture = original;
        }
    }

    /// <summary>
    /// C1 (artifacts/audit/05-core-review.md): um segmento que cruza a área sai inteiro, com o G0
    /// até um início fora dela. O plano precisa reportar os bounds do movimento REALMENTE
    /// emitido — o preflight valida estes, nunca o retângulo selecionado.
    /// </summary>
    [Fact]
    public void ASegmentThatCrossesTheAreaIsEmittedWhole_AndItsBoundsGoPastTheArea()
    {
        var file = GCodeProgram.Parse(new[]
        {
            "G21", "G90",
            "G0 Z5",
            "G0 X-5 Y5",
            "G1 Z-0.1 F100",
            "G1 X15 Y5 F300",
            "G0 Z5",
            "M5",
        });

        var plan = RemillPlanner.Plan(
            file, RemillArea.FromCorners(0, 0, 10, 10), new RemillOptions(SafeZ: 5));

        Assert.True(plan.CanRun, plan.Problem);
        Assert.Contains(plan.Lines, line => line.Contains("X15"));
        Assert.Equal(-5, plan.MinX, 6);
        Assert.Equal(15, plan.MaxX, 6);
        Assert.Equal(5, plan.MinY, 6);
        Assert.Equal(5, plan.MaxY, 6);
    }

    [Fact]
    public void TheBoundsCoverOnlyTheEmittedMovement()
    {
        var plan = RemillPlanner.Plan(
            TwoCuts(),
            RemillArea.FromCorners(-1, -1, 12, 1),
            new RemillOptions(SafeZ: 5));

        Assert.True(plan.CanRun, plan.Problem);
        // Só o primeiro corte (0..10 em Y0) é emitido; o segundo (20..30) não entra nos bounds.
        Assert.Equal(0, plan.MinX, 6);
        Assert.Equal(10, plan.MaxX, 6);
        Assert.Equal(0, plan.MinY, 6);
        Assert.Equal(0, plan.MaxY, 6);
    }
}
