using System.Globalization;

namespace Pulsar.Core.Probing;

/// <summary>A position in MACHINE coordinates (MPos), in millimetres.</summary>
public readonly record struct MachinePoint(double X, double Y, double Z)
{
    public bool IsFinite => double.IsFinite(X) && double.IsFinite(Y) && double.IsFinite(Z);

    public override string ToString() => string.Create(
        CultureInfo.InvariantCulture, $"({X:0.###}, {Y:0.###}, {Z:0.###})");
}
