using Pulsar.Core.Jobs;
using Xunit;

namespace Pulsar.Core.Tests;

public class ProbeRecoveryTests
{
    [Fact]
    public void ReturnPlan_UsesWorkCoordinatesAndNeverHomes()
    {
        var plan = ProbeRecovery.ReturnPlan(12.5, -3.25, 5);

        Assert.Equal(new[] { "G21 G90 G54", "G0 Z5", "G0 X12.5 Y-3.25" }, plan);
        Assert.DoesNotContain(plan, line =>
            line.Contains("$H", StringComparison.Ordinal)
            || line.Contains("G28", StringComparison.Ordinal)
            || line.Contains("G30", StringComparison.Ordinal)
            || line.Contains("G53", StringComparison.Ordinal));
    }
}
