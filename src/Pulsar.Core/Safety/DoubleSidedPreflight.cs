using Pulsar.Core.Geometry;
using Pulsar.Core.Jobs;

namespace Pulsar.Core.Safety;

/// <summary>Additional gates for executing a job on a particular PCB face.</summary>
public static class DoubleSidedPreflight
{
    public static PreflightResult Check(
        MachineFacts machine,
        MachineLimits limits,
        JobExtents job,
        FaceJob face,
        BoardPreparation preparation,
        double alignmentToleranceMm = 0.1)
    {
        var result = JobPreflight.Check(machine, limits, job);

        if (face.Side == BoardSide.Bottom && !preparation.BoardWasFlipped)
        {
            result.Blocks.Add("Face inferior não preparada: confirme que a placa foi virada.");
        }

        if (!preparation.FiducialsMeasured || preparation.Alignment is null)
        {
            result.Blocks.Add("Meça os dois fiduciais antes de executar esta face.");
        }
        else if (!preparation.Alignment.Value.IsWithin(alignmentToleranceMm))
        {
            result.Blocks.Add(
                $"Alinhamento excede o limite de {alignmentToleranceMm:0.###} mm " +
                $"(erro máximo {preparation.Alignment.Value.MaximumErrorMm:0.###} mm).");
        }

        if (!preparation.HeightMapComplete || !preparation.HeightMapApplied)
        {
            result.Blocks.Add($"O mapa de altura da face {face.Side} não está completo e aplicado.");
        }

        CheckTransformedBounds(face.MachineBounds, limits, result);
        return result;
    }

    private static void CheckTransformedBounds(BoundsMm bounds, MachineLimits limits, PreflightResult result)
    {
        if (bounds.MinX < limits.MinX - MachineLimits.ToleranceMm
            || bounds.MaxX > limits.MaxX + MachineLimits.ToleranceMm)
        {
            result.Blocks.Add(
                $"A transformação da face sai do curso X ({bounds.MinX:0.###} a {bounds.MaxX:0.###} mm).");
        }

        if (bounds.MinY < limits.MinY - MachineLimits.ToleranceMm
            || bounds.MaxY > limits.MaxY + MachineLimits.ToleranceMm)
        {
            result.Blocks.Add(
                $"A transformação da face sai do curso Y ({bounds.MinY:0.###} a {bounds.MaxY:0.###} mm).");
        }
    }
}
