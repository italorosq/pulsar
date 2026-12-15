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
        Assert.False(JobPreflight.Check(ReadyMachine(), Limits, InsideJob("G91 G1 X1 F100")).CanRun);
        Assert.True(JobPreflight.Check(ReadyMachine(), Limits, InsideJob("G91.1", "G90", "G1 X1 F100")).CanRun);
    }

    [Fact]
    public void IncrementalWordInsideAComment_IsIgnored()
    {
        var result = JobPreflight.Check(ReadyMachine(), Limits, InsideJob("G90", "(G91 nao e modal)", "G1 X1 F100 ; G91"));

        Assert.True(result.CanRun, string.Join(" | ", result.Blocks));
    }

    [Fact]
    public void InchesInTheText_NeedsConfirmation()
    {
        var result = JobPreflight.Check(ReadyMachine(), Limits, InsideJob("G20", "G1 X1 F4"));

        Assert.True(result.CanRun);
        Assert.True(result.NeedsConfirmation);
        Assert.Contains(result.Confirmations, c => c.Contains("polegadas"));
    }

    [Fact]
    public void CoordinateOffsetInTheText_NeedsConfirmation()
    {
        var result = JobPreflight.Check(ReadyMachine(), Limits, InsideJob("G92 X0 Y0", "G1 X1 F100"));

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
            InsideJob("G20", "G1 X1 F4") with { ConfirmableWarnings = new[] { "DANGER: origin" } });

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

    // ---- movimentos que quebram a fresa -------------------------------------------------

    private static PreflightResult Run(params string[] lines) =>
        JobPreflight.Check(ReadyMachine(), Limits, InsideJob(lines));

    [Fact]
    public void TypicalIsolationJob_PassesTheMotionChecks()
    {
        var result = Run(
            "G90 G21", "G0 Z5", "G0 X1 Y1", "G1 Z-0.05 F40", "G1 X10 Y1 F150",
            "G2 X12 Y3 I0 J2", "G1 Z1 F40", "G0 Z5", "G0 X20 Y20", "G1 Z-0.05", "G1 X30");

        Assert.True(result.CanRun, string.Join(" | ", result.Blocks));
        Assert.Empty(result.Confirmations);
    }

    [Theory]
    [InlineData("G0 Z-0.1")]
    [InlineData("G0 X10 Y10 Z-0.05")]
    public void RapidEndingBelowTheSurface_Blocks(string plunge)
    {
        var result = Run("G90", "G0 Z5", "G0 X1 Y1", plunge, "G1 X20 F100");

        Assert.False(result.CanRun);
        Assert.Contains(result.Blocks, b => b.Contains("G0") && b.Contains("na linha 4"));
    }

    [Fact]
    public void RapidAcrossTheBoardAfterACut_Blocks()
    {
        // Modal: o G0 sem Z anda em X/Y na profundidade do corte anterior.
        var result = Run("G90", "G0 Z5", "G1 Z-0.05 F40", "G1 X5 F100", "G0 X20");

        Assert.False(result.CanRun);
        Assert.Contains(result.Blocks, b => b.Contains("G0") && b.Contains("na linha 5"));
    }

    [Fact]
    public void RapidRetractFromTheCut_IsAllowed()
    {
        var result = Run("G90", "G0 Z5", "G1 Z-0.05 F40", "G1 X5 F100", "G0 Z5", "G0 X20");

        Assert.True(result.CanRun, string.Join(" | ", result.Blocks));
    }

    [Fact]
    public void CutWithoutFeed_Blocks()
    {
        var result = Run("G90", "G0 Z5", "G1 Z-0.05", "G1 X10");

        Assert.False(result.CanRun);
        Assert.Contains(result.Blocks, b => b.Contains("erro 22") && b.Contains("em 2 linhas (a primeira é a 3)"));
    }

    [Fact]
    public void FastPlunge_NeedsConfirmation()
    {
        var result = Run("G90", "G0 Z5", "G1 Z-0.05 F500", "G1 X10 F150");

        Assert.True(result.NeedsConfirmation);
        Assert.Contains(result.Confirmations, c => c.Contains("Mergulho") && c.Contains("500"));
    }

    [Fact]
    public void FastCut_NeedsConfirmation()
    {
        var result = Run("G90", "G0 Z5", "G1 Z-0.05 F40", "G1 X10 F1200", "G1 X20 F2000");

        Assert.True(result.NeedsConfirmation);
        Assert.Contains(result.Confirmations, c => c.Contains("Corte a até F2000") && c.Contains("em 2 linhas"));
    }

    [Fact]
    public void FastTravelAboveTheSurface_IsNotACut()
    {
        var result = Run("G90", "G1 Z5 F3000", "G1 X100 Y100 F3000", "G1 Z-0.05 F40", "G1 X101 F150");

        Assert.True(result.CanRun, string.Join(" | ", result.Blocks));
        Assert.Empty(result.Confirmations);
    }

    [Fact]
    public void FeedLimitsComeFromTheProfile()
    {
        var limits = Limits with { MaxCutFeedMmMin = 2000, MaxPlungeFeedMmMin = 600 };
        var result = JobPreflight.Check(ReadyMachine(), limits,
            InsideJob("G90", "G0 Z5", "G1 Z-0.05 F500", "G1 X10 F1200"));

        Assert.Empty(result.Confirmations);
    }

    [Fact]
    public void AxisWordsOfANonMotionCode_AreNotReadAsARapid()
    {
        var result = Run("G90", "G0 Z5", "G92 Z-1", "G1 Z-0.05 F40", "G1 X5 F100");

        Assert.DoesNotContain(result.Blocks, b => b.Contains("G0"));
    }

    [Fact]
    public void AfterG28TheHeightIsUnknown()
    {
        // Depois do G28 o Z é o da posição guardada: um G0 X Y não pode herdar o Z-0.05 de antes.
        var result = Run("G90", "G1 Z-0.05 F40", "G1 X5 F100", "G28", "G0 X20 Y20");

        Assert.DoesNotContain(result.Blocks, b => b.Contains("G0"));
    }

    [Fact]
    public void InverseTimeFeed_Blocks()
    {
        var result = Run("G90", "G93", "G1 Z-0.05 F40");

        Assert.False(result.CanRun);
        Assert.Contains(result.Blocks, b => b.Contains("G93"));
    }
}
