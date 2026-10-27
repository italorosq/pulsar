namespace Pulsar.Core.Cam;

/// <summary>Everything the CAM needs for one single-sided job.</summary>
public sealed record CamSettings
{
    public Tool IsolationTool { get; init; } = ToolLibrary.VBit01;
    public IsolationOptions Isolation { get; init; } = new();

    public DrillOptions Drill { get; init; } = new();

    public Tool ContourTool { get; init; } = ToolLibrary.EndMill20;
    public ContourOptions Contour { get; init; } = new();

    public double SafeZMm { get; init; } = 5.0;

    /// <summary>Board thickness, used to derive the drill and contour depth defaults.</summary>
    public double BoardThicknessMm { get; init; } = 1.6;

    public CamSettings ForThickness(double thicknessMm) => this with
    {
        BoardThicknessMm = thicknessMm,
        Drill = Drill with { DepthMm = -(thicknessMm + 0.3) },
        Contour = Contour with { DepthMm = thicknessMm + 0.2 },
    };
}
