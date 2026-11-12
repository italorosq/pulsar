using System.Globalization;

namespace Pulsar.Core.Jobs;

public static class ProbeRecovery
{
    public static IReadOnlyList<string> ReturnPlan(double x, double y, double safeZ) => new[]
    {
        "G21 G90 G54",
        "G0 Z" + F(safeZ),
        "G0 X" + F(x) + " Y" + F(y),
    };

    private static string F(double value) => value.ToString("0.###", CultureInfo.InvariantCulture);
}
