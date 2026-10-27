namespace Pulsar.Core.Geometry;

/// <summary>Describes how a face's design coordinates map to the machine work coordinates.</summary>
public readonly record struct BoardTransform(
    PointMm Origin,
    double RotationDegrees,
    bool MirroredX,
    double MirrorWidthMm)
{
    public static BoardTransform Identity => new(PointMm.Origin, 0, false, 0);

    public PointMm Transform(PointMm point)
    {
        double x = MirroredX ? MirrorWidthMm - point.X : point.X;
        double radians = RotationDegrees * Math.PI / 180.0;
        double cos = Math.Cos(radians);
        double sin = Math.Sin(radians);

        return new PointMm(
            Origin.X + x * cos - point.Y * sin,
            Origin.Y + x * sin + point.Y * cos);
    }

    public BoundsMm Transform(BoundsMm bounds)
    {
        var corners = new[]
        {
            Transform(new PointMm(bounds.MinX, bounds.MinY)),
            Transform(new PointMm(bounds.MinX, bounds.MaxY)),
            Transform(new PointMm(bounds.MaxX, bounds.MinY)),
            Transform(new PointMm(bounds.MaxX, bounds.MaxY)),
        };

        return new BoundsMm(
            corners.Min(point => point.X),
            corners.Min(point => point.Y),
            corners.Max(point => point.X),
            corners.Max(point => point.Y));
    }

    public static FiducialAlignment Fit(
        PointMm expectedFirst,
        PointMm expectedSecond,
        PointMm measuredFirst,
        PointMm measuredSecond,
        bool mirroredX = false,
        double mirrorWidthMm = 0)
    {
        if (expectedFirst.DistanceTo(expectedSecond) < 1e-9)
        {
            throw new ArgumentException("Os fiduciais esperados não podem ocupar o mesmo ponto.");
        }

        if (measuredFirst.DistanceTo(measuredSecond) < 1e-9)
        {
            throw new ArgumentException("Os fiduciais medidos não podem ocupar o mesmo ponto.");
        }

        var sourceFirst = mirroredX
            ? new PointMm(mirrorWidthMm - expectedFirst.X, expectedFirst.Y)
            : expectedFirst;
        var sourceSecond = mirroredX
            ? new PointMm(mirrorWidthMm - expectedSecond.X, expectedSecond.Y)
            : expectedSecond;

        double sourceAngle = Math.Atan2(
            sourceSecond.Y - sourceFirst.Y,
            sourceSecond.X - sourceFirst.X);
        double measuredAngle = Math.Atan2(
            measuredSecond.Y - measuredFirst.Y,
            measuredSecond.X - measuredFirst.X);
        double rotation = NormalizeDegrees((measuredAngle - sourceAngle) * 180.0 / Math.PI);
        double radians = rotation * Math.PI / 180.0;
        double cos = Math.Cos(radians);
        double sin = Math.Sin(radians);
        var rotatedFirst = new PointMm(
            sourceFirst.X * cos - sourceFirst.Y * sin,
            sourceFirst.X * sin + sourceFirst.Y * cos);

        var transform = new BoardTransform(
            new PointMm(measuredFirst.X - rotatedFirst.X, measuredFirst.Y - rotatedFirst.Y),
            rotation,
            mirroredX,
            mirrorWidthMm);

        double errorFirst = transform.Transform(expectedFirst).DistanceTo(measuredFirst);
        double errorSecond = transform.Transform(expectedSecond).DistanceTo(measuredSecond);
        return new FiducialAlignment(transform, errorFirst, errorSecond);
    }

    private static double NormalizeDegrees(double degrees)
    {
        while (degrees > 180) degrees -= 360;
        while (degrees <= -180) degrees += 360;
        return degrees;
    }
}

public readonly record struct FiducialAlignment(
    BoardTransform Transform,
    double FirstErrorMm,
    double SecondErrorMm)
{
    public double MaximumErrorMm => Math.Max(FirstErrorMm, SecondErrorMm);
    public bool IsWithin(double toleranceMm) => MaximumErrorMm <= toleranceMm;
}
