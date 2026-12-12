using coppercli.Core.GCode;

namespace Pulsar.Core.Leveling;

/// <summary>
/// The Z correction to add to a cut at a point given in the G-code's own (work) coordinates.
/// </summary>
public interface IHeightField
{
    /// <summary>Correction in mm; <paramref name="outside"/> is true when the point lies off the grid
    /// and the nearest edge value was used.</summary>
    double CorrectionAt(double x, double y, out bool outside);
}

/// <summary>The legacy work-coordinate height map of the vendored core (<c>.pgrid</c>).</summary>
public sealed class ProbeGridField : IHeightField
{
    private readonly ProbeGrid _grid;

    public ProbeGridField(ProbeGrid grid)
    {
        _grid = grid ?? throw new ArgumentNullException(nameof(grid));
        if (!grid.HasCompleteData)
        {
            throw new InvalidOperationException(
                "O mapa de altura está incompleto: meça todos os pontos da grade antes de aplicá-lo ao G-code.");
        }
    }

    public double CorrectionAt(double x, double y, out bool outside)
    {
        const double tolerance = 1e-6;
        outside = x < _grid.Min.X - tolerance || x > _grid.Max.X + tolerance
                  || y < _grid.Min.Y - tolerance || y > _grid.Max.Y + tolerance;
        return _grid.InterpolateZ(x, y);
    }
}
