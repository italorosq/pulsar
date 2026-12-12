using System.IO.Compression;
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

    /// <summary>What to do with this file; starts at the suggestion and the operator may change it.</summary>
    public LayerRole Role { get; set; }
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

    /// <summary>The layers with a given role, in file order.</summary>
    public IEnumerable<LayerFile> WithRole(LayerRole role) => Layers.Where(l => l.Role == role);
    public DrillProgram? NonPlatedDrill => Layer(BoardLayer.DrillNonPlated)?.Drill;

    public static BoardImport FromFiles(IEnumerable<string> paths)
    {
        var import = new BoardImport();

        foreach (var path in paths.OrderBy(p => p, StringComparer.OrdinalIgnoreCase))
        {
            string fileName = Path.GetFileName(path);
            string extension = Path.GetExtension(fileName).ToLowerInvariant();
            if (extension is ".gbrjob" or ".json" or ".pdf" or ".png") continue;

            bool excellonText = extension == ".txt" && SniffExcellon(path);
            if (LayerClassifier.IsDrillExtension(fileName) || excellonText)
            {
                var drill = ExcellonParser.ParseFile(path);
                import.Layers.Add(new LayerFile
                {
                    Path = path,
                    FileName = fileName,
                    Kind = LayerKind.Drill,
                    Layer = DrillLayer(fileName, drill.FileFunction),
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

        foreach (var layer in import.Layers) layer.Role = LayerClassifier.SuggestRole(layer.Layer);

        import.ResolveBounds();
        import.Validate();
        return import;
    }

    /// <summary>
    /// A .zip from KiCad, EasyEDA, JLC or Altium: extracted to a fresh temporary folder (entries that
    /// would escape it are refused) and imported from there, subfolders included.
    /// </summary>
    public static BoardImport FromZip(string zipPath)
    {
        string target = Path.Combine(Path.GetTempPath(), "Pulsar", "import", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(target);
        string root = Path.GetFullPath(target) + Path.DirectorySeparatorChar;

        using (var archive = System.IO.Compression.ZipFile.OpenRead(zipPath))
        {
            foreach (var entry in archive.Entries)
            {
                if (string.IsNullOrEmpty(entry.Name)) continue;
                string destination = Path.GetFullPath(Path.Combine(target, entry.FullName));
                if (!destination.StartsWith(root, StringComparison.OrdinalIgnoreCase))
                {
                    throw new InvalidDataException($"Entrada inválida no .zip: {entry.FullName}");
                }

                Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
                entry.ExtractToFile(destination, overwrite: true);
            }
        }

        var import = FromFiles(Directory.EnumerateFiles(target, "*", SearchOption.AllDirectories));
        import.Name = Path.GetFileNameWithoutExtension(zipPath);
        return import;
    }

    /// <summary>Files, folders or a single .zip, as dropped on the import screen.</summary>
    public static BoardImport FromPaths(IReadOnlyList<string> paths)
    {
        if (paths.Count == 1 && string.Equals(Path.GetExtension(paths[0]), ".zip", StringComparison.OrdinalIgnoreCase))
        {
            return FromZip(paths[0]);
        }

        var files = new List<string>();
        foreach (var path in paths)
        {
            if (Directory.Exists(path)) files.AddRange(Directory.EnumerateFiles(path, "*", SearchOption.TopDirectoryOnly));
            else files.Add(path);
        }

        var import = FromFiles(files);
        if (string.IsNullOrEmpty(import.Name) && paths.Count > 0)
        {
            import.Name = Directory.Exists(paths[0]) ? Path.GetFileName(paths[0].TrimEnd('\\', '/')) : Path.GetFileNameWithoutExtension(paths[0]);
        }

        return import;
    }

    private static BoardLayer DrillLayer(string fileName, string? fileFunction)
    {
        var layer = LayerClassifier.Classify(fileName, fileFunction);
        return layer is BoardLayer.DrillPlated or BoardLayer.DrillNonPlated ? layer : BoardLayer.DrillPlated;
    }

    private static bool SniffExcellon(string path)
    {
        try
        {
            return LayerClassifier.LooksLikeExcellon(File.ReadLines(path));
        }
        catch (IOException)
        {
            return false;
        }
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
