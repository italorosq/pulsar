using System.Globalization;
using System.Text.RegularExpressions;
using Pulsar.Core.Geometry;

namespace Pulsar.Core.GCode;

/// <summary>Transforms absolute XY motion for a prepared board face.</summary>
public static class BoardGCodeTransform
{
    private static readonly Regex Word = new(
        @"(?<letter>[XYIJ])\s*(?<value>[+-]?(?:\d+\.?\d*|\.\d+))",
        RegexOptions.Compiled | RegexOptions.IgnoreCase);

    private static readonly Regex Motion = new(
        @"\bG\s*(?<code>[0123])\b",
        RegexOptions.Compiled | RegexOptions.IgnoreCase);

    public static IReadOnlyList<string> Apply(
        IReadOnlyList<string> lines,
        BoardTransform transform)
    {
        var output = new List<string>(lines.Count);
        double currentX = 0;
        double currentY = 0;

        foreach (var line in lines)
        {
            var motion = Motion.Match(line);
            if (!motion.Success)
            {
                output.Add(line);
                continue;
            }

            var words = Word.Matches(line).Cast<Match>().ToArray();
            if (words.Any(word =>
                char.ToUpperInvariant(word.Groups["letter"].Value[0]) is 'I' or 'J'))
            {
                throw new InvalidOperationException(
                    "A transformação de duas faces exige arcos sem I/J ou a conversão prévia para segmentos lineares.");
            }

            var x = Find(words, 'X');
            var y = Find(words, 'Y');

            if (x is null && y is null)
            {
                output.Add(line);
                continue;
            }

            double targetX = WordValue(x) ?? currentX;
            double targetY = WordValue(y) ?? currentY;
            PointMm transformed = transform.Transform(new PointMm(targetX, targetY));
            string updated = Replace(line, x, transformed.X);
            updated = Replace(updated, Word.Matches(updated).Cast<Match>().FirstOrDefault(m =>
                char.ToUpperInvariant(m.Groups["letter"].Value[0]) == 'Y'), transformed.Y);
            if (x is null) updated = AppendWord(updated, 'X', transformed.X);
            if (y is null) updated = AppendWord(updated, 'Y', transformed.Y);

            currentX = targetX;
            currentY = targetY;
            output.Add(updated);
        }

        return output;
    }

    private static Match? Find(IReadOnlyList<Match> words, char letter) =>
        words.LastOrDefault(word =>
            char.ToUpperInvariant(word.Groups["letter"].Value[0]) == letter);

    private static double? WordValue(Match? match) =>
        match is not null && double.TryParse(
            match.Groups["value"].Value,
            NumberStyles.Float,
            CultureInfo.InvariantCulture,
            out double value)
            ? value
            : null;

    private static string Replace(string line, Match? match, double value)
    {
        if (match is null) return line;
        string replacement = match.Groups["letter"].Value
            + value.ToString("0.######", CultureInfo.InvariantCulture);
        return line[..match.Index] + replacement + line[(match.Index + match.Length)..];
    }

    private static string AppendWord(string line, char letter, double value)
    {
        int comment = line.IndexOf(';');
        string word = $" {letter}{value.ToString("0.######", CultureInfo.InvariantCulture)}";
        return comment < 0
            ? line + word
            : line[..comment] + word + line[comment..];
    }
}
