namespace Pulsar.Core.Probing;

/// <summary>Spread of N probes on the same point.</summary>
public sealed record RepeatabilityStats(
    IReadOnlyList<double> Values,
    double Mean,
    double StdDev,
    double Range,
    double LimitMm)
{
    /// <summary>True when the range exceeds the limit: the probe or its mount is not repeatable enough.</summary>
    public bool ExceedsLimit => Range > LimitMm + 1e-9;

    public static RepeatabilityStats From(IReadOnlyList<double> values, double limitMm = 0.02)
    {
        ArgumentNullException.ThrowIfNull(values);
        if (values.Count == 0) throw new ArgumentException("Pelo menos um valor.", nameof(values));

        double mean = values.Average();
        double variance = values.Count > 1
            ? values.Sum(v => (v - mean) * (v - mean)) / (values.Count - 1)
            : 0;

        return new RepeatabilityStats(
            values.ToArray(),
            mean,
            Math.Sqrt(variance),
            values.Max() - values.Min(),
            limitMm);
    }

    public string Summary =>
        string.Format(System.Globalization.CultureInfo.GetCultureInfo("pt-BR"),
            "{0} toques · média {1:0.0000} mm · desvio {2:0.0000} mm · amplitude {3:0.0000} mm",
            Values.Count, Mean, StdDev, Range);
}
