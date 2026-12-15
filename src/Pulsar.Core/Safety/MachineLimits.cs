namespace Pulsar.Core.Safety;

/// <summary>
/// The work area of the machine, in work coordinates. Work zero sits <see cref="WorkOriginXMm"/> and
/// <see cref="WorkOriginYMm"/> inside the machine's lower-left travel, so the usable range is
/// [-origin, travel - origin] on each axis. Z is measured from work zero down to the machine's top.
/// </summary>
public sealed record MachineLimits(
    double WidthMm,
    double HeightMm,
    double ZMm,
    double WorkOriginXMm,
    double WorkOriginYMm,
    double MaxDepthMm,
    double ProbeMaxDepthMm = 10,
    double MaxCutFeedMmMin = 600,
    double MaxPlungeFeedMmMin = 150)
{
    /// <summary>Tolerance for float comparisons on coordinates, in mm.</summary>
    public const double ToleranceMm = 0.001;

    public const double MinimumProbeDepthMm = 3.0;

    public double MinX => -WorkOriginXMm;
    public double MaxX => WidthMm - WorkOriginXMm;
    public double MinY => -WorkOriginYMm;
    public double MaxY => HeightMm - WorkOriginYMm;

    /// <summary>False when the profile cannot describe a real work area.</summary>
    public bool IsUsable =>
        WidthMm > 0 && HeightMm > 0 && ZMm > 0 && MaxDepthMm > 0
        && WorkOriginXMm >= 0 && WorkOriginYMm >= 0
        && WorkOriginXMm < WidthMm && WorkOriginYMm < HeightMm;

    public bool ContainsXY(double x, double y) =>
        x >= MinX - ToleranceMm && x <= MaxX + ToleranceMm
        && y >= MinY - ToleranceMm && y <= MaxY + ToleranceMm;

    public bool AcceptsProbeDepth(double depth) =>
        depth > MinimumProbeDepthMm
        && depth <= ProbeMaxDepthMm
        && depth <= ZMm;
}
