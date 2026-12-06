using Pulsar.Core.Geometry;

namespace Pulsar.Core.Gerber;

/// <summary>
/// A Gerber aperture macro: primitive lines evaluated with the parameters the aperture
/// definition supplies. Supports circle, outline, polygon, vector line and the two
/// rectangular line primitives that KiCad emits.
/// </summary>
public sealed class ApertureMacro
{
    public string Name { get; }

    private readonly List<string> _primitives;

    private ApertureMacro(string name, List<string> primitives)
    {
        Name = name;
        _primitives = primitives;
    }

    public static ApertureMacro Parse(string name, IEnumerable<string> primitiveLines) =>
        new(name, primitiveLines.Select(l => l.Trim()).Where(l => l.Length > 0).ToList());

    public PolygonSet Build(IReadOnlyList<double> parameters, Action<string>? warn = null)
    {
        var result = PolygonSet.Empty;

        foreach (var line in _primitives)
        {
            // Primitive 0 is a comment, and it is written without commas: "0 some text".
            string head = line.Split(',', ' ', '\t')[0].Trim();
            if (head == "0") continue;

            var parts = line.Split(',');
            if (!int.TryParse(parts[0].Trim(), out int code))
            {
                warn?.Invoke($"Aperture macro {Name}: ignored line '{line}'.");
                continue;
            }

            double[] values;
            try
            {
                values = new double[parts.Length - 1];
                for (int i = 1; i < parts.Length; i++)
                {
                    values[i - 1] = MacroExpression.Evaluate(parts[i].Trim(), parameters);
                }
            }
            catch (FormatException ex)
            {
                warn?.Invoke($"Aperture macro {Name}: {ex.Message}");
                continue;
            }

            try
            {
                var shape = BuildPrimitive(code, values, warn);

                if (shape is null) continue;

                bool hasExposure = code != 0 && values.Length > 0;
                bool dark = !hasExposure || values[0] >= 0.5;
                result = dark ? result.Union(shape) : result.Subtract(shape);
            }
            catch (Exception ex) when (ex is ArgumentException or ArithmeticException
                or InvalidOperationException or IndexOutOfRangeException or ArgumentOutOfRangeException)
            {
                // C8 (artifacts/audit/05-core-review.md): geometria degenerada (polígono sem
                // vértices, medidas absurdas) não pode derrubar o import inteiro; a primitiva
                // é ignorada com um aviso e o resto do macro segue.
                warn?.Invoke($"Aperture macro {Name}: primitive {code} produced invalid geometry — {ex.Message}");
            }
        }

        return result;
    }

    private PolygonSet? BuildPrimitive(int code, double[] v, Action<string>? warn)
    {
        switch (code)
        {
            case 1: // circle: exposure, diameter, x, y, rotation
            {
                double d = Value(v, 1), x = Value(v, 2), y = Value(v, 3), rotation = Value(v, 4);
                return PolygonSet.Circle(d).Translate(x, y).Rotate(rotation);
            }

            case 2: // vector line, deprecated form
            case 20: // vector line: exposure, width, x1, y1, x2, y2, rotation
            {
                double width = Value(v, 1);
                var points = new[] { new PointMm(Value(v, 2), Value(v, 3)), new PointMm(Value(v, 4), Value(v, 5)) };
                double rotation = Value(v, 6);
                return PolygonSet.FromStrokes(new (IReadOnlyList<PointMm>, double)[] { (points, width) },
                                              cap: EndCap.Butt)
                                   .Rotate(rotation);
            }

            case 4: // outline: exposure, n, x0,y0 .. xn,yn, rotation
            {
                int n = (int)Math.Round(Value(v, 1));
                if (n < 3)
                {
                    warn?.Invoke($"Aperture macro {Name}: outline with {n} points is invalid.");
                    return null;
                }

                // KiCad repeats the first point before the rotation, so the rotation is simply
                // the last value and every pair before it is a vertex. A repeated closing point
                // is harmless to the polygon builder.
                bool hasRotation = v.Length > 2 + n * 2;
                double rotation = hasRotation ? v[^1] : 0;
                int valueCount = v.Length - 2 - (hasRotation ? 1 : 0);
                int pairCount = valueCount / 2;

                if (pairCount < 3)
                {
                    warn?.Invoke($"Aperture macro {Name}: outline with {pairCount} points is invalid.");
                    return null;
                }

                var points = new List<PointMm>(pairCount);
                for (int i = 0; i < pairCount; i++)
                {
                    points.Add(new PointMm(Value(v, 2 + i * 2), Value(v, 3 + i * 2)));
                }

                if (points.Count > 3 && points[0] == points[^1])
                {
                    points.RemoveAt(points.Count - 1);
                }

                return PolygonSet.FromPolygons(new[] { points }).Rotate(rotation);
            }

            case 5: // polygon: exposure, vertices, x, y, diameter, rotation
            {
                int vertices = (int)Math.Round(Value(v, 1));
                double x = Value(v, 2), y = Value(v, 3), diameter = Value(v, 4), rotation = Value(v, 5);
                return PolygonSet.RegularPolygon(diameter, vertices, 0).Translate(x, y).Rotate(rotation);
            }

            case 21: // centre line: exposure, width, height, x, y, rotation
            {
                double w = Value(v, 1), h = Value(v, 2), x = Value(v, 3), y = Value(v, 4), rotation = Value(v, 5);
                return PolygonSet.Rectangle(w, h).Translate(x, y).Rotate(rotation);
            }

            case 22: // lower-left line: exposure, width, height, x, y, rotation
            {
                double w = Value(v, 1), h = Value(v, 2), x = Value(v, 3), y = Value(v, 4), rotation = Value(v, 5);
                return PolygonSet.Rectangle(w, h).Translate(x + w / 2, y + h / 2).Rotate(rotation);
            }

            case 6:
                warn?.Invoke($"Aperture macro {Name}: moiré primitives are not supported; ignored.");
                return null;

            case 7:
                warn?.Invoke($"Aperture macro {Name}: thermal primitives are not supported; ignored.");
                return null;

            default:
                warn?.Invoke($"Aperture macro {Name}: primitive {code} is not supported; ignored.");
                return null;
        }
    }

    private static double Value(double[] values, int index) => index < values.Length ? values[index] : 0;
}
