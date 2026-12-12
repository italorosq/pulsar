using System.Text.Json;
using System.Text.Json.Serialization;

namespace Pulsar.Core.Cam;

/// <summary>
/// The operator's tool library: V-bits (tip and angle), drills (diameter) and end mills, each with a
/// suggested RPM, feed, plunge and depth. Saved as JSON.
/// </summary>
public sealed class ToolCatalog
{
    private static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() },
    };

    public List<Tool> Tools { get; init; } = new();

    public IEnumerable<Tool> OfKind(ToolKind kind) => Tools.Where(t => t.Kind == kind);

    public Tool? Find(string name) => Tools.FirstOrDefault(t => string.Equals(t.Name, name, StringComparison.OrdinalIgnoreCase));

    /// <summary>The drill closest to <paramref name="diameterMm"/>, or null when the library has none.</summary>
    public Tool? NearestDrill(double diameterMm) =>
        OfKind(ToolKind.Drill).OrderBy(t => Math.Abs(t.DiameterMm - diameterMm)).ThenBy(t => t.DiameterMm).FirstOrDefault();

    public static ToolCatalog Default() => new()
    {
        Tools =
        {
            new Tool { Name = "Fresa V 0,1 mm 30°", Kind = ToolKind.VBit, DiameterMm = 0.1, AngleDeg = 30, FeedMmMin = 150, PlungeMmMin = 40, Rpm = 12000, DefaultDepthMm = 0.05 },
            new Tool { Name = "Fresa V 0,2 mm 30°", Kind = ToolKind.VBit, DiameterMm = 0.2, AngleDeg = 30, FeedMmMin = 180, PlungeMmMin = 40, Rpm = 12000, DefaultDepthMm = 0.06 },
            new Tool { Name = "Fresa V 0,1 mm 20°", Kind = ToolKind.VBit, DiameterMm = 0.1, AngleDeg = 20, FeedMmMin = 120, PlungeMmMin = 30, Rpm = 12000, DefaultDepthMm = 0.05 },
            new Tool { Name = "Broca 0,6 mm", Kind = ToolKind.Drill, DiameterMm = 0.6, FeedMmMin = 50, PlungeMmMin = 40, Rpm = 12000, DefaultDepthMm = 1.9 },
            new Tool { Name = "Broca 0,8 mm", Kind = ToolKind.Drill, DiameterMm = 0.8, FeedMmMin = 60, PlungeMmMin = 50, Rpm = 12000, DefaultDepthMm = 1.9 },
            new Tool { Name = "Broca 1,0 mm", Kind = ToolKind.Drill, DiameterMm = 1.0, FeedMmMin = 60, PlungeMmMin = 50, Rpm = 11000, DefaultDepthMm = 1.9 },
            new Tool { Name = "Broca 1,2 mm", Kind = ToolKind.Drill, DiameterMm = 1.2, FeedMmMin = 60, PlungeMmMin = 50, Rpm = 10000, DefaultDepthMm = 1.9 },
            new Tool { Name = "Broca 3,0 mm", Kind = ToolKind.Drill, DiameterMm = 3.0, FeedMmMin = 50, PlungeMmMin = 40, Rpm = 8000, DefaultDepthMm = 1.9 },
            new Tool { Name = "Fresa de topo 1,0 mm", Kind = ToolKind.EndMill, DiameterMm = 1.0, FeedMmMin = 200, PlungeMmMin = 40, Rpm = 12000, DefaultDepthMm = 1.8 },
            new Tool { Name = "Fresa de topo 2,0 mm", Kind = ToolKind.EndMill, DiameterMm = 2.0, FeedMmMin = 300, PlungeMmMin = 60, Rpm = 10000, DefaultDepthMm = 1.8 },
        },
    };

    public static ToolCatalog LoadOrDefault(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                var tools = JsonSerializer.Deserialize<List<Tool>>(File.ReadAllText(path), Json);
                if (tools is { Count: > 0 }) return new ToolCatalog { Tools = tools };
            }
        }
        catch (Exception)
        {
            // A broken file falls back to the defaults; the next save rewrites it.
        }

        return Default();
    }

    public void Save(string path)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        File.WriteAllText(path, JsonSerializer.Serialize(Tools, Json));
    }
}
