using Clipper2Lib;
using Pulsar.Core.Geometry;

namespace Pulsar.Core.Gerber;

/// <summary>
/// Turns a <see cref="GerberDocument"/> into filled polygons. Objects are painted in file order:
/// a run of dark objects is unioned and a run of clear objects is subtracted, which is how
/// Gerber polarity composites.
/// </summary>
public static class GerberGeometryBuilder
{
    public static PolygonSet Build(GerberDocument document, Action<string>? warn = null)
    {
        var result = PolygonSet.Empty;
        var batch = new Paths64();
        GerberPolarity batchPolarity = GerberPolarity.Dark;
        bool hasBatch = false;

        void Flush()
        {
            if (!hasBatch) return;

            var union = new PolygonSet(batch).Union();
            result = batchPolarity == GerberPolarity.Dark
                ? result.Union(union)
                : result.Subtract(union);

            batch = new Paths64();
            hasBatch = false;
        }

        foreach (var obj in document.Objects)
        {
            if (!hasBatch)
            {
                batchPolarity = obj.Polarity;
                hasBatch = true;
            }
            else if (obj.Polarity != batchPolarity)
            {
                Flush();
                batchPolarity = obj.Polarity;
                hasBatch = true;
            }

            var shape = ShapeOf(obj, warn);
            if (!shape.IsEmpty) batch.AddRange(shape.Paths);
        }

        Flush();
        return result;
    }

    private static PolygonSet ShapeOf(GerberObject obj, Action<string>? warn)
    {
        switch (obj)
        {
            case GerberFlash flash:
                return flash.Aperture.BuildShape().Translate(flash.At.X, flash.At.Y);

            case GerberStroke stroke:
                if (stroke.Points.Count == 0) return PolygonSet.Empty;

                if (stroke.Points.Count == 1)
                {
                    return PolygonSet.Circle(stroke.WidthMm).Translate(stroke.Points[0].X, stroke.Points[0].Y);
                }

                return PolygonSet.FromStrokes(
                    new (IReadOnlyList<PointMm>, double)[] { (stroke.Points, stroke.WidthMm) });

            case GerberRegion region:
                return PolygonSet.FromPolygons(region.Contours);

            default:
                warn?.Invoke($"Unknown Gerber object {obj.GetType().Name}; ignored.");
                return PolygonSet.Empty;
        }
    }
}
