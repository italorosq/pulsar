using Pulsar.Core.Probing;

namespace Pulsar.Core.GCode;

/// <summary>Where the program goes on a located board.</summary>
/// <param name="G54X">Machine X to write as the new work zero (G10 L2 P1).</param>
/// <param name="G54Y">Machine Y to write as the new work zero.</param>
/// <param name="Lines">The program rotated with the board, its lower-left cut corner at work (0, 0).</param>
public sealed record Placement(double G54X, double G54Y, double AngleDeg, IReadOnlyList<string> Lines, string? Problem)
{
    public bool Ok => Problem is null;
}

/// <summary>
/// Rotates and moves a program onto a located board: the program's lower-left corner goes to the
/// board's lower-left corner plus a margin, measured along the board's own edges.
/// </summary>
/// <remarks>
/// The new work zero is that corner (in machine coordinates), so the transformed program starts at
/// (0, 0) and the operator's existing G54 Z is untouched. Arcs are linearised first: a rotated arc
/// keeps its shape, but its I/J would have to be rotated as well, and the height map needs chords anyway.
/// </remarks>
public static class PlacementTransform
{
    public static Placement Place(IReadOnlyList<string> lines, BoardRect board, double marginMm,
                                  double minX, double minY, double maxX, double maxY)
    {
        ArgumentNullException.ThrowIfNull(lines);
        ArgumentNullException.ThrowIfNull(board);

        double width = maxX - minX, height = maxY - minY;
        if (!(marginMm >= 0)) return Fail("Margem inválida.");
        if (width + 2 * marginMm > board.Width + 1e-6 || height + 2 * marginMm > board.Height + 1e-6)
        {
            return Fail($"O desenho ({width:0.#} × {height:0.#} mm) com margem de {marginMm:0.#} mm não cabe na placa ({board.Width:0.#} × {board.Height:0.#} mm).");
        }

        var (zx, zy) = board.FromBoard(marginMm, marginMm);
        var straight = ArcLinearizer.Apply(lines, 0.5);
        var rotated = Rotate(straight, board.AngleDeg, minX, minY);
        return new Placement(zx, zy, board.AngleDeg, rotated, null);

        Placement Fail(string why) => new(0, 0, board.AngleDeg, Array.Empty<string>(), why);
    }

    /// <summary>
    /// Every motion block gets <c>(x, y) → R(angle)·(x − originX, y − originY)</c>. Both X and Y are
    /// written on every motion block that names either, since a rotation mixes them.
    /// </summary>
    public static IReadOnlyList<string> Rotate(IReadOnlyList<string> lines, double angleDeg, double originX, double originY)
    {
        double a = angleDeg * Math.PI / 180, cos = Math.Cos(a), sin = Math.Sin(a);
        var output = new List<string>(lines.Count);
        double? x = null, y = null;
        int motion = -1;

        foreach (string raw in lines)
        {
            string line = raw ?? string.Empty;
            var words = GCodeText.Words(line);
            foreach (var w in words)
            {
                if (!w.Is('G')) continue;
                if (GCodeText.Nearly(w.Value, 0) || GCodeText.Nearly(w.Value, 1)) motion = (int)Math.Round(w.Value);
                if (GCodeText.Nearly(w.Value, 2) || GCodeText.Nearly(w.Value, 3))
                    throw new InvalidOperationException("Arcos precisam ser convertidos antes de rotacionar.");
            }

            double? lx = GCodeText.ValueOf(words, 'X');
            double? ly = GCodeText.ValueOf(words, 'Y');
            if (motion is not (0 or 1) || (lx is null && ly is null))
            {
                output.Add(line);
                continue;
            }

            x = lx ?? x;
            y = ly ?? y;
            if (x is not double px || y is not double py)
            {
                throw new InvalidOperationException("Um movimento nomeia só X ou só Y antes de a posição ser conhecida; não dá para rotacionar.");
            }

            double dx = px - originX, dy = py - originY;
            string nx = "X" + GCodeText.Format(dx * cos - dy * sin);
            string ny = "Y" + GCodeText.Format(dx * sin + dy * cos);

            // Rewrite from the last word backwards so earlier indexes stay valid.
            var xw = words.LastOrDefault(w => w.Is('X'));
            var yw = words.LastOrDefault(w => w.Is('Y'));
            string text = line;
            if (lx is not null && ly is not null)
            {
                if (xw.Start > yw.Start) { text = GCodeText.Replace(text, xw, nx); text = GCodeText.Replace(text, yw, ny); }
                else { text = GCodeText.Replace(text, yw, ny); text = GCodeText.Replace(text, xw, nx); }
            }
            else if (lx is not null)
            {
                text = GCodeText.Replace(text, xw, nx + " " + ny);
            }
            else
            {
                text = GCodeText.Replace(text, yw, nx + " " + ny);
            }

            output.Add(text);
        }

        return output;
    }
}
