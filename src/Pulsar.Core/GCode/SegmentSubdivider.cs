namespace Pulsar.Core.GCode;

/// <summary>
/// Splits long <c>G1</c> moves into pieces no longer than a given length, so a height map can
/// follow the board along them. Rapids are never split.
/// </summary>
/// <remarks>
/// Only blocks made of motion words (G0/G1, X, Y, Z, F, optionally a comment) are split; anything
/// else is kept verbatim. The input is absolute millimetres with arcs already linearised.
/// </remarks>
public static class SegmentSubdivider
{
    public static IReadOnlyList<string> Apply(IReadOnlyList<string> lines, double maxSegmentMm = 1.0)
    {
        ArgumentNullException.ThrowIfNull(lines);
        if (!(maxSegmentMm > 0)) throw new ArgumentOutOfRangeException(nameof(maxSegmentMm));

        var output = new List<string>(lines.Count * 2);
        double? x = null, y = null, z = null;
        int motion = -1;

        foreach (string raw in lines)
        {
            string line = raw ?? string.Empty;
            var words = GCodeText.Words(line);

            int? explicitMotion = null;
            foreach (var w in words)
            {
                if (w.Is('G') && (GCodeText.Nearly(w.Value, 0) || GCodeText.Nearly(w.Value, 1)
                                  || GCodeText.Nearly(w.Value, 2) || GCodeText.Nearly(w.Value, 3)))
                {
                    explicitMotion = (int)Math.Round(w.Value);
                }
            }

            if (explicitMotion is int m) motion = m;
            bool namesAxis = words.Any(w => w.Is('X') || w.Is('Y') || w.Is('Z'));
            double? lineX = GCodeText.ValueOf(words, 'X');
            double? lineY = GCodeText.ValueOf(words, 'Y');
            double? lineZ = GCodeText.ValueOf(words, 'Z');

            bool onlyMotionWords = words.All(w => w.Is('X') || w.Is('Y') || w.Is('Z') || w.Is('F')
                                                  || (w.Is('G') && (GCodeText.Nearly(w.Value, 0) || GCodeText.Nearly(w.Value, 1))));

            if (motion == 1 && namesAxis && onlyMotionWords
                && x is double sx && y is double sy && z is double sz)
            {
                double ex = lineX ?? sx, ey = lineY ?? sy, ez = lineZ ?? sz;
                // XY length: a plunge does not cross the board, so it is never cut up.
                double length = Math.Sqrt((ex - sx) * (ex - sx) + (ey - sy) * (ey - sy));
                int pieces = (int)Math.Ceiling(length / maxSegmentMm - 1e-9);

                if (pieces > 1)
                {
                    double? feed = GCodeText.ValueOf(words, 'F');
                    int commentAt = line.IndexOfAny(new[] { '(', ';' });
                    string? comment = commentAt >= 0 ? line[commentAt..].Trim() : null;

                    for (int k = 1; k <= pieces; k++)
                    {
                        double t = (double)k / pieces;
                        double px = k == pieces ? ex : sx + (ex - sx) * t;
                        double py = k == pieces ? ey : sy + (ey - sy) * t;
                        double pz = k == pieces ? ez : sz + (ez - sz) * t;
                        string text = "G1 X" + GCodeText.Format(px) + " Y" + GCodeText.Format(py) + " Z" + GCodeText.Format(pz);
                        if (k == 1 && feed is double f) text += " F" + GCodeText.Format(f);
                        if (k == pieces && comment is not null) text += " " + comment;
                        output.Add(text);
                    }

                    x = ex; y = ey; z = ez;
                    continue;
                }
            }

            output.Add(line);
            if (motion is 0 or 1 or 2 or 3 && namesAxis)
            {
                x = lineX ?? x;
                y = lineY ?? y;
                z = lineZ ?? z;
            }
        }

        return output;
    }
}
