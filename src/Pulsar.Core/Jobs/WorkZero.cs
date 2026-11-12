using System.Text.Json;
using System.Text.Json.Serialization;
using coppercli.Core.Util;

namespace Pulsar.Core.Jobs;

public sealed record WorkZero(
    double X,
    double Y,
    double Z,
    bool XSet,
    bool YSet,
    bool ZSet,
    string SavedAt)
{
    public const double ToleranceMm = 0.001;

    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    [JsonIgnore]
    public bool HasAnyAxis => XSet || YSet || ZSet;

    public bool Matches(Vector3 g54) =>
        (!XSet || Math.Abs(g54.X - X) <= ToleranceMm)
        && (!YSet || Math.Abs(g54.Y - Y) <= ToleranceMm)
        && (!ZSet || Math.Abs(g54.Z - Z) <= ToleranceMm);

    public bool IsSane(double widthMm, double heightMm, double zMm) =>
        (!XSet || Math.Abs(X) <= widthMm + ToleranceMm)
        && (!YSet || Math.Abs(Y) <= heightMm + ToleranceMm)
        && (!ZSet || Math.Abs(Z) <= zMm + ToleranceMm);

    public void Save(string path)
    {
        string? directory = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(directory)) Directory.CreateDirectory(directory);

        string temp = path + ".tmp";
        File.WriteAllText(temp, JsonSerializer.Serialize(this, JsonOptions));
        File.Move(temp, path, overwrite: true);
    }

    public static WorkZero? Load(string path)
    {
        try
        {
            if (!File.Exists(path)) return null;

            var zero = JsonSerializer.Deserialize<WorkZero>(File.ReadAllText(path));
            if (zero is null || !zero.HasAnyAxis) return null;
            if (!double.IsFinite(zero.X) || !double.IsFinite(zero.Y) || !double.IsFinite(zero.Z)) return null;

            return zero;
        }
        catch (Exception)
        {
            return null;
        }
    }

    public static void Delete(string path)
    {
        try
        {
            if (File.Exists(path)) File.Delete(path);
        }
        catch (Exception)
        {
        }
    }
}
