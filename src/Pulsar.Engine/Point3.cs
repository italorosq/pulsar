using System.Globalization;

namespace Pulsar.Engine;

/// <summary>Um ponto (ou vetor) em milímetros. Imutável.</summary>
public readonly record struct Point3(double X, double Y, double Z)
{
    /// <summary>Posição desconhecida: os três eixos são NaN.</summary>
    public static readonly Point3 Unknown = new(double.NaN, double.NaN, double.NaN);

    public static readonly Point3 Zero = new(0, 0, 0);

    public bool IsKnown => double.IsFinite(X) && double.IsFinite(Y) && double.IsFinite(Z);

    public double Length => Math.Sqrt(X * X + Y * Y + Z * Z);

    public double LengthXY => Math.Sqrt(X * X + Y * Y);

    public static Point3 operator +(Point3 a, Point3 b) => new(a.X + b.X, a.Y + b.Y, a.Z + b.Z);

    public static Point3 operator -(Point3 a, Point3 b) => new(a.X - b.X, a.Y - b.Y, a.Z - b.Z);

    public static Point3 operator *(Point3 a, double k) => new(a.X * k, a.Y * k, a.Z * k);

    public static Point3 operator /(Point3 a, double k) => new(a.X / k, a.Y / k, a.Z / k);

    /// <summary>Distância entre dois pontos.</summary>
    public double DistanceTo(Point3 other) => (other - this).Length;

    /// <summary>Interpolação linear: 0 devolve este ponto, 1 devolve <paramref name="other"/>.</summary>
    public Point3 Lerp(Point3 other, double t) => this + (other - this) * t;

    /// <summary>Os mesmos X/Y com outro Z.</summary>
    public Point3 WithZ(double z) => new(X, Y, z);

    public override string ToString() =>
        string.Create(CultureInfo.InvariantCulture, $"({X:0.###}, {Y:0.###}, {Z:0.###})");
}

/// <summary>Um ponto no plano XY, em milímetros. Imutável.</summary>
public readonly record struct Point2(double X, double Y)
{
    public static Point2 operator +(Point2 a, Point2 b) => new(a.X + b.X, a.Y + b.Y);

    public static Point2 operator -(Point2 a, Point2 b) => new(a.X - b.X, a.Y - b.Y);

    public static Point2 operator *(Point2 a, double k) => new(a.X * k, a.Y * k);

    public double Length => Math.Sqrt(X * X + Y * Y);

    public override string ToString() =>
        string.Create(CultureInfo.InvariantCulture, $"({X:0.###}, {Y:0.###})");
}
