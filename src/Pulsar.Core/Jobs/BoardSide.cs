using Pulsar.Core.Geometry;

namespace Pulsar.Core.Jobs;

public enum BoardSide
{
    Top,
    Bottom,
}

public sealed record FaceJob(
    BoardSide Side,
    string SourceFile,
    BoundsMm DesignBounds,
    BoardTransform Transform,
    bool HeightMapComplete,
    bool HeightMapApplied,
    double AlignmentErrorMm,
    bool BoardWasFlipped)
{
    public BoundsMm MachineBounds => Transform.Transform(DesignBounds);

    public bool AlignmentValid(double toleranceMm) =>
        AlignmentErrorMm >= 0 && AlignmentErrorMm <= toleranceMm;
}

/// <summary>Persistent state required to prepare one face independently from the other.</summary>
public sealed record BoardPreparation(
    BoardSide Side,
    bool BoardWasFlipped,
    bool FiducialsMeasured,
    FiducialAlignment? Alignment,
    bool HeightMapComplete,
    bool HeightMapApplied)
{
    public bool IsReady(double toleranceMm) =>
        (Side == BoardSide.Top || BoardWasFlipped)
        && FiducialsMeasured
        && Alignment is { } alignment
        && alignment.IsWithin(toleranceMm)
        && HeightMapComplete
        && HeightMapApplied;
}
