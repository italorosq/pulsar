namespace Pulsar.Core.Geometry;

/// <summary>
/// Geometry is computed in integer nanometres, the unit Clipper2 needs to stay exact.
/// Board coordinates are millimetres at the edges only.
/// </summary>
public static class Units
{
    public const long NanoPerMm = 1_000_000;

    public static long ToNano(double millimetres) =>
        (long)Math.Round(millimetres * NanoPerMm, MidpointRounding.AwayFromZero);

    public static double ToMillimetres(long nanometres) => nanometres / (double)NanoPerMm;

    public static double ToMillimetresSquared(long squareNanometres) =>
        squareNanometres / (double)(NanoPerMm * NanoPerMm);
}
