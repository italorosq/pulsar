using Pulsar.Core.Probing;

namespace Pulsar.Core.Leveling;

/// <summary>Pauses a long routine between points. Thread-safe.</summary>
public sealed class PauseGate
{
    private volatile TaskCompletionSource<bool>? _paused;

    public bool IsPaused => _paused is not null;

    public void Pause() => Interlocked.CompareExchange(
        ref _paused, new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously), null);

    public void Resume() => Interlocked.Exchange(ref _paused, null)?.TrySetResult(true);

    public Task WaitIfPausedAsync(CancellationToken ct) =>
        _paused is { } gate ? gate.Task.WaitAsync(ct) : Task.CompletedTask;
}

public sealed record HeightMapProgress(int Done, int Total, string Message);

/// <summary>Why a map run ended.</summary>
public sealed record HeightMapRunResult(bool Complete, string Message)
{
    public static HeightMapRunResult Stopped(string message) => new(false, message);
}

/// <summary>
/// Measures a <see cref="HeightMap"/> with the side probe: the reference point first, then every
/// unmeasured node in zig-zag order, then the reference again to show drift.
/// </summary>
/// <remarks>
/// Travel happens at the highest contact measured so far plus the clearance, so a warped board
/// never meets the probe sideways. The first descent (the reference) starts from wherever the
/// operator left the spindle. A miss stops the run and keeps every point measured, so a second
/// run measures only what is missing.
/// </remarks>
public sealed class HeightMapRoutine
{
    /// <summary>Drift of the reference between the first and the last reading that deserves a warning.</summary>
    public const double DriftWarningMm = 0.02;

    private readonly ProbeRoutine _probe;

    public HeightMapRoutine(ProbeRoutine probe) => _probe = probe ?? throw new ArgumentNullException(nameof(probe));

    public async Task<HeightMapRunResult> RunAsync(
        HeightMap map, PauseGate? pause, IProgress<HeightMapProgress>? progress, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(map);

        string? ready = _probe.CheckReady();
        if (ready is not null) return HeightMapRunResult.Stopped(ready);

        // Every node checked before the first move: a grid that leaves the machine never starts.
        var settings = _probe.Settings;
        for (int i = 0; i < map.Columns; i++)
        {
            for (int j = 0; j < map.Rows; j++)
            {
                var (x, y) = map.NodePosition(i, j);
                double sx = x - settings.OffsetX, sy = y - settings.OffsetY;
                if (!_probe.Envelope.ContainsXY(sx, sy))
                {
                    return HeightMapRunResult.Stopped(
                        $"O ponto X{x:0.##} Y{y:0.##} leva o spindle para fora do curso (X{sx:0.##} Y{sy:0.##} MPos). Reduza a área.");
                }
            }
        }

        int total = map.TotalPoints - map.MeasuredCount + 2;
        int done = 0;
        double clearance = settings.ClearanceMm;
        double search = Math.Min(settings.MaxSearchMm, clearance + settings.GridOvershootMm);
        double highest;

        void Report(string message) => progress?.Report(new HeightMapProgress(done, total, message));

        // 1. Reference, from the operator's height (they placed the probe a few mm above the copper).
        if (map.ReferenceZ is null)
        {
            Report("Tocando o ponto de referência…");
            double startZ = _probe.Machine.Position.Z;
            var reference = await _probe.ProbeSideAsync(map.ReferenceX, map.ReferenceY, startZ, ct).ConfigureAwait(false);
            if (!reference.Touched)
            {
                return HeightMapRunResult.Stopped("Referência: " + (reference.Message ?? "sem contato."));
            }

            map.RecordReference(reference.Z);
        }

        done++;
        highest = map.ReferenceZ!.Value;
        for (int i = 0; i < map.Columns; i++)
            for (int j = 0; j < map.Rows; j++)
                if (map.RawZ(i, j) is double z) highest = Math.Max(highest, z);

        // 2. The grid.
        foreach (var (i, j) in map.ZigZagOrder().ToList())
        {
            ct.ThrowIfCancellationRequested();
            if (pause is not null && pause.IsPaused)
            {
                Report("Pausado. Clique em Continuar.");
                await pause.WaitIfPausedAsync(ct).ConfigureAwait(false);
            }

            var (x, y) = map.NodePosition(i, j);
            Report($"Ponto {done} de {total - 1} — X{x:0.##} Y{y:0.##}");

            var outcome = await _probe.ProbeSideAsync(x, y, highest + clearance, ct, search).ConfigureAwait(false);
            if (!outcome.Touched)
            {
                return HeightMapRunResult.Stopped(
                    $"Ponto X{x:0.##} Y{y:0.##}: {outcome.Message ?? "sem contato."} Os pontos medidos foram mantidos; sonde de novo para medir só o que falta.");
            }

            map.Record(i, j, outcome.Z);
            highest = Math.Max(highest, outcome.Z);
            done++;
            Report($"Ponto {done - 1} medido.");
        }

        // 3. Reference again: a change here is drift (temperature, a loose clamp, the probe mount).
        var again = await _probe.ProbeSideAsync(map.ReferenceX, map.ReferenceY, highest + clearance, ct, search)
            .ConfigureAwait(false);
        if (again.Touched) map.RecordReferenceAfter(again.Z);
        done++;

        string drift = map.ReferenceDrift is double d
            ? Math.Abs(d) > DriftWarningMm
                ? $" ATENÇÃO: a referência variou {d:+0.000;-0.000} mm durante o mapa — confira a fixação da placa e do apalpador."
                : $" Deriva da referência {d:+0.000;-0.000} mm."
            : "";

        Report("Mapa completo.");
        return new HeightMapRunResult(map.IsComplete,
            $"Mapa completo: {map.TotalPoints} pontos, desnível máximo {map.MaxDeviation:0.000} mm.{drift}");
    }
}
