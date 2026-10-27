using System.Globalization;
using Pulsar.Core.Geometry;

namespace Pulsar.Core.Excellon;

/// <summary>
/// Parses an Excellon drill file. Handles the KiCad 10 dialect (header with FMAT/METRIC and
/// decimal coordinates) and the older fixed-format files by assuming 3.3 metric or 2.4 inch,
/// which is reported as a diagnostic.
/// </summary>
public sealed class ExcellonParser
{
    private readonly DrillProgram _program = new();
    private readonly HashSet<string> _warned = new(StringComparer.Ordinal);

    private bool _metric = true;
    private bool _absolute = true;
    private int _selectedTool;
    private double _x;
    private double _y;

    private ExcellonParser()
    {
    }

    public static DrillProgram Parse(string text)
    {
        var parser = new ExcellonParser();
        parser.Run(text);
        return parser._program;
    }

    public static DrillProgram ParseFile(string path) => Parse(File.ReadAllText(path));

    private void Run(string text)
    {
        foreach (var raw in text.Split('\n'))
        {
            string line = raw.Trim();
            if (line.Length == 0) continue;

            if (line.StartsWith(';'))
            {
                ParseComment(line);
                continue;
            }

            if (line == "%" || line == "M95")
            {
                continue;
            }

            if (line.StartsWith("M48", StringComparison.Ordinal))
            {
                continue;
            }

            if (line.StartsWith("METRIC", StringComparison.Ordinal)) { _metric = true; continue; }
            if (line.StartsWith("INCH", StringComparison.Ordinal)) { _metric = false; continue; }
            if (line.StartsWith("FMAT", StringComparison.Ordinal)) continue;
            if (line.StartsWith("VER", StringComparison.Ordinal)) continue;

            if (TryParseToolDefinition(line)) continue;

            if (line.StartsWith('T') && !line.Contains('X') && !line.Contains('Y'))
            {
                string digits = new(line.Skip(1).TakeWhile(char.IsDigit).ToArray());
                if (int.TryParse(digits, out int tool)) _selectedTool = tool;
                continue;
            }

            if (line.StartsWith("M30", StringComparison.Ordinal) ||
                line.StartsWith("M00", StringComparison.Ordinal) ||
                line.StartsWith("M02", StringComparison.Ordinal))
            {
                break;
            }

            if (line.StartsWith("M15", StringComparison.Ordinal) ||
                line.StartsWith("M16", StringComparison.Ordinal) ||
                line.StartsWith("M17", StringComparison.Ordinal))
            {
                Warn("Routed slots (M15/M16/M17) are not supported; ignored.");
                continue;
            }

            if (line.Contains('X') || line.Contains('Y')) ParseCoordinateLine(line);
        }
    }

    private void ParseComment(string line)
    {
        // ; #@! TF.FileFunction,Plated,1,2,PTH
        int index = line.IndexOf("TF.FileFunction", StringComparison.Ordinal);
        if (index >= 0)
        {
            string value = line[(index + "TF.FileFunction".Length)..].TrimStart(',', ' ');
            _program.FileFunction = value;
            _program.Plated = !value.StartsWith("NonPlated", StringComparison.OrdinalIgnoreCase);
        }

        // ; FORMAT={3:3/ absolute / metric / decimal}
        if (line.Contains("FORMAT=", StringComparison.OrdinalIgnoreCase))
        {
            string format = line[(line.IndexOf('=') + 1)..].Trim('{', '}', ' ');
            if (format.Contains("inch", StringComparison.OrdinalIgnoreCase)) _metric = false;
            if (format.Contains("metric", StringComparison.OrdinalIgnoreCase)) _metric = true;
        }
    }

    private bool TryParseToolDefinition(string line)
    {
        // T1C0.800
        if (line.Length < 4 || line[0] != 'T') return false;

        int i = 1;
        while (i < line.Length && char.IsDigit(line[i])) i++;
        if (i == 1 || i >= line.Length) return false;
        if (char.ToUpperInvariant(line[i]) != 'C') return false;

        string numberText = line.Substring(1, i - 1);
        string diameterText = line.Substring(i + 1);

        if (!int.TryParse(numberText, NumberStyles.Integer, CultureInfo.InvariantCulture, out int number)) return false;
        if (!double.TryParse(diameterText, NumberStyles.Float, CultureInfo.InvariantCulture, out double diameter))
        {
            Warn($"Tool T{number} has an unreadable diameter '{diameterText}'.");
            return true;
        }

        _program.Tools.RemoveAll(t => t.Number == number);
        _program.Tools.Add(new DrillTool
        {
            Number = number,
            DiameterMm = _metric ? diameter : diameter * 25.4,
        });

        return true;
    }

    private void ParseCoordinateLine(string line)
    {
        var words = new List<(char Letter, double Value)>();

        int i = 0;
        while (i < line.Length)
        {
            char c = char.ToUpperInvariant(line[i]);
            if (c is not ('X' or 'Y' or 'G' or 'R'))
            {
                i++;
                continue;
            }

            i++;
            int start = i;
            while (i < line.Length && (char.IsDigit(line[i]) || line[i] is '-' or '+' or '.')) i++;

            string number = line[start..i];
            if (number.Length == 0) continue;

            if (c == 'G')
            {
                if (int.TryParse(number, out int g))
                {
                    if (g == 90) _absolute = true;
                    else if (g == 91) _absolute = false;
                    else if (g == 85) words.Add(('G', 85));
                }

                continue;
            }

            words.Add((c, ParseCoordinate(number)));
        }

        bool isSlot = words.Any(w => w.Letter == 'G' && Math.Abs(w.Value - 85) < 0.0001);
        var xs = words.Where(w => w.Letter == 'X').Select(w => w.Value).ToList();
        var ys = words.Where(w => w.Letter == 'Y').Select(w => w.Value).ToList();

        if (xs.Count == 0 && ys.Count == 0) return;

        if (isSlot)
        {
            if (xs.Count < 2 || ys.Count < 2)
            {
                Warn("A G85 slot needs two X/Y pairs; ignored.");
                return;
            }

            var start = new PointMm(xs[0], ys[0]);
            var end = new PointMm(xs[1], ys[1]);
            _program.Slots.Add(new DrillSlot(_selectedTool, start, end));
            _x = end.X;
            _y = end.Y;
            return;
        }

        double x = _absolute ? (xs.Count > 0 ? xs[^1] : _x) : _x + (xs.Count > 0 ? xs[^1] : 0);
        double y = _absolute ? (ys.Count > 0 ? ys[^1] : _y) : _y + (ys.Count > 0 ? ys[^1] : 0);

        if (_selectedTool == 0)
        {
            Warn("A drill hit appeared before any tool was selected.");
            return;
        }

        if (_program.Tools.All(t => t.Number != _selectedTool))
        {
            Warn($"A drill hit used undefined tool T{_selectedTool}.");
            return;
        }

        _program.Hits.Add(new DrillHit(_selectedTool, new PointMm(x, y)));
        _x = x;
        _y = y;
    }

    private double ParseCoordinate(string text)
    {
        if (text.Contains('.'))
        {
            return double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out double value)
                ? (_metric ? value : value * 25.4)
                : 0;
        }

        // Fixed format without a decimal point: 3.3 metric, 2.4 inch.
        Warn("Fixed-format coordinates without a decimal point; assuming 3.3 metric or 2.4 inch.");

        if (!long.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out long raw)) return 0;

        double scale = _metric ? 1000.0 : 10000.0;
        double millimetres = raw / scale;
        return _metric ? millimetres : millimetres * 25.4;
    }

    private void Warn(string message)
    {
        if (_warned.Add(message)) _program.Diagnostics.Add(message);
    }
}

