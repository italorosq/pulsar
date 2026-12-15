namespace Pulsar.Core.Probing;

/// <summary>What touches the copper while the height map is measured (ADR 0005).</summary>
public enum MapProbe
{
    /// <summary>The spring side probe beside the spindle, no tool in the collet, with its X/Y offset.</summary>
    SideProbe,

    /// <summary>
    /// The milling tool itself: a clip on the tool or collet, the copper wired to the probe input, offset 0.
    /// The reference contact is also the tool's Z zero, as long as the tool is not changed afterwards.
    /// </summary>
    Tool,
}
