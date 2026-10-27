using Pulsar.Core.Geometry;

namespace Pulsar.Core.Excellon;

public sealed class DrillTool
{
    public required int Number { get; init; }
    public required double DiameterMm { get; init; }

    public override string ToString() => $"T{Number} ({DiameterMm:0.###} mm)";
}

public readonly record struct DrillHit(int ToolNumber, PointMm At);

public readonly record struct DrillSlot(int ToolNumber, PointMm Start, PointMm End);

/// <summary>A parsed Excellon drill file: tools, hits and routed slots.</summary>
public sealed class DrillProgram
{
    public List<DrillTool> Tools { get; } = new();
    public List<DrillHit> Hits { get; } = new();
    public List<DrillSlot> Slots { get; } = new();
    public List<string> Diagnostics { get; } = new();

    public bool Plated { get; set; } = true;

    /// <summary>e.g. <c>Plated,1,2,PTH</c>, from the KiCad file attribute.</summary>
    public string? FileFunction { get; set; }

    public DrillTool? Tool(int number) => Tools.FirstOrDefault(t => t.Number == number);

    public IEnumerable<double> Diameters() => Tools.Select(t => t.DiameterMm).Distinct().OrderBy(d => d);

    /// <summary>The same program moved by (dx, dy), without mutating the original.</summary>
    public DrillProgram Translated(double dx, double dy)
    {
        var copy = new DrillProgram { Plated = Plated, FileFunction = FileFunction };
        copy.Tools.AddRange(Tools);
        copy.Hits.AddRange(Hits.Select(h => h with { At = new PointMm(h.At.X + dx, h.At.Y + dy) }));
        copy.Slots.AddRange(Slots.Select(s => s with
        {
            Start = new PointMm(s.Start.X + dx, s.Start.Y + dy),
            End = new PointMm(s.End.X + dx, s.End.Y + dy),
        }));
        copy.Diagnostics.AddRange(Diagnostics);
        return copy;
    }
}

