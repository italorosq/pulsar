using System.Globalization;

namespace Pulsar.Core.GCode;

/// <summary>
/// "Refresar mais fundo": the same program with every cut lowered by a fixed amount. Only feed moves
/// (G1/G2/G3) whose written Z is at or below the surface change; rapids, retracts and travels above
/// the board stay exactly as they were.
/// </summary>
/// <remarks>
/// Apply it to the ORIGINAL program (nominal depths), then level the result again: classifying cuts by
/// their nominal Z is reliable, while a levelled cut can sit above Z0 where the board is high. The map
/// correction therefore stays applied, and neither the zero nor the map is redone.
/// </remarks>
public static class DeepenTransform
{
    public static IReadOnlyList<string> Apply(IReadOnlyList<string> lines, double extraDepthMm)
    {
        ArgumentNullException.ThrowIfNull(lines);
        if (!double.IsFinite(extraDepthMm) || extraDepthMm < 0 || extraDepthMm > 1)
        {
            throw new ArgumentOutOfRangeException(nameof(extraDepthMm), "A profundidade extra deve ficar entre 0 e 1 mm.");
        }

        if (extraDepthMm == 0) return lines.ToList();

        var output = new List<string>(lines.Count);
        int motion = -1;

        foreach (string raw in lines)
        {
            string line = raw ?? string.Empty;
            var words = GCodeText.Words(line);
            foreach (var w in words)
            {
                if (w.Is('G') && (GCodeText.Nearly(w.Value, 0) || GCodeText.Nearly(w.Value, 1)
                                  || GCodeText.Nearly(w.Value, 2) || GCodeText.Nearly(w.Value, 3)))
                {
                    motion = (int)Math.Round(w.Value);
                }
            }

            var z = words.LastOrDefault(w => w.Is('Z'));
            if (motion is 1 or 2 or 3 && z.Length > 0 && z.Value <= 0)
            {
                line = GCodeText.Replace(line, z, "Z" + GCodeText.Format(z.Value - extraDepthMm));
            }

            output.Add(line);
        }

        return output;
    }

    /// <summary>Deepest cut Z written in the program (most negative feed-move Z), or 0.</summary>
    public static double DeepestCut(IReadOnlyList<string> lines)
    {
        double deepest = 0;
        int motion = -1;
        foreach (string raw in lines)
        {
            var words = GCodeText.Words(raw ?? string.Empty);
            foreach (var w in words)
            {
                if (w.Is('G') && (GCodeText.Nearly(w.Value, 0) || GCodeText.Nearly(w.Value, 1)
                                  || GCodeText.Nearly(w.Value, 2) || GCodeText.Nearly(w.Value, 3)))
                {
                    motion = (int)Math.Round(w.Value);
                }
            }

            if (motion is 1 or 2 or 3 && GCodeText.ValueOf(words, 'Z') is double z && z < deepest) deepest = z;
        }

        return deepest;
    }
}

/// <summary>The deeper passes of one isolation in this session: 0,05 → 0,07 → 0,09 mm.</summary>
public sealed class DeepenSession
{
    private readonly List<double> _depths = new();

    /// <param name="baseDepthMm">Depth of the original cut, positive.</param>
    public DeepenSession(double baseDepthMm)
    {
        BaseDepthMm = Math.Abs(baseDepthMm);
        _depths.Add(BaseDepthMm);
    }

    public double BaseDepthMm { get; }

    /// <summary>Total depth of the last pass sent, positive.</summary>
    public double CurrentDepthMm => _depths[^1];

    /// <summary>Extra depth relative to the original program for the next pass.</summary>
    public double ExtraFor(double stepMm) => CurrentDepthMm + Math.Abs(stepMm) - BaseDepthMm;

    public double NextDepth(double stepMm) => CurrentDepthMm + Math.Abs(stepMm);

    public IReadOnlyList<double> Depths => _depths;

    /// <summary>Records that a pass at <paramref name="stepMm"/> deeper than the last was sent.</summary>
    public void Record(double stepMm) => _depths.Add(NextDepth(stepMm));

    public string History => string.Join(" → ", _depths.Select(d => d.ToString("0.00", CultureInfo.GetCultureInfo("pt-BR")))) + " mm";
}
