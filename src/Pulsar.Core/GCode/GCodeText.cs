using System.Globalization;
using System.Text.RegularExpressions;

namespace Pulsar.Core.GCode;

/// <summary>
/// A word of a G-code block: its letter, its numeric parameter, and the span it occupies in the
/// line, so one value can be rewritten without disturbing the feed, the comments or the order of
/// the words.
/// </summary>
internal readonly record struct GCodeWord(char Letter, double Value, int Start, int Length)
{
    public bool Is(char letter) => Letter == char.ToUpperInvariant(letter);
}

/// <summary>
/// Text-level reading of G-code lines, shared by <see cref="GCodeSanitizer"/> and
/// <see cref="LevelingTransform"/>. It answers only "which words does this line have and where do
/// they sit"; it never models the machine. Comments are blanked out with spaces of the same
/// length, so every index found here can be used to edit the original line.
/// </summary>
internal static class GCodeText
{
    /// <summary>A letter followed by a number, with the sign and the dot anywhere they are legal.</summary>
    private static readonly Regex WordPattern = new(
        @"([A-Za-z])\s*([+-]?(?:\d+\.?\d*|\.\d+))",
        RegexOptions.Compiled);

    public static bool Nearly(double a, double b) => Math.Abs(a - b) < 1e-9;

    /// <summary>
    /// The line with every comment replaced by spaces: parenthesized comments (an unclosed one
    /// runs to the end of the line, as it does for the parser) and everything from a semicolon on.
    /// </summary>
    public static string MaskComments(string line)
    {
        var chars = line.ToCharArray();
        bool inComment = false;

        for (int i = 0; i < chars.Length; i++)
        {
            char c = chars[i];

            if (inComment)
            {
                if (c == ')')
                {
                    inComment = false;
                }

                chars[i] = ' ';
                continue;
            }

            if (c == '(')
            {
                inComment = true;
                chars[i] = ' ';
                continue;
            }

            if (c == ';')
            {
                for (int j = i; j < chars.Length; j++)
                {
                    chars[j] = ' ';
                }

                break;
            }
        }

        return new string(chars);
    }

    /// <summary>The words of the line outside its comments, in the order they appear.</summary>
    public static IReadOnlyList<GCodeWord> Words(string line)
    {
        var words = new List<GCodeWord>();

        foreach (Match match in WordPattern.Matches(MaskComments(line)))
        {
            if (!double.TryParse(
                    match.Groups[2].Value,
                    NumberStyles.Float,
                    CultureInfo.InvariantCulture,
                    out double value))
            {
                continue;
            }

            words.Add(new GCodeWord(
                char.ToUpperInvariant(match.Groups[1].Value[0]),
                value,
                match.Index,
                match.Length));
        }

        return words;
    }

    /// <summary>The parameter of a word, or null when the line does not name it. The last one wins,
    /// as it does for the parser.</summary>
    public static double? ValueOf(IReadOnlyList<GCodeWord> words, char letter)
    {
        for (int i = words.Count - 1; i >= 0; i--)
        {
            if (words[i].Is(letter))
            {
                return words[i].Value;
            }
        }

        return null;
    }

    public static bool AnyCode(IReadOnlyList<GCodeWord> words, char letter, double value) =>
        words.Any(word => word.Is(letter) && Nearly(word.Value, value));

    /// <summary>The line with one word's text replaced; everything else is kept character for
    /// character.</summary>
    public static string Replace(string line, GCodeWord word, string text) =>
        line.Remove(word.Start, word.Length).Insert(word.Start, text);

    /// <summary>
    /// A coordinate as G-code has to carry it: invariant culture (never a decimal comma), at most
    /// three decimals - the precision the Pulsar.Grbl writer uses - and never a negative zero.
    /// </summary>
    public static string Format(double value)
    {
        if (Math.Abs(value) < 0.0005)
        {
            value = 0;
        }

        return value.ToString("0.###", CultureInfo.InvariantCulture);
    }
}
