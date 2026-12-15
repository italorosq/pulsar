namespace Pulsar.Core.Probing;

/// <summary>
/// Everything the probing routines need to know about the side probe (spring stem + Omron D2F) and the
/// touch plate. Both share the GRBL probe input; the routine in use decides which one is touching.
/// </summary>
/// <remarks>
/// The side probe sits beside the spindle: its tip is at <c>spindle + (OffsetX, OffsetY)</c>. To measure
/// the workpiece at (x, y) the machine moves the spindle to <c>(x − OffsetX, y − OffsetY)</c>. Every
/// distance here is in millimetres, every feed in mm/min.
/// </remarks>
public sealed record ProbeSettings
{
    /// <summary>X of the side-probe tip relative to the spindle axis.</summary>
    public double OffsetX { get; init; }

    /// <summary>Y of the side-probe tip relative to the spindle axis.</summary>
    public double OffsetY { get; init; }

    /// <summary>
    /// How far the side-probe tip hangs below the spindle nose. Informational: the height map is
    /// relative to a reference point, so this value never enters a cut.
    /// </summary>
    public double OffsetZ { get; init; }

    /// <summary>Feed of the first, fast descent.</summary>
    public double FastFeed { get; init; } = 200;

    /// <summary>Feed of the second, slow descent whose contact is the one recorded.</summary>
    public double SlowFeed { get; init; } = 30;

    /// <summary>Lift after the fast contact, before the slow descent.</summary>
    public double BackoffMm { get; init; } = 0.5;

    /// <summary>Longest fast descent. The routine never moves down further than this in one probe.</summary>
    public double MaxSearchMm { get; init; } = 5;

    /// <summary>Height above the surface at which the probe travels between points ("altura segura").</summary>
    public double ClearanceMm { get; init; } = 2;

    /// <summary>Thickness of the touch plate. Zero means "not configured" and blocks the plate wizard.</summary>
    public double PlateThicknessMm { get; init; }

    /// <summary>First step when walking outward to find a board edge.</summary>
    public double EdgeCoarseStepMm { get; init; } = 1;

    /// <summary>Resolution the edge is refined to.</summary>
    public double EdgeFineStepMm { get; init; } = 0.1;

    /// <summary>A drop larger than this relative to the board surface counts as "off the board".</summary>
    public double EdgeDropMm { get; init; } = 1;

    /// <summary>Furthest the edge search walks from the start point before giving up.</summary>
    public double EdgeSearchMaxMm { get; init; } = 80;

    /// <summary>Range above which a repeatability test is flagged.</summary>
    public double RepeatabilityLimitMm { get; init; } = 0.02;

    /// <summary>Spindle position, in machine coordinates, where tools are changed. Null: not set.</summary>
    public MachinePoint? ToolChangePosition { get; init; }

    /// <summary>
    /// Fast feed when the TOOL is the probe (map with the tool, zero on the copper). Kept low: a V bit
    /// tip is a few hundredths of a millimetre and breaks on the overshoot of a fast G38.
    /// </summary>
    public double ToolFastFeed { get; init; } = 60;

    /// <summary>Slow feed when the tool is the probe; this contact is the one recorded.</summary>
    public double ToolSlowFeed { get; init; } = 10;

    /// <summary>Highest fast feed accepted with the tool as the probe (mm/min).</summary>
    public const double ToolFeedCeiling = 100;

    /// <summary>Highest slow feed with the tool: the recorded contact must stop almost dead.</summary>
    public const double ToolSlowFeedCeiling = 25;

    /// <summary>
    /// How far below the travel height a grid point may search past the clearance. The side probe
    /// has spring travel; with the tool <see cref="For"/> limits it to 1 mm, so a point that falls off
    /// the board (1.6 mm of laminate) never drives the tip into the bed.
    /// </summary>
    public double GridOvershootMm { get; init; } = 3;

    /// <summary>
    /// What the map screen starts with (ADR 0005). The tool: the side probe is not built on the machine
    /// yet. The operator's last choice is saved here.
    /// </summary>
    public MapProbe DefaultMapProbe { get; init; } = MapProbe.Tool;

    /// <summary>The slow descent length: back to where the fast contact was, plus a margin.</summary>
    public double SlowSearchMm => BackoffMm + 1.0;

    /// <summary>Why these settings cannot drive a probe, or an empty list when they can.</summary>
    public IReadOnlyList<string> Validate(double probeMaxDepthMm = 10)
    {
        var errors = new List<string>();

        static bool Positive(double v) => double.IsFinite(v) && v > 0;

        if (!double.IsFinite(OffsetX) || !double.IsFinite(OffsetY) || !double.IsFinite(OffsetZ))
            errors.Add("Offset do apalpador inválido.");
        if (Math.Abs(OffsetX) > 200 || Math.Abs(OffsetY) > 200)
            errors.Add("Offset do apalpador maior que 200 mm: confira as medidas.");
        if (!Positive(FastFeed) || FastFeed > 2000) errors.Add("Avanço rápido do probe deve estar entre 0 e 2000 mm/min.");
        if (!Positive(SlowFeed) || SlowFeed > FastFeed) errors.Add("Avanço lento deve ser positivo e não maior que o rápido.");
        if (!Positive(BackoffMm) || BackoffMm > 3) errors.Add("Recuo entre as descidas deve estar entre 0 e 3 mm.");
        if (!Positive(MaxSearchMm) || MaxSearchMm > probeMaxDepthMm)
            errors.Add($"Distância máxima de busca deve estar entre 0 e {probeMaxDepthMm:0.##} mm.");
        if (!Positive(ClearanceMm) || ClearanceMm > 20) errors.Add("Altura segura deve estar entre 0 e 20 mm.");
        if (!double.IsFinite(PlateThicknessMm) || PlateThicknessMm < 0 || PlateThicknessMm > 20)
            errors.Add("Espessura da bolacha deve estar entre 0 e 20 mm.");
        if (!Positive(EdgeFineStepMm) || !Positive(EdgeCoarseStepMm) || EdgeFineStepMm > EdgeCoarseStepMm)
            errors.Add("Passos da busca de borda inválidos (fino ≤ grosso).");
        if (!Positive(EdgeDropMm) || EdgeDropMm >= MaxSearchMm)
            errors.Add("A queda de borda deve ser positiva e menor que a busca máxima.");
        if (!Positive(EdgeSearchMaxMm)) errors.Add("Alcance da busca de borda inválido.");
        if (!Positive(RepeatabilityLimitMm)) errors.Add("Limite de repetibilidade inválido.");
        if (ToolChangePosition is { IsFinite: false }) errors.Add("Posição de troca inválida.");
        if (!Positive(ToolFastFeed) || ToolFastFeed > ToolFeedCeiling)
            errors.Add($"Avanço rápido com a fresa deve estar entre 0 e {ToolFeedCeiling:0} mm/min (fresa V é frágil).");
        if (!Positive(ToolSlowFeed) || ToolSlowFeed > ToolFastFeed || ToolSlowFeed > ToolSlowFeedCeiling)
            errors.Add($"Avanço lento com a fresa deve estar entre 0 e {ToolSlowFeedCeiling:0} mm/min e não ser maior que o rápido com a fresa.");
        if (!Positive(GridOvershootMm) || GridOvershootMm > 10)
            errors.Add("A busca abaixo da altura segura deve estar entre 0 e 10 mm.");

        return errors;
    }

    /// <summary>
    /// The settings a routine uses when <paramref name="probe"/> touches the copper. For the tool:
    /// no X/Y/Z offset (the tool IS the probe), the slow tool feeds, and at most 1 mm of grid overshoot.
    /// </summary>
    public ProbeSettings For(MapProbe probe) => probe == MapProbe.Tool
        ? this with
        {
            OffsetX = 0,
            OffsetY = 0,
            OffsetZ = 0,
            FastFeed = ToolFastFeed,
            SlowFeed = ToolSlowFeed,
            GridOvershootMm = Math.Min(GridOvershootMm, 1.0),
        }
        : this;
}
