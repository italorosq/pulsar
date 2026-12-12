namespace Pulsar.Core.Leveling;

/// <summary>Bilinear interpolation on a regular grid, clamped to the grid's edges.</summary>
public static class Bilinear
{
    /// <summary>
    /// Interpolates <paramref name="values"/> (indexed [column, row]) at (x, y). Outside the grid the
    /// nearest edge value is used and <paramref name="outside"/> is set.
    /// </summary>
    public static double Interpolate(
        double[,] values, double minX, double minY, double stepX, double stepY,
        double x, double y, out bool outside)
    {
        ArgumentNullException.ThrowIfNull(values);
        int cols = values.GetLength(0), rows = values.GetLength(1);
        if (cols < 2 || rows < 2) throw new ArgumentException("A grade precisa de pelo menos 2 × 2 pontos.");
        if (!(stepX > 0) || !(stepY > 0)) throw new ArgumentException("Passo da grade inválido.");

        double maxX = minX + (cols - 1) * stepX;
        double maxY = minY + (rows - 1) * stepY;
        const double tolerance = 1e-6;

        outside = x < minX - tolerance || x > maxX + tolerance || y < minY - tolerance || y > maxY + tolerance;

        double u = (Math.Clamp(x, minX, maxX) - minX) / stepX;
        double v = (Math.Clamp(y, minY, maxY) - minY) / stepY;

        int i = Math.Clamp((int)Math.Floor(u), 0, cols - 2);
        int j = Math.Clamp((int)Math.Floor(v), 0, rows - 2);
        double fu = Math.Clamp(u - i, 0, 1);
        double fv = Math.Clamp(v - j, 0, 1);

        double lower = values[i, j] * (1 - fu) + values[i + 1, j] * fu;
        double upper = values[i, j + 1] * (1 - fu) + values[i + 1, j + 1] * fu;
        return lower * (1 - fv) + upper * fv;
    }
}
