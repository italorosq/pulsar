using Pulsar.Core.Geometry;

namespace Pulsar.Core.Gerber;

public enum GerberPolarity
{
    Dark,
    Clear,
}

public enum GerberUnits
{
    Millimetres,
    Inches,
}

/// <summary>Apertures are defined once and flashed or swept by the data blocks.</summary>
public sealed class GerberAperture
{
    public required int Code { get; init; }

    /// <summary>Standard template letter (C, R, O, P) or the name of an aperture macro.</summary>
    public required string Template { get; init; }

    public double[] Parameters { get; init; } = Array.Empty<double>();

    /// <summary>For macro apertures: the evaluated outline in aperture-local coordinates.</summary>
    public PolygonSet? MacroShape { get; init; }

    public bool IsMacro => MacroShape is not null;

    /// <summary>Width used when the aperture sweeps a line (D01).</summary>
    public double StrokeWidthMm => Template.ToUpperInvariant() switch
    {
        "C" => Parameter(0),
        "R" or "O" => Math.Min(Parameter(0), Parameter(1)),
        "P" => Parameter(0),
        _ => 0,
    };

    public double Parameter(int index) => index < Parameters.Length ? Parameters[index] : 0;

    public PolygonSet BuildShape()
    {
        var shape = Template.ToUpperInvariant() switch
        {
            "C" => PolygonSet.Circle(Parameter(0)),
            "R" => PolygonSet.Rectangle(Parameter(0), Parameter(1)),
            "O" => PolygonSet.Obround(Parameter(0), Parameter(1)),
            "P" => PolygonSet.RegularPolygon(Parameter(0), (int)Math.Round(Parameter(1)), Parameter(2)),
            _ => MacroShape ?? PolygonSet.Empty,
        };

        double hole = HoleDiameter();
        if (hole > 0)
        {
            shape = shape.Subtract(PolygonSet.Circle(hole));
        }

        return shape;
    }

    /// <summary>The optional hole diameter that follows a standard aperture's dimensions.</summary>
    private double HoleDiameter() => Template.ToUpperInvariant() switch
    {
        "C" => Parameter(1),
        "R" or "O" => Parameter(2),
        "P" => Parameter(3),
        _ => 0,
    };
}

public abstract class GerberObject
{
    public GerberPolarity Polarity { get; set; } = GerberPolarity.Dark;
}

public sealed class GerberFlash : GerberObject
{
    public PointMm At { get; set; }
    public required GerberAperture Aperture { get; set; }
}

public sealed class GerberStroke : GerberObject
{
    public List<PointMm> Points { get; } = new();
    public double WidthMm { get; set; }
}

public sealed class GerberRegion : GerberObject
{
    public List<List<PointMm>> Contours { get; } = new();
}

public sealed class GerberDocument
{
    public List<GerberObject> Objects { get; } = new();
    public Dictionary<string, string> FileAttributes { get; } = new(StringComparer.OrdinalIgnoreCase);
    public List<string> Diagnostics { get; } = new();
    public GerberUnits Units { get; set; } = GerberUnits.Millimetres;

    /// <summary>e.g. <c>Copper,L1,Top</c> or <c>Profile,NP</c>, from the X2 file attribute.</summary>
    public string? FileFunction => FileAttributes.GetValueOrDefault("FileFunction");

    /// <summary>e.g. <c>Positive</c>.</summary>
    public string? FilePolarity => FileAttributes.GetValueOrDefault("FilePolarity");

    public BoundsMm RawBounds()
    {
        var bounds = BoundsMm.Empty;
        bool any = false;

        foreach (var obj in Objects)
        {
            foreach (var p in ObjectPoints(obj))
            {
                bounds = bounds.Union(new BoundsMm(p.X, p.Y, p.X, p.Y));
                any = true;
            }
        }

        return any ? bounds : default;
    }

    private static IEnumerable<PointMm> ObjectPoints(GerberObject obj)
    {
        switch (obj)
        {
            case GerberFlash flash:
                yield return flash.At;
                break;
            case GerberStroke stroke:
                foreach (var p in stroke.Points) yield return p;
                break;
            case GerberRegion region:
                foreach (var contour in region.Contours)
                {
                    foreach (var p in contour) yield return p;
                }

                break;
        }
    }
}
