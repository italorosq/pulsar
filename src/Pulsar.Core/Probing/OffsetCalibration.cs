namespace Pulsar.Core.Probing;

/// <summary>
/// Calibration of the side-probe X/Y offset with a witness mark and a drilled hole.
/// </summary>
/// <remarks>
/// <para>The operator marks a point P with the side probe (the spindle goes to <c>P − offset</c>), then
/// mills a shallow hole with the tool at the same nominal P, and measures the hole's displacement from
/// the mark: <c>d = hole − mark</c>.</para>
/// <para>With the configured offset <c>o</c> and the true one <c>t</c>, the probe actually touched at
/// <c>P − o + t</c> and the hole is at <c>P</c>, so <c>d = o − t</c> and the corrected offset is
/// <c>t = o − d</c>.</para>
/// </remarks>
public static class OffsetCalibration
{
    /// <summary>The largest correction accepted in one step; bigger than this is a measuring mistake.</summary>
    public const double MaxCorrectionMm = 10;

    /// <param name="settings">Current settings (offset <c>o</c>).</param>
    /// <param name="holeMinusMarkX">Measured X displacement of the hole relative to the mark, mm.</param>
    /// <param name="holeMinusMarkY">Measured Y displacement of the hole relative to the mark, mm.</param>
    public static ProbeSettings Correct(ProbeSettings settings, double holeMinusMarkX, double holeMinusMarkY)
    {
        ArgumentNullException.ThrowIfNull(settings);

        if (!double.IsFinite(holeMinusMarkX) || !double.IsFinite(holeMinusMarkY))
            throw new ArgumentException("Deslocamento medido inválido.");
        if (Math.Abs(holeMinusMarkX) > MaxCorrectionMm || Math.Abs(holeMinusMarkY) > MaxCorrectionMm)
            throw new ArgumentException(
                $"Deslocamento acima de {MaxCorrectionMm:0} mm: confira a medida (furo − marca) antes de corrigir.");

        return settings with
        {
            OffsetX = settings.OffsetX - holeMinusMarkX,
            OffsetY = settings.OffsetY - holeMinusMarkY,
        };
    }

    /// <summary>Where the spindle goes to mark workpiece point (px, py) with the side probe.</summary>
    public static (double X, double Y) MarkSpindlePosition(ProbeSettings settings, double px, double py) =>
        (px - settings.OffsetX, py - settings.OffsetY);
}
