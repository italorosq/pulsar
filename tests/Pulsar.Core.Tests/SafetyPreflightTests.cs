using Pulsar.Core.Safety;
using Xunit;

namespace Pulsar.Core.Tests;

public class SafetyPreflightTests
{
    // TTC450 Pro: 450 x 450 x 80 mm, work zero 5 mm inside the travel, depth limit 3 mm.
    private static readonly MachineLimits Limits = new(450, 450, 80, 5, 5, 3);

    private static MachineFacts ReadyMachine() => new(
        Connected: true,
        Idle: true,
        Homed: true,
        ZeroX: true,
        ZeroY: true,
        ZeroZ: true,
        HeightMapApplied: true,
        HeightMapComplete: true);

    private static JobExtents InsideJob(params string[] lines) => new(
        HasMotion: true,
        MinX: 0, MinY: 0, MinZ: -0.05,
        MaxX: 40, MaxY: 50, MaxZ: 5,
        ConfirmableWarnings: Array.Empty<string>(),
        Lines: lines.Length == 0 ? new[] { "G90", "G1 X10 Y10 F100" } : lines);

    [Fact]
    public void ReadyMachineAndInsideJob_CanRunWithoutConfirmation()
    {
        var result = JobPreflight.Check(ReadyMachine(), Limits, InsideJob());

        Assert.True(result.CanRun, string.Join(" | ", result.Blocks));
        Assert.False(result.NeedsConfirmation);
        Assert.Empty(result.Confirmations);
    }

    [Fact]
    public void Disconnected_Blocks()
    {
        var machine = ReadyMachine() with { Connected = false, Idle = false, Homed = false };

        var result = JobPreflight.Check(machine, Limits, InsideJob());

        Assert.False(result.CanRun);
        Assert.Contains(result.Blocks, b => b.Contains("desconectada"));
    }

    [Fact]
    public void NotIdle_Blocks()
    {
        var result = JobPreflight.Check(ReadyMachine() with { Idle = false }, Limits, InsideJob());

        Assert.False(result.CanRun);
        Assert.Contains(result.Blocks, b => b.Contains("não está parada"));
    }

    [Fact]
    public void NotHomed_Blocks()
    {
        var result = JobPreflight.Check(ReadyMachine() with { Homed = false }, Limits, InsideJob());

        Assert.False(result.CanRun);
        Assert.Contains(result.Blocks, b => b.Contains("homing"));
    }

    [Fact]
    public void StoppedWhileCutting_Blocks_UntilHomed()
    {
        var result = JobPreflight.Check(ReadyMachine() with { StoppedWhileCutting = true }, Limits, InsideJob());

        Assert.False(result.CanRun);
        Assert.Contains(result.Blocks, b => b.Contains("parou durante o corte"));
    }

    [Fact]
    public void MissingWorkZero_BlocksAndNamesTheAxis()
    {
        var result = JobPreflight.Check(ReadyMachine() with { ZeroZ = false }, Limits, InsideJob());

        Assert.False(result.CanRun);
        Assert.Contains(result.Blocks, b => b.Contains("Z") && b.Contains("zero de trabalho"));
    }

    [Fact]
    public void IncompleteHeightMap_Blocks()
    {
        var machine = ReadyMachine() with { HeightMapApplied = true, HeightMapComplete = false };

        var result = JobPreflight.Check(machine, Limits, InsideJob());

        Assert.False(result.CanRun);
        Assert.Contains(result.Blocks, b => b.Contains("mapa de altura"));
    }

    [Fact]
    public void NoHeightMap_Blocks()
    {
        var machine = ReadyMachine() with { HeightMapApplied = false, HeightMapComplete = false };

        var result = JobPreflight.Check(machine, Limits, InsideJob());

        Assert.False(result.CanRun);
        Assert.Contains(result.Blocks, b => b.Contains("Nenhum mapa de altura"));
    }

    [Theory]
    [InlineData(-5.1, 0, 40, 50)]   // X below the work area
    [InlineData(0, 0, 445.1, 50)]   // X past the far end of the travel
    public void XOutsideTheWorkArea_Blocks(double minX, double minY, double maxX, double maxY)
    {
        var job = InsideJob() with { MinX = minX, MinY = minY, MaxX = maxX, MaxY = maxY };

        var result = JobPreflight.Check(ReadyMachine(), Limits, job);

        Assert.False(result.CanRun);
        Assert.Contains(result.Blocks, b => b.Contains("sai da área"));
    }

    [Fact]
    public void YOutsideTheWorkArea_Blocks()
    {
        var job = InsideJob() with { MinY = -6 };

        var result = JobPreflight.Check(ReadyMachine(), Limits, job);

        Assert.False(result.CanRun);
        Assert.Contains(result.Blocks, b => b.StartsWith("Y de"));
    }

    [Fact]
    public void TooDeep_Blocks()
    {
        var job = InsideJob() with { MinZ = -3.5 };

        var result = JobPreflight.Check(ReadyMachine(), Limits, job);

        Assert.False(result.CanRun);
        Assert.Contains(result.Blocks, b => b.Contains("Profundidade"));
    }

    [Fact]
    public void AboveTheTravelZ_Blocks()
    {
        var job = InsideJob() with { MaxZ = 81 };

        var result = JobPreflight.Check(ReadyMachine(), Limits, job);

        Assert.False(result.CanRun);
        Assert.Contains(result.Blocks, b => b.Contains("curso Z"));
    }

    [Fact]
    public void NeverRisesAboveTheSurface_BlocksForLackOfSafeHeight()
    {
        var job = InsideJob() with { MaxZ = 0 };

        var result = JobPreflight.Check(ReadyMachine(), Limits, job);

        Assert.False(result.CanRun);
        Assert.Contains(result.Blocks, b => b.Contains("altura segura"));
    }

    [Fact]
    public void NoMotion_Blocks()
    {
        var job = InsideJob() with { HasMotion = false };

        Assert.False(JobPreflight.Check(ReadyMachine(), Limits, job).CanRun);
    }

    [Fact]
    public void IncrementalMode_Blocks_ButArcCenterModeDoesNot()
    {
        Assert.False(JobPreflight.Check(ReadyMachine(), Limits, InsideJob("G91 G1 X1")).CanRun);
        Assert.True(JobPreflight.Check(ReadyMachine(), Limits, InsideJob("G91.1", "G90", "G1 X1")).CanRun);
    }

    [Fact]
    public void IncrementalWordInsideAComment_IsIgnored()
    {
        var result = JobPreflight.Check(ReadyMachine(), Limits, InsideJob("G90", "(G91 nao e modal)", "G1 X1 ; G91"));

        Assert.True(result.CanRun, string.Join(" | ", result.Blocks));
    }

    [Fact]
    public void InchesInTheText_NeedsConfirmation()
    {
        var result = JobPreflight.Check(ReadyMachine(), Limits, InsideJob("G20", "G1 X1"));

        Assert.True(result.CanRun);
        Assert.True(result.NeedsConfirmation);
        Assert.Contains(result.Confirmations, c => c.Contains("polegadas"));
    }

    [Fact]
    public void CoordinateOffsetInTheText_NeedsConfirmation()
    {
        var result = JobPreflight.Check(ReadyMachine(), Limits, InsideJob("G92 X0 Y0", "G1 X1"));

        Assert.True(result.NeedsConfirmation);
        Assert.Contains(result.Confirmations, c => c.Contains("G92"));
    }

    [Fact]
    public void ParserDangerWarnings_NeedConfirmation()
    {
        var job = InsideJob() with
        {
            ConfirmableWarnings = new[] { "DANGER: job reaches past work zero" },
        };

        var result = JobPreflight.Check(ReadyMachine(), Limits, job);

        Assert.True(result.CanRun);
        Assert.True(result.NeedsConfirmation);
        Assert.Contains(result.Confirmations, c => c.StartsWith("DANGER"));
    }

    [Fact]
    public void ABlockWinsOverConfirmations()
    {
        var result = JobPreflight.Check(
            ReadyMachine() with { Homed = false },
            Limits,
            InsideJob("G20", "G1 X1") with { ConfirmableWarnings = new[] { "DANGER: origin" } });

        Assert.False(result.CanRun);
        Assert.False(result.NeedsConfirmation);
    }

    [Theory]
    [InlineData(0, 0, true)]
    [InlineData(-5, -5, true)]
    [InlineData(445, 445, true)]
    [InlineData(445.5, 0, false)]
    [InlineData(0, -5.5, false)]
    public void Limits_ContainsXY_UsesTheWorkOrigin(double x, double y, bool expected)
    {
        Assert.Equal(expected, Limits.ContainsXY(x, y));
    }

    [Fact]
    public void Limits_RejectAProfileThatCannotDescribeAWorkArea()
    {
        Assert.False(new MachineLimits(0, 450, 80, 5, 5, 3).IsUsable);
        Assert.False(new MachineLimits(450, 450, 80, 500, 5, 3).IsUsable);
        Assert.True(Limits.IsUsable);
    }

    /// <summary>
    /// S1/S2 (artifacts/audit/07-safety-security.md): códigos que mudam o quadro de referência
    /// no meio do job bloqueiam aqui também — defense in depth sobre o sanitizador, que já
    /// descarta essas linhas na carga.
    /// </summary>
    [Fact]
    public void MachineCoordinates_G53_InJobText_Blocks()
    {
        var result = JobPreflight.Check(ReadyMachine(), Limits, InsideJob("G53 G0 X400", "G1 X1 F100"));

        Assert.False(result.CanRun);
        Assert.Contains(result.Blocks, b => b.Contains("G53"));
    }

    [Fact]
    public void OffsetWrite_G10_InJobText_Blocks()
    {
        var result = JobPreflight.Check(ReadyMachine(), Limits, InsideJob("G10 L20 P1 X5", "G1 X1 F100"));

        Assert.False(result.CanRun);
        Assert.Contains(result.Blocks, b => b.Contains("G10"));
    }

    [Fact]
    public void ToolLengthOffset_G43_1_InJobText_Blocks()
    {
        var result = JobPreflight.Check(ReadyMachine(), Limits, InsideJob("G43.1 Z5", "G1 X1 F100"));

        Assert.False(result.CanRun);
        Assert.Contains(result.Blocks, b => b.Contains("G43.1"));
    }

    [Theory]
    [InlineData("G38.2 Z-5 F50")]
    [InlineData("G38.3 Z-5 F50")]
    public void ProbeCycle_G38_InJobText_Blocks(string probeLine)
    {
        var result = JobPreflight.Check(ReadyMachine(), Limits, InsideJob(probeLine, "G1 X1 F100"));

        Assert.False(result.CanRun);
        Assert.Contains(result.Blocks, b => b.Contains("G38"));
    }
}
