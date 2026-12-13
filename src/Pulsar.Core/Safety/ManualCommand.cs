using System.Text.RegularExpressions;

namespace Pulsar.Core.Safety;

/// <summary>Facts about a command typed by the operator.</summary>
public static class ManualCommand
{
    // G10 (offsets), G92/G92.1, G43.1/G49 (tool length), G54–G59 (other work system) and $RST.
    private static readonly Regex ZeroChanging = new(
        @"(?<![A-Za-z])G0*(10|92(\.\d)?|43\.1|49|5[4-9](\.\d)?)(?![\d.])|^\s*\$RST",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    public static bool ChangesZero(string line) => ZeroChanging.IsMatch(line);
}
