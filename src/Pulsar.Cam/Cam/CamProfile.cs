using Pulsar.Core.Import;

namespace Pulsar.Core.Cam;

/// <summary>
/// A ready-made recipe for one job of the sequence ("Isolamento fino 30°", "Furação", "Recorte 1 mm"):
/// which tool, how deep, how many passes. One click generates the G-code of the layer.
/// </summary>
public sealed record CamProfile
{
    public required string Name { get; init; }
    public required LayerRole Role { get; init; }

    /// <summary>Tool name in the catalog. Drilling picks the nearest drill per hole size instead.</summary>
    public string? ToolName { get; init; }

    /// <summary>Cut depth, positive mm (isolation depth, or total depth for drilling/cutout).</summary>
    public double DepthMm { get; init; } = 0.05;

    public int Passes { get; init; } = 1;

    /// <summary>Overlap between isolation passes, as a fraction of the cut width.</summary>
    public double StepoverRatio { get; init; } = 0.8;

    /// <summary>Extra gap between the copper edge and the cut (isolation).</summary>
    public double ClearanceMm { get; init; }

    /// <summary>Largest depth per pass (cutout).</summary>
    public double MaxDepthPerPassMm { get; init; } = 0.6;

    public bool UseTabs { get; init; } = true;

    public override string ToString() => Name;

    public static IReadOnlyList<CamProfile> Defaults(double boardThicknessMm = 1.6) => new[]
    {
        new CamProfile { Name = "Isolamento fino 30°", Role = LayerRole.Isolation, ToolName = "Fresa V 0,1 mm 30°", DepthMm = 0.05, Passes = 1 },
        new CamProfile { Name = "Isolamento 2 passadas", Role = LayerRole.Isolation, ToolName = "Fresa V 0,1 mm 30°", DepthMm = 0.06, Passes = 2 },
        new CamProfile { Name = "Isolamento fino 30° (baixo)", Role = LayerRole.IsolationBottom, ToolName = "Fresa V 0,1 mm 30°", DepthMm = 0.05, Passes = 1 },
        new CamProfile { Name = "Furação", Role = LayerRole.Drilling, DepthMm = boardThicknessMm + 0.3 },
        new CamProfile { Name = "Recorte 1 mm", Role = LayerRole.Cutout, ToolName = "Fresa de topo 1,0 mm", DepthMm = boardThicknessMm + 0.2, MaxDepthPerPassMm = 0.6 },
        new CamProfile { Name = "Recorte 2 mm", Role = LayerRole.Cutout, ToolName = "Fresa de topo 2,0 mm", DepthMm = boardThicknessMm + 0.2, MaxDepthPerPassMm = 0.8 },
    };
}
