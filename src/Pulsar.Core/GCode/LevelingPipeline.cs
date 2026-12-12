using Pulsar.Core.Leveling;

namespace Pulsar.Core.GCode;

/// <summary>Options of the full height-map correction.</summary>
/// <param name="MaxSegmentMm">Longest straight piece after arcs and long G1 are cut up (default 1 mm).</param>
/// <param name="ClearanceMm">Height a rapid rises to before crossing in X/Y from below it.</param>
public sealed record LevelingOptions(double MaxSegmentMm = 1.0, double ClearanceMm = 5);

/// <summary>
/// Arcs → chords, long G1 → pieces of at most N mm, then the map added to every cut point. Rapids are
/// never moved; only feed moves at or below the surface follow the board.
/// </summary>
public static class LevelingPipeline
{
    public static LevelingResult Apply(IReadOnlyList<string> lines, IHeightField field, LevelingOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(lines);
        ArgumentNullException.ThrowIfNull(field);
        options ??= new LevelingOptions();

        var straight = ArcLinearizer.Apply(lines, options.MaxSegmentMm);
        var pieces = SegmentSubdivider.Apply(straight, options.MaxSegmentMm);
        return LevelingTransform.ApplyField(pieces, field, options.ClearanceMm);
    }

    /// <summary>A one-line summary in pt-BR for the operator.</summary>
    public static string Describe(LevelingResult result)
    {
        string text = result.CorrectedPoints == 0
            ? "Nenhum ponto de corte para corrigir."
            : $"{result.CorrectedPoints} pontos corrigidos, de {result.MinCorrection:+0.000;-0.000} a {result.MaxCorrection:+0.000;-0.000} mm.";
        if (result.OutsideGrid > 0)
        {
            text += $" ATENÇÃO: {result.OutsideGrid} ponto(s) fora da grade usaram o valor da borda — aumente a área do mapa.";
        }

        return text;
    }
}
