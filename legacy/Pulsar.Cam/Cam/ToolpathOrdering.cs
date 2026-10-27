using Pulsar.Core.Geometry;

namespace Pulsar.Core.Cam;

public static class ToolpathOrdering
{
    /// <summary>Greedy nearest-neighbour ordering, so the tool does not cross the board between cuts.</summary>
    public static List<Toolpath> NearestNeighbour(IReadOnlyList<Toolpath> paths, PointMm? start = null)
    {
        var remaining = new List<Toolpath>(paths);
        var ordered = new List<Toolpath>(remaining.Count);

        if (remaining.Count == 0) return ordered;

        PointMm current = start ?? remaining[0].Points[0];

        while (remaining.Count > 0)
        {
            int best = 0;
            double bestDistance = double.MaxValue;

            for (int i = 0; i < remaining.Count; i++)
            {
                double distance = current.DistanceTo(remaining[i].Points[0]);
                if (distance < bestDistance)
                {
                    bestDistance = distance;
                    best = i;
                }
            }

            var picked = remaining[best];
            remaining.RemoveAt(best);
            ordered.Add(picked);
            current = picked.Points[^1];
        }

        return ordered;
    }

    /// <summary>Nearest-neighbour ordering for a list of points (drill hits).</summary>
    public static List<PointMm> NearestNeighbour(IReadOnlyList<PointMm> points, PointMm? start = null)
    {
        var remaining = new List<PointMm>(points);
        var ordered = new List<PointMm>(remaining.Count);

        if (remaining.Count == 0) return ordered;

        PointMm current = start ?? remaining[0];

        while (remaining.Count > 0)
        {
            int best = 0;
            double bestDistance = double.MaxValue;

            for (int i = 0; i < remaining.Count; i++)
            {
                double distance = current.DistanceTo(remaining[i]);
                if (distance < bestDistance)
                {
                    bestDistance = distance;
                    best = i;
                }
            }

            var picked = remaining[best];
            remaining.RemoveAt(best);
            ordered.Add(picked);
            current = picked;
        }

        return ordered;
    }
}
