using System.IO.Compression;
using System.Text.Json;
using System.Text.Json.Serialization;
using Pulsar.Core.Geometry;
using Pulsar.Core.Import;

namespace Pulsar.Core.Jobs;

public sealed record ProjectLayer(string FileName, string Kind, string Layer, string? Function, int Count);

public sealed record ProjectManifest(
    int SchemaVersion,
    string Name,
    string CreatedAt,
    double MinX,
    double MinY,
    double MaxX,
    double MaxY,
    IReadOnlyList<ProjectLayer> Layers)
{
    [JsonIgnore]
    public BoundsMm Bounds => new(MinX, MinY, MaxX, MaxY);
}

/// <summary>
/// A .pulsar file is a ZIP holding project.json and the source Gerber/Excellon files.
/// The manifest is the reproducible record of what the job was cut from.
/// </summary>
public static class PulsarProject
{
    public const int CurrentSchemaVersion = 1;
    public const string ManifestFileName = "project.json";
    public const string SourcesFolder = "sources";

    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    public static ProjectManifest Save(string zipPath, string name, BoardImport import)
    {
        string staging = Path.Combine(Path.GetTempPath(), "pulsar-project-" + Guid.NewGuid().ToString("N"));

        try
        {
            Directory.CreateDirectory(staging);
            string sources = Path.Combine(staging, SourcesFolder);
            Directory.CreateDirectory(sources);

            var layers = new List<ProjectLayer>();

            foreach (var layer in import.Layers)
            {
                string target = Path.Combine(sources, layer.FileName);
                File.Copy(layer.Path, target, overwrite: true);

                layers.Add(new ProjectLayer(
                    layer.FileName,
                    layer.Kind.ToString(),
                    layer.Layer.ToString(),
                    layer.FileFunction,
                    layer.Gerber?.Objects.Count ?? (layer.Drill?.Hits.Count ?? 0) + (layer.Drill?.Slots.Count ?? 0)));
            }

            var manifest = new ProjectManifest(
                CurrentSchemaVersion,
                name,
                DateTimeOffset.Now.ToString("O"),
                import.BoardBounds.MinX,
                import.BoardBounds.MinY,
                import.BoardBounds.MaxX,
                import.BoardBounds.MaxY,
                layers);

            File.WriteAllText(Path.Combine(staging, ManifestFileName),
                JsonSerializer.Serialize(manifest, JsonOptions));

            if (File.Exists(zipPath)) File.Delete(zipPath);
            ZipFile.CreateFromDirectory(staging, zipPath, CompressionLevel.Optimal, includeBaseDirectory: false);

            return manifest;
        }
        finally
        {
            try { Directory.Delete(staging, recursive: true); } catch (IOException) { /* best effort */ }
        }
    }

    /// <summary>Extracts the project into <paramref name="extractFolder"/> and returns its manifest.</summary>
    public static ProjectManifest Open(string zipPath, string extractFolder)
    {
        if (Directory.Exists(extractFolder))
        {
            foreach (var file in Directory.EnumerateFiles(extractFolder, "*", SearchOption.AllDirectories))
            {
                File.Delete(file);
            }
        }

        Directory.CreateDirectory(extractFolder);
        ZipFile.ExtractToDirectory(zipPath, extractFolder, overwriteFiles: true);

        string manifestPath = Path.Combine(extractFolder, ManifestFileName);
        if (!File.Exists(manifestPath))
        {
            throw new InvalidDataException("The .pulsar file has no project.json.");
        }

        var manifest = JsonSerializer.Deserialize<ProjectManifest>(File.ReadAllText(manifestPath), JsonOptions)
                       ?? throw new InvalidDataException("The project.json is empty.");

        if (manifest.SchemaVersion > CurrentSchemaVersion)
        {
            throw new InvalidDataException(
                $"The project was written by a newer Pulsar (schema {manifest.SchemaVersion}).");
        }

        return manifest;
    }

    /// <summary>The folder holding the extracted sources, for re-importing after Open.</summary>
    public static string SourcesOf(string extractFolder) => Path.Combine(extractFolder, SourcesFolder);
}

