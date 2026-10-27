namespace Pulsar.Core.Import;

public enum BoardLayer
{
    Unknown,
    CopperTop,
    CopperBottom,
    EdgeCuts,
    DrillPlated,
    DrillNonPlated,
    MaskTop,
    MaskBottom,
    SilkTop,
    SilkBottom,
}

public enum LayerKind
{
    Gerber,
    Drill,
}

public static class LayerClassifier
{
    /// <summary>Classifies from the Gerber/Excellon file-function attribute (preferred).</summary>
    public static BoardLayer FromFileFunction(string? function)
    {
        if (string.IsNullOrWhiteSpace(function)) return BoardLayer.Unknown;

        string value = function.Trim();

        if (Starts(value, "Copper"))
        {
            if (Contains(value, "Top")) return BoardLayer.CopperTop;
            if (Contains(value, "Bot")) return BoardLayer.CopperBottom;
            return BoardLayer.Unknown;
        }

        if (Starts(value, "Profile")) return BoardLayer.EdgeCuts;

        if (Starts(value, "Soldermask"))
        {
            if (Contains(value, "Top")) return BoardLayer.MaskTop;
            if (Contains(value, "Bot")) return BoardLayer.MaskBottom;
            return BoardLayer.Unknown;
        }

        if (Starts(value, "Legend") || Starts(value, "Silkscreen"))
        {
            if (Contains(value, "Top")) return BoardLayer.SilkTop;
            if (Contains(value, "Bot")) return BoardLayer.SilkBottom;
            return BoardLayer.Unknown;
        }

        if (Starts(value, "NonPlated")) return BoardLayer.DrillNonPlated;
        if (Starts(value, "Plated")) return BoardLayer.DrillPlated;

        return BoardLayer.Unknown;
    }

    /// <summary>Falls back to the file name, which KiCad and Protel both encode.</summary>
    public static BoardLayer FromFileName(string fileName)
    {
        string name = fileName.ToLowerInvariant();
        string extension = Path.GetExtension(name);

        if (name.Contains("edge_cuts") || extension == ".gko" || name.Contains("-edge")) return BoardLayer.EdgeCuts;
        if (name.Contains("npth")) return BoardLayer.DrillNonPlated;
        if (name.Contains("pth")) return BoardLayer.DrillPlated;

        if (name.Contains("f_cu") || extension == ".gtl") return BoardLayer.CopperTop;
        if (name.Contains("b_cu") || extension == ".gbl") return BoardLayer.CopperBottom;

        if (name.Contains("f_mask") || extension == ".gtm") return BoardLayer.MaskTop;
        if (name.Contains("b_mask") || extension == ".gbm") return BoardLayer.MaskBottom;

        if (name.Contains("f_silkscreen") || extension == ".gto") return BoardLayer.SilkTop;
        if (name.Contains("b_silkscreen") || extension == ".gbo") return BoardLayer.SilkBottom;

        if (extension is ".drl" or ".xln") return BoardLayer.DrillPlated;

        return BoardLayer.Unknown;
    }

    public static BoardLayer Classify(string fileName, string? fileFunction)
    {
        BoardLayer fromFunction = FromFileFunction(fileFunction);
        return fromFunction != BoardLayer.Unknown ? fromFunction : FromFileName(fileName);
    }

    public static bool IsDrillExtension(string fileName) =>
        Path.GetExtension(fileName).ToLowerInvariant() is ".drl" or ".xln";

    public static bool IsGerberExtension(string fileName) =>
        Path.GetExtension(fileName).ToLowerInvariant() is
            ".gbr" or ".gtl" or ".gbl" or ".gko" or ".gtm" or ".gbm" or ".gto" or ".gbo" or ".gbs" or ".gts";

    private static bool Starts(string value, string prefix) =>
        value.StartsWith(prefix, StringComparison.OrdinalIgnoreCase);

    private static bool Contains(string value, string text) =>
        value.Contains(text, StringComparison.OrdinalIgnoreCase);
}
