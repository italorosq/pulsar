using Pulsar.Core.Geometry;

namespace Pulsar.Core.Cam;

public sealed record IsolationOptions
{
    /// <summary>Gap between the copper edge and the cut centreline, added to half the cut width.</summary>
    public double ClearanceMm { get; init; }

    /// <summary>Cut depth, negative.</summary>
    public double DepthMm { get; init; } = -0.05;

    public int Passes { get; init; } = 1;

    /// <summary>Distance between passes as a fraction of the cut width.</summary>
    public double StepoverRatio { get; init; } = 0.8;

    public double SafeZMm { get; init; } = 5.0;
}

/// <summary>
/// Isolation routing: grow the copper by the cut half-width and follow the resulting outline.
/// Each additional pass grows it by one stepover, so a wide bit still clears a narrow gap.
/// </summary>
public static class IsolationPlanner
{
    private const double MinimumStepMm = 0.02;

    public static List<Toolpath> Plan(PolygonSet copper, Tool tool, IsolationOptions options)
    {
        var paths = new List<Toolpath>();

        if (copper.IsEmpty) return paths;

        double depth = Math.Abs(options.DepthMm);
        if (depth <= 0) depth = 0.05;

        double width = tool.WidthAtDepth(depth);
        double step = Math.Max(width * options.StepoverRatio, MinimumStepMm);
        double firstOffset = options.ClearanceMm + width / 2.0;

        for (int pass = 0; pass < Math.Max(1, options.Passes); pass++)
        {
            var grown = copper.Offset(firstOffset + pass * step);
            if (grown.IsEmpty) continue;

            foreach (var contour in grown.ToPolygons())
            {
                if (contour.Count < 3) continue;

                paths.Add(new Toolpath
                {
                    Kind = ToolpathKind.Isolation,
                    Points = Close(contour),
                    DepthMm = options.DepthMm,
                    SafeZMm = options.SafeZMm,
                    FeedMmMin = tool.FeedMmMin,
                    PlungeMmMin = tool.PlungeMmMin,
                });
            }
        }

        return ToolpathOrdering.NearestNeighbour(paths);
    }

    internal static List<PointMm> Close(IReadOnlyList<PointMm> contour)
    {
        var points = new List<PointMm>(contour);
        if (points.Count > 0 && points[0].DistanceTo(points[^1]) > 1e-6)
        {
            points.Add(points[0]);
        }

        return points;
    }
}
