using Pulsar.Core.Safety;
using Xunit;

namespace Pulsar.Core.Tests;

public class ProbeLimitsTests
{
    private static MachineLimits Limits(double probeMax = 10) => new(450, 450, 80, 5, 5, 3, probeMax);

    [Fact]
    public void ProbeDepth_MustBeGreaterThanThree()
    {
        var limits = Limits();

        Assert.False(limits.AcceptsProbeDepth(3));
        Assert.True(limits.AcceptsProbeDepth(3.001));
        Assert.True(limits.AcceptsProbeDepth(10));
    }

    [Fact]
    public void ProbeDepth_IsLimitedByTheConfiguredProbeMaximum()
    {
        var limits = Limits(probeMax: 12);

        Assert.True(limits.AcceptsProbeDepth(12));
        Assert.False(limits.AcceptsProbeDepth(12.001));
    }

    [Fact]
    public void ProbeDepth_IsLimitedByZTravel()
    {
        var limits = new MachineLimits(450, 450, 4, 5, 5, 3, 10);

        Assert.True(limits.AcceptsProbeDepth(4));
        Assert.False(limits.AcceptsProbeDepth(4.001));
    }

    [Fact]
    public void DefaultProbeMaximumIsTen()
    {
        var limits = new MachineLimits(450, 450, 80, 5, 5, 3);

        Assert.Equal(10, limits.ProbeMaxDepthMm);
    }
}
