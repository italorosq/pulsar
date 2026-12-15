using Pulsar.Engine.GCode;
using Pulsar.Core.GCode;
using Pulsar.Core.Jobs;

namespace Pulsar.Core.Leveling;

/// <summary>Where the G-code's X0 Y0 sits relative to a map measured in machine coordinates.</summary>
public enum MapZero
{
    /// <summary>The work zero that was active when the map was measured (stored in the .pmap).</summary>
    SavedInMap,

    /// <summary>The map's reference point is at a given (x, y) of the G-code.</summary>
    ReferenceAt,

    /// <summary>The G-code's X0 Y0 is the lower-left node of the map.</summary>
    LowerLeftCorner,
}

/// <summary>The corrected program and what was done to it.</summary>
public sealed record OfflineLevelingResult(IReadOnlyList<string> Lines, string Summary, int OutsideGrid);

/// <summary>
/// Applies a saved height map to a G-code file with no machine connected, so the result can be run
/// later or by another sender.
/// </summary>
public static class OfflineLeveling
{
    public static IHeightField FieldFrom(HeightMap map, MapZero zero, double referenceX = 0, double referenceY = 0)
    {
        ArgumentNullException.ThrowIfNull(map);

        var (g54X, g54Y) = zero switch
        {
            MapZero.SavedInMap when map is { WorkOffsetX: double x, WorkOffsetY: double y } => (x, y),
            MapZero.SavedInMap => throw new InvalidOperationException(
                "Este mapa não guarda o zero X/Y. Informe onde o ponto de referência fica no G-code."),
            MapZero.ReferenceAt => (map.ReferenceX - referenceX, map.ReferenceY - referenceY),
            _ => (map.MinX, map.MinY),
        };

        return map.InWorkCoordinates(g54X, g54Y);
    }

    public static OfflineLevelingResult Apply(IReadOnlyList<string> source, IHeightField field,
                                              double maxSegmentMm = 1.0)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(field);

        // The same chain the app uses before sending: repair, normalise, repair again.
        var raw = Sanitize(source);
        var program = GCodeProgram.Parse(ToolChangeMap.Normalize(raw));
        if (!program.IsValid) throw new InvalidOperationException("Arquivo recusado: " + program.Problems[0]);
        var normalised = Sanitize(program.Normalized);

        var result = LevelingPipeline.Apply(normalised, field, new LevelingOptions(Math.Max(0.1, maxSegmentMm)));
        if (result.CorrectedPoints == 0)
            throw new InvalidOperationException("Nenhum corte para corrigir: o arquivo não desce até a superfície (Z ≤ 0).");

        var lines = new List<string>
        {
            "(Pulsar: mapa de altura aplicado)",
            "(Zere o Z no ponto de referencia do mapa antes de executar)",
        };
        lines.AddRange(result.Lines);

        return new OfflineLevelingResult(lines, LevelingPipeline.Describe(result), result.OutsideGrid);
    }

    private static IReadOnlyList<string> Sanitize(IReadOnlyList<string> lines)
    {
        var sanitized = GCodeSanitizer.Apply(lines);
        if (sanitized.HasBlocks)
            throw new InvalidOperationException("Arquivo recusado: " + sanitized.Blocks[0]);
        return sanitized.Lines;
    }
}
