using System.Globalization;
using Pulsar.Core.Geometry;

namespace Pulsar.Core.Cam;

/// <summary>Cut width of a V-bit against the tightest gap between copper areas.</summary>
public sealed record IsolationReport(double CutWidthMm, double? MinGapMm, string? Warning);

public static class IsolationCheck
{
    /// <summary><c>width = tip + 2 · depth · tan(angle / 2)</c>; an end mill cuts its diameter.</summary>
    public static double CutWidth(Tool tool, double depthMm) => tool.WidthAtDepth(Math.Abs(depthMm));

    /// <summary>
    /// The smallest distance between two separate copper areas, found by growing the copper until
    /// islands merge (bisection to 0.005 mm). Null with fewer than two islands or no gap below
    /// <paramref name="searchUpToMm"/>.
    /// </summary>
    public static double? MinCopperGap(PolygonSet copper, double searchUpToMm = 2.0)
    {
        ArgumentNullException.ThrowIfNull(copper);
        var merged = copper.Union();
        int islands = Islands(merged);
        if (islands < 2) return null;
        if (Islands(merged.Offset(searchUpToMm / 2)) == islands) return null;

        double lo = 0, hi = searchUpToMm / 2;
        while (hi - lo > 0.0025)
        {
            double mid = (lo + hi) / 2;
            if (Islands(merged.Offset(mid)) < islands) hi = mid;
            else lo = mid;
        }

        return 2 * (lo + hi) / 2;
    }

    public static IsolationReport Check(PolygonSet copper, Tool tool, double depthMm)
    {
        double width = CutWidth(tool, depthMm);
        double? gap = MinCopperGap(copper);
        var pt = CultureInfo.GetCultureInfo("pt-BR");
        string? warning = gap is double g && width > g + 1e-6
            ? string.Format(pt,
                "O corte da fresa ({0:0.000} mm a {1:0.000} mm de profundidade) é maior que o menor espaçamento entre trilhas ({2:0.000} mm): o isolamento vai comer cobre. Use uma ponta menor, menos profundidade ou um ângulo menor.",
                width, Math.Abs(depthMm), g)
            : null;
        return new IsolationReport(width, gap, warning);
    }

    /// <summary>Outer contours only: holes inside an island do not make another island.</summary>
    private static int Islands(PolygonSet set) =>
        set.ToPolygons().Count(p => SignedArea(p) > 0);

    private static double SignedArea(IReadOnlyList<PointMm> points)
    {
        double area = 0;
        for (int i = 0; i < points.Count; i++)
        {
            var a = points[i];
            var b = points[(i + 1) % points.Count];
            area += a.X * b.Y - b.X * a.Y;
        }

        return area / 2;
    }
}
