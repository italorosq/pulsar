using Pulsar.Core.Probing;
using Pulsar.Core.Safety;
using Xunit;

namespace Pulsar.Core.Tests;

public class PrbReportTests
{
    [Fact]
    public void Parses_A_Contact_In_Machine_Coordinates()
    {
        Assert.True(PrbReport.TryParse("[PRB:-120.500,-80.250,-35.125:1]", out var r));
        Assert.True(r.Touched);
        Assert.Equal(-120.5, r.Position.X, 6);
        Assert.Equal(-80.25, r.Position.Y, 6);
        Assert.Equal(-35.125, r.Position.Z, 6);
    }

    [Fact]
    public void A_Miss_Is_Parsed_As_Not_Touched()
    {
        Assert.True(PrbReport.TryParse("[PRB:0.000,0.000,-10.000:0]", out var r));
        Assert.False(r.Touched);
        Assert.Equal(-10, r.Position.Z, 6);
    }

    [Fact]
    public void Extra_Axes_Are_Ignored()
    {
        Assert.True(PrbReport.TryParse("[PRB:1.000,2.000,3.000,4.000:1]", out var r));
        Assert.Equal(3, r.Position.Z, 6);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("ok")]
    [InlineData("[PRB:1.0,2.0:1]")]
    [InlineData("[PRB:1.0,2.0,3.0:2]")]
    [InlineData("[PRB:1.0,2.0,3.0]")]
    [InlineData("[PRB:1,0,2,0,abc:1]")]
    [InlineData("[PRB:1.0,2.0,3.0:1")]
    [InlineData("[G54:1.0,2.0,3.0]")]
    public void Malformed_Lines_Are_Refused(string? line)
    {
        Assert.False(PrbReport.TryParse(line, out _));
    }

    [Fact]
    public void Format_Round_Trips_Invariantly()
    {
        var report = new PrbReport(new MachinePoint(-1.5, 2.25, -3.125), true);
        Assert.Equal("[PRB:-1.500,2.250,-3.125:1]", report.Format());
        Assert.Equal(report, PrbReport.Parse(report.Format()));
    }
}

public class RepeatabilityStatsTests
{
    [Fact]
    public void Computes_Mean_Sample_StdDev_And_Range()
    {
        var stats = RepeatabilityStats.From(new[] { -10.000, -10.004, -10.002, -10.006 });
        Assert.Equal(-10.003, stats.Mean, 6);
        Assert.Equal(0.006, stats.Range, 6);
        Assert.Equal(0.0025820, stats.StdDev, 6);
        Assert.False(stats.ExceedsLimit);
    }

    [Fact]
    public void Flags_A_Range_Above_The_Limit()
    {
        var stats = RepeatabilityStats.From(new[] { -10.00, -10.03 }, 0.02);
        Assert.True(stats.ExceedsLimit);
    }

    [Fact]
    public void Exactly_At_The_Limit_Is_Accepted()
    {
        Assert.False(RepeatabilityStats.From(new[] { -1.00, -1.02 }, 0.02).ExceedsLimit);
    }
}

public class OffsetCalibrationTests
{
    [Fact]
    public void Corrected_Offset_Is_Configured_Minus_Measured_Displacement()
    {
        // True offset (25, -3); configured (24.6, -3.3). The probe touched at P - o + t = P + (0.4, 0.3),
        // the hole is at P, so the hole sits (-0.4, -0.3) from the mark.
        var configured = new ProbeSettings { OffsetX = 24.6, OffsetY = -3.3 };
        var corrected = OffsetCalibration.Correct(configured, -0.4, -0.3);
        Assert.Equal(25.0, corrected.OffsetX, 9);
        Assert.Equal(-3.0, corrected.OffsetY, 9);
    }

    [Fact]
    public void A_Displacement_Too_Large_Is_Refused()
    {
        Assert.Throws<ArgumentException>(() => OffsetCalibration.Correct(new ProbeSettings(), 12, 0));
    }

    [Fact]
    public void Mark_Position_Subtracts_The_Offset()
    {
        var s = new ProbeSettings { OffsetX = 30, OffsetY = 5 };
        Assert.Equal((-130.0, -55.0), OffsetCalibration.MarkSpindlePosition(s, -100, -50));
    }
}

public class MachineEnvelopeTests
{
    private static readonly MachineEnvelope Ttc = MachineEnvelope.FromTravel(450, 450, 80);

    [Fact]
    public void Default_Travel_Is_On_The_Negative_Side()
    {
        Assert.True(Ttc.Contains(new MachinePoint(-225, -225, -40)));
        Assert.False(Ttc.Contains(new MachinePoint(10, -225, -40)));
        Assert.False(Ttc.Contains(new MachinePoint(-225, -225, -81)));
    }

    [Fact]
    public void Check_Names_The_Offending_Target()
    {
        Assert.Null(Ttc.Check(new MachinePoint(-1, -1, -1), "Ponto"));
        Assert.Contains("curso Z", Ttc.Check(new MachinePoint(-1, -1, 5), "Ponto"));
        Assert.Contains("fora do curso", Ttc.Check(new MachinePoint(-500, -1, -1), "Ponto"));
    }

    [Fact]
    public void An_Empty_Envelope_Is_Not_Usable()
    {
        Assert.False(new MachineEnvelope(0, 0, 0, 0, 0, 0).IsUsable);
        Assert.NotNull(new MachineEnvelope(0, 0, 0, 0, 0, 0).Check(new MachinePoint(0, 0, 0), "P"));
    }
}

public class ProbeSettingsTests
{
    [Fact]
    public void Defaults_Are_Valid()
    {
        Assert.Empty(new ProbeSettings().Validate());
        Assert.Equal(200, new ProbeSettings().FastFeed);
        Assert.Equal(30, new ProbeSettings().SlowFeed);
    }

    [Fact]
    public void Slow_Feed_Above_Fast_Is_Refused()
    {
        Assert.NotEmpty(new ProbeSettings { SlowFeed = 300 }.Validate());
    }

    [Fact]
    public void Search_Beyond_The_Machine_Probe_Limit_Is_Refused()
    {
        Assert.NotEmpty(new ProbeSettings { MaxSearchMm = 12 }.Validate(probeMaxDepthMm: 10));
    }
}
