using System.Globalization;
using System.Text.RegularExpressions;
using Pulsar.Core.Geometry;

namespace Pulsar.Core.Gerber;

/// <summary>
/// Parses a Gerber X2 file into objects (flashes, strokes and regions). The coordinate format,
/// polarity, step-repeat and aperture macros are honoured; anything unsupported is reported as
/// a diagnostic instead of throwing.
/// </summary>
public sealed class GerberParser
{
    private static readonly Regex FormatPattern = new(@"^FS([LT]?)([AI])(?:X(\d)(\d))?(?:Y(\d)(\d))?$",
        RegexOptions.CultureInvariant);

    private readonly GerberDocument _doc = new();
    private readonly Dictionary<int, GerberAperture> _apertures = new();
    private readonly Dictionary<string, ApertureMacro> _macros = new(StringComparer.Ordinal);
    private readonly HashSet<string> _warned = new(StringComparer.Ordinal);

    private CoordinateFormat _format = new(4, 6, 4, 6, Incremental: false, TrailingOmitted: false);
    private double _x;
    private double _y;
    private GerberAperture? _aperture;
    private int _operation = 2;
    private int _interpolation = 1;
    private GerberPolarity _polarity = GerberPolarity.Dark;
    private bool _region;
    private List<PointMm>? _contour;
    private List<List<PointMm>>? _regionContours;
    private bool _multiQuadrant = true;

    private StepRepeat? _stepRepeat;
    private int _stepRepeatStart;

    private GerberParser()
    {
    }

    public static GerberDocument Parse(string text)
    {
        var parser = new GerberParser();
        parser.Run(text);
        return parser._doc;
    }

    public static GerberDocument ParseFile(string path) => Parse(File.ReadAllText(path));

    private void Run(string text)
    {
        int i = 0;
        while (i < text.Length)
        {
            if (char.IsWhiteSpace(text[i]))
            {
                i++;
                continue;
            }

            if (text[i] == '%')
            {
                int end = text.IndexOf('%', i + 1);
                if (end < 0)
                {
                    Warn("Gerber ended inside an extended command.");
                    break;
                }

                HandleExtendedBlock(text.Substring(i + 1, end - i - 1));
                i = end + 1;
                continue;
            }

            int terminator = text.IndexOf('*', i);
            if (terminator < 0)
            {
                Warn("Gerber ended without a terminating '*'.");
                break;
            }

            string block = text.Substring(i, terminator - i).Trim();
            if (block.Length > 0) HandleData(block);
            i = terminator + 1;
        }

        FlushStepRepeat();
        EndRegionIfOpen();
    }

    private void HandleExtendedBlock(string block)
    {
        var parts = block.Split('*');

        for (int i = 0; i < parts.Length; i++)
        {
            string command = parts[i].Trim();
            if (command.Length == 0) continue;

            if (command.StartsWith("AM", StringComparison.Ordinal))
            {
                string name = command.Substring(2).Trim();
                var body = new List<string>();
                for (int k = i + 1; k < parts.Length; k++)
                {
                    if (parts[k].Trim().Length > 0) body.Add(parts[k]);
                }

                _macros[name] = ApertureMacro.Parse(name, body);
                return;
            }

            HandleExtended(command);
        }
    }

    private void HandleExtended(string command)
    {
        if (command.StartsWith("FS", StringComparison.Ordinal))
        {
            ParseFormat(command);
            return;
        }

        if (command.StartsWith("MO", StringComparison.Ordinal))
        {
            _doc.Units = command.Contains("IN", StringComparison.OrdinalIgnoreCase)
                ? GerberUnits.Inches
                : GerberUnits.Millimetres;
            return;
        }

        if (command.StartsWith("AD", StringComparison.Ordinal))
        {
            ParseAperture(command);
            return;
        }

        if (command.StartsWith("LP", StringComparison.Ordinal))
        {
            _polarity = command.EndsWith("C", StringComparison.OrdinalIgnoreCase)
                ? GerberPolarity.Clear
                : GerberPolarity.Dark;
            return;
        }

        if (command.StartsWith("SR", StringComparison.Ordinal))
        {
            ParseStepRepeat(command);
            return;
        }

        if (command.StartsWith("TF.", StringComparison.Ordinal) ||
            command.StartsWith("TA.", StringComparison.Ordinal) ||
            command.StartsWith("TO.", StringComparison.Ordinal))
        {
            ParseAttribute(command);
            return;
        }

        if (command.StartsWith("AB", StringComparison.Ordinal))
        {
            Warn("Aperture blocks (AB) are not supported; ignored.");
            return;
        }

        // TD, IN, LN and other attributes do not affect geometry.
    }

    private void ParseFormat(string command)
    {
        var match = FormatPattern.Match(command);
        if (!match.Success)
        {
            Warn($"Unrecognised coordinate format '{command}'; assuming 4.6 absolute millimetres.");
            return;
        }

        bool trailing = match.Groups[1].Value == "T";
        bool incremental = match.Groups[2].Value == "I";

        int xInt = match.Groups[3].Success ? int.Parse(match.Groups[3].Value, CultureInfo.InvariantCulture) : 4;
        int xDec = match.Groups[4].Success ? int.Parse(match.Groups[4].Value, CultureInfo.InvariantCulture) : 6;
        int yInt = match.Groups[5].Success ? int.Parse(match.Groups[5].Value, CultureInfo.InvariantCulture) : xInt;
        int yDec = match.Groups[6].Success ? int.Parse(match.Groups[6].Value, CultureInfo.InvariantCulture) : xDec;

        _format = new CoordinateFormat(xInt, xDec, yInt, yDec, incremental, trailing);
    }

    private void ParseAperture(string command)
    {
        // ADD<code><template>[,<params separated by X>]
        string body = command.Substring(2);
        if (body.Length == 0 || body[0] != 'D')
        {
            Warn($"Unrecognised aperture definition '{command}'.");
            return;
        }

        body = body.Substring(1);
        int digits = 0;
        while (digits < body.Length && char.IsDigit(body[digits])) digits++;

        if (digits == 0 || !int.TryParse(body.Substring(0, digits), out int code))
        {
            Warn($"Aperture without a code: '{command}'.");
            return;
        }

        string rest = body.Substring(digits);
        int comma = rest.IndexOf(',');
        string template = comma >= 0 ? rest.Substring(0, comma) : rest;
        string parameterText = comma >= 0 ? rest.Substring(comma + 1) : string.Empty;

        var parameters = new List<double>();
        if (parameterText.Length > 0)
        {
            foreach (var token in parameterText.Split('X'))
            {
                if (double.TryParse(token, NumberStyles.Float, CultureInfo.InvariantCulture, out double value))
                {
                    parameters.Add(value);
                }
                else
                {
                    Warn($"Aperture D{code}: parameter '{token}' is not a number.");
                }
            }
        }

        PolygonSet? macroShape = null;
        if (!IsStandardTemplate(template))
        {
            if (_macros.TryGetValue(template, out var macro))
            {
                macroShape = macro.Build(parameters, Warn);
            }
            else
            {
                Warn($"Aperture D{code} uses unknown macro '{template}'.");
                macroShape = PolygonSet.Empty;
            }
        }

        _apertures[code] = new GerberAperture
        {
            Code = code,
            Template = template,
            Parameters = parameters.ToArray(),
            MacroShape = macroShape,
        };
    }

    private static bool IsStandardTemplate(string template) =>
        template.ToUpperInvariant() is "C" or "R" or "O" or "P";

    private void ParseStepRepeat(string command)
    {
        if (command.Length <= 2)
        {
            FlushStepRepeat();
            return;
        }

        var values = new Dictionary<char, double>();
        string body = command.Substring(2);
        int i = 0;
        while (i < body.Length)
        {
            char key = char.ToUpperInvariant(body[i]);
            i++;
            int start = i;
            while (i < body.Length && (char.IsDigit(body[i]) || body[i] is '-' or '+' or '.')) i++;
            if (start == i) continue;

            if (double.TryParse(body[start..i], NumberStyles.Float, CultureInfo.InvariantCulture, out double value))
            {
                values[key] = value;
            }
        }

        int nx = (int)Math.Max(1, values.GetValueOrDefault('X', 1));
        int ny = (int)Math.Max(1, values.GetValueOrDefault('Y', 1));
        double dx = ToMillimetres(values.GetValueOrDefault('I', 0));
        double dy = ToMillimetres(values.GetValueOrDefault('J', 0));

        FlushStepRepeat();
        _stepRepeat = new StepRepeat(nx, ny, dx, dy);
        _stepRepeatStart = _doc.Objects.Count;
    }

    private void FlushStepRepeat()
    {
        if (_stepRepeat is not { } repeat) return;

        var originals = _doc.Objects.Skip(_stepRepeatStart).ToList();

        for (int ix = 0; ix < repeat.CountX; ix++)
        {
            for (int iy = 0; iy < repeat.CountY; iy++)
            {
                if (ix == 0 && iy == 0) continue;

                double dx = ix * repeat.StepX;
                double dy = iy * repeat.StepY;
                foreach (var obj in originals)
                {
                    _doc.Objects.Add(Translate(obj, dx, dy));
                }
            }
        }

        _stepRepeat = null;
    }

    private void ParseAttribute(string command)
    {
        // TF.FileFunction,Copper,L1,Top
        int dot = command.IndexOf('.');
        int comma = command.IndexOf(',');
        if (dot < 0 || comma < 0 || comma < dot) return;

        string key = command.Substring(dot + 1, comma - dot - 1);
        string value = command.Substring(comma + 1);
        _doc.FileAttributes[key] = value;
    }

    private void HandleData(string block)
    {
        if (block.StartsWith("G04", StringComparison.OrdinalIgnoreCase)) return;

        double? nx = null, ny = null, iOffset = null, jOffset = null;
        int? operation = null;
        int? aperture = null;
        bool regionStart = false, regionEnd = false;

        int p = 0;
        while (p < block.Length)
        {
            if (!char.IsLetter(block[p]))
            {
                p++;
                continue;
            }

            char letter = char.ToUpperInvariant(block[p]);
            p++;
            int start = p;
            while (p < block.Length && (char.IsDigit(block[p]) || block[p] is '-' or '+' or '.')) p++;
            string number = block[start..p];

            switch (letter)
            {
                case 'G':
                {
                    if (!int.TryParse(number, NumberStyles.Integer, CultureInfo.InvariantCulture, out int g)) break;

                    switch (g)
                    {
                        case 1: _interpolation = 1; break;
                        case 2: _interpolation = 2; break;
                        case 3: _interpolation = 3; break;
                        case 36: regionStart = true; break;
                        case 37: regionEnd = true; break;
                        case 70: _doc.Units = GerberUnits.Inches; break;
                        case 71: _doc.Units = GerberUnits.Millimetres; break;
                        case 74: _multiQuadrant = false; break;
                        case 75: _multiQuadrant = true; break;
                        case 91: _format = _format with { Incremental = true }; break;
                        case 90: _format = _format with { Incremental = false }; break;
                    }

                    break;
                }

                case 'X': nx = ParseCoordinate(number, _format.XDecimals); break;
                case 'Y': ny = ParseCoordinate(number, _format.YDecimals); break;
                case 'I': iOffset = ParseCoordinate(number, _format.XDecimals); break;
                case 'J': jOffset = ParseCoordinate(number, _format.YDecimals); break;

                case 'D':
                {
                    if (!int.TryParse(number, NumberStyles.Integer, CultureInfo.InvariantCulture, out int d)) break;

                    if (d >= 10) aperture = d;
                    else if (d is 1 or 2 or 3) operation = d;
                    break;
                }

                case 'M':
                    // M00/M01/M02 end the drawing; nothing to do.
                    break;
            }
        }

        if (regionStart) StartRegion();
        if (aperture is int code) SelectAperture(code);

        if (nx.HasValue || ny.HasValue || operation.HasValue)
        {
            ExecuteMove(nx, ny, iOffset, jOffset, operation ?? _operation);
        }

        if (regionEnd) EndRegion();
    }

    private void SelectAperture(int code)
    {
        if (_apertures.TryGetValue(code, out var aperture))
        {
            _aperture = aperture;
        }
        else
        {
            Warn($"Aperture D{code} was selected but never defined.");
            _aperture = null;
        }
    }

    private void ExecuteMove(double? nx, double? ny, double? iOffset, double? jOffset, int operation)
    {
        double tx = nx.HasValue ? (_format.Incremental ? _x + nx.Value : nx.Value) : _x;
        double ty = ny.HasValue ? (_format.Incremental ? _y + ny.Value : ny.Value) : _y;

        var start = new PointMm(_x, _y);
        var end = new PointMm(tx, ty);

        switch (operation)
        {
            case 1:
                if (_region) AddRegionSegment(start, end, iOffset ?? 0, jOffset ?? 0);
                else AddStroke(start, end, iOffset ?? 0, jOffset ?? 0);

                _operation = 1;
                break;

            case 2:
                if (_region) BreakRegionContour(end);
                _operation = 2;
                break;

            case 3:
                Flash(end);
                _operation = 3;
                break;

            default:
                _operation = operation;
                break;
        }

        _x = tx;
        _y = ty;
    }

    private void AddStroke(PointMm start, PointMm end, double iOffset, double jOffset)
    {
        if (_aperture is null)
        {
            Warn("A draw command has no aperture selected.");
            return;
        }

        double width = _aperture.StrokeWidthMm;
        if (width <= 0)
        {
            Warn($"Aperture D{_aperture.Code} cannot be used to draw a line.");
            width = 0.1;
        }

        var points = new List<PointMm> { start };

        if (_interpolation == 1)
        {
            if (start != end) points.Add(end);
            else return; // a zero-length line would only be a dot, which Gerber does not draw here
        }
        else
        {
            points.AddRange(ArcPoints(start, end, iOffset, jOffset));
        }

        var stroke = new GerberStroke { WidthMm = width, Polarity = _polarity };
        stroke.Points.AddRange(points);
        _doc.Objects.Add(stroke);
    }

    private void Flash(PointMm at)
    {
        if (_aperture is null)
        {
            Warn("A flash command has no aperture selected.");
            return;
        }

        _doc.Objects.Add(new GerberFlash { At = at, Aperture = _aperture, Polarity = _polarity });
    }

    private void StartRegion()
    {
        if (_region) return;

        _region = true;
        _regionContours = new List<List<PointMm>>();
        _contour = new List<PointMm> { new(_x, _y) };
    }

    private void BreakRegionContour(PointMm at)
    {
        if (!_region) return;

        if (_contour is { Count: >= 3 })
        {
            _regionContours!.Add(_contour);
        }

        _contour = new List<PointMm> { at };
    }

    private void AddRegionSegment(PointMm start, PointMm end, double iOffset, double jOffset)
    {
        if (!_region || _contour is null) return;

        if (_contour.Count == 0) _contour.Add(start);

        if (_interpolation == 1)
        {
            _contour.Add(end);
        }
        else
        {
            _contour.AddRange(ArcPoints(start, end, iOffset, jOffset));
        }
    }

    private void EndRegion()
    {
        if (!_region) return;

        if (_contour is { Count: >= 3 })
        {
            _regionContours!.Add(_contour);
        }

        if (_regionContours is { Count: > 0 })
        {
            var region = new GerberRegion { Polarity = _polarity };
            region.Contours.AddRange(_regionContours);
            _doc.Objects.Add(region);
        }

        ResetRegion();
    }

    private void EndRegionIfOpen()
    {
        if (_region) EndRegion();
    }

    private void ResetRegion()
    {
        _region = false;
        _contour = null;
        _regionContours = null;
    }

    private IEnumerable<PointMm> ArcPoints(PointMm start, PointMm end, double iOffset, double jOffset)
    {
        var centre = new PointMm(start.X + iOffset, start.Y + jOffset);
        double radius = centre.DistanceTo(start);

        if (radius <= 1e-9)
        {
            Warn("An arc has a zero radius; drawn as a straight line.");
            yield return end;
            yield break;
        }

        double startAngle = Math.Atan2(start.Y - centre.Y, start.X - centre.X);
        double endAngle = Math.Atan2(end.Y - centre.Y, end.X - centre.X);
        bool clockwise = _interpolation == 2;

        if (_multiQuadrant)
        {
            if (clockwise)
            {
                while (endAngle >= startAngle) endAngle -= 2 * Math.PI;
            }
            else
            {
                while (endAngle <= startAngle) endAngle += 2 * Math.PI;
            }
        }
        else
        {
            // Single quadrant: the sweep is at most 90 degrees, in the commanded direction.
            double sweep = endAngle - startAngle;
            if (clockwise && sweep > 0) endAngle -= 2 * Math.PI;
            if (!clockwise && sweep < 0) endAngle += 2 * Math.PI;
        }

        double totalSweep = Math.Abs(endAngle - startAngle);
        int steps = Math.Max(4, (int)Math.Ceiling(totalSweep / (2 * Math.PI) * 128));

        for (int i = 1; i <= steps; i++)
        {
            double angle = startAngle + (endAngle - startAngle) * i / steps;
            yield return new PointMm(centre.X + radius * Math.Cos(angle), centre.Y + radius * Math.Sin(angle));
        }
    }

    private double ParseCoordinate(string text, int decimals)
    {
        if (text.Length == 0) return 0;

        if (_format.TrailingOmitted)
        {
            Warn("Trailing-zero-omitted coordinates are read as if leading zeros were omitted.");
        }

        if (!double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out double raw))
        {
            Warn($"Coordinate '{text}' is not a number.");
            return 0;
        }

        double value = raw / Math.Pow(10, decimals);
        return ToMillimetres(value);
    }

    private double ToMillimetres(double valueInFileUnits) =>
        _doc.Units == GerberUnits.Inches ? valueInFileUnits * 25.4 : valueInFileUnits;

    private static GerberObject Translate(GerberObject obj, double dx, double dy)
    {
        switch (obj)
        {
            case GerberFlash flash:
                return new GerberFlash
                {
                    At = new PointMm(flash.At.X + dx, flash.At.Y + dy),
                    Aperture = flash.Aperture,
                    Polarity = flash.Polarity,
                };

            case GerberStroke stroke:
            {
                var copy = new GerberStroke { WidthMm = stroke.WidthMm, Polarity = stroke.Polarity };
                copy.Points.AddRange(stroke.Points.Select(p => new PointMm(p.X + dx, p.Y + dy)));
                return copy;
            }

            case GerberRegion region:
            {
                var copy = new GerberRegion { Polarity = region.Polarity };
                foreach (var contour in region.Contours)
                {
                    copy.Contours.Add(contour.Select(p => new PointMm(p.X + dx, p.Y + dy)).ToList());
                }

                return copy;
            }

            default:
                return obj;
        }
    }

    private void Warn(string message)
    {
        if (_warned.Add(message)) _doc.Diagnostics.Add(message);
    }

    private sealed record CoordinateFormat(int XIntegerDigits, int XDecimals, int YIntegerDigits,
                                           int YDecimals, bool Incremental, bool TrailingOmitted);

    private readonly record struct StepRepeat(int CountX, int CountY, double StepX, double StepY);
}
