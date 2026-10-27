using Pulsar.Core.Geometry;
using Xunit;

namespace Pulsar.Core.Tests;

public class GeometryTests
{
    private const double Tolerance = 0.01; // mm²

    [Fact]
    public void Rectangle_HasTheExpectedAreaAndBounds()
    {
        var rect = PolygonSet.FromPolygons(new[]
        {
            new[]
            {
                new PointMm(0, 0), new PointMm(10, 0), new PointMm(10, 5), new PointMm(0, 5),
            },
        });

        Assert.Equal(50.0, rect.AreaMm2, Tolerance);
        Assert.Equal(new BoundsMm(0, 0, 10, 5), rect.Bounds);
    }

    [Fact]
    public void Circle_AreaIsWithinOnePercentOfPiR2()
    {
        var circle = PolygonSet.Circle(10);

        double expected = Math.PI * 25;
        Assert.InRange(circle.AreaMm2, expected * 0.99, expected * 1.01);
        Assert.InRange(circle.Bounds.MinX, -5.001, -4.999);
        Assert.InRange(circle.Bounds.MaxX, 4.999, 5.001);
    }

    [Fact]
    public void Union_OfOverlappingSquares_CountsTheOverlapOnce()
    {
        var a = Square(0, 0, 10);
        var b = Square(5, 0, 10);

        var union = a.Union(b);

        Assert.Equal(150.0, union.AreaMm2, Tolerance);
    }

    [Fact]
    public void Subtract_RemovesAHole()
    {
        var plate = Square(0, 0, 10);
        var hole = PolygonSet.Circle(4).Translate(5, 5);

        var result = plate.Subtract(hole);

        Assert.InRange(result.AreaMm2, 100 - Math.PI * 4, 100 - Math.PI * 4 + 1);
        Assert.Equal(2, result.ContourCount);
    }

    [Fact]
    public void Offset_GrowsTheOutline()
    {
        var square = Square(0, 0, 10);

        var grown = square.Offset(0.5, JoinKind.Miter);

        Assert.Equal(11.0 * 11.0, grown.AreaMm2, 0.1);
        Assert.Equal(-0.5, grown.Bounds.MinX, 0.001);
    }

    [Fact]
    public void Strokes_GrowToTheirWidth()
    {
        var stroke = PolygonSet.FromStrokes(new (IReadOnlyList<PointMm> Points, double WidthMm)[]
        {
            (new[] { new PointMm(0, 0), new PointMm(10, 0) }, 0.2),
        });

        Assert.Equal(2.0, stroke.AreaMm2, 0.05);
        Assert.InRange(stroke.Bounds.MinY, -0.101, -0.099);
        Assert.InRange(stroke.Bounds.MaxY, 0.099, 0.101);
    }

    [Fact]
    public void ClipTo_KeepsOnlyTheInside()
    {
        var square = Square(0, 0, 10);

        var clipped = square.ClipTo(new BoundsMm(0, 0, 5, 10));

        Assert.Equal(50.0, clipped.AreaMm2, Tolerance);
    }

    [Fact]
    public void Obround_IsAStadium()
    {
        var obround = PolygonSet.Obround(10, 4);

        // A 6x4 rectangle plus a circle of diameter 4.
        double expected = 6 * 4 + Math.PI * 4;
        Assert.InRange(obround.AreaMm2, expected * 0.99, expected * 1.01);
    }

    [Fact]
    public void RegularPolygon_HasTheRequestedVertexCount()
    {
        var hexagon = PolygonSet.RegularPolygon(10, 6, 0);

        var contour = Assert.Single(hexagon.ToPolygons());
        Assert.Equal(6, contour.Count);
    }

    [Fact]
    public void Translate_MovesBounds()
    {
        var square = Square(0, 0, 2).Translate(10, -3);

        Assert.Equal(new BoundsMm(10, -3, 12, -1), square.Bounds);
    }

    private static PolygonSet Square(double x, double y, double side) =>
        PolygonSet.FromPolygons(new[]
        {
            new[]
            {
                new PointMm(x, y),
                new PointMm(x + side, y),
                new PointMm(x + side, y + side),
                new PointMm(x, y + side),
            },
        });
}
