using Pulsar.Engine.GCode;
using Pulsar.Core.Leveling;

namespace Pulsar.Core.GCode;

/// <summary>The levelled lines and what the correction did.</summary>
/// <param name="OutsideGrid">Corrected points that fell off the map; the nearest edge value was used.</param>
public sealed record LevelingResult(
    IReadOnlyList<string> Lines,
    int CorrectedPoints,
    int OutsideGrid,
    double MinCorrection,
    double MaxCorrection);

/// <summary>
/// Applies the measured board heights to a list of G-code lines, moving only what cuts.
/// </summary>
/// <remarks>
/// <para>
/// This replaces the old whole-file grid application, whose two dangerous habits are fixed here: it
/// added the map to every feed move, so a travel written at <c>Z0.5</c> over a region measured at
/// -1.0 mm became a cut at <c>Z-0.5</c> (H1), and it left a rapid that named no Z at the depth the
/// last cut ended at (H2). Here the map is added only to a move whose own Z is at or below zero, the
/// rapid never receives it, and a rapid that has to cross in X/Y rises to the clearance first.
/// </para>
/// <para>
/// The transform works line by line and keeps every line it does not have to change verbatim
/// (feeds, M-codes, comments, dwells). It refuses a file it cannot bend correctly - arcs, relative
/// mode, an arc plane other than XY, inches - with an <see cref="InvalidOperationException"/> whose
/// message the caller can show as is.
/// </para>
/// <para>
/// The input is the normalised list a <c>GCodeProgram</c> emits (millimetres, absolute, <c>G90 G21</c>).
/// Blocks that move the frame of reference without naming an axis - <c>G53</c>, <c>G92</c>,
/// <c>G10</c>, <c>M6</c> - are passed through untouched, and the modelled position keeps the last
/// coordinate the file named, so a cut after one of them is fitted from that coordinate. Refusing
/// those files belongs to the preflight, which already asks the operator to confirm them.
/// </para>
/// </remarks>
public static class LevelingTransform
{
    /// <summary>
    /// Returns a copy of <paramref name="lines"/> fitted to <paramref name="map"/>.
    /// </summary>
    /// <param name="lines">Normalised G-code lines, in millimetres and absolute mode.</param>
    /// <param name="map">A complete height map, as measured by the probe.</param>
    /// <param name="clearanceMm">Height above the surface a rapid must reach before crossing, in mm.</param>
    /// <exception cref="InvalidOperationException">The file has arcs, relative moves, an arc plane
    /// other than XY, or inches, so the map cannot be applied to it safely.</exception>
    public static IReadOnlyList<string> Apply(
        IReadOnlyList<string> lines,
        ProbeGrid map,
        double clearanceMm = 5)
    {
        ArgumentNullException.ThrowIfNull(lines);
        ArgumentNullException.ThrowIfNull(map);
        return ApplyField(lines, new ProbeGridField(map), clearanceMm).Lines;
    }

    /// <summary>
    /// Fits the cuts of <paramref name="lines"/> to <paramref name="field"/> (work coordinates) and
    /// reports how many points were corrected and how many fell outside the map.
    /// </summary>
    public static LevelingResult ApplyField(
        IReadOnlyList<string> lines,
        IHeightField field,
        double clearanceMm = 5)
    {
        ArgumentNullException.ThrowIfNull(lines);
        ArgumentNullException.ThrowIfNull(field);

        if (!double.IsFinite(clearanceMm) || clearanceMm < 0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(clearanceMm), clearanceMm, "A folga (clearance) tem de ser um número finito e não negativo.");
        }

        int corrected = 0, outsideCount = 0;
        double minCorrection = double.PositiveInfinity, maxCorrection = double.NegativeInfinity;

        var output = new List<string>(lines.Count + 8);

        // What the file says, as written. A travel above the surface keeps this value untouched.
        double? x = null;
        double? y = null;
        double? z = null;

        // What was last emitted for Z, after any map correction. This is what the tool is at, so
        // it is what the clearance check has to look at.
        double? emittedZ = null;

        int lastMotion = -1;

        for (int index = 0; index < lines.Count; index++)
        {
            string line = lines[index] ?? string.Empty;
            int number = index + 1;

            var words = GCodeText.Words(line);

            ThrowIfUnsupported(words, number);

            int? explicitMotion = MotionCode(words);

            if (explicitMotion is int motionWord)
            {
                lastMotion = motionWord;
            }

            bool namesAxis = words.Any(word => word.Is('X') || word.Is('Y') || word.Is('Z'));

            bool isMotion = explicitMotion is 0 or 1
                || (explicitMotion is null && namesAxis && lastMotion is 0 or 1);

            if (!isMotion)
            {
                output.Add(line);
                continue;
            }

            int motion = explicitMotion ?? lastMotion;

            // A block that names no axis only changes the feed or the mode; nothing to place.
            if (!namesAxis)
            {
                output.Add(line);
                continue;
            }

            double? lineX = GCodeText.ValueOf(words, 'X');
            double? lineY = GCodeText.ValueOf(words, 'Y');
            double? lineZ = GCodeText.ValueOf(words, 'Z');

            double? targetX = lineX ?? x;
            double? targetY = lineY ?? y;

            if (motion == 0)
            {
                // The map never touches a rapid. It only has to rise before it crosses, so it
                // cannot drag the tool through the board on the way to the next cut (H2).
                if (emittedZ is double current && current < clearanceMm && MovesXY(lineX, lineY, x, y))
                {
                    output.Add("G0 Z" + GCodeText.Format(clearanceMm));
                    emittedZ = clearanceMm;
                }

                output.Add(line);

                if (lineX is double newX) x = newX;
                if (lineY is double newY) y = newY;

                if (lineZ is double newZ)
                {
                    z = newZ;
                    emittedZ = newZ;
                }

                continue;
            }

            // A block that names Z sets the file's height for what follows, cut or not.
            if (lineZ is double written)
            {
                z = written;
                emittedZ = written;
            }

            // Only a move at or below the surface follows the board. This is the H1 fix: a G1
            // written at Z0.5 is a travel, and no map value can pull it down.
            if (z is double nominal && nominal <= 0 && targetX is double atX && targetY is double atY)
            {
                double correction = field.CorrectionAt(atX, atY, out bool outside);
                double fitted = nominal + correction;
                corrected++;
                if (outside) outsideCount++;
                minCorrection = Math.Min(minCorrection, correction);
                maxCorrection = Math.Max(maxCorrection, correction);

                if (correction != 0)
                {
                    line = WriteZ(line, words, fitted);
                }

                emittedZ = fitted;
            }

            output.Add(line);

            if (targetX is double finalX) x = finalX;
            if (targetY is double finalY) y = finalY;
        }

        return corrected == 0
            ? new LevelingResult(output, 0, 0, 0, 0)
            : new LevelingResult(output, corrected, outsideCount, minCorrection, maxCorrection);
    }

    /// <summary>Refuses what cannot be levelled as straight, absolute moves over an XY board.</summary>
    private static void ThrowIfUnsupported(IReadOnlyList<GCodeWord> words, int number)
    {
        foreach (var word in words)
        {
            if (!word.Is('G'))
            {
                continue;
            }

            if (GCodeText.Nearly(word.Value, 2) || GCodeText.Nearly(word.Value, 3))
            {
                throw new InvalidOperationException(
                    $"O mapa de altura não pode ser aplicado: a linha {number} tem um arco (G{GCodeText.Format(word.Value)}). " +
                    "Esta transformação desloca só retas; gere o G-code com os arcos convertidos em G1 e tente de novo.");
            }

            if (GCodeText.Nearly(word.Value, 91))
            {
                throw new InvalidOperationException(
                    $"O mapa de altura não pode ser aplicado: a linha {number} usa modo incremental (G91). " +
                    "Converta o arquivo para coordenadas absolutas (G90) e tente de novo.");
            }

            if (GCodeText.Nearly(word.Value, 18) || GCodeText.Nearly(word.Value, 19))
            {
                throw new InvalidOperationException(
                    $"O mapa de altura não pode ser aplicado: a linha {number} seleciona um plano de arco fora de XY " +
                    $"(G{GCodeText.Format(word.Value)}), e o GRBL 1.1 não aceita esses arcos. " +
                    "Converta os arcos para o plano XY e tente de novo.");
            }

            if (GCodeText.Nearly(word.Value, 20))
            {
                throw new InvalidOperationException(
                    $"O mapa de altura não pode ser aplicado: a linha {number} está em polegadas (G20). " +
                    "Converta o arquivo para milímetros (G21) e tente de novo.");
            }
        }
    }

    /// <summary>The motion code of the block (G0/G1), or null when it names none.</summary>
    private static int? MotionCode(IReadOnlyList<GCodeWord> words)
    {
        int? motion = null;

        foreach (var word in words)
        {
            if (!word.Is('G'))
            {
                continue;
            }

            if (GCodeText.Nearly(word.Value, 0) || GCodeText.Nearly(word.Value, 1))
            {
                motion = (int)Math.Round(word.Value);
            }
        }

        return motion;
    }

    /// <summary>
    /// Rewrites the block's Z, or appends one after its last word when it does not name Z. The
    /// word is changed in place so the feed, the other axes and any comment stay where they are;
    /// appending after the last word keeps the value out of a trailing comment.
    /// </summary>
    private static string WriteZ(string line, IReadOnlyList<GCodeWord> words, double value)
    {
        string text = "Z" + GCodeText.Format(value);

        for (int i = words.Count - 1; i >= 0; i--)
        {
            if (words[i].Is('Z'))
            {
                return GCodeText.Replace(line, words[i], text);
            }
        }

        if (words.Count == 0)
        {
            return line;
        }

        var last = words[^1];
        return line.Insert(last.Start + last.Length, " " + text);
    }

    /// <summary>True when the block moves in X or Y: a named axis that differs from where the tool
    /// is, or an axis named while the position is not known yet.</summary>
    private static bool MovesXY(double? lineX, double? lineY, double? x, double? y)
    {
        if (lineX is double newX && (x is not double currentX || Math.Abs(newX - currentX) > 1e-9))
        {
            return true;
        }

        return lineY is double newY && (y is not double currentY || Math.Abs(newY - currentY) > 1e-9);
    }
}
