namespace Pulsar.Core.Geometry;

/// <summary>A point on the board, in millimetres.</summary>
public readonly record struct PointMm(double X, double Y)
{
    public static PointMm Origin => new(0, 0);

    public static PointMm operator +(PointMm a, PointMm b) => new(a.X + b.X, a.Y + b.Y);
    public static PointMm operator -(PointMm a, PointMm b) => new(a.X - b.X, a.Y - b.Y);

    public double DistanceTo(PointMm other)
    {
        double dx = X - other.X;
        double dy = Y - other.Y;
        return Math.Sqrt(dx * dx + dy * dy);
    }

    public override string ToString() => $"({X:0.###}, {Y:0.###}) mm";
}
