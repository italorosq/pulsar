using Pulsar.Core.Excellon;
using Pulsar.Core.Geometry;
using Pulsar.Core.Gerber;

namespace Pulsar.Core.Import;

public sealed class LayerFile
{
    public required string Path { get; init; }
    public required string FileName { get; init; }
    public required LayerKind Kind { get; init; }
    public required BoardLayer Layer { get; set; }
    public GerberDocument? Gerber { get; init; }
    public DrillProgram? Drill { get; init; }

    public string? FileFunction => Gerber?.FileFunction ?? Drill?.FileFunction;
}

/// <summary>The layers of one board, classified and parsed.</summary>
public sealed class BoardImport
{
    public string Name { get; set; } = "";
    public List<LayerFile> Layers { get; } = new();
    public List<string> Diagnostics { get; } = new();
    public BoundsMm BoardBounds { get; set; }

    public LayerFile? Layer(BoardLayer layer) => Layers.FirstOrDefault(l => l.Layer == layer);

    public GerberDocument? TopCopper => Layer(BoardLayer.CopperTop)?.Gerber;
    public GerberDocument? EdgeCuts => Layer(BoardLayer.EdgeCuts)?.Gerber;
    public DrillProgram? PlatedDrill => Layer(BoardLayer.DrillPlated)?.Drill;
    public DrillProgram? NonPlatedDrill => Layer(BoardLayer.DrillNonPlated)?.Drill;

    public static BoardImport FromFiles(IEnumerable<string> paths)
    {
        var import = new BoardImport();

        foreach (var path in paths.OrderBy(p => p, StringComparer.OrdinalIgnoreCase))
        {
            string fileName = Path.GetFileName(path);
            string extension = Path.GetExtension(fileName).ToLowerInvariant();
            if (extension is ".gbrjob" or ".json" or ".pdf" or ".png") continue;

            if (LayerClassifier.IsDrillExtension(fileName))
            {
                var drill = ExcellonParser.ParseFile(path);
                import.Layers.Add(new LayerFile
                {
                    Path = path,
                    FileName = fileName,
                    Kind = LayerKind.Drill,
                    Layer = LayerClassifier.Classify(fileName, drill.FileFunction),
                    Drill = drill,
                });
                continue;
            }

            if (!LayerClassifier.IsGerberExtension(fileName)) continue;

            var gerber = GerberParser.ParseFile(path);
            import.Layers.Add(new LayerFile
            {
                Path = path,
                FileName = fileName,
                Kind = LayerKind.Gerber,
                Layer = LayerClassifier.Classify(fileName, gerber.FileFunction),
                Gerber = gerber,
            });
        }

        import.ResolveBounds();
        import.Validate();
        return import;
    }

    public static BoardImport FromFolder(string folder) =>
        FromFiles(Directory.EnumerateFiles(folder, "*", SearchOption.TopDirectoryOnly));

    private void ResolveBounds()
    {
        if (EdgeCuts is not null)
        {
            // The Edge.Cuts path is the board edge; its stroke width is only how the line was
            // plotted, so the centreline bounds are the board size.
            var outline = EdgeCuts.RawBounds();
            if (outline.Width > 0 && outline.Height > 0)
            {
                BoardBounds = outline;
                return;
            }
        }

        var copper = TopCopper is null ? PolygonSet.Empty : GerberGeometryBuilder.Build(TopCopper);
        if (!copper.IsEmpty)
        {
            BoardBounds = copper.Bounds;
            Diagnostics.Add("No Edge.Cuts outline found; the copper bounds were used as the board size.");
            return;
        }

        Diagnostics.Add("No board outline or copper layer found.");
    }

    private void Validate()
    {
        if (TopCopper is null) Diagnostics.Add("No top copper layer found.");
        if (EdgeCuts is null) Diagnostics.Add("No Edge.Cuts layer found.");

        foreach (var layer in Layers)
        {
            if (layer.Layer == BoardLayer.Unknown)
            {
                Diagnostics.Add($"Could not tell which board layer '{layer.FileName}' is.");
            }
        }
    }
}
