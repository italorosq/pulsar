using System.Globalization;
using Pulsar.Core.Cam;
using Pulsar.Core.Excellon;
using Pulsar.Core.GCode;
using Pulsar.Core.Geometry;
using Pulsar.Core.Gerber;
using Pulsar.Core.Import;

namespace Pulsar.Core.Jobs;

/// <summary>What the operator chose on the CAM screen.</summary>
public sealed record CamSelection
{
    public required CamProfile Isolation { get; init; }
    public CamProfile? IsolationBottom { get; init; }
    public required CamProfile Drilling { get; init; }
    public required CamProfile Cutout { get; init; }
    public double SafeZMm { get; init; } = 5;
    public double BoardThicknessMm { get; init; } = 1.6;

    /// <summary>Drill two alignment holes on the flip axis (double-sided boards).</summary>
    public bool AlignmentHoles { get; init; }

    public double AlignmentHoleDiameterMm { get; init; } = 3.0;
}

/// <summary>One file of the sequence.</summary>
public sealed record CamOutput(string Name, LayerRole Role, string GCode, string Summary);

/// <summary>
/// Turns an imported board into one G-code file per step of the sequence — isolation (top),
/// isolation (bottom, mirrored), drilling (one M6 per drill group), cutout — with the profiles the
/// operator picked. Coordinates are relative to the board's lower-left corner.
/// </summary>
public sealed class CamPlan
{
    public List<CamOutput> Outputs { get; } = new();
    public List<string> Warnings { get; } = new();
    public IsolationReport? Isolation { get; private set; }
    public IReadOnlyList<DrillGroup> DrillGroups { get; private set; } = Array.Empty<DrillGroup>();

    public static CamPlan Build(BoardImport board, CamSelection selection, ToolCatalog catalog)
    {
        ArgumentNullException.ThrowIfNull(board);
        ArgumentNullException.ThrowIfNull(selection);
        ArgumentNullException.ThrowIfNull(catalog);

        var plan = new CamPlan();
        var pt = CultureInfo.GetCultureInfo("pt-BR");
        var bounds = board.BoardBounds;
        double dx = -bounds.MinX, dy = -bounds.MinY;
        var jobBounds = new BoundsMm(0, 0, bounds.Width, bounds.Height);
        double axis = jobBounds.Width / 2;
        var options = new GCodeOptions
        {
            SafeZMm = selection.SafeZMm,
            UseSpindle = false,
            UseToolChanges = true,
            SkipFirstToolChange = true,
            ProgramName = board.Name,
        };

        // ------------------------------------------------ isolation (top and bottom)
        void Isolate(LayerRole role, CamProfile profile, bool mirror)
        {
            var layer = board.WithRole(role).FirstOrDefault(l => l.Gerber is not null);
            if (layer?.Gerber is null) return;

            var tool = catalog.Find(profile.ToolName ?? "") ?? catalog.OfKind(ToolKind.VBit).FirstOrDefault();
            if (tool is null)
            {
                plan.Warnings.Add("A biblioteca não tem fresa V para o isolamento.");
                return;
            }

            var copper = GerberGeometryBuilder.Build(layer.Gerber).Translate(dx, dy);
            if (mirror) copper = DoubleSided.MirrorX(copper, axis);

            var report = IsolationCheck.Check(copper, tool, profile.DepthMm);
            if (!mirror) plan.Isolation = report;
            if (report.Warning is not null) plan.Warnings.Add((mirror ? "Baixo: " : "") + report.Warning);

            var operation = new Operation { Name = mirror ? "Isolamento (baixo, espelhado)" : "Isolamento", Tool = tool.WithNumber(1), Kind = ToolpathKind.Isolation };
            operation.Paths.AddRange(IsolationPlanner.Plan(copper, tool, new IsolationOptions
            {
                DepthMm = -Math.Abs(profile.DepthMm),
                Passes = profile.Passes,
                StepoverRatio = profile.StepoverRatio,
                ClearanceMm = profile.ClearanceMm,
                SafeZMm = selection.SafeZMm,
            }));

            if (operation.Paths.Count == 0)
            {
                plan.Warnings.Add($"{operation.Name}: nenhum caminho gerado ({layer.FileName}).");
                return;
            }

            string summary = string.Format(pt, "{0} · {1} · corte {2:0.000} mm a {3:0.000} mm · {4:0} mm de trilha",
                profile.Name, tool.Name, report.CutWidthMm, Math.Abs(profile.DepthMm), operation.LengthMm);
            plan.Outputs.Add(new CamOutput(
                (mirror ? "2b-isolamento-baixo" : "1-isolamento"), role, GCodeWriter.Write(new[] { operation }, options), summary));
        }

        Isolate(LayerRole.Isolation, selection.Isolation, mirror: false);
        if (selection.IsolationBottom is not null) Isolate(LayerRole.IsolationBottom, selection.IsolationBottom, mirror: true);

        // ------------------------------------------------ drilling
        var drill = new DrillProgram();
        foreach (var layer in board.WithRole(LayerRole.Drilling).Where(l => l.Drill is not null))
        {
            var program = layer.Drill!.Translated(dx, dy);
            int offset = drill.Tools.Count == 0 ? 0 : drill.Tools.Max(t => t.Number);
            foreach (var t in program.Tools) drill.Tools.Add(new DrillTool { Number = t.Number + offset, DiameterMm = t.DiameterMm });
            foreach (var h in program.Hits) drill.Hits.Add(h with { ToolNumber = h.ToolNumber + offset });
            foreach (var s in program.Slots) drill.Slots.Add(s with { ToolNumber = s.ToolNumber + offset });
        }

        if (selection.AlignmentHoles)
        {
            int number = (drill.Tools.Count == 0 ? 0 : drill.Tools.Max(t => t.Number)) + 1;
            drill.Tools.Add(new DrillTool { Number = number, DiameterMm = selection.AlignmentHoleDiameterMm });
            foreach (var hole in DoubleSided.AlignmentHoles(jobBounds)) drill.Hits.Add(new DrillHit(number, hole));
        }

        if (drill.Hits.Count + drill.Slots.Count > 0)
        {
            var (groups, problems) = DrillGrouping.Group(drill, catalog);
            plan.DrillGroups = groups;
            plan.Warnings.AddRange(problems);

            var operations = new List<Operation>();
            int toolNumber = 1;
            foreach (var group in groups)
            {
                var bit = group.Bit.WithNumber(toolNumber++);
                var operation = new Operation { Name = $"Furação {bit.DiameterMm:0.###} mm", Tool = bit, Kind = ToolpathKind.Drill };
                var numbers = drill.Tools.Where(t => group.HoleDiametersMm.Contains(t.DiameterMm)).Select(t => t.Number).ToHashSet();
                var hits = drill.Hits.Where(h => numbers.Contains(h.ToolNumber)).Select(h => h.At).ToList();
                foreach (var at in ToolpathOrdering.NearestNeighbour(hits))
                {
                    operation.Paths.Add(new Toolpath
                    {
                        Kind = ToolpathKind.Drill, Points = new[] { at }, DepthMm = -Math.Abs(selection.Drilling.DepthMm),
                        SafeZMm = selection.SafeZMm, FeedMmMin = bit.FeedMmMin, PlungeMmMin = bit.PlungeMmMin,
                    });
                }

                foreach (var slot in drill.Slots.Where(s => numbers.Contains(s.ToolNumber)))
                {
                    operation.Paths.Add(new Toolpath
                    {
                        Kind = ToolpathKind.Drill, Points = new[] { slot.Start, slot.End }, DepthMm = -Math.Abs(selection.Drilling.DepthMm),
                        SafeZMm = selection.SafeZMm, FeedMmMin = bit.FeedMmMin, PlungeMmMin = bit.PlungeMmMin,
                    });
                }

                if (operation.Paths.Count > 0) operations.Add(operation);
            }

            if (operations.Count > 0)
            {
                string summary = string.Join(" · ", groups.Select(g =>
                    string.Format(pt, "{0} ({1} furos)", g.Bit.Name, g.Hits + g.Slots)));
                plan.Outputs.Add(new CamOutput("3-furacao", LayerRole.Drilling, GCodeWriter.Write(operations, options),
                    $"{groups.Count} troca(s) de broca: {summary}"));
            }
        }

        // ------------------------------------------------ cutout
        var edge = board.WithRole(LayerRole.Cutout).FirstOrDefault(l => l.Gerber is not null)?.Gerber;
        if (edge is not null)
        {
            var tool = catalog.Find(selection.Cutout.ToolName ?? "") ?? catalog.OfKind(ToolKind.EndMill).FirstOrDefault();
            var loops = PolylineStitcher.Stitch(EdgeSegments(edge, dx, dy));
            if (tool is null)
            {
                plan.Warnings.Add("A biblioteca não tem fresa de topo para o recorte.");
            }
            else if (loops.Count == 0)
            {
                plan.Warnings.Add("O contorno da placa não forma um laço fechado; o recorte foi omitido.");
            }
            else
            {
                var operation = new Operation { Name = "Recorte", Tool = tool.WithNumber(1), Kind = ToolpathKind.Contour };
                operation.Paths.AddRange(ContourPlanner.Plan(loops, tool, new ContourOptions
                {
                    DepthMm = Math.Abs(selection.Cutout.DepthMm),
                    MaxDepthPerPassMm = selection.Cutout.MaxDepthPerPassMm,
                    UseTabs = selection.Cutout.UseTabs,
                    SafeZMm = selection.SafeZMm,
                }));
                plan.Outputs.Add(new CamOutput("4-recorte", LayerRole.Cutout, GCodeWriter.Write(new[] { operation }, options),
                    string.Format(pt, "{0} · {1} · {2:0.0} mm em {3} passadas", selection.Cutout.Name, tool.Name,
                        Math.Abs(selection.Cutout.DepthMm), operation.Paths.Select(p => p.DepthMm).Distinct().Count())));
            }
        }

        if (plan.Outputs.Count == 0) plan.Warnings.Add("Nenhuma camada marcada para gerar G-code.");
        return plan;
    }

    /// <summary>Writes every output as <c>&lt;folder&gt;/&lt;board&gt;-&lt;step&gt;.nc</c>; returns the paths in order.</summary>
    public IReadOnlyList<string> WriteTo(string folder, string boardName)
    {
        Directory.CreateDirectory(folder);
        var paths = new List<string>();
        foreach (var output in Outputs)
        {
            string path = Path.Combine(folder, $"{boardName}-{output.Name}.nc");
            File.WriteAllText(path, output.GCode);
            paths.Add(path);
        }

        return paths;
    }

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
                        segments.Add(contour.Select(p => new PointMm(p.X + dx, p.Y + dy)).ToList());
                    break;
            }
        }

        return segments;
    }
}
