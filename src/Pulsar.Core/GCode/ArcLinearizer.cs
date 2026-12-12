namespace Pulsar.Core.GCode;

/// <summary>
/// Replaces every XY arc (<c>G2</c>/<c>G3</c>, with I/J or R) by straight <c>G1</c> chords, so the
/// height map and the board placement can bend it like any other cut.
/// </summary>
/// <remarks>
/// The input is absolute (G90) and in millimetres, as the normalised list a <c>GCodeFile</c> emits.
/// Arc centres are incremental (<c>G91.1</c>, GRBL's default) unless the file says <c>G90.1</c>.
/// Helical arcs move Z linearly along the chords. A chord is never longer than
/// <c>maxSegmentMm</c> and never deviates from the true arc by more than <c>toleranceMm</c>.
/// </remarks>
public static class ArcLinearizer
{
    public static IReadOnlyList<string> Apply(IReadOnlyList<string> lines, double maxSegmentMm = 1.0,
                                              double toleranceMm = 0.005)
    {
        ArgumentNullException.ThrowIfNull(lines);
        if (!(maxSegmentMm > 0)) throw new ArgumentOutOfRangeException(nameof(maxSegmentMm));
        if (!(toleranceMm > 0)) throw new ArgumentOutOfRangeException(nameof(toleranceMm));

        var output = new List<string>(lines.Count);
        double? x = null, y = null, z = null;
        int motion = -1;
        bool absoluteCentres = false;

        for (int index = 0; index < lines.Count; index++)
        {
            string line = lines[index] ?? string.Empty;
            var words = GCodeText.Words(line);

            int? explicitMotion = null;
            foreach (var w in words)
            {
                if (!w.Is('G')) continue;
                if (GCodeText.Nearly(w.Value, 0) || GCodeText.Nearly(w.Value, 1)
                    || GCodeText.Nearly(w.Value, 2) || GCodeText.Nearly(w.Value, 3))
                {
                    explicitMotion = (int)Math.Round(w.Value);
                }
                else if (GCodeText.Nearly(w.Value, 90.1)) absoluteCentres = true;
                else if (GCodeText.Nearly(w.Value, 91.1)) absoluteCentres = false;
                else if (GCodeText.Nearly(w.Value, 18) || GCodeText.Nearly(w.Value, 19))
                {
                    throw new InvalidOperationException(
                        $"Linha {index + 1}: arco fora do plano XY (G{GCodeText.Format(w.Value)}) não pode ser convertido.");
                }
                else if (GCodeText.Nearly(w.Value, 91))
                {
                    throw new InvalidOperationException(
                        $"Linha {index + 1}: modo incremental (G91); converta o arquivo para G90.");
                }
            }

            bool namesAxis = words.Any(w => w.Is('X') || w.Is('Y') || w.Is('Z'));
            if (explicitMotion is int m) motion = m;

            double? lineX = GCodeText.ValueOf(words, 'X');
            double? lineY = GCodeText.ValueOf(words, 'Y');
            double? lineZ = GCodeText.ValueOf(words, 'Z');
            bool isArc = (motion is 2 or 3) && (namesAxis || words.Any(w => w.Is('I') || w.Is('J') || w.Is('R')));

            if (!isArc)
            {
                output.Add(line);
                if (motion is 0 or 1 && namesAxis)
                {
                    x = lineX ?? x;
                    y = lineY ?? y;
                    z = lineZ ?? z;
                }

                continue;
            }

            if (x is not double sx || y is not double sy)
            {
                throw new InvalidOperationException(
                    $"Linha {index + 1}: arco sem posição inicial conhecida; o arquivo precisa de um G0/G1 com X e Y antes.");
            }

            double sz = z ?? 0;
            double ex = lineX ?? sx, ey = lineY ?? sy, ez = lineZ ?? sz;
            double? feed = GCodeText.ValueOf(words, 'F');
            bool clockwise = motion == 2;

            double cx, cy;
            double? r = GCodeText.ValueOf(words, 'R');
            double? i = GCodeText.ValueOf(words, 'I');
            double? j = GCodeText.ValueOf(words, 'J');

            if (r is double radius && i is null && j is null)
            {
                (cx, cy) = CentreFromRadius(sx, sy, ex, ey, radius, clockwise, index + 1);
            }
            else
            {
                cx = absoluteCentres ? i ?? sx : sx + (i ?? 0);
                cy = absoluteCentres ? j ?? sy : sy + (j ?? 0);
            }

            var chords = Chords(sx, sy, sz, ex, ey, ez, cx, cy, clockwise, maxSegmentMm, toleranceMm);
            string? comment = Comment(line);
            for (int k = 0; k < chords.Count; k++)
            {
                var p = chords[k];
                string text = "G1 X" + GCodeText.Format(p.X) + " Y" + GCodeText.Format(p.Y);
                if (lineZ is not null || z is not null) text += " Z" + GCodeText.Format(p.Z);
                if (k == 0 && feed is double f) text += " F" + GCodeText.Format(f);
                if (k == chords.Count - 1 && comment is not null) text += " " + comment;
                output.Add(text);
            }

            x = ex;
            y = ey;
            if (lineZ is not null) z = ez;

            // The output now runs in G1; a later block that names no motion code keeps arcs in the
            // input, so the modal state of the input keeps being tracked separately (motion stays 2/3).
        }

        return output;
    }

    /// <summary>
    /// Points along the arc from (sx, sy) to (ex, ey) about (cx, cy), excluding the start and
    /// including the exact end point. A full circle when start and end coincide.
    /// </summary>
    public static List<(double X, double Y, double Z)> Chords(
        double sx, double sy, double sz, double ex, double ey, double ez,
        double cx, double cy, bool clockwise, double maxSegmentMm, double toleranceMm)
    {
        double radius = Math.Sqrt((sx - cx) * (sx - cx) + (sy - cy) * (sy - cy));
        double endRadius = Math.Sqrt((ex - cx) * (ex - cx) + (ey - cy) * (ey - cy));
        if (radius < 1e-9) return new() { (ex, ey, ez) };
        if (Math.Abs(radius - endRadius) > Math.Max(0.01, radius * 0.002))
        {
            throw new InvalidOperationException(
                $"Arco inconsistente: raio inicial {radius:0.###} mm e final {endRadius:0.###} mm não coincidem.");
        }

        double a0 = Math.Atan2(sy - cy, sx - cx);
        double a1 = Math.Atan2(ey - cy, ex - cx);
        double sweep = clockwise ? a0 - a1 : a1 - a0;
        if (sweep <= 1e-9) sweep += 2 * Math.PI;

        double byLength = maxSegmentMm / radius;
        double byTolerance = toleranceMm < radius ? 2 * Math.Acos(1 - toleranceMm / radius) : Math.PI;
        double maxStep = Math.Min(byLength, byTolerance);
        int count = Math.Max(1, (int)Math.Ceiling(sweep / maxStep));

        var points = new List<(double, double, double)>(count);
        for (int k = 1; k <= count; k++)
        {
            if (k == count)
            {
                points.Add((ex, ey, ez));
                break;
            }

            double t = (double)k / count;
            double a = clockwise ? a0 - sweep * t : a0 + sweep * t;
            points.Add((cx + radius * Math.Cos(a), cy + radius * Math.Sin(a), sz + (ez - sz) * t));
        }

        return points;
    }

    private static (double X, double Y) CentreFromRadius(double sx, double sy, double ex, double ey, double r,
                                                         bool clockwise, int number)
    {
        double dx = ex - sx, dy = ey - sy;
        double d = Math.Sqrt(dx * dx + dy * dy);
        if (d < 1e-9) throw new InvalidOperationException($"Linha {number}: arco com R e início igual ao fim não define um círculo.");
        double half = d / 2;
        double absR = Math.Abs(r);
        if (absR < half - 1e-6)
            throw new InvalidOperationException($"Linha {number}: raio R{absR:0.###} menor que metade da corda.");

        double h = Math.Sqrt(Math.Max(0, absR * absR - half * half));
        double mx = sx + dx / 2, my = sy + dy / 2;
        // GRBL convention: positive R takes the short arc (≤ 180°), negative R the long one.
        double sign = (clockwise ? 1 : -1) * (r < 0 ? -1 : 1);
        return (mx + sign * h * dy / d, my - sign * h * dx / d);
    }

    private static string? Comment(string line)
    {
        int start = line.IndexOfAny(new[] { '(', ';' });
        return start >= 0 ? line[start..].Trim() : null;
    }
}
