using Pulsar.Engine.Protocol;

namespace Pulsar.Engine;

/// <summary>
/// A máquina de estados do motor. Um só valor, derivado com prioridade fixa:
/// Desconectado › Alarme › Erro › Hold › Pausa › Enviando › Parado.
/// </summary>
public enum EngineState
{
    /// <summary>Sem enlace com a controladora.</summary>
    Disconnected,

    /// <summary>Conectado, sem job. A GRBL pode estar executando um comando manual (jog, probe).</summary>
    Idle,

    /// <summary>Um job está sendo transmitido ou ainda esvaziando o buffer da GRBL.</summary>
    Sending,

    /// <summary>A GRBL está em feed hold (ou porta aberta).</summary>
    Hold,

    /// <summary>O job parou numa pausa do programa (M0/M1/M2/M6) com a máquina parada.</summary>
    Paused,

    /// <summary>A GRBL recusou uma linha do job: máquina segurada, retomada travada até o Stop.</summary>
    Error,

    /// <summary>A GRBL está em alarme.</summary>
    Alarm,
}

/// <summary>O que a máquina está fazendo, em termos que a tela usa.</summary>
public enum MachineActivity
{
    Disconnected,
    Idle,
    Running,
    Hold,
    Alarm,
}

/// <summary>A fase interna de um job.</summary>
public enum JobPhase
{
    /// <summary>Enviando linhas.</summary>
    Running,

    /// <summary>Parou de enviar (pausa ou fim) e espera a GRBL confirmar e parar.</summary>
    Draining,

    /// <summary>Numa pausa do programa, com a máquina parada.</summary>
    Paused,

    /// <summary>Uma recusa, alarme, reset ou queda durante o job.</summary>
    Faulted,

    /// <summary>Todas as linhas confirmadas e a máquina parada.</summary>
    Completed,

    /// <summary>Parado pelo operador.</summary>
    Stopped,
}

/// <summary>Como a GRBL respondeu a uma linha.</summary>
public enum ReplyKind
{
    Ok,

    /// <summary><c>error:N</c>: a linha foi descartada.</summary>
    Error,

    /// <summary>Um alarme, reset ou queda descartou a linha antes da resposta.</summary>
    Abandoned,

    /// <summary>O tempo esgotou. A linha pode ainda estar no buffer da GRBL.</summary>
    Timeout,

    /// <summary>O motor recusou enviar (motivo em <see cref="CommandReply.Message"/>).</summary>
    NotSent,
}

/// <summary>A resposta a uma linha enviada.</summary>
public sealed record CommandReply(ReplyKind Kind, int Code = 0, string? Message = null)
{
    public bool Ran => Kind == ReplyKind.Ok;

    public static CommandReply Ok { get; } = new(ReplyKind.Ok);

    public static CommandReply Refused(string why) => new(ReplyKind.NotSent, 0, why);

    /// <summary>O motivo em português, para log e mensagens.</summary>
    public string Describe() => Kind switch
    {
        ReplyKind.Ok => "ok",
        ReplyKind.Error => GrblCodes.DescribeError(Code),
        ReplyKind.Abandoned => Message ?? "a linha foi descartada por um alarme, reset ou queda do enlace",
        ReplyKind.Timeout => "a GRBL não respondeu a tempo",
        _ => Message ?? "não enviado",
    };

    public override string ToString() => Describe();
}

/// <summary>O resultado de um G38.x: a resposta e o contato informado em <c>[PRB]</c>.</summary>
public sealed record ProbeOutcome(CommandReply Reply, ProbeReport? Report);

/// <summary>Onde e por que o job pausou.</summary>
/// <param name="LineIndex">Índice (base 0) da linha da pausa, que não foi enviada.</param>
public sealed record JobPause(PauseKind Kind, int LineIndex, string Line);

/// <summary>Uma recusa ou alarme durante o job.</summary>
/// <param name="LineIndex">Índice da linha recusada, ou -1 quando não se aplica (alarme, queda).</param>
public sealed record JobFault(string Message, int LineIndex, string? Line, int ErrorCode = 0, int AlarmCode = 0);

/// <summary>O estado de um job, copiado no snapshot.</summary>
/// <param name="Total">Linhas do arquivo.</param>
/// <param name="Start">Primeira linha do envio (executar a partir de uma linha).</param>
/// <param name="Sent">Próxima linha a enviar: todas antes dela já foram para a GRBL (ou eram vazias).</param>
/// <param name="Acked">Linhas confirmadas (ok) mais as vazias, contadas a partir do início do arquivo.</param>
public sealed record JobStatus(
    int Total,
    int Start,
    int Sent,
    int Acked,
    JobPhase Phase,
    JobPause? Pause,
    JobFault? Fault)
{
    /// <summary>O job ainda é dono da máquina: enviando, esvaziando, em pausa ou segurado por uma recusa.</summary>
    public bool IsActive => Phase is JobPhase.Running or JobPhase.Draining or JobPhase.Paused or JobPhase.Faulted;

    /// <summary>Há linhas da GRBL ainda em movimento por conta do job (fora da pausa).</summary>
    public bool IsStreaming => Phase is JobPhase.Running or JobPhase.Draining;
}

/// <summary>Uma mensagem para o log do operador.</summary>
public enum MessageLevel
{
    Info,
    Warning,
    Error,
}

/// <summary>Uma mensagem do motor, já em português.</summary>
public sealed record EngineMessage(MessageLevel Level, string Text);

/// <summary>
/// Tudo o que se sabe da máquina num instante. Imutável: o motor troca a referência inteira, e quem lê
/// (a tela, outra thread) sempre vê um conjunto coerente.
/// </summary>
public sealed record MachineSnapshot
{
    public static readonly MachineSnapshot Disconnected = new();

    public EngineState State { get; init; } = EngineState.Disconnected;

    public bool Connected { get; init; }

    public GrblState Grbl { get; init; } = GrblState.Unknown;

    public int SubState { get; init; } = -1;

    public Point3 MPos { get; init; } = Point3.Unknown;

    public Point3 WPos { get; init; } = Point3.Unknown;

    public Point3 Wco { get; init; } = Point3.Zero;

    /// <summary>O deslocamento G54 lido por <c>$#</c>, ou desconhecido.</summary>
    public Point3 G54 { get; init; } = Point3.Unknown;

    public double Feed { get; init; }

    public double Spindle { get; init; }

    public Overrides Overrides { get; init; } = Overrides.Default;

    public GrblPins Pins { get; init; }

    public bool ProbePin => (Pins & GrblPins.Probe) != 0;

    public bool IsHomed { get; init; }

    /// <summary>Um job foi parado ou recusado com a fresa cortando: a posição pode ter se perdido.</summary>
    public bool StoppedWhileCutting { get; init; }

    /// <summary>Retomar (cycle start ou continuar o job) está travado até o Stop.</summary>
    public bool ResumeLocked { get; init; }

    /// <summary>Quantos relatórios de status chegaram nesta conexão.</summary>
    public long StatusCount { get; init; }

    public JobStatus? Job { get; init; }

    /// <summary>Velocidades máximas $110–$112 em mm/min, ou desconhecidas.</summary>
    public Point3 MaxRates { get; init; } = Point3.Unknown;

    public MachineActivity Activity => !Connected ? MachineActivity.Disconnected : Grbl switch
    {
        GrblState.Alarm => MachineActivity.Alarm,
        GrblState.Hold or GrblState.Door => MachineActivity.Hold,
        GrblState.Run or GrblState.Jog or GrblState.Home => MachineActivity.Running,
        _ => MachineActivity.Idle,
    };

    /// <summary>Conectado, a GRBL em Idle e nenhum job transmitindo.</summary>
    public bool IsIdle => Connected && Grbl == GrblState.Idle && Job?.IsStreaming != true;

    public bool IsAlarm => Connected && Grbl == GrblState.Alarm;

    public bool IsDoor => Connected && Grbl == GrblState.Door;

    /// <summary>Feed hold concluído (Hold:0): os eixos pararam.</summary>
    public bool IsHoldComplete => Connected && Grbl == GrblState.Hold && SubState == 0;

    /// <summary>Um job está transmitindo ou esvaziando o buffer.</summary>
    public bool IsStreaming => Job?.IsStreaming == true;

    /// <summary>"Parado", "Enviando", … para a tela.</summary>
    public string StateText => State switch
    {
        EngineState.Disconnected => "Desconectado",
        EngineState.Idle => Grbl switch
        {
            GrblState.Run => "Movendo",
            GrblState.Jog => "Jog",
            GrblState.Home => "Homing",
            GrblState.Check => "Verificação",
            GrblState.Sleep => "Dormindo",
            GrblState.Unknown => "Aguardando",
            _ => "Parado",
        },
        EngineState.Sending => "Enviando",
        EngineState.Hold => Grbl == GrblState.Door ? "Porta aberta" : "Hold",
        EngineState.Paused => Job?.Pause?.Kind == PauseKind.ToolChange ? "Troca de ferramenta" : "Pausa",
        EngineState.Error => "Erro",
        EngineState.Alarm => "Alarme",
        _ => State.ToString(),
    };
}

/// <summary>Ajustes do motor.</summary>
public sealed record EngineOptions
{
    /// <summary>Buffer de recepção da GRBL usado na contagem de caracteres.</summary>
    public int RxBufferBytes { get; init; } = 128;

    /// <summary>Máximo de caracteres (sem espaços) por linha.</summary>
    public int MaxLineChars { get; init; } = JobLines.DefaultMaxLineChars;

    /// <summary>Intervalo entre pedidos de status.</summary>
    public int StatusIntervalMs { get; init; } = 100;

    /// <summary>
    /// Teto do override de avanço. A GRBL vai até 200% e escala também o mergulho; a preflight valida os
    /// avanços do arquivo a 100%, e uma fresa V de 0,1 mm não aguenta o dobro.
    /// </summary>
    public int MaxFeedOverridePercent { get; init; } = 120;

    /// <summary>Quanto o Stop espera o feed hold parar os eixos antes do soft reset.</summary>
    public int HoldSettleMs { get; init; } = 500;

    public int HomingTimeoutMs { get; init; } = 120_000;

    public int CommandTimeoutMs { get; init; } = 5_000;

    /// <summary>Lê <c>$$</c> e <c>$#</c> logo depois de conectar.</summary>
    public bool ReadSettingsOnConnect { get; init; } = true;
}
