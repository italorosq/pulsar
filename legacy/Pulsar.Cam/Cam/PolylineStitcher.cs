using Pulsar.Core.Geometry;

namespace Pulsar.Core.Cam;

/// <summary>
/// Joins the individual segments a Gerber file draws (one D01 per edge) into the closed loops a
/// contour cut needs.
/// </summary>
public static class PolylineStitcher
{
    private const double ToleranceMm = 0.001;

    public static List<List<PointMm>> Stitch(IEnumerable<IReadOnlyList<PointMm>> segments)
    {
        var remaining = segments
            .Where(s => s.Count >= 2)
            .Select(s => new List<PointMm>(s))
            .ToList();

        var loops = new List<List<PointMm>>();

        while (remaining.Count > 0)
        {
            var current = remaining[0];
            remaining.RemoveAt(0);

            bool extended = true;
            while (extended)
            {
                extended = false;

                if (Same(current[0], current[^1]))
                {
                    break;
                }

                for (int i = 0; i < remaining.Count; i++)
                {
                    var next = remaining[i];

                    if (Same(current[^1], next[0]))
                    {
                        current.AddRange(next.Skip(1));
                    }
                    else if (Same(current[^1], next[^1]))
                    {
                        current.AddRange(next.AsEnumerable().Reverse().Skip(1));
                    }
                    else if (Same(current[0], next[^1]))
                    {
                        current.InsertRange(0, next.Take(next.Count - 1));
                    }
                    else if (Same(current[0], next[0]))
                    {
                        current.InsertRange(0, next.AsEnumerable().Reverse().Take(next.Count - 1));
                    }
                    else
                    {
                        continue;
                    }

                    remaining.RemoveAt(i);
                    extended = true;
                    break;
                }
            }

            if (current.Count >= 3) loops.Add(current);
        }

        return loops;
    }

    private static bool Same(PointMm a, PointMm b) => a.DistanceTo(b) <= ToleranceMm;
}
