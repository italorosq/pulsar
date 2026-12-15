using Pulsar.Engine;

namespace Pulsar.Core.Probing;

/// <summary>
/// <see cref="IProbeMachine"/> sobre o motor do Pulsar. Toda resposta que não seja <c>ok</c> vira
/// <see cref="MachineFaultException"/>: uma rotina nunca segue depois de um <c>error:N</c>, de um
/// <c>ALARM</c> ou de uma queda do enlace.
/// </summary>
/// <remarks>
/// O contato vem do <c>[PRB:…]</c> que o motor captura junto com a resposta do G38, em coordenadas de
/// máquina, como a GRBL o informa.
/// </remarks>
public sealed class GrblProbePort : IProbeMachine
{
    /// <summary>Uma linha de movimento é respondida quando planejada; um planejador cheio pode demorar.</summary>
    private const int MotionAnswerTimeoutMs = 60_000;

    /// <summary>O máximo que uma espera por status novo pode levar.</summary>
    private const int StatusTimeoutMs = 3_000;

    private readonly GrblEngine _engine;
    private readonly Action? _abort;

    /// <param name="abort">Como parar a máquina; o padrão é a parada segura do motor.</param>
    public GrblProbePort(GrblEngine engine, Action? abort = null)
    {
        _engine = engine ?? throw new ArgumentNullException(nameof(engine));
        _abort = abort;
    }

    public bool IsConnected => _engine.Snapshot.Connected;

    public bool IsHomed => _engine.Snapshot.IsHomed;

    public bool IsAlarm => _engine.Snapshot.IsAlarm;

    public bool ProbePinTriggered => _engine.Snapshot.ProbePin;

    public MachinePoint Position
    {
        get
        {
            var p = _engine.Snapshot.MPos;
            return new MachinePoint(p.X, p.Y, p.Z);
        }
    }

    public async Task SendAsync(string line, CancellationToken ct)
    {
        ThrowIfFaulted();
        var reply = await _engine.SendAsync(line, MotionAnswerTimeoutMs, ct).ConfigureAwait(false);
        ThrowUnlessRan(reply, line);
    }

    public async Task SyncAsync(CancellationToken ct)
    {
        // A GRBL só responde ao G4 depois que todo movimento anterior terminou: esse ok é a prova de
        // que os eixos pararam. Dois status novos garantem que a posição lida já é a final.
        await SendAsync("G4 P0", ct).ConfigureAwait(false);
        if (!await _engine.WaitFreshStatusAsync(2, StatusTimeoutMs, ct).ConfigureAwait(false))
        {
            ThrowIfFaulted();
            throw new MachineFaultException("A GRBL parou de enviar o status.");
        }

        ThrowIfFaulted();
    }

    public async Task<PrbReport> ProbeAsync(string line, TimeSpan timeout, CancellationToken ct)
    {
        ThrowIfFaulted();

        // A GRBL executa o ciclo G38 até o fim antes de responder e manda o [PRB] antes do ok.
        var outcome = await _engine.ProbeAsync(line, (int)timeout.TotalMilliseconds, ct).ConfigureAwait(false);
        ThrowUnlessRan(outcome.Reply, line);

        if (outcome.Report is not { } report)
        {
            throw new MachineFaultException("A GRBL terminou o probe sem informar o contato ([PRB]).");
        }

        var p = report.Position;
        return new PrbReport(new MachinePoint(p.X, p.Y, p.Z), report.Touched);
    }

    public void Abort()
    {
        if (_abort is not null)
        {
            _abort();
            return;
        }

        try { _engine.StopAsync().Wait(TimeSpan.FromSeconds(3)); }
        catch (Exception) { /* parando de qualquer forma */ }
    }

    private void ThrowIfFaulted()
    {
        var s = _engine.Snapshot;
        if (!s.Connected) throw new MachineFaultException("Conexão com a máquina perdida.");
        if (s.IsAlarm) throw new MachineFaultException("A máquina entrou em alarme.");
    }

    private void ThrowUnlessRan(CommandReply reply, string line)
    {
        switch (reply.Kind)
        {
            case ReplyKind.Ok:
                return;
            case ReplyKind.Error:
                throw new MachineFaultException($"A GRBL recusou '{line}': {reply.Describe()}.");
            case ReplyKind.Abandoned:
                throw new MachineFaultException(
                    _engine.Snapshot.Connected
                        ? $"A GRBL alarmou ou reiniciou durante '{line}'."
                        : "Conexão com a máquina perdida.");
            case ReplyKind.Timeout:
                throw new MachineFaultException($"A GRBL não respondeu a '{line}'.");
            default:
                throw new MachineFaultException(
                    _engine.Snapshot.Connected
                        ? $"'{line}' não foi enviado: {reply.Describe()}"
                        : "Conexão com a máquina perdida.");
        }
    }
}
