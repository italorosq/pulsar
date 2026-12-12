using System.Globalization;
using Pulsar.Core.Safety;

namespace Pulsar.Core.Probing;

/// <summary>The result of a touch-plate zero.</summary>
/// <param name="ContactZ">Machine Z of the spindle when the tool touched the plate.</param>
public sealed record ToolZeroResult(bool Ok, double ContactZ, string Message);

/// <summary>
/// Zeroes Z for the tool in the collet with the touch plate, and moves to the tool-change position.
/// </summary>
/// <remarks>
/// <para>The plate lies on the copper at the height map's reference point and its clip is on the tool.
/// A fast and a slow bounded <c>G38.3</c> find the plate's top; the work Z there is set to the plate
/// thickness with <c>G10 L20 P1</c>, so Z0 is the copper at the reference — exactly what the relative
/// map expects.</para>
/// <para>The routine returns the tool to the height it started from and writes the offset for that
/// height (<c>Z = thickness + start − contact</c>), so nothing is sent while the tool still presses
/// the plate.</para>
/// </remarks>
public sealed class ToolZeroRoutine
{
    private readonly ProbeRoutine _probe;

    public ToolZeroRoutine(ProbeRoutine probe) => _probe = probe ?? throw new ArgumentNullException(nameof(probe));

    /// <summary>Probes the plate under the tool and writes the work Z offset.</summary>
    public async Task<ToolZeroResult> ZeroOnPlateAsync(CancellationToken ct)
    {
        double thickness = _probe.Settings.PlateThicknessMm;
        if (!(thickness > 0))
        {
            return new ToolZeroResult(false, 0,
                "Informe a espessura da bolacha em Configurações (medida com paquímetro) antes de zerar.");
        }

        var outcome = await _probe.ProbeHereAsync(ct).ConfigureAwait(false);
        if (!outcome.Touched)
        {
            return new ToolZeroResult(false, 0, outcome.Message ?? "A fresa não tocou a bolacha.");
        }

        await _probe.Machine.SyncAsync(ct).ConfigureAwait(false);
        double startZ = _probe.Machine.Position.Z;
        double workZ = thickness + (startZ - outcome.Z);

        await _probe.Machine.SendAsync("G10 L20 P1 Z" + workZ.ToString("0.####", CultureInfo.InvariantCulture), ct)
            .ConfigureAwait(false);
        await _probe.Machine.SyncAsync(ct).ConfigureAwait(false);

        return new ToolZeroResult(true, outcome.Z,
            string.Format(CultureInfo.GetCultureInfo("pt-BR"),
                "Z zerado com a bolacha ({0:0.###} mm). RETIRE A BOLACHA e a garra antes de fresar.", thickness));
    }

    /// <summary>
    /// Moves the spindle to (x, y) in machine coordinates at <paramref name="travelZ"/>, rising first.
    /// </summary>
    public async Task<string?> MoveToAsync(double x, double y, double travelZ, CancellationToken ct, string what = "Destino")
    {
        string? ready = _probe.CheckReady();
        if (ready is not null) return ready;

        var envelope = _probe.Envelope;
        var here = _probe.Machine.Position;
        double liftZ = Math.Max(here.Z, travelZ);
        string? problem = envelope.Check(new MachinePoint(x, y, travelZ), what)
                          ?? envelope.Check(new MachinePoint(here.X, here.Y, liftZ), "Altura de deslocamento");
        if (problem is not null) return problem;

        if (here.Z < liftZ - MachineEnvelope.ToleranceMm)
        {
            await _probe.Machine.SendAsync("G53 G0 Z" + ProbeRoutine.F(liftZ), ct).ConfigureAwait(false);
        }

        await _probe.Machine.SendAsync($"G53 G0 X{ProbeRoutine.F(x)} Y{ProbeRoutine.F(y)}", ct).ConfigureAwait(false);
        await _probe.Machine.SendAsync("G53 G0 Z" + ProbeRoutine.F(travelZ), ct).ConfigureAwait(false);
        await _probe.Machine.SyncAsync(ct).ConfigureAwait(false);
        return null;
    }

    /// <summary>Goes to the configured tool-change position: up to the top of Z first, then over.</summary>
    public async Task<string?> MoveToToolChangeAsync(CancellationToken ct)
    {
        if (_probe.Settings.ToolChangePosition is not MachinePoint target)
        {
            return "A posição de troca não está configurada (Configurações → Gravar posição de troca).";
        }

        double top = _probe.Envelope.ZMax - 1;
        string? up = await MoveToAsync(_probe.Machine.Position.X, _probe.Machine.Position.Y, top, ct, "Subida")
            .ConfigureAwait(false);
        if (up is not null) return up;

        return await MoveToAsync(target.X, target.Y, target.Z, ct, "Posição de troca").ConfigureAwait(false);
    }
}
