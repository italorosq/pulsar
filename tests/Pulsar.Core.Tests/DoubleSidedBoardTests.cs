using Pulsar.Core.Geometry;
using Pulsar.Core.GCode;
using Pulsar.Core.Jobs;
using Pulsar.Core.Safety;
using Xunit;

namespace Pulsar.Core.Tests;

public sealed class DoubleSidedBoardTests
{
    [Fact]
    public void IdentityTransformKeepsBounds()
    {
        var transform = BoardTransform.Identity;
        var bounds = transform.Transform(new BoundsMm(10, 20, 30, 40));

        Assert.Equal(new BoundsMm(10, 20, 30, 40), bounds);
    }

    [Fact]
    public void FiducialsRecoverTranslationAndRotation()
    {
        var alignment = BoardTransform.Fit(
            new PointMm(10, 10),
            new PointMm(90, 10),
            new PointMm(20, 20),
            new PointMm(99.939, 22.797));

        Assert.Equal(2, alignment.Transform.RotationDegrees, 0.02);
        var first = alignment.Transform.Transform(new PointMm(10, 10));
        var second = alignment.Transform.Transform(new PointMm(90, 10));
        Assert.Equal(20, first.X, 0.01);
        Assert.Equal(20, first.Y, 0.01);
        Assert.Equal(99.939, second.X, 0.02);
        Assert.Equal(22.797, second.Y, 0.02);
        Assert.True(alignment.IsWithin(0.1));
    }

    [Fact]
    public void MirroredFiducialsRecoverBottomFace()
    {
        var alignment = BoardTransform.Fit(
            new PointMm(10, 10),
            new PointMm(90, 10),
            new PointMm(90, 10),
            new PointMm(10, 10),
            mirroredX: true,
            mirrorWidthMm: 100);

        Assert.Equal(0, alignment.Transform.RotationDegrees, 0.001);
        Assert.True(alignment.IsWithin(0.001));
        Assert.Equal(new PointMm(90, 10), alignment.Transform.Transform(new PointMm(10, 10)));
    }

    [Fact]
    public void BottomFaceRequiresFlipAndAppliedMap()
    {
        var machine = new MachineFacts(true, true, true, true, true, true, true, true);
        var limits = new MachineLimits(100, 100, 50, 5, 5, 3);
        var transform = BoardTransform.Identity;
        var face = new FaceJob(
            BoardSide.Bottom,
            "bottom.nc",
            new BoundsMm(10, 10, 90, 90),
            transform,
            true,
            true,
            0.02,
            true);
        var preparation = new BoardPreparation(
            BoardSide.Bottom,
            true,
            true,
            new FiducialAlignment(transform, 0.02, 0.01),
            true,
            true);

        var result = DoubleSidedPreflight.Check(
            machine,
            limits,
            new JobExtents(true, 10, 10, -1, 90, 90, 5, Array.Empty<string>(), new[] { "G1 X10 F100" }),
            face,
            preparation);

        Assert.True(result.CanRun);
        Assert.Empty(result.Blocks);
    }

    [Fact]
    public void BottomFaceBlocksWhenBoardWasNotFlipped()
    {
        var transform = BoardTransform.Identity;
        var face = new FaceJob(
            BoardSide.Bottom,
            "bottom.nc",
            new BoundsMm(0, 0, 10, 10),
            transform,
            true,
            true,
            0,
            false);
        var preparation = new BoardPreparation(
            BoardSide.Bottom,
            false,
            true,
            new FiducialAlignment(transform, 0, 0),
            true,
            true);

        var result = DoubleSidedPreflight.Check(
            new MachineFacts(true, true, true, true, true, true, true, true),
            new MachineLimits(100, 100, 50, 5, 5, 3),
            new JobExtents(true, 0, 0, -1, 10, 10, 5, Array.Empty<string>(), new[] { "G1 X10 F100" }),
            face,
            preparation);

        Assert.Contains(result.Blocks, message => message.Contains("placa foi virada"));
    }

    [Fact]
    public void GCodeTransformRewritesAbsoluteXY()
    {
        var lines = BoardGCodeTransform.Apply(
            new[] { "G90", "G1 X10 Y20 Z-0.1", "G1 X15" },
            new BoardTransform(new PointMm(5, -2), 0, false, 0));

        Assert.Equal("G1 X15 Y18 Z-0.1", lines[1]);
        Assert.Equal("G1 X20 Y18", lines[2]);
    }
}
