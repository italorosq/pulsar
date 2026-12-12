using System.Globalization;

namespace Pulsar.Core.Probing;

/// <summary>
/// A located board in MACHINE coordinates (workpiece points): the lower-left corner, the size along
/// the board's own axes and its rotation (degrees, counter-clockwise from machine +X).
/// </summary>
public sealed record BoardRect(double OriginX, double OriginY, double Width, double Height, double AngleDeg)
{
    private double Rad => AngleDeg * Math.PI / 180;

    /// <summary>A point given in the board's own frame (u along its bottom edge, v along its left edge).</summary>
    public (double X, double Y) FromBoard(double u, double v) =>
        (OriginX + u * Math.Cos(Rad) - v * Math.Sin(Rad), OriginY + u * Math.Sin(Rad) + v * Math.Cos(Rad));

    public (double U, double V) ToBoard(double x, double y)
    {
        double dx = x - OriginX, dy = y - OriginY;
        return (dx * Math.Cos(Rad) + dy * Math.Sin(Rad), -dx * Math.Sin(Rad) + dy * Math.Cos(Rad));
    }

    /// <summary>Corners counter-clockwise from the lower-left one.</summary>
    public IReadOnlyList<(double X, double Y)> Corners() => new[]
    {
        FromBoard(0, 0), FromBoard(Width, 0), FromBoard(Width, Height), FromBoard(0, Height),
    };

    public bool Contains(double x, double y)
    {
        var (u, v) = ToBoard(x, y);
        return u >= -1e-6 && u <= Width + 1e-6 && v >= -1e-6 && v <= Height + 1e-6;
    }

    public override string ToString() => string.Format(CultureInfo.GetCultureInfo("pt-BR"),
        "{0:0.0} × {1:0.0} mm, ângulo {2:+0.00;-0.00}°, canto X{3:0.00} Y{4:0.00} (MPos)",
        Width, Height, AngleDeg, OriginX, OriginY);
}

/// <summary>One shallow probe used by the edge search.</summary>
public readonly record struct SurfaceSample(bool Touched, double Z);

/// <summary>
/// Finds the edges of a PCB blank by walking outward from a point on it with shallow probes, then
/// fits the rectangle.
/// </summary>
/// <remarks>
/// <para>For each direction the probe steps outward (coarse step) until the copper "disappears" — no
/// contact within the shallow search, or a drop larger than the edge threshold relative to the last
/// point on the board — then halves the interval down to the fine step.</para>
/// <para>A first pass from the start point gives the size; a second pass measures two points on each
/// edge, at ±30 % of the board across it, which gives the rotation. All coordinates are machine
/// coordinates of the workpiece point (the side-probe tip).</para>
/// </remarks>
public sealed class BoardLocator
{
    public delegate Task<SurfaceSample> Prober(double x, double y, double referenceZ, CancellationToken ct);

    private readonly Prober _probe;
    private readonly ProbeSettings _settings;

    public BoardLocator(Prober probe, ProbeSettings settings)
    {
        _probe = probe ?? throw new ArgumentNullException(nameof(probe));
        _settings = settings ?? throw new ArgumentNullException(nameof(settings));
    }

    public int ProbeCount { get; private set; }

    public event Action<string>? Progress;

    public async Task<(BoardRect? Board, string Message)> LocateAsync(double startX, double startY, CancellationToken ct)
    {
        var start = await SampleAsync(startX, startY, double.NaN, ct).ConfigureAwait(false);
        if (!start.Touched)
        {
            return (null, "O apalpador não encontrou cobre no ponto inicial. Posicione-o sobre a placa, 2 a 4 mm acima, e tente de novo.");
        }

        // Pass 1: one edge in each direction through the start point.
        double? left = await EdgeAsync(startX, startY, -1, 0, start.Z, ct).ConfigureAwait(false);
        double? right = await EdgeAsync(startX, startY, 1, 0, start.Z, ct).ConfigureAwait(false);
        double? bottom = await EdgeAsync(startX, startY, 0, -1, start.Z, ct).ConfigureAwait(false);
        double? top = await EdgeAsync(startX, startY, 0, 1, start.Z, ct).ConfigureAwait(false);
        if (left is null || right is null || bottom is null || top is null)
        {
            return (null, $"Uma borda não apareceu em {_settings.EdgeSearchMaxMm:0} mm. A placa é maior que o alcance da busca ou o apalpador saiu do cobre.");
        }

        double cx = startX + (right.Value - left.Value) / 2;
        double cy = startY + (top.Value - bottom.Value) / 2;
        double width = left.Value + right.Value;
        double height = bottom.Value + top.Value;

        // Pass 2: two points per edge, ±30 % across the board from its centre.
        double ay = 0.3 * height, ax = 0.3 * width;
        var cz = await SampleAsync(cx, cy, start.Z, ct).ConfigureAwait(false);
        double z0 = cz.Touched ? cz.Z : start.Z;

        async Task<(double X, double Y)?> Point(double ox, double oy, int dx, int dy)
        {
            double? d = await EdgeAsync(ox, oy, dx, dy, z0, ct).ConfigureAwait(false);
            return d is null ? null : (ox + dx * d.Value, oy + dy * d.Value);
        }

        var l1 = await Point(cx, cy - ay, -1, 0); var l2 = await Point(cx, cy + ay, -1, 0);
        var r1 = await Point(cx, cy - ay, 1, 0); var r2 = await Point(cx, cy + ay, 1, 0);
        var b1 = await Point(cx - ax, cy, 0, -1); var b2 = await Point(cx + ax, cy, 0, -1);
        var t1 = await Point(cx - ax, cy, 0, 1); var t2 = await Point(cx + ax, cy, 0, 1);

        if (l1 is null || l2 is null || r1 is null || r2 is null || b1 is null || b2 is null || t1 is null || t2 is null)
        {
            return (null, "Não foi possível medir dois pontos em cada borda: confira se a placa é retangular e está inteira sob o alcance.");
        }

        var board = Fit(l1.Value, l2.Value, r1.Value, r2.Value, b1.Value, b2.Value, t1.Value, t2.Value);
        return (board, $"Placa localizada: {board} · {ProbeCount} toques.");
    }

    /// <summary>
    /// The rectangle through two points on each edge: one common angle (the circular mean of the four
    /// edge directions), each edge line through its own midpoint.
    /// </summary>
    public static BoardRect Fit(
        (double X, double Y) left1, (double X, double Y) left2,
        (double X, double Y) right1, (double X, double Y) right2,
        (double X, double Y) bottom1, (double X, double Y) bottom2,
        (double X, double Y) top1, (double X, double Y) top2)
    {
        static double Dir((double X, double Y) a, (double X, double Y) b) => Math.Atan2(b.Y - a.Y, b.X - a.X);

        // Bottom/top run along the board's X axis; left/right along its Y axis (90° more).
        double[] angles =
        {
            Dir(bottom1, bottom2), Dir(top1, top2),
            Dir(left1, left2) - Math.PI / 2, Dir(right1, right2) - Math.PI / 2,
        };
        double s = angles.Sum(Math.Sin), c = angles.Sum(Math.Cos);
        double theta = Math.Atan2(s, c);

        double ux = Math.Cos(theta), uy = Math.Sin(theta);
        double vx = -uy, vy = ux;

        static (double X, double Y) Mid((double X, double Y) a, (double X, double Y) b) => ((a.X + b.X) / 2, (a.Y + b.Y) / 2);
        var ml = Mid(left1, left2); var mr = Mid(right1, right2);
        var mb = Mid(bottom1, bottom2); var mt = Mid(top1, top2);

        double leftU = ml.X * ux + ml.Y * uy, rightU = mr.X * ux + mr.Y * uy;
        double bottomV = mb.X * vx + mb.Y * vy, topV = mt.X * vx + mt.Y * vy;

        double ox = ux * leftU + vx * bottomV;
        double oy = uy * leftU + vy * bottomV;
        return new BoardRect(ox, oy, rightU - leftU, topV - bottomV, theta * 180 / Math.PI);
    }

    /// <summary>Distance from (x, y) along (dx, dy) to the edge, or null when none within reach.</summary>
    private async Task<double?> EdgeAsync(double x, double y, int dx, int dy, double surfaceZ, CancellationToken ct)
    {
        double step = _settings.EdgeCoarseStepMm;
        double inside = 0;
        double lastZ = surfaceZ;
        double? outside = null;

        Progress?.Invoke($"Procurando a borda {Name(dx, dy)}…");

        for (double d = step; d <= _settings.EdgeSearchMaxMm + 1e-9; d += step)
        {
            ct.ThrowIfCancellationRequested();
            var sample = await SampleAsync(x + dx * d, y + dy * d, lastZ, ct).ConfigureAwait(false);
            if (IsOnBoard(sample, lastZ))
            {
                inside = d;
                lastZ = sample.Z;
            }
            else
            {
                outside = d;
                break;
            }
        }

        if (outside is null) return null;

        double hi = outside.Value;
        while (hi - inside > _settings.EdgeFineStepMm + 1e-9)
        {
            ct.ThrowIfCancellationRequested();
            double mid = (inside + hi) / 2;
            var sample = await SampleAsync(x + dx * mid, y + dy * mid, lastZ, ct).ConfigureAwait(false);
            if (IsOnBoard(sample, lastZ))
            {
                inside = mid;
                lastZ = sample.Z;
            }
            else
            {
                hi = mid;
            }
        }

        return (inside + hi) / 2;
    }

    private bool IsOnBoard(SurfaceSample sample, double surfaceZ) =>
        sample.Touched && surfaceZ - sample.Z <= _settings.EdgeDropMm;

    private async Task<SurfaceSample> SampleAsync(double x, double y, double referenceZ, CancellationToken ct)
    {
        ProbeCount++;
        return await _probe(x, y, referenceZ, ct).ConfigureAwait(false);
    }

    private static string Name(int dx, int dy) => (dx, dy) switch
    {
        (-1, 0) => "−X",
        (1, 0) => "+X",
        (0, -1) => "−Y",
        _ => "+Y",
    };

    /// <summary>
    /// The probe the locator uses on a real machine: travel at the last contact plus the clearance,
    /// shallow search (clearance + edge drop + 0.5 mm). A NaN reference (first point) probes from
    /// the current height with the full search.
    /// </summary>
    public static Prober FromRoutine(ProbeRoutine routine) => async (x, y, referenceZ, ct) =>
    {
        var settings = routine.Settings;
        ProbeOutcome outcome;
        if (double.IsNaN(referenceZ))
        {
            outcome = await routine.ProbeSideAsync(x, y, routine.Machine.Position.Z, ct).ConfigureAwait(false);
        }
        else
        {
            double search = Math.Min(settings.MaxSearchMm, settings.ClearanceMm + settings.EdgeDropMm + 0.5);
            outcome = await routine.ProbeSideAsync(x, y, referenceZ + settings.ClearanceMm, ct, search).ConfigureAwait(false);
        }

        if (outcome.Status == ProbeStatus.Refused)
        {
            throw new RoutineRefusedException(outcome.Message ?? "O probe recusou o ponto.");
        }

        return new SurfaceSample(outcome.Touched, outcome.Z);
    };
}
