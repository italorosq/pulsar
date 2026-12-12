using System.Globalization;
using Pulsar.Core.Safety;

namespace Pulsar.Core.Probing;

public enum ProbeStatus
{
    /// <summary>The slow descent touched; <see cref="ProbeOutcome.Z"/> is the contact height.</summary>
    Contact,

    /// <summary>The descent ran its full, bounded distance without touching. Not a machine fault.</summary>
    NoContact,

    /// <summary>The routine refused to move (a precondition failed); nothing went down.</summary>
    Refused,
}

/// <summary>The result of one probe. <see cref="Z"/> and <see cref="Contact"/> are machine coordinates.</summary>
public sealed record ProbeOutcome(ProbeStatus Status, MachinePoint Contact, string? Message)
{
    public bool Touched => Status == ProbeStatus.Contact;

    public double Z => Contact.Z;

    public static ProbeOutcome Refused(string message) => new(ProbeStatus.Refused, default, message);
}

/// <summary>
/// The reusable probe: travel at a safe height, a fast bounded <c>G38.3</c>, a short lift, a slow
/// <c>G38.3</c>, and the contact read from <c>[PRB:…]</c> in MACHINE coordinates.
/// </summary>
/// <remarks>
/// <para><c>G38.3</c> (not <c>G38.2</c>) so a miss is reported as <c>[PRB:…:0]</c> and does not alarm.</para>
/// <para>Before each descent the probe input must read released. A triggered input means a stuck switch,
/// swarf, or the plate clip shorted; descending would make GRBL alarm (ALARM:4) or crush the stem.</para>
/// <para>All moves are <c>G53</c> and checked against the <see cref="MachineEnvelope"/>; every descent is
/// bounded by <see cref="ProbeSettings.MaxSearchMm"/>.</para>
/// </remarks>
public sealed class ProbeRoutine
{
    private readonly IProbeMachine _machine;
    private readonly MachineEnvelope _envelope;

    public ProbeRoutine(IProbeMachine machine, ProbeSettings settings, MachineEnvelope envelope)
    {
        _machine = machine ?? throw new ArgumentNullException(nameof(machine));
        Settings = settings ?? throw new ArgumentNullException(nameof(settings));
        _envelope = envelope ?? throw new ArgumentNullException(nameof(envelope));
    }

    public ProbeSettings Settings { get; }

    public IProbeMachine Machine => _machine;

    public MachineEnvelope Envelope => _envelope;

    /// <summary>Why no routine may start now, or null when it may.</summary>
    public string? CheckReady()
    {
        if (!_machine.IsConnected) return "Máquina desconectada.";
        if (_machine.IsAlarm) return "A máquina está em alarme. Destrave e faça homing.";
        if (!_machine.IsHomed) return "Faça homing antes de qualquer rotina de probe.";
        if (!_envelope.IsUsable) return "O curso da máquina (MPos) não está configurado.";
        if (!_envelope.Contains(_machine.Position))
        {
            return $"A posição atual {_machine.Position} está fora do curso configurado: confira o curso (MPos) nas Configurações.";
        }

        var errors = Settings.Validate();
        return errors.Count > 0 ? errors[0] : null;
    }

    /// <summary>
    /// Probes with the SIDE PROBE at workpiece point (<paramref name="px"/>, <paramref name="py"/>):
    /// the spindle goes to <c>p − offset</c>.
    /// </summary>
    public Task<ProbeOutcome> ProbeSideAsync(double px, double py, double travelZ, CancellationToken ct,
                                            double? searchMm = null) =>
        ProbeAtAsync(px - Settings.OffsetX, py - Settings.OffsetY, travelZ, ct, searchMm);

    /// <summary>
    /// Moves the SPINDLE to machine (<paramref name="x"/>, <paramref name="y"/>) at <paramref name="travelZ"/>
    /// and probes down from there. The probe returns to <paramref name="travelZ"/> afterwards.
    /// </summary>
    /// <param name="searchMm">Descent length; defaults to <see cref="ProbeSettings.MaxSearchMm"/>, never more.</param>
    public async Task<ProbeOutcome> ProbeAtAsync(double x, double y, double travelZ, CancellationToken ct,
                                                 double? searchMm = null)
    {
        string? ready = CheckReady();
        if (ready is not null) return ProbeOutcome.Refused(ready);

        double search = BoundedSearch(searchMm);
        var current = _machine.Position;
        double liftZ = Math.Max(current.Z, travelZ);

        string? problem =
            _envelope.Check(new MachinePoint(x, y, travelZ), "Ponto de probe")
            ?? _envelope.Check(new MachinePoint(x, y, travelZ - search - Settings.SlowSearchMm), "Fim da descida do probe")
            ?? _envelope.Check(new MachinePoint(current.X, current.Y, liftZ), "Altura de deslocamento");
        if (problem is not null) return ProbeOutcome.Refused(problem);

        if (current.Z < travelZ - MachineEnvelope.ToleranceMm)
        {
            await _machine.SendAsync("G53 G0 Z" + F(travelZ), ct).ConfigureAwait(false);
        }

        await _machine.SendAsync($"G53 G0 X{F(x)} Y{F(y)}", ct).ConfigureAwait(false);
        await _machine.SendAsync("G53 G0 Z" + F(travelZ), ct).ConfigureAwait(false);
        await _machine.SyncAsync(ct).ConfigureAwait(false);

        var outcome = await DescendTwoStageAsync(search, ct).ConfigureAwait(false);

        // Back to the travel height for the next point. A fault already threw past this line, and a
        // stopped machine must not be sent anything else.
        await _machine.SendAsync("G53 G0 Z" + F(travelZ), ct).ConfigureAwait(false);
        await _machine.SyncAsync(ct).ConfigureAwait(false);

        return outcome;
    }

    /// <summary>
    /// Probes straight down from where the tool is now (touch plate). Returns to the starting height.
    /// </summary>
    public async Task<ProbeOutcome> ProbeHereAsync(CancellationToken ct, double? searchMm = null)
    {
        string? ready = CheckReady();
        if (ready is not null) return ProbeOutcome.Refused(ready);

        double search = BoundedSearch(searchMm);
        await _machine.SyncAsync(ct).ConfigureAwait(false);

        var start = _machine.Position;
        string? problem = _envelope.Check(
            new MachinePoint(start.X, start.Y, start.Z - search - Settings.SlowSearchMm), "Fim da descida do probe");
        if (problem is not null) return ProbeOutcome.Refused(problem);

        var outcome = await DescendTwoStageAsync(search, ct).ConfigureAwait(false);

        await _machine.SendAsync("G53 G0 Z" + F(start.Z), ct).ConfigureAwait(false);
        await _machine.SyncAsync(ct).ConfigureAwait(false);
        return outcome;
    }

    /// <summary>N probes at the same machine point, for the repeatability test.</summary>
    public async Task<(RepeatabilityStats? Stats, ProbeOutcome? Failure)> RepeatabilityAsync(
        double x, double y, double travelZ, int count, CancellationToken ct, IProgress<int>? progress = null)
    {
        if (count < 2 || count > 100) return (null, ProbeOutcome.Refused("Use de 2 a 100 toques."));

        var values = new List<double>(count);
        for (int i = 0; i < count; i++)
        {
            ct.ThrowIfCancellationRequested();
            var outcome = await ProbeAtAsync(x, y, travelZ, ct).ConfigureAwait(false);
            if (!outcome.Touched) return (null, outcome);
            values.Add(outcome.Z);
            progress?.Report(i + 1);
        }

        return (RepeatabilityStats.From(values, Settings.RepeatabilityLimitMm), null);
    }

    private double BoundedSearch(double? searchMm)
    {
        double max = Settings.MaxSearchMm;
        double search = searchMm ?? max;
        if (!double.IsFinite(search) || search <= 0) search = max;
        return Math.Min(search, max);
    }

    private async Task<ProbeOutcome> DescendTwoStageAsync(double search, CancellationToken ct)
    {
        if (_machine.ProbePinTriggered)
        {
            return ProbeOutcome.Refused(
                "O probe já está acionado antes da descida: pino travado, cavaco sob o apalpador ou garra encostada. Nada foi movido para baixo.");
        }

        var fast = await ProbeRelativeAsync(search, Settings.FastFeed, ct).ConfigureAwait(false);
        if (!fast.Touched)
        {
            return new ProbeOutcome(ProbeStatus.NoContact, fast.Position,
                $"Sem contato em {search:0.##} mm de descida. Aproxime o apalpador da placa ou aumente a busca.");
        }

        await _machine.SendAsync($"G91 G0 Z{F(Settings.BackoffMm)}", ct).ConfigureAwait(false);
        await _machine.SendAsync("G90", ct).ConfigureAwait(false);
        await _machine.SyncAsync(ct).ConfigureAwait(false);

        if (_machine.ProbePinTriggered)
        {
            return new ProbeOutcome(ProbeStatus.Refused, fast.Position,
                $"O probe não soltou após recuar {Settings.BackoffMm:0.##} mm: aumente o recuo ou confira a mola.");
        }

        var slow = await ProbeRelativeAsync(Settings.SlowSearchMm, Settings.SlowFeed, ct).ConfigureAwait(false);
        if (!slow.Touched)
        {
            return new ProbeOutcome(ProbeStatus.NoContact, slow.Position,
                "A descida lenta não tocou, embora a rápida tenha tocado: superfície solta ou contato intermitente.");
        }

        return new ProbeOutcome(ProbeStatus.Contact, slow.Position, null);
    }

    private async Task<PrbReport> ProbeRelativeAsync(double distance, double feed, CancellationToken ct)
    {
        var timeout = TimeSpan.FromSeconds(Math.Clamp(distance / feed * 60 * 1.5 + 5, 10, 180));

        // A fault throws past the G90: the abort that follows soft-resets GRBL, which restores
        // absolute mode on its own, and sending more to a faulted machine would hide the cause.
        var report = await _machine.ProbeAsync(
            $"G91 G38.3 Z-{F(distance)} F{F(feed)}", timeout, ct).ConfigureAwait(false);

        await _machine.SendAsync("G90", ct).ConfigureAwait(false);
        return report;
    }

    internal static string F(double value) => value.ToString("0.####", CultureInfo.InvariantCulture);
}
