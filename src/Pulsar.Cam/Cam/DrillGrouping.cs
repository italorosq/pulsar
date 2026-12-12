using Pulsar.Core.Excellon;

namespace Pulsar.Core.Cam;

/// <summary>One drill change: the bit from the library and the hole sizes it covers.</summary>
public sealed record DrillGroup(Tool Bit, IReadOnlyList<double> HoleDiametersMm, int Hits, int Slots)
{
    /// <summary>Largest difference between a requested hole and the bit, mm (signed: bit − hole).</summary>
    public double WorstDifferenceMm => HoleDiametersMm.Select(d => Bit.DiameterMm - d).OrderByDescending(Math.Abs).First();
}

public static class DrillGrouping
{
    /// <summary>
    /// Groups the program's holes by the library drill nearest to each size: one tool change per
    /// group, smallest bit first. Holes with no drill in the library are left out and reported.
    /// </summary>
    public static (IReadOnlyList<DrillGroup> Groups, IReadOnlyList<string> Problems) Group(
        DrillProgram program, ToolCatalog catalog)
    {
        ArgumentNullException.ThrowIfNull(program);
        ArgumentNullException.ThrowIfNull(catalog);

        var problems = new List<string>();
        var byBit = new Dictionary<string, (Tool Bit, List<double> Sizes, int Hits, int Slots)>();

        foreach (var tool in program.Tools.OrderBy(t => t.DiameterMm))
        {
            int hits = program.Hits.Count(h => h.ToolNumber == tool.Number);
            int slots = program.Slots.Count(s => s.ToolNumber == tool.Number);
            if (hits + slots == 0) continue;

            var bit = catalog.NearestDrill(tool.DiameterMm);
            if (bit is null)
            {
                problems.Add($"Nenhuma broca na biblioteca para furos de {tool.DiameterMm:0.###} mm.");
                continue;
            }

            if (!byBit.TryGetValue(bit.Name, out var entry)) entry = (bit, new List<double>(), 0, 0);
            entry.Sizes.Add(tool.DiameterMm);
            byBit[bit.Name] = (bit, entry.Sizes, entry.Hits + hits, entry.Slots + slots);
        }

        var groups = byBit.Values
            .OrderBy(v => v.Bit.DiameterMm)
            .Select(v => new DrillGroup(v.Bit, v.Sizes.Distinct().OrderBy(d => d).ToList(), v.Hits, v.Slots))
            .ToList();

        foreach (var g in groups)
        {
            if (Math.Abs(g.WorstDifferenceMm) > 0.2)
            {
                problems.Add($"{g.Bit.Name} para furos de {string.Join(", ", g.HoleDiametersMm.Select(d => d.ToString("0.###")))} mm: diferença de {g.WorstDifferenceMm:+0.00;-0.00} mm.");
            }
        }

        return (groups, problems);
    }
}
