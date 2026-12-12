using Pulsar.Core.Excellon;
using Pulsar.Core.Geometry;

namespace Pulsar.Core.Cam;

/// <summary>
/// Double-sided boards: the bottom is milled after flipping the board about a vertical axis (X is
/// mirrored about the board centre), and two alignment holes on that axis pin the board in place.
/// </summary>
public static class DoubleSided
{
    public static double Mirror(double x, double axisX) => 2 * axisX - x;

    public static PolygonSet MirrorX(PolygonSet set, double axisX)
    {
        var polygons = set.ToPolygons()
            .Select(p => p.Select(pt => new PointMm(Mirror(pt.X, axisX), pt.Y)).Reverse().ToList());
        return PolygonSet.FromPolygons(polygons);
    }

    public static DrillProgram MirrorX(DrillProgram program, double axisX)
    {
        var mirrored = new DrillProgram { Plated = program.Plated, FileFunction = program.FileFunction };
        mirrored.Tools.AddRange(program.Tools);
        foreach (var h in program.Hits) mirrored.Hits.Add(h with { At = new PointMm(Mirror(h.At.X, axisX), h.At.Y) });
        foreach (var s in program.Slots)
        {
            mirrored.Slots.Add(s with
            {
                Start = new PointMm(Mirror(s.Start.X, axisX), s.Start.Y),
                End = new PointMm(Mirror(s.End.X, axisX), s.End.Y),
            });
        }

        return mirrored;
    }

    /// <summary>
    /// Two holes on the flip axis (the board's vertical centre line), <paramref name="outsideMm"/>
    /// beyond the bottom and top edges: they land on the same spot after the flip.
    /// </summary>
    public static IReadOnlyList<PointMm> AlignmentHoles(BoundsMm board, double outsideMm = 5)
    {
        double axis = (board.MinX + board.MaxX) / 2;
        return new[] { new PointMm(axis, board.MinY - outsideMm), new PointMm(axis, board.MaxY + outsideMm) };
    }
}
