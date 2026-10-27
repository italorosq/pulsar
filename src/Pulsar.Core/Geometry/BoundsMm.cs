namespace Pulsar.Core.Geometry;

/// <summary>An axis-aligned rectangle on the board, in millimetres.</summary>
public readonly record struct BoundsMm(double MinX, double MinY, double MaxX, double MaxY)
{
    public double Width => MaxX - MinX;
    public double Height => MaxY - MinY;

    public bool IsEmpty => MaxX < MinX || MaxY < MinY;

    public static BoundsMm Empty => new(double.PositiveInfinity, double.PositiveInfinity,
                                        double.NegativeInfinity, double.NegativeInfinity);

    public static BoundsMm FromPoints(IEnumerable<PointMm> points)
    {
        double minX = double.PositiveInfinity, minY = double.PositiveInfinity;
        double maxX = double.NegativeInfinity, maxY = double.NegativeInfinity;

        foreach (var p in points)
        {
            if (p.X < minX) minX = p.X;
            if (p.Y < minY) minY = p.Y;
            if (p.X > maxX) maxX = p.X;
            if (p.Y > maxY) maxY = p.Y;
        }

        return new BoundsMm(minX, minY, maxX, maxY);
    }

    public BoundsMm Union(BoundsMm other) => new(
        Math.Min(MinX, other.MinX),
        Math.Min(MinY, other.MinY),
        Math.Max(MaxX, other.MaxX),
        Math.Max(MaxY, other.MaxY));

    public BoundsMm Expand(double margin) => new(MinX - margin, MinY - margin, MaxX + margin, MaxY + margin);

    public bool Contains(PointMm p) => p.X >= MinX && p.X <= MaxX && p.Y >= MinY && p.Y <= MaxY;

    public override string ToString() =>
        $"[{MinX:0.###}, {MinY:0.###}] .. [{MaxX:0.###}, {MaxY:0.###}] mm";
}
