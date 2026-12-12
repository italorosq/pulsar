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

/// <summary>What the operator wants done with a layer file.</summary>
public enum LayerRole
{
    Ignore,

    /// <summary>Isolation routing of the top copper.</summary>
    Isolation,

    /// <summary>Isolation of the bottom copper, mirrored (double-sided boards).</summary>
    IsolationBottom,

    Drilling,

    /// <summary>The board outline, cut out at the end.</summary>
    Cutout,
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

    /// <summary>
    /// Falls back to the file name: KiCad (<c>board-F_Cu.gbr</c>, <c>board-PTH.drl</c>), EasyEDA
    /// (<c>Gerber_TopLayer.GTL</c>, <c>Drill_PTH_Through.DRL</c>) and Altium/Protel extensions
    /// (<c>.GTL .GBL .GKO .GM1 .GTS .GTO</c>, NC drill <c>.TXT</c>).
    /// </summary>
    public static BoardLayer FromFileName(string fileName)
    {
        string name = Path.GetFileName(fileName).ToLowerInvariant();
        string extension = Path.GetExtension(name);
        string stem = Path.GetFileNameWithoutExtension(name);

        // Non-copper layers first: their names contain "top"/"bottom" too.
        if (name.Contains("paste") || extension is ".gtp" or ".gbp") return BoardLayer.Unknown;
        if (name.Contains("f_mask") || name.Contains("topsoldermask") || name.Contains("top_solder") || extension is ".gts" or ".gtm")
            return BoardLayer.MaskTop;
        if (name.Contains("b_mask") || name.Contains("bottomsoldermask") || name.Contains("bottom_solder") || extension is ".gbs" or ".gbm")
            return BoardLayer.MaskBottom;
        if (name.Contains("f_silkscreen") || name.Contains("f_silks") || name.Contains("topsilk") || extension == ".gto")
            return BoardLayer.SilkTop;
        if (name.Contains("b_silkscreen") || name.Contains("b_silks") || name.Contains("bottomsilk") || extension == ".gbo")
            return BoardLayer.SilkBottom;

        if (name.Contains("edge_cuts") || name.Contains("edge.cuts") || name.Contains("boardoutline") || name.Contains("board_outline")
            || stem.EndsWith("outline") || stem.EndsWith("-edge") || extension is ".gko" or ".gm1" or ".gml" or ".gm")
            return BoardLayer.EdgeCuts;

        if (name.Contains("npth") || name.Contains("non-plated") || name.Contains("nonplated")) return BoardLayer.DrillNonPlated;
        if (name.Contains("pth") || name.Contains("plated") || name.Contains("roundholes") || name.Contains("slotholes")
            || stem.EndsWith("drill") || name.StartsWith("drill"))
        {
            return IsDrillExtension(name) || extension == ".txt" ? BoardLayer.DrillPlated : BoardLayer.Unknown;
        }

        if (name.Contains("f_cu") || name.Contains("toplayer") || name.Contains("top_layer") || extension == ".gtl") return BoardLayer.CopperTop;
        if (name.Contains("b_cu") || name.Contains("bottomlayer") || name.Contains("bottom_layer") || extension == ".gbl") return BoardLayer.CopperBottom;

        if (extension is ".drl" or ".xln" or ".exc") return BoardLayer.DrillPlated;

        return BoardLayer.Unknown;
    }

    /// <summary>The job a layer usually gets, for the operator to confirm or change.</summary>
    public static LayerRole SuggestRole(BoardLayer layer) => layer switch
    {
        BoardLayer.CopperTop => LayerRole.Isolation,
        BoardLayer.CopperBottom => LayerRole.IsolationBottom,
        BoardLayer.EdgeCuts => LayerRole.Cutout,
        BoardLayer.DrillPlated or BoardLayer.DrillNonPlated => LayerRole.Drilling,
        _ => LayerRole.Ignore,
    };

    /// <summary>
    /// True for an Excellon program whatever its extension (Altium writes NC drill as .TXT): the
    /// header starts with M48, or tool definitions like <c>T01C0.800</c> appear early.
    /// </summary>
    public static bool LooksLikeExcellon(IEnumerable<string> firstLines)
    {
        foreach (string raw in firstLines.Take(40))
        {
            string line = raw.Trim().ToUpperInvariant();
            if (line == "M48") return true;
            if (System.Text.RegularExpressions.Regex.IsMatch(line, @"^T\d+(F\d+)?(S\d+)?C\d*\.?\d+")) return true;
        }

        return false;
    }

    public static BoardLayer Classify(string fileName, string? fileFunction)
    {
        BoardLayer fromFunction = FromFileFunction(fileFunction);
        return fromFunction != BoardLayer.Unknown ? fromFunction : FromFileName(fileName);
    }

    public static bool IsDrillExtension(string fileName) =>
        Path.GetExtension(fileName).ToLowerInvariant() is ".drl" or ".xln" or ".exc";

    public static bool IsGerberExtension(string fileName) =>
        Path.GetExtension(fileName).ToLowerInvariant() is
            ".gbr" or ".ger" or ".gtl" or ".gbl" or ".gko" or ".gm1" or ".gml" or ".gm" or ".gtm" or ".gbm"
            or ".gto" or ".gbo" or ".gbs" or ".gts" or ".gtp" or ".gbp";

    private static bool Starts(string value, string prefix) =>
        value.StartsWith(prefix, StringComparison.OrdinalIgnoreCase);

    private static bool Contains(string value, string text) =>
        value.Contains(text, StringComparison.OrdinalIgnoreCase);
}
