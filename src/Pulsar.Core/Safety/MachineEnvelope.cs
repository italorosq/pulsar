using Pulsar.Core.Probing;

namespace Pulsar.Core.Safety;

/// <summary>
/// The travel of the machine in MACHINE coordinates (MPos). Every <c>G53</c> move a probing routine
/// sends is checked against it first.
/// </summary>
/// <remarks>
/// Standard GRBL 1.1 places machine zero at the homing corner and the rest of the travel on the
/// negative side ([−travel, 0] on each axis), which is the default here. A controller that reports
/// otherwise (GRBL_ESP32 with <c>$Homing/MPos</c>) needs the bounds set in the profile; the routines
/// refuse to run while the position right after homing lies outside the envelope.
/// </remarks>
public sealed record MachineEnvelope(
    double XMin, double XMax,
    double YMin, double YMax,
    double ZMin, double ZMax)
{
    public const double ToleranceMm = 0.01;

    /// <summary>GRBL's default convention: machine zero at home, travel toward negative.</summary>
    public static MachineEnvelope FromTravel(double travelX, double travelY, double travelZ) =>
        new(-travelX, 0, -travelY, 0, -travelZ, 0);

    public bool IsUsable =>
        double.IsFinite(XMin) && double.IsFinite(XMax) && XMax > XMin
        && double.IsFinite(YMin) && double.IsFinite(YMax) && YMax > YMin
        && double.IsFinite(ZMin) && double.IsFinite(ZMax) && ZMax > ZMin;

    public bool ContainsXY(double x, double y) =>
        IsUsable
        && x >= XMin - ToleranceMm && x <= XMax + ToleranceMm
        && y >= YMin - ToleranceMm && y <= YMax + ToleranceMm;

    public bool ContainsZ(double z) =>
        IsUsable && z >= ZMin - ToleranceMm && z <= ZMax + ToleranceMm;

    public bool Contains(MachinePoint p) => p.IsFinite && ContainsXY(p.X, p.Y) && ContainsZ(p.Z);

    /// <summary>Why <paramref name="target"/> cannot be reached, or null when it can.</summary>
    public string? Check(MachinePoint target, string what)
    {
        if (!IsUsable) return "O curso da máquina (MPos) não está configurado.";
        if (!target.IsFinite) return $"{what}: posição inválida.";
        if (!ContainsXY(target.X, target.Y))
            return $"{what} fora do curso da máquina: X{target.X:0.###} Y{target.Y:0.###} (MPos).";
        if (!ContainsZ(target.Z))
            return $"{what} fora do curso Z: Z{target.Z:0.###} (MPos).";
        return null;
    }
}
