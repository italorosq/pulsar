using Pulsar.Core.Excellon;
using Pulsar.Core.Geometry;

namespace Pulsar.Core.Cam;

public sealed record DrillOptions
{
    /// <summary>Drill depth, negative. For a 1.6 mm board, about -1.9 mm through into the spoil board.</summary>
    public double DepthMm { get; init; } = -1.9;

    public double SafeZMm { get; init; } = 5.0;
    public double FeedMmMin { get; init; } = 60.0;
    public double PlungeMmMin { get; init; } = 40.0;
    public int Rpm { get; init; } = 8000;
}

public static class DrillPlanner
{
    /// <summary>
    /// One operation per drill diameter, hits ordered nearest-neighbour. Slots become two-point
    /// cuts with the same tool.
    /// </summary>
    public static List<Operation> Plan(DrillProgram drill, DrillOptions options, int firstToolNumber)
    {
        var operations = new List<Operation>();

        var toolNumbers = drill.Hits.Select(h => h.ToolNumber)
            .Concat(drill.Slots.Select(s => s.ToolNumber))
            .Distinct()
            .OrderBy(n => n);

        int toolNumber = firstToolNumber;

        foreach (int number in toolNumbers)
        {
            var definition = drill.Tool(number);
            if (definition is null) continue;

            var tool = new Tool
            {
                Name = definition.ToString(),
                Kind = ToolKind.Drill,
                DiameterMm = definition.DiameterMm,
                FeedMmMin = options.FeedMmMin,
                PlungeMmMin = options.PlungeMmMin,
                Rpm = options.Rpm,
                Number = toolNumber++,
            };

            var operation = new Operation
            {
                Name = $"Furação {definition.DiameterMm:0.###} mm",
                Tool = tool,
                Kind = ToolpathKind.Drill,
            };

            var hits = drill.Hits.Where(h => h.ToolNumber == number).Select(h => h.At).ToList();
            foreach (var at in ToolpathOrdering.NearestNeighbour(hits))
            {
                operation.Paths.Add(new Toolpath
                {
                    Kind = ToolpathKind.Drill,
                    Points = new[] { at },
                    DepthMm = options.DepthMm,
                    SafeZMm = options.SafeZMm,
                    FeedMmMin = options.FeedMmMin,
                    PlungeMmMin = options.PlungeMmMin,
                });
            }

            foreach (var slot in drill.Slots.Where(s => s.ToolNumber == number))
            {
                operation.Paths.Add(new Toolpath
                {
                    Kind = ToolpathKind.Drill,
                    Points = new[] { slot.Start, slot.End },
                    DepthMm = options.DepthMm,
                    SafeZMm = options.SafeZMm,
                    FeedMmMin = options.FeedMmMin,
                    PlungeMmMin = options.PlungeMmMin,
                });
            }

            if (operation.Paths.Count > 0) operations.Add(operation);
        }

        return operations;
    }
}
