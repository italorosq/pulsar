namespace Pulsar.Sim;

/// <summary>
/// The bed and the PCB blank the simulated machine probes, in MACHINE coordinates.
/// </summary>
/// <remarks>
/// The board is a rectangle (lower-left corner, size, rotation) whose copper top is a tilted plane
/// plus a dome ("bow"). Off the board the probe falls to the bed, <see cref="BoardThicknessMm"/> lower.
/// </remarks>
public sealed class SimWorkpiece
{
    public double BoardX { get; set; } = -300;
    public double BoardY { get; set; } = -250;
    public double BoardWidth { get; set; } = 100;
    public double BoardHeight { get; set; } = 70;

    /// <summary>Rotation of the board about its lower-left corner, degrees, counter-clockwise.</summary>
    public double BoardAngleDeg { get; set; }

    /// <summary>Machine Z of the copper at the lower-left corner.</summary>
    public double TopZ { get; set; } = -60;

    /// <summary>Slope of the copper along the board's own X axis (mm per mm).</summary>
    public double TiltX { get; set; }

    /// <summary>Slope of the copper along the board's own Y axis (mm per mm).</summary>
    public double TiltY { get; set; }

    /// <summary>Height of the dome at the board centre (positive bulges up).</summary>
    public double BowMm { get; set; }

    public double BoardThicknessMm { get; set; } = 1.6;

    /// <summary>Board-local coordinates (u along the board's X edge, v along its Y edge).</summary>
    public (double U, double V) ToLocal(double x, double y)
    {
        double a = BoardAngleDeg * Math.PI / 180;
        double dx = x - BoardX, dy = y - BoardY;
        return (dx * Math.Cos(a) + dy * Math.Sin(a), -dx * Math.Sin(a) + dy * Math.Cos(a));
    }

    public (double X, double Y) FromLocal(double u, double v)
    {
        double a = BoardAngleDeg * Math.PI / 180;
        return (BoardX + u * Math.Cos(a) - v * Math.Sin(a), BoardY + u * Math.Sin(a) + v * Math.Cos(a));
    }

    public bool IsOnBoard(double x, double y)
    {
        var (u, v) = ToLocal(x, y);
        return u >= 0 && u <= BoardWidth && v >= 0 && v <= BoardHeight;
    }

    /// <summary>The copper height at (x, y) as if the board extended there.</summary>
    public double CopperZ(double x, double y)
    {
        var (u, v) = ToLocal(x, y);
        double bow = 0;
        if (BowMm != 0 && BoardWidth > 0 && BoardHeight > 0)
        {
            double su = 2 * u / BoardWidth - 1, sv = 2 * v / BoardHeight - 1;
            bow = BowMm * (1 - su * su) * (1 - sv * sv);
        }

        return TopZ + TiltX * u + TiltY * v + bow;
    }

    /// <summary>What a probe lands on at (x, y): copper on the board, the bed off it.</summary>
    public double SurfaceZ(double x, double y) =>
        IsOnBoard(x, y) ? CopperZ(x, y) : TopZ - BoardThicknessMm;
}
