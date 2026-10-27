using Pulsar.Core.Cam;
using Pulsar.Core.GCode;
using Pulsar.Core.Geometry;
using Pulsar.Core.Gerber;
using Pulsar.Core.Import;

namespace Pulsar.Core.Jobs;

/// <summary>
/// Builds the whole single-sided job from an imported board: isolation, drilling and the
/// board outline, in that order. Coordinates are relative to the board's lower-left corner.
/// </summary>
public sealed class CamJob
{
    public required BoardImport Board { get; init; }
    public required CamSettings Settings { get; init; }

    public List<Operation> Operations { get; } = new();
    public List<string> Diagnostics { get; } = new();

    /// <summary>The board area in job coordinates: (0,0) to (width, height).</summary>
    public BoundsMm BoardBounds { get; private set; }

    public double TotalLengthMm => Operations.Sum(o => o.LengthMm);

    public static CamJob Build(BoardImport board, CamSettings settings)
    {
        var job = new CamJob { Board = board, Settings = settings };

        if (board.TopCopper is null)
        {
            job.Diagnostics.Add("A placa não tem camada de cobre superior.");
            return job;
        }

        var source = board.BoardBounds;
        double dx = -source.MinX;
        double dy = -source.MinY;
        job.BoardBounds = new BoundsMm(0, 0, source.Width, source.Height);

        var copper = GerberGeometryBuilder.Build(board.TopCopper).Translate(dx, dy);

        var isolationTool = settings.IsolationTool.WithNumber(1);
        var isolation = new Operation
        {
            Name = "Isolamento",
            Tool = isolationTool,
            Kind = ToolpathKind.Isolation,
        };

        isolation.Paths.AddRange(IsolationPlanner.Plan(
            copper, isolationTool, settings.Isolation with { SafeZMm = settings.SafeZMm }));

        if (isolation.Paths.Count == 0)
        {
            job.Diagnostics.Add("O isolamento não gerou nenhum caminho.");
        }
        else
        {
            job.Operations.Add(isolation);
        }

        int nextTool = 2;

        if (board.PlatedDrill is not null && (board.PlatedDrill.Hits.Count > 0 || board.PlatedDrill.Slots.Count > 0))
        {
            var drillProgram = board.PlatedDrill.Translated(dx, dy);
            var drillOperations = DrillPlanner.Plan(
                drillProgram, settings.Drill with { SafeZMm = settings.SafeZMm }, nextTool);

            foreach (var operation in drillOperations)
            {
                job.Operations.Add(operation);
                nextTool = Math.Max(nextTool, operation.Tool.Number + 1);
            }
        }

        if (board.EdgeCuts is not null)
        {
            var segments = EdgeSegments(board.EdgeCuts, dx, dy);
            var loops = PolylineStitcher.Stitch(segments);

            if (loops.Count == 0)
            {
                job.Diagnostics.Add("O contorno da placa não forma um laço fechado.");
            }
            else
            {
                var contourTool = settings.ContourTool.WithNumber(nextTool);
                var contour = new Operation
                {
                    Name = "Contorno",
                    Tool = contourTool,
                    Kind = ToolpathKind.Contour,
                };

                contour.Paths.AddRange(ContourPlanner.Plan(
                    loops, contourTool, settings.Contour with { SafeZMm = settings.SafeZMm }));

                if (contour.Paths.Count > 0) job.Operations.Add(contour);
            }
        }
        else
        {
            job.Diagnostics.Add("A placa não tem contorno (Edge.Cuts); o corte de separação foi omitido.");
        }

        return job;
    }

    public string ToGCode(bool useToolChanges = true, DateTimeOffset? generatedAt = null) =>
        GCodeWriter.Write(Operations, new GCodeOptions
        {
            SafeZMm = Settings.SafeZMm,
            UseToolChanges = useToolChanges,
            ProgramName = Board.Name,
            GeneratedAt = generatedAt,
        });

    public ValidationResult Validate(ValidationContext context) => GCodeValidator.Validate(Operations, context);

    private static List<IReadOnlyList<PointMm>> EdgeSegments(GerberDocument edgeCuts, double dx, double dy)
    {
        var segments = new List<IReadOnlyList<PointMm>>();

        foreach (var obj in edgeCuts.Objects)
        {
            switch (obj)
            {
                case GerberStroke stroke:
                    segments.Add(stroke.Points.Select(p => new PointMm(p.X + dx, p.Y + dy)).ToList());
                    break;

                case GerberRegion region:
                    foreach (var contour in region.Contours)
                    {
                        segments.Add(contour.Select(p => new PointMm(p.X + dx, p.Y + dy)).ToList());
                    }

                    break;
            }
        }

        return segments;
    }
}
