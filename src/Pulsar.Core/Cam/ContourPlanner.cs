using Pulsar.Core.Geometry;

namespace Pulsar.Core.Cam;

public sealed record ContourOptions
{
    /// <summary>Total cut depth, positive. The board thickness plus a little into the spoil board.</summary>
    public double DepthMm { get; init; } = 1.8;

    public double MaxDepthPerPassMm { get; init; } = 1.0;
    public double ClearanceMm { get; init; } = 0.1;
    public double SafeZMm { get; init; } = 5.0;
    public bool UseTabs { get; init; } = true;
    public int TabCount { get; init; } = 4;
    public double TabWidthMm { get; init; } = 1.5;
}

/// <summary>
/// Cuts the board out along the Edge.Cuts loop. The path is offset outward by the tool radius so
/// the board keeps its size; early passes cut the full loop and the last pass leaves tabs.
/// </summary>
public static class ContourPlanner
{
    public static List<Toolpath> Plan(IEnumerable<IReadOnlyList<PointMm>> loops, Tool tool, ContourOptions options)
    {
        var paths = new List<Toolpath>();
        double delta = tool.DiameterMm / 2.0 + options.ClearanceMm;
        double totalDepth = Math.Abs(options.DepthMm);

        if (totalDepth <= 0) totalDepth = 1.8;

        int passes = Math.Max(1, (int)Math.Ceiling(totalDepth / Math.Max(0.1, options.MaxDepthPerPassMm)));
        double step = totalDepth / passes;

        foreach (var loop in loops)
        {
            if (loop.Count < 3) continue;

            var contour = OffsetLoop(loop, delta);
            if (contour.Count < 3) continue;

            contour = IsolationPlanner.Close(contour);

            for (int pass = 1; pass <= passes; pass++)
            {
                bool lastPass = pass == passes;
                double depth = -step * pass;

                var segments = lastPass && options.UseTabs
                    ? SplitForTabs(contour, options.TabCount, options.TabWidthMm)
                    : new List<List<PointMm>> { contour };

                foreach (var segment in segments)
                {
                    if (segment.Count < 2) continue;

                    paths.Add(new Toolpath
                    {
                        Kind = ToolpathKind.Contour,
                        Points = segment,
                        DepthMm = depth,
                        SafeZMm = options.SafeZMm,
                        FeedMmMin = tool.FeedMmMin,
                        PlungeMmMin = tool.PlungeMmMin,
                    });
                }
            }
        }

        return ToolpathOrdering.NearestNeighbour(paths);
    }

    private static List<PointMm> OffsetLoop(IReadOnlyList<PointMm> loop, double delta)
    {
        var set = PolygonSet.FromPolygons(new[] { loop }).Offset(delta);
        if (set.IsEmpty) return new List<PointMm>();

        var contours = set.ToPolygons();
        if (contours.Count == 0) return new List<PointMm>();

        return contours
            .OrderByDescending(c => Math.Abs(SignedArea(c)))
            .First()
            .ToList();
    }

    /// <summary>
    /// Splits the closed loop into the pieces left between the tabs. The cut boundaries are
    /// interpolated exactly, so a tab of the requested width is left even where the loop has only
    /// its corner vertices.
    /// </summary>
    private static List<List<PointMm>> SplitForTabs(IReadOnlyList<PointMm> contour, int tabCount, double tabWidthMm)
    {
        var points = new List<PointMm>(contour);
        if (points.Count > 1 && points[0].DistanceTo(points[^1]) < 1e-9)
        {
            points.RemoveAt(points.Count - 1);
        }

        if (points.Count < 3 || tabCount <= 0 || tabWidthMm <= 0)
        {
            return new List<List<PointMm>> { points };
        }

        int n = points.Count;
        var cumulative = new double[n + 1];

        for (int i = 1; i <= n; i++)
        {
            var from = points[i - 1];
            var to = points[i % n];
            cumulative[i] = cumulative[i - 1] + from.DistanceTo(to);
        }

        double perimeter = cumulative[n];
        if (perimeter <= tabWidthMm * tabCount * 1.5) return new List<List<PointMm>> { points };

        double gap = tabWidthMm / 2.0;
        var segments = new List<List<PointMm>>();

        for (int tab = 0; tab < tabCount; tab++)
        {
            double start = (tab + 0.5) * perimeter / tabCount + gap;
            double end = (tab + 1.5) * perimeter / tabCount - gap;

            if (end - start < 1e-6) continue;

            segments.Add(Extract(points, cumulative, perimeter, start, end));
        }

        return segments.Count == 0 ? new List<List<PointMm>> { points } : segments;
    }

    /// <summary>The part of the loop between two distances, with boundary points interpolated.</summary>
    private static List<PointMm> Extract(IReadOnlyList<PointMm> points, double[] cumulative,
                                         double perimeter, double start, double end)
    {
        var result = new List<PointMm> { PointAt(points, cumulative, perimeter, start) };

        for (int i = 0; i < points.Count; i++)
        {
            double distance = cumulative[i];
            if (distance > start && distance < end)
            {
                result.Add(points[i]);
            }
            else if (distance + perimeter > start && distance + perimeter < end)
            {
                result.Add(points[i]);
            }
        }

        result.Add(PointAt(points, cumulative, perimeter, end));
        return result;
    }

    private static PointMm PointAt(IReadOnlyList<PointMm> points, double[] cumulative,
                                   double perimeter, double distance)
    {
        while (distance >= perimeter) distance -= perimeter;
        while (distance < 0) distance += perimeter;

        int n = points.Count;
        for (int i = 0; i < n; i++)
        {
            double from = cumulative[i];
            double to = cumulative[i + 1];

            if (distance >= from && distance <= to)
            {
                double span = to - from;
                if (span <= 1e-12) return points[i];

                double t = (distance - from) / span;
                var a = points[i];
                var b = points[(i + 1) % n];
                return new PointMm(a.X + (b.X - a.X) * t, a.Y + (b.Y - a.Y) * t);
            }
        }

        return points[0];
    }

    private static double SignedArea(IReadOnlyList<PointMm> contour)
    {
        double sum = 0;
        for (int i = 0, j = contour.Count - 1; i < contour.Count; j = i++)
        {
            sum += contour[j].X * contour[i].Y - contour[i].X * contour[j].Y;
        }

        return sum / 2;
    }
}
