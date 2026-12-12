using Pulsar.Core.Geometry;

namespace Pulsar.Core.Cam;

public enum ToolpathKind
{
    Isolation,
    Drill,
    Contour,
}

/// <summary>One continuous cut: move to its first point, plunge to <see cref="DepthMm"/>, follow the points.</summary>
public sealed class Toolpath
{
    public required ToolpathKind Kind { get; init; }
    public required IReadOnlyList<PointMm> Points { get; init; }
    public required double DepthMm { get; init; }
    public required double SafeZMm { get; init; }
    public required double FeedMmMin { get; init; }
    public required double PlungeMmMin { get; init; }

    public bool IsClosed =>
        Points.Count > 2 && Points[0].DistanceTo(Points[^1]) < 1e-6;

    public double LengthMm
    {
        get
        {
            double total = 0;
            for (int i = 1; i < Points.Count; i++) total += Points[i - 1].DistanceTo(Points[i]);
            return total;
        }
    }
}

/// <summary>One tool's work: the tool, the depth and the ordered cuts.</summary>
public sealed class Operation
{
    public required string Name { get; init; }
    public required Tool Tool { get; init; }
    public required ToolpathKind Kind { get; init; }
    public List<Toolpath> Paths { get; } = new();

    public double DepthMm => Paths.Count == 0 ? 0 : Paths.Min(p => p.DepthMm);

    public double LengthMm => Paths.Sum(p => p.LengthMm);

    public override string ToString() => $"{Name}: {Tool}, {Paths.Count} paths, {LengthMm:0} mm";
}
