using System.Globalization;
using System.Text;
using Pulsar.Core.Cam;

namespace Pulsar.Core.GCode;

public sealed record GCodeOptions
{
    public double SafeZMm { get; init; } = 5.0;
    public bool UseToolChanges { get; init; } = true;
    /// <summary>
    /// Emit M3/M5. Off for the TTC450: its spindle is switched by hand, so the program only carries a
    /// comment with the suggested speed.
    /// </summary>
    public bool UseSpindle { get; init; } = true;

    /// <summary>
    /// The first tool is already in the collet and zeroed when the file starts (the sequence asks for
    /// it between files), so only the later operations get an M6.
    /// </summary>
    public bool SkipFirstToolChange { get; init; }
    public string ProgramName { get; init; } = "Pulsar";

    /// <summary>Fixed for reproducible output; defaults to now.</summary>
    public DateTimeOffset? GeneratedAt { get; init; }
}

/// <summary>
/// Writes the job as plain GRBL G-code: millimetres, absolute, one operation per tool, with a
/// retract after every cut. Numbers always use a dot, whatever the machine's locale.
/// </summary>
public static class GCodeWriter
{
    public static string Write(IReadOnlyList<Operation> operations, GCodeOptions options)
    {
        var text = new StringBuilder();

        text.AppendLine($"; Pulsar - {options.ProgramName}");
        var generated = options.GeneratedAt ?? DateTimeOffset.Now;
        text.AppendLine($"; generated {generated:yyyy-MM-dd HH:mm}");
        text.AppendLine("G21 ; millimetres");
        text.AppendLine("G90 ; absolute");
        text.AppendLine("G17 ; XY plane");
        text.AppendLine("G94 ; feed per minute");
        text.AppendLine($"G0 Z{N(options.SafeZMm)}");
        text.AppendLine();

        bool firstOperation = true;
        foreach (var operation in operations)
        {
            text.AppendLine($"; {operation.Name} - {operation.Tool}");

            if (options.UseToolChanges && operation.Tool.Number > 0 && !(firstOperation && options.SkipFirstToolChange))
            {
                text.AppendLine($"T{operation.Tool.Number} M6");
            }

            firstOperation = false;

            if (options.UseSpindle)
            {
                text.AppendLine($"M3 S{operation.Tool.Rpm}");
                text.AppendLine("G4 P2");
            }
            else
            {
                text.AppendLine($"; spindle manual: ligue a ~{operation.Tool.Rpm} rpm");
            }

            foreach (var path in operation.Paths)
            {
                if (path.Points.Count == 0) continue;

                var first = path.Points[0];
                text.AppendLine($"G0 X{N(first.X)} Y{N(first.Y)}");
                text.AppendLine($"G1 Z{N(path.DepthMm)} F{N(path.PlungeMmMin)}");

                for (int i = 1; i < path.Points.Count; i++)
                {
                    var point = path.Points[i];
                    text.AppendLine($"G1 X{N(point.X)} Y{N(point.Y)} F{N(path.FeedMmMin)}");
                }

                text.AppendLine($"G0 Z{N(path.SafeZMm)}");
            }

            if (options.UseSpindle) text.AppendLine("M5");
            text.AppendLine();
        }

        text.AppendLine($"G0 Z{N(options.SafeZMm)}");
        text.AppendLine("M30");

        return text.ToString();
    }

    private static string N(double value) => value.ToString("0.####", CultureInfo.InvariantCulture);
}

