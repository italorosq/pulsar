namespace Pulsar.Core.Cam;

public enum ToolKind
{
    VBit,
    EndMill,
    Drill,
}

/// <summary>A cutting tool. V-bits get wider with depth, which is what sets the isolation width.</summary>
public sealed record Tool
{
    public required string Name { get; init; }
    public ToolKind Kind { get; init; } = ToolKind.VBit;
    public double DiameterMm { get; init; } = 0.1;

    /// <summary>Full included angle of a V-bit, in degrees.</summary>
    public double AngleDeg { get; init; } = 30;

    public double FeedMmMin { get; init; } = 120;
    public double PlungeMmMin { get; init; } = 30;
    public int Rpm { get; init; } = 10000;

    /// <summary>Usual cut depth for this tool, positive mm (isolation depth for a V-bit).</summary>
    public double DefaultDepthMm { get; init; } = 0.05;

    /// <summary>Tool number used in the G-code (T1, T2...). Assigned when the job is built.</summary>
    public int Number { get; init; }

    /// <summary>The cut width at <paramref name="depthMm"/> (positive depth below the surface).</summary>
    public double WidthAtDepth(double depthMm)
    {
        if (Kind != ToolKind.VBit) return DiameterMm;

        double halfAngle = AngleDeg * Math.PI / 360.0;
        return DiameterMm + 2 * Math.Abs(depthMm) * Math.Tan(halfAngle);
    }

    public Tool WithNumber(int number) => this with { Number = number };

    public override string ToString() => Kind == ToolKind.VBit
        ? $"{Name} (V-bit {DiameterMm:0.##} mm, {AngleDeg:0.#}°)"
        : $"{Name} ({DiameterMm:0.##} mm)";
}

public static class ToolLibrary
{
    public static Tool VBit01 => new()
    {
        Name = "V-bit 0.1/30",
        Kind = ToolKind.VBit,
        DiameterMm = 0.1,
        AngleDeg = 30,
        FeedMmMin = 120,
        PlungeMmMin = 30,
        Rpm = 10000,
    };

    public static Tool VBit02 => new()
    {
        Name = "V-bit 0.2/30",
        Kind = ToolKind.VBit,
        DiameterMm = 0.2,
        AngleDeg = 30,
        FeedMmMin = 120,
        PlungeMmMin = 30,
        Rpm = 10000,
    };

    public static Tool EndMill20 => new()
    {
        Name = "End mill 2.0",
        Kind = ToolKind.EndMill,
        DiameterMm = 2.0,
        FeedMmMin = 300,
        PlungeMmMin = 60,
        Rpm = 9000,
    };

    public static Tool Drill(double diameterMm) => new()
    {
        Name = $"Drill {diameterMm:0.###}",
        Kind = ToolKind.Drill,
        DiameterMm = diameterMm,
        FeedMmMin = 60,
        PlungeMmMin = 40,
        Rpm = 8000,
    };

    public static IReadOnlyList<Tool> Presets { get; } = new[]
    {
        VBit01, VBit02, EndMill20, Drill(0.8), Drill(1.0), Drill(1.5), Drill(3.0),
    };
}
