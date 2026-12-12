using System.Globalization;

namespace Pulsar.Core.Probing;

/// <summary>
/// GRBL's answer to a probe cycle: <c>[PRB:x,y,z:s]</c>. The position is in MACHINE coordinates
/// and <c>s</c> is 1 when the probe touched, 0 when the cycle ran its whole distance without contact
/// (only possible with <c>G38.3</c>/<c>G38.5</c>; <c>G38.2</c> alarms instead).
/// </summary>
public readonly record struct PrbReport(MachinePoint Position, bool Touched)
{
    private const string Prefix = "[PRB:";

    /// <summary>
    /// Parses one line. Extra axes (A, B, ...) after Z are accepted and ignored.
    /// </summary>
    /// <returns>False for anything that is not a well formed PRB report.</returns>
    public static bool TryParse(string? line, out PrbReport report)
    {
        report = default;
        if (line is null) return false;

        string text = line.Trim();
        if (!text.StartsWith(Prefix, StringComparison.Ordinal) || !text.EndsWith(']')) return false;

        string body = text[Prefix.Length..^1];
        int colon = body.LastIndexOf(':');
        if (colon <= 0 || colon == body.Length - 1) return false;

        string flag = body[(colon + 1)..];
        bool touched;
        if (flag == "1") touched = true;
        else if (flag == "0") touched = false;
        else return false;

        string[] axes = body[..colon].Split(',');
        if (axes.Length < 3) return false;

        var values = new double[3];
        for (int i = 0; i < 3; i++)
        {
            if (!double.TryParse(axes[i], NumberStyles.Float, CultureInfo.InvariantCulture, out values[i])
                || !double.IsFinite(values[i]))
            {
                return false;
            }
        }

        for (int i = 3; i < axes.Length; i++)
        {
            if (!double.TryParse(axes[i], NumberStyles.Float, CultureInfo.InvariantCulture, out _)) return false;
        }

        report = new PrbReport(new MachinePoint(values[0], values[1], values[2]), touched);
        return true;
    }

    public static PrbReport Parse(string line) =>
        TryParse(line, out var report)
            ? report
            : throw new FormatException($"Resposta de probe malformada: '{line}'.");

    public string Format() => string.Create(
        CultureInfo.InvariantCulture,
        $"[PRB:{Position.X:0.000},{Position.Y:0.000},{Position.Z:0.000}:{(Touched ? 1 : 0)}]");
}
