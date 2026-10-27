using Clipper2Lib;

namespace Pulsar.Core.Geometry;

public enum JoinKind
{
    Round,
    Miter,
    Square,
    Bevel,
}

public enum EndCap
{
    Round,
    Butt,
    Square,
}

/// <summary>
/// A set of filled polygons in millimetres, backed by Clipper2 in nanometres.
/// Holes are represented by contour orientation, as Clipper2 expects.
/// </summary>
public sealed class PolygonSet
{
    /// <summary>Curve tolerance: one micrometre, so arcs do not explode into thousands of vertices.</summary>
    private const double ArcToleranceNm = 1_000;

    private readonly Paths64 _paths;

    internal PolygonSet(Paths64 paths) => _paths = paths;

    public static PolygonSet Empty => new(new Paths64());

    internal Paths64 Paths => _paths;

    public bool IsEmpty => _paths.Count == 0;

    public int ContourCount => _paths.Count;

    /// <summary>Area in square millimetres, holes subtracted by orientation.</summary>
    public double AreaMm2
    {
        get
        {
            double total = 0;
            foreach (var path in _paths)
            {
                total += SignedAreaNm2(path);
            }

            return Units.ToMillimetresSquared((long)Math.Round(total));
        }
    }

    public BoundsMm Bounds
    {
        get
        {
            if (_paths.Count == 0) return new BoundsMm(0, 0, 0, 0);

            double minX = double.PositiveInfinity, minY = double.PositiveInfinity;
            double maxX = double.NegativeInfinity, maxY = double.NegativeInfinity;

            foreach (var path in _paths)
            {
                foreach (var p in path)
                {
                    double x = Units.ToMillimetres(p.X);
                    double y = Units.ToMillimetres(p.Y);
                    if (x < minX) minX = x;
                    if (y < minY) minY = y;
                    if (x > maxX) maxX = x;
                    if (y > maxY) maxY = y;
                }
            }

            return new BoundsMm(minX, minY, maxX, maxY);
        }
    }

    /// <summary>Contours as closed polylines in millimetres. The last point is not repeated.</summary>
    public IReadOnlyList<IReadOnlyList<PointMm>> ToPolygons()
    {
        var result = new List<IReadOnlyList<PointMm>>(_paths.Count);
        foreach (var path in _paths)
        {
            var points = new List<PointMm>(path.Count);
            foreach (var p in path)
            {
                points.Add(new PointMm(Units.ToMillimetres(p.X), Units.ToMillimetres(p.Y)));
            }

            result.Add(points);
        }

        return result;
    }

    public static PolygonSet FromPolygons(IEnumerable<IEnumerable<PointMm>> polygons)
    {
        var paths = new Paths64();
        foreach (var polygon in polygons)
        {
            var path = new Path64();
            foreach (var p in polygon)
            {
                path.Add(new Point64(Units.ToNano(p.X), Units.ToNano(p.Y)));
            }

            if (path.Count >= 3) paths.Add(path);
        }

        return new PolygonSet(paths);
    }

    /// <summary>
    /// Grows open polylines by half their width, as a Gerber stroke does. Each entry carries its
    /// own width, because a Gerber file changes aperture between strokes.
    /// </summary>
    public static PolygonSet FromStrokes(IEnumerable<(IReadOnlyList<PointMm> Points, double WidthMm)> strokes,
                                         JoinKind join = JoinKind.Round, EndCap cap = EndCap.Round)
    {
        var byWidth = new Dictionary<double, Paths64>();

        foreach (var (points, width) in strokes)
        {
            if (points.Count == 0 || width <= 0) continue;

            long widthNm = Units.ToNano(width);
            if (!byWidth.TryGetValue(widthNm, out var paths))
            {
                paths = new Paths64();
                byWidth[widthNm] = paths;
            }

            var path = new Path64();
            foreach (var p in points)
            {
                path.Add(new Point64(Units.ToNano(p.X), Units.ToNano(p.Y)));
            }

            if (path.Count == 1)
            {
                // A zero-length stroke is a dot: make it a segment too short to have a direction.
                path.Add(new Point64(path[0].X + 1, path[0].Y));
            }

            paths.Add(path);
        }

        var endType = cap switch
        {
            EndCap.Butt => EndType.Butt,
            EndCap.Square => EndType.Square,
            _ => EndType.Round,
        };

        var result = new Paths64();
        foreach (var (widthNm, paths) in byWidth)
        {
            var grown = Clipper.InflatePaths(paths, widthNm / 2.0, ToJoin(join), endType,
                                             miterLimit: 2.0, arcTolerance: ArcToleranceNm);
            result.AddRange(Clipper.Union(grown, FillRule.NonZero));
        }

        return new PolygonSet(Clipper.Union(result, FillRule.NonZero));
    }

    public PolygonSet Union(PolygonSet other)
    {
        if (IsEmpty) return other;
        if (other.IsEmpty) return this;

        return new PolygonSet(Clipper.Union(_paths, other._paths, FillRule.NonZero));
    }

    public PolygonSet Union() => new(Clipper.Union(_paths, FillRule.NonZero));

    public PolygonSet Subtract(PolygonSet other)
    {
        if (IsEmpty || other.IsEmpty) return this;

        return new PolygonSet(Clipper.Difference(_paths, other._paths, FillRule.NonZero));
    }

    public PolygonSet Intersect(PolygonSet other)
    {
        if (IsEmpty || other.IsEmpty) return Empty;

        return new PolygonSet(Clipper.Intersect(_paths, other._paths, FillRule.NonZero));
    }

    /// <summary>Grows (positive delta) or shrinks (negative) the polygons.</summary>
    public PolygonSet Offset(double deltaMm, JoinKind join = JoinKind.Round)
    {
        if (IsEmpty) return this;

        long deltaNm = Units.ToNano(deltaMm);
        if (deltaNm == 0) return this;

        var grown = Clipper.InflatePaths(_paths, deltaNm, ToJoin(join), EndType.Polygon,
                                         miterLimit: 2.0, arcTolerance: ArcToleranceNm);
        return new PolygonSet(Clipper.Union(grown, FillRule.NonZero));
    }

    public PolygonSet ClipTo(BoundsMm bounds)
    {
        if (IsEmpty) return this;

        var rect = new Path64
        {
            new(Units.ToNano(bounds.MinX), Units.ToNano(bounds.MinY)),
            new(Units.ToNano(bounds.MaxX), Units.ToNano(bounds.MinY)),
            new(Units.ToNano(bounds.MaxX), Units.ToNano(bounds.MaxY)),
            new(Units.ToNano(bounds.MinX), Units.ToNano(bounds.MaxY)),
        };

        return new PolygonSet(Clipper.Intersect(_paths, new Paths64 { rect }, FillRule.NonZero));
    }

    public PolygonSet Translate(double dxMm, double dyMm)
    {
        long dx = Units.ToNano(dxMm);
        long dy = Units.ToNano(dyMm);
        if (dx == 0 && dy == 0) return this;

        var moved = new Paths64();
        foreach (var path in _paths)
        {
            var copy = new Path64(path.Count);
            foreach (var p in path)
            {
                copy.Add(new Point64(p.X + dx, p.Y + dy));
            }

            moved.Add(copy);
        }

        return new PolygonSet(moved);
    }

    /// <summary>Rotates every polygon around the origin.</summary>
    public PolygonSet Rotate(double degrees)
    {
        if (IsEmpty || degrees == 0) return this;

        double radians = degrees * Math.PI / 180.0;
        double cos = Math.Cos(radians);
        double sin = Math.Sin(radians);

        var rotated = new Paths64();
        foreach (var path in _paths)
        {
            var copy = new Path64(path.Count);
            foreach (var p in path)
            {
                double x = p.X * cos - p.Y * sin;
                double y = p.X * sin + p.Y * cos;
                copy.Add(new Point64((long)Math.Round(x), (long)Math.Round(y)));
            }

            rotated.Add(copy);
        }

        return new PolygonSet(rotated);
    }

    /// <summary>A regular polygon approximation of a circle, centred at the origin.</summary>
    public static PolygonSet Circle(double diameterMm, int segments = 64) =>
        Ellipse(diameterMm, diameterMm, segments);

    public static PolygonSet Ellipse(double widthMm, double heightMm, int segments = 64)
    {
        var path = new Path64(segments);
        double rx = Units.ToNano(widthMm) / 2.0;
        double ry = Units.ToNano(heightMm) / 2.0;

        for (int i = 0; i < segments; i++)
        {
            double angle = 2 * Math.PI * i / segments;
            path.Add(new Point64((long)Math.Round(rx * Math.Cos(angle)),
                                 (long)Math.Round(ry * Math.Sin(angle))));
        }

        return new PolygonSet(new Paths64 { path });
    }

    public static PolygonSet Rectangle(double widthMm, double heightMm)
    {
        long hw = Units.ToNano(widthMm) / 2;
        long hh = Units.ToNano(heightMm) / 2;

        var path = new Path64
        {
            new(-hw, -hh), new(hw, -hh), new(hw, hh), new(-hw, hh),
        };

        return new PolygonSet(new Paths64 { path });
    }

    /// <summary>A polygon with the given circumscribed diameter, first vertex pointing up unless rotated.</summary>
    public static PolygonSet RegularPolygon(double diameterMm, int vertices, double rotationDegrees)
    {
        if (vertices < 3) throw new ArgumentOutOfRangeException(nameof(vertices));

        long radius = Units.ToNano(diameterMm) / 2;
        double start = (rotationDegrees + 90) * Math.PI / 180.0;
        var path = new Path64(vertices);

        for (int i = 0; i < vertices; i++)
        {
            double angle = start + 2 * Math.PI * i / vertices;
            path.Add(new Point64((long)Math.Round(radius * Math.Cos(angle)),
                                 (long)Math.Round(radius * Math.Sin(angle))));
        }

        return new PolygonSet(new Paths64 { path });
    }

    /// <summary>An obround (stadium) with the given width and height, centred at the origin.</summary>
    public static PolygonSet Obround(double widthMm, double heightMm)
    {
        long w = Units.ToNano(widthMm);
        long h = Units.ToNano(heightMm);

        if (w <= 0 || h <= 0) return Empty;

        // Offset a horizontal or vertical line by half the short side, then clip the ends square.
        if (w >= h)
        {
            long r = h / 2;
            var line = new Paths64
            {
                new Path64 { new(-w / 2 + r, 0), new(w / 2 - r, 0) },
            };

            return new PolygonSet(Clipper.InflatePaths(line, r, JoinType.Round, EndType.Round,
                                                       miterLimit: 2.0, arcTolerance: ArcToleranceNm));
        }
        else
        {
            long r = w / 2;
            var line = new Paths64
            {
                new Path64 { new(0, -h / 2 + r), new(0, h / 2 - r) },
            };

            return new PolygonSet(Clipper.InflatePaths(line, r, JoinType.Round, EndType.Round,
                                                       miterLimit: 2.0, arcTolerance: ArcToleranceNm));
        }
    }

    private static JoinType ToJoin(JoinKind join) => join switch
    {
        JoinKind.Miter => JoinType.Miter,
        JoinKind.Square => JoinType.Square,
        JoinKind.Bevel => JoinType.Bevel,
        _ => JoinType.Round,
    };

    private static double SignedAreaNm2(Path64 path)
    {
        double sum = 0;
        for (int i = 0, j = path.Count - 1; i < path.Count; j = i++)
        {
            sum += (double)path[j].X * path[i].Y - (double)path[i].X * path[j].Y;
        }

        return sum / 2.0;
    }
}
