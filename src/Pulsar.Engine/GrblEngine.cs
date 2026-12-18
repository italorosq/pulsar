using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.Text;
using Pulsar.Engine.Protocol;
using Pulsar.Engine.Transport;

namespace Pulsar.Engine;

/// <summary>
/// A conexão do Pulsar com uma GRBL 1.1: enlace, status, comandos, jog, homing, probe e o envio de
/// arquivos por contagem de caracteres.
/// </summary>
/// <remarks>
/// <para>Threads: uma lê o enlace em laço síncrono e processa cada linha recebida; um timer pede o status;
/// os eventos saem numa thread própria, então um assinante lento nunca atrasa a leitura nem segura um
/// lock do motor. O estado é publicado como <see cref="MachineSnapshot"/> imutável.</para>
/// <para>Segurança nativa: uma recusa (<c>error:N</c>) ou alarme durante o job faz feed hold na hora e trava
/// a retomada até o <see cref="StopAsync"/>; o jog e os comandos manuais são recusados enquanto o job
/// transmite; o override de avanço tem teto; as pausas M0/M1/M2/M6 só são anunciadas com a máquina parada.</para>
/// </remarks>
public sealed class GrblEngine : IDisposable
{
    private readonly object _gate = new();
    private readonly object _writeLock = new();
    private readonly object _connectLock = new();
    private readonly EngineOptions _options;
    private readonly Func<LinkSettings, ILink> _linkFactory;
    private readonly BlockingCollection<Action> _events = new();
    private readonly Thread _dispatcher;

    private LinkSettings _settings;
    private ILink? _link;
    private Thread? _reader;
    private Timer? _poller;
    private long _session;
    private volatile MachineSnapshot _snapshot = MachineSnapshot.Disconnected;
    private bool _disposed;

    // ---- estado protegido por _gate
    private bool _connected;
    private bool _ready;
    private GrblState _grbl = GrblState.Unknown;
    private int _sub = -1;
    private Point3 _mpos = Point3.Unknown;
    private Point3 _wco = Point3.Zero;
    private Point3 _g54 = Point3.Unknown;
    private double _feed;
    private double _spindle;
    private Overrides _ov = Overrides.Default;
    private GrblPins _pins;
    private bool _homed;
    private bool _stoppedWhileCutting;
    private bool _resumeLocked;
    private long _statusCount;
    private long _statusAtDrainReady = long.MaxValue;
    private int _requestedFeed = 100;
    private readonly Queue<Entry> _inFlight = new();
    private int _inFlightBytes;
    private readonly LinkedList<Entry> _waiting = new();
    private Job? _job;
    private readonly Dictionary<int, double> _grblSettings = new();

    public GrblEngine(LinkSettings settings, EngineOptions? options = null, Func<LinkSettings, ILink>? linkFactory = null)
    {
        _settings = settings ?? throw new ArgumentNullException(nameof(settings));
        _options = options ?? new EngineOptions();
        _linkFactory = linkFactory ?? (s => s.CreateLink());
        _dispatcher = new Thread(Dispatch) { IsBackground = true, Name = "Pulsar.Engine.Events" };
        _dispatcher.Start();
    }

    // ===================================================================== superfície pública

    /// <summary>O estado mais recente. Leitura sem lock, de qualquer thread.</summary>
    public MachineSnapshot Snapshot => _snapshot;

    public EngineOptions Options => _options;

    public LinkSettings Settings => _settings;

    public bool IsConnected => _snapshot.Connected;

    /// <summary>As configurações <c>$N=valor</c> lidas da GRBL.</summary>
    public IReadOnlyDictionary<int, double> GrblSettings
    {
        get { lock (_gate) return new Dictionary<int, double>(_grblSettings); }
    }

    /// <summary>Cada novo estado publicado.</summary>
    public event Action<MachineSnapshot>? SnapshotChanged;

    /// <summary>Cada linha recebida da GRBL, inclusive status e ok.</summary>
    public event Action<string>? LineReceived;

    /// <summary>O enlace abriu (true) ou caiu/fechou (false).</summary>
    public event Action<bool>? ConnectionChanged;

    /// <summary>O job parou numa pausa do programa, com a máquina parada.</summary>
    public event Action<JobPause>? JobPaused;

    /// <summary>Uma recusa, alarme, reset ou queda durante o job. A máquina já foi segurada.</summary>
    public event Action<JobFault>? JobFaulted;

    /// <summary>Todas as linhas do job foram executadas e a máquina parou.</summary>
    public event Action? JobCompleted;

    /// <summary>Mensagens para o log, em português.</summary>
    public event Action<EngineMessage>? Message;

    /// <summary>Troca o destino da próxima conexão. Recusado enquanto conectado.</summary>
    public bool Retarget(LinkSettings settings)
    {
        lock (_connectLock)
        {
            if (IsConnected) return false;
            _settings = settings;
            return true;
        }
    }

    // ===================================================================== conexão

    /// <summary>Abre o enlace. Os comandos esperam a GRBL se apresentar (banner ou primeiro status).</summary>
    public bool Connect() => Connect(out _);

    public bool Connect(out string? error)
    {
        error = null;
        lock (_connectLock)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (IsConnected) return true;

            var link = _linkFactory(_settings);
            try
            {
                link.Open();
            }
            catch (Exception ex)
            {
                link.Dispose();
                string why = $"Não abriu {_settings.Describe()}: {ex.Message}";
                error = why;
                PostMessage(MessageLevel.Error, why);
                return false;
            }

            long session;
            lock (_gate)
            {
                session = ++_session;
                _link = link;
                _connected = true;
                _ready = false;
                _grbl = GrblState.Unknown;
                _sub = -1;
                _mpos = Point3.Unknown;
                _g54 = Point3.Unknown;
                _homed = false;
                _resumeLocked = false;
                _statusCount = 0;
                _requestedFeed = 100;
                _ov = Overrides.Default;
                _pins = GrblPins.None;
                _job = null;
                _inFlight.Clear();
                _inFlightBytes = 0;
                _waiting.Clear();
                PublishLocked();
            }

            _reader = new Thread(() => ReadLoop(link, session)) { IsBackground = true, Name = "Pulsar.Engine.Reader" };
            _reader.Start();
            _poller = new Timer(_ => Poll(session), null, 0, Math.Max(10, _options.StatusIntervalMs));

            if (_options.ReadSettingsOnConnect)
            {
                SubmitInternal("$$");
                SubmitInternal("$#");
            }

            Post(() => ConnectionChanged?.Invoke(true));
            return true;
        }
    }

    /// <summary>
    /// Fecha o enlace. Com a máquina em movimento ou um job transmitindo, faz antes a parada segura
    /// (feed hold, espera, soft reset): fechar a porta não para a GRBL, que seguiria o buffer sozinha.
    /// </summary>
    public void Disconnect()
    {
        lock (_connectLock)
        {
            bool moving;
            lock (_gate)
            {
                if (!_connected) return;
                moving = _job?.IsStreaming == true || IsMovingLocked();
            }

            if (moving)
            {
                try { SafeStopAsync(stopJob: true).Wait(TimeSpan.FromSeconds(3)); }
                catch (Exception) { /* fechando de qualquer forma */ }
            }

            ILink? link;
            Thread? reader;
            lock (_gate)
            {
                _session++;
                link = _link;
                reader = _reader;
                _link = null;
                _connected = false;
                _ready = false;
                _homed = false;
                AbandonAllLocked("Desconectado.");
                if (_job is { IsActive: true } job) job.Phase = JobPhase.Stopped;
                PublishLocked();
            }

            _poller?.Dispose();
            _poller = null;
            try { link?.Close(); } catch (Exception) { /* fechando */ }
            if (reader is not null && reader != Thread.CurrentThread) reader.Join(1000);
            _reader = null;
            Post(() => ConnectionChanged?.Invoke(false));
        }
    }

    // ===================================================================== comandos

    /// <summary>Envia uma linha e espera a resposta. Lança <see cref="OperationCanceledException"/> no cancelamento.</summary>
    public async Task<CommandReply> SendAsync(string line, int timeoutMs = 0, CancellationToken ct = default) =>
        (await SubmitAndWaitAsync(line, timeoutMs, ct, probe: false, homing: false).ConfigureAwait(false)).Reply;

    /// <summary>Envia sem esperar. Uma recusa vira mensagem no log. Devolve o motivo quando não enviou.</summary>
    public string? SendLine(string line)
    {
        var (entry, refusal) = Submit(line, probe: false, homing: false, logErrors: true);
        if (refusal is not null)
        {
            Post(() => Message?.Invoke(new EngineMessage(MessageLevel.Warning, $"'{line.Trim()}' não enviado: {refusal}")));
        }

        return entry is null ? refusal : null;
    }

    /// <summary>
    /// Um ciclo G38.x: envia a linha, espera a resposta e devolve o contato informado em <c>[PRB]</c>
    /// (coordenadas de máquina).
    /// </summary>
    public async Task<ProbeOutcome> ProbeAsync(string line, int timeoutMs, CancellationToken ct = default)
    {
        var (reply, entry) = await SubmitAndWaitAsync(line, timeoutMs, ct, probe: true, homing: false).ConfigureAwait(false);
        ProbeReport? report;
        lock (_gate) report = entry?.Probe;
        return new ProbeOutcome(reply, report);
    }

    /// <summary>
    /// <c>$H</c>. É o único caminho que marca a máquina como referenciada. Recusado com um job ativo.
    /// </summary>
    public async Task<CommandReply> HomeAsync(CancellationToken ct = default)
    {
        lock (_gate)
        {
            if (_job is { IsActive: true }) return CommandReply.Refused("Há um job em curso.");
        }

        var (reply, _) = await SubmitAndWaitAsync("$H", _options.HomingTimeoutMs, ct, probe: false, homing: true)
            .ConfigureAwait(false);
        return reply;
    }

    /// <summary>Relê os deslocamentos (<c>$#</c>). Verdadeiro quando a GRBL respondeu.</summary>
    public async Task<bool> RefreshOffsetsAsync(int timeoutMs = 0, CancellationToken ct = default)
    {
        var reply = await SendAsync("$#", timeoutMs, ct).ConfigureAwait(false);
        return reply.Ran;
    }

    /// <summary>
    /// <c>G4 P0</c>: a GRBL só responde depois que todo movimento anterior terminou. Em seguida espera um
    /// status novo, para o snapshot já mostrar a posição final.
    /// </summary>
    public async Task<CommandReply> SyncAsync(int timeoutMs = 120_000, CancellationToken ct = default)
    {
        var reply = await SendAsync("G4 P0", timeoutMs, ct).ConfigureAwait(false);
        if (!reply.Ran) return reply;
        await WaitFreshStatusAsync(2, 3000, ct).ConfigureAwait(false);
        return reply;
    }

    /// <summary>
    /// Jog relativo (<c>$J=G91 G21 …</c>). Recusado com um job transmitindo ou segurado: a GRBL guardaria
    /// o jog atrás das linhas do job. Numa pausa (M0/M6) o jog é permitido.
    /// </summary>
    public string? Jog(char axis, double distance, double feed)
    {
        axis = char.ToUpperInvariant(axis);
        if (axis is not ('X' or 'Y' or 'Z')) return "Eixo de jog inválido.";
        if (!double.IsFinite(distance) || distance == 0) return "Distância de jog inválida.";
        if (!double.IsFinite(feed) || feed <= 0) return "Avanço de jog inválido.";

        lock (_gate)
        {
            if (!_connected) return "Máquina desconectada.";
            if (_job is { IsStreaming: true } or { Phase: JobPhase.Faulted }) return "Jog recusado: há um job em curso.";
            if (_grbl == GrblState.Alarm) return "A máquina está em alarme.";
        }

        return SendLine($"$J=G91 G21 {axis}{Num.F(distance)} F{Num.F(feed)}");
    }

    /// <summary>Cancela um jog em curso (0x85).</summary>
    public void JogCancel() => WriteRealtime(Realtime.JogCancel);

    // ===================================================================== tempo real

    /// <summary>Feed hold (!). Sempre aceito, na hora.</summary>
    public void FeedHold() => WriteRealtime(Realtime.FeedHold);

    /// <summary>Cycle start (~). Recusado depois de uma recusa ou alarme no job, até o Stop.</summary>
    public bool CycleStart()
    {
        lock (_gate)
        {
            if (!_connected || _resumeLocked) return false;
        }

        return WriteRealtime(Realtime.CycleStart);
    }

    /// <summary>Sobe o override de avanço 10%, até o teto. Falso no teto.</summary>
    public bool FeedOverrideUp()
    {
        lock (_gate)
        {
            if (!_connected) return false;
            int next = Math.Max(_ov.Feed, _requestedFeed) + 10;
            if (next > _options.MaxFeedOverridePercent) return false;
            _requestedFeed = next;
        }

        return WriteRealtime(Realtime.FeedOverridePlus10);
    }

    /// <summary>Desce o override de avanço 10%, até 10%.</summary>
    public bool FeedOverrideDown()
    {
        lock (_gate)
        {
            if (!_connected) return false;
            _requestedFeed = Math.Max(10, Math.Min(_ov.Feed, _requestedFeed) - 10);
        }

        return WriteRealtime(Realtime.FeedOverrideMinus10);
    }

    /// <summary>Volta o override de avanço a 100%.</summary>
    public bool FeedOverrideReset()
    {
        lock (_gate) _requestedFeed = 100;
        return WriteRealtime(Realtime.FeedOverrideReset);
    }

    // ===================================================================== job

    /// <summary>
    /// Começa a enviar <paramref name="lines"/> a partir de <paramref name="startAt"/>. Todas as linhas
    /// são preparadas antes da primeira ir ao fio; uma linha que a GRBL não leria recusa o job inteiro.
    /// </summary>
    /// <returns>Null quando começou; senão o motivo.</returns>
    public string? StartJob(IReadOnlyList<string> lines, int startAt = 0)
    {
        ArgumentNullException.ThrowIfNull(lines);

        lock (_gate)
        {
            if (!_connected) return "Máquina desconectada.";
            if (_job is { IsActive: true }) return "Já há um job em curso.";
            if (_grbl == GrblState.Alarm) return "A máquina está em alarme.";
            if (_grbl is GrblState.Hold or GrblState.Door) return "A máquina está em hold: pare ou retome antes.";
            if (startAt < 0 || startAt >= lines.Count) return "Não há linhas para enviar a partir desse ponto.";

            var prepared = new PreparedLine[lines.Count];
            int maxBytes = _options.RxBufferBytes - 1;
            bool any = false;
            for (int i = 0; i < lines.Count; i++)
            {
                prepared[i] = i < startAt
                    ? new PreparedLine("", PauseKind.None, null)
                    : JobLines.Prepare(lines[i], _options.MaxLineChars, maxBytes);

                if (prepared[i].Problem is { } problem)
                {
                    return $"Linha {i + 1} recusada: {problem}.";
                }

                any |= prepared[i].Text.Length > 0 && prepared[i].Pause == PauseKind.None;
            }

            if (!any) return "O arquivo não tem linhas para enviar.";

            _resumeLocked = false;
            _requestedFeed = 100;
            WriteRealtime(Realtime.FeedOverrideReset);

            _job = new Job(lines.ToArray(), prepared, startAt);
            _statusAtDrainReady = long.MaxValue;
            FlushLocked();
            PublishLocked();
        }

        return null;
    }

    /// <summary>Continua o job depois de uma pausa M0/M1/M2/M6. Falso se não há pausa ou a retomada está travada.</summary>
    public bool ContinueJob()
    {
        lock (_gate)
        {
            if (!_connected || _resumeLocked) return false;
            if (_job is not { Phase: JobPhase.Paused, Pause: { } pause } job) return false;

            job.Pause = null;
            job.Next = pause.LineIndex + 1;
            job.Acked = job.Next;
            job.Phase = JobPhase.Running;
            _statusAtDrainReady = long.MaxValue;
            FlushLocked();
            PublishLocked();
            return true;
        }
    }

    /// <summary>
    /// Parada segura: o job para de enviar na hora; com a máquina em movimento, feed hold, espera os eixos
    /// pararem (até <see cref="EngineOptions.HoldSettleMs"/>) e só então soft reset — com o hold
    /// concluído a GRBL conserva a posição. Parar com o job cortando marca
    /// <see cref="MachineSnapshot.StoppedWhileCutting"/>. Destrava a retomada.
    /// </summary>
    public Task StopAsync() => SafeStopAsync(stopJob: true);

    /// <summary>
    /// Soft reset (0x18) imediato, sem o feed hold antes. Com a máquina em movimento a GRBL perde a
    /// posição (ALARM:3): para parar com segurança use <see cref="StopAsync"/>.
    /// </summary>
    public void SoftReset()
    {
        lock (_gate)
        {
            if (_job is { IsActive: true } job)
            {
                if (job.IsStreaming) _stoppedWhileCutting = true;
                job.Phase = JobPhase.Stopped;
            }

            WriteRealtime(Realtime.SoftReset);
            AbandonAllLocked("Soft reset.");
            _resumeLocked = false;
            PublishLocked();
        }
    }

    /// <summary>Marca que a fresa parou no meio do corte: o próximo job exige homing.</summary>
    public void NoteStoppedWhileCutting()
    {
        lock (_gate)
        {
            _stoppedWhileCutting = true;
            PublishLocked();
        }
    }

    // ===================================================================== espera

    /// <summary>Espera o snapshot cumprir a condição. Falso no tempo esgotado.</summary>
    public async Task<bool> WaitUntilAsync(Func<MachineSnapshot, bool> condition, int timeoutMs, CancellationToken ct = default)
    {
        var elapsed = Stopwatch.StartNew();
        while (!condition(_snapshot))
        {
            if (elapsed.ElapsedMilliseconds > timeoutMs) return false;
            await Task.Delay(10, ct).ConfigureAwait(false);
        }

        return true;
    }

    /// <summary>Espera um status novo dizer Idle (sem job transmitindo).</summary>
    public async Task<bool> WaitForIdleAsync(int timeoutMs, CancellationToken ct = default)
    {
        long from = _snapshot.StatusCount;
        bool ok = await WaitUntilAsync(s => !s.Connected || (s.StatusCount > from && s.IsIdle), timeoutMs, ct)
            .ConfigureAwait(false);
        return ok && _snapshot.IsIdle;
    }

    /// <summary>Espera <paramref name="count"/> relatórios de status novos. Falso no tempo esgotado ou na queda.</summary>
    public async Task<bool> WaitFreshStatusAsync(int count = 1, int timeoutMs = 3000, CancellationToken ct = default)
    {
        long target = _snapshot.StatusCount + count;
        bool ok = await WaitUntilAsync(s => !s.Connected || s.StatusCount >= target, timeoutMs, ct).ConfigureAwait(false);
        return ok && _snapshot.Connected;
    }

    public void Dispose()
    {
        if (_disposed) return;
        Disconnect();
        _disposed = true;
        _events.CompleteAdding();
    }

    // ===================================================================== envio

    private async Task<(CommandReply Reply, Entry? Entry)> SubmitAndWaitAsync(
        string line, int timeoutMs, CancellationToken ct, bool probe, bool homing)
    {
        var (entry, refusal) = Submit(line, probe, homing, logErrors: false);
        if (entry is null) return (CommandReply.Refused(refusal ?? "não enviado"), null);

        int timeout = timeoutMs > 0 ? timeoutMs : _options.CommandTimeoutMs;
        var reply = entry.Reply!.Task;

        using var delayCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var delay = Task.Delay(timeout, delayCts.Token);
        var winner = await Task.WhenAny(reply, delay).ConfigureAwait(false);
        if (winner == reply)
        {
            delayCts.Cancel();
            return (await reply.ConfigureAwait(false), entry);
        }

        // Ainda não transmitida: sai da fila, para não disparar depois que o chamador desistiu.
        lock (_gate) _waiting.Remove(entry);
        ct.ThrowIfCancellationRequested();
        entry.Reply.TrySetResult(new CommandReply(ReplyKind.Timeout));
        return (await reply.ConfigureAwait(false), entry);
    }

    private void SubmitInternal(string line) => Submit(line, probe: false, homing: false, logErrors: false);

    private (Entry? Entry, string? Refusal) Submit(string line, bool probe, bool homing, bool logErrors)
    {
        if (line is null) return (null, "linha nula");
        string text = line.Trim();
        if (text.Length == 0) return (null, "comando vazio");
        if (text.Contains('\n') || text.Contains('\r')) return (null, "envie um comando por vez");

        foreach (char c in text)
        {
            if (c < ' ' || c > '~') return (null, "caractere de controle ou fora do ASCII");
            if (Realtime.IsRealtimeChar(c) && !(c == '?' && text == "?"))
            {
                return (null, $"o caractere '{c}' é um comando de tempo real");
            }
        }

        int bytes = Encoding.ASCII.GetByteCount(text) + 1;
        if (bytes > _options.RxBufferBytes - 1) return (null, "a linha não cabe no buffer de recepção da GRBL");

        lock (_gate)
        {
            if (!_connected) return (null, "Máquina desconectada.");
            if (_job is { IsStreaming: true }) return (null, "Há um job em curso: pare ou espere terminar.");
            if (_job is { Phase: JobPhase.Faulted })
            {
                return (null, "O job foi segurado por uma recusa da GRBL: pare (Stop) antes de enviar comandos.");
            }

            var entry = new Entry(text, bytes)
            {
                Reply = new TaskCompletionSource<CommandReply>(TaskCreationOptions.RunContinuationsAsynchronously),
                CaptureProbe = probe,
                Homing = homing,
                LogErrors = logErrors,
            };

            _waiting.AddLast(entry);
            FlushLocked();
            return (entry, null);
        }
    }

    /// <summary>Transmite o que couber no buffer da GRBL: primeiro os comandos, depois as linhas do job.</summary>
    private void FlushLocked()
    {
        if (!_connected || !_ready) return;

        while (_waiting.First is { } node)
        {
            if (!Fits(node.Value.Bytes)) return;
            _waiting.RemoveFirst();
            TransmitLocked(node.Value);
        }

        PumpJobLocked();
    }

    private bool Fits(int bytes) => _inFlightBytes + bytes <= _options.RxBufferBytes - 1;

    private void PumpJobLocked()
    {
        if (_job is not { Phase: JobPhase.Running } job) return;
        if (_grbl == GrblState.Alarm) return;

        while (job.Next < job.Lines.Length)
        {
            int index = job.Next;
            var line = job.Lines[index];

            if (line.Pause != PauseKind.None)
            {
                if (HasWorkAfter(job, index))
                {
                    job.DrainPause = index;
                    BeginDrainLocked(job);
                    return;
                }

                // Uma pausa sem nada executável depois é o fim do programa.
                job.Next = job.Lines.Length;
                break;
            }

            if (line.Text.Length == 0)
            {
                job.Next++;
                if (job.InFlight == 0) job.Acked = job.Next;
                continue;
            }

            int bytes = line.Text.Length + 1;
            if (!Fits(bytes)) return;

            job.Next++;
            TransmitLocked(new Entry(line.Text, bytes) { Job = job, JobIndex = index });
        }

        job.DrainPause = -1;
        BeginDrainLocked(job);
    }

    private static bool HasWorkAfter(Job job, int index)
    {
        for (int i = index + 1; i < job.Lines.Length; i++)
        {
            if (job.Lines[i].Text.Length > 0 && job.Lines[i].Pause == PauseKind.None) return true;
        }

        return false;
    }

    private void BeginDrainLocked(Job job)
    {
        job.Phase = JobPhase.Draining;
        _statusAtDrainReady = job.InFlight == 0 ? _statusCount : long.MaxValue;
    }

    private void TransmitLocked(Entry entry)
    {
        _inFlight.Enqueue(entry);
        _inFlightBytes += entry.Bytes;
        if (entry.Job is { } job) job.InFlight++;
        entry.Transmitted = true;
        WriteRaw(Encoding.ASCII.GetBytes(entry.Text + "\n"));
    }

    private bool WriteRealtime(byte command) => WriteRaw(new[] { command });

    private bool WriteRaw(ReadOnlySpan<byte> data)
    {
        var link = _link;
        if (link is null) return false;
        lock (_writeLock)
        {
            try
            {
                link.Write(data);
                return true;
            }
            catch (Exception)
            {
                return false; // a leitura percebe a queda e encerra a sessão
            }
        }
    }

    private void Poll(long session)
    {
        if (Interlocked.Read(ref _session) != session) return;
        WriteRealtime(Realtime.StatusQuery);
    }

    // ===================================================================== parada segura

    private async Task SafeStopAsync(bool stopJob)
    {
        bool moving;
        long statusAtStop;
        lock (_gate)
        {
            if (!_connected)
            {
                if (_job is { IsActive: true } idle) idle.Phase = JobPhase.Stopped;
                _resumeLocked = false;
                PublishLocked();
                return;
            }

            bool streaming = _job?.IsStreaming == true;
            if (stopJob && _job is { IsActive: true } job)
            {
                if (streaming) _stoppedWhileCutting = true;
                job.Phase = JobPhase.Stopped;
            }

            moving = streaming || IsMovingLocked();
            statusAtStop = _statusCount;
            PublishLocked();
        }

        if (moving)
        {
            WriteRealtime(Realtime.FeedHold);

            // O hold desacelera os eixos; o reset só vem com eles parados (ou no tempo limite).
            await Task.Delay(Math.Min(60, _options.HoldSettleMs)).ConfigureAwait(false);
            await WaitUntilAsync(
                s => !s.Connected || s.IsAlarm
                     || (s.StatusCount > statusAtStop && (s.IsHoldComplete || s.Grbl == GrblState.Idle)),
                _options.HoldSettleMs).ConfigureAwait(false);
        }

        WriteRealtime(Realtime.SoftReset);

        lock (_gate)
        {
            AbandonAllLocked("Parado pelo operador (soft reset).");
            _resumeLocked = false;
            _requestedFeed = 100;
            PublishLocked();
        }
    }

    private bool IsMovingLocked() =>
        _grbl is GrblState.Run or GrblState.Jog or GrblState.Home || (_grbl == GrblState.Hold && _sub != 0);

    // ===================================================================== leitura

    private void ReadLoop(ILink link, long session)
    {
        var buffer = new byte[4096];
        var line = new StringBuilder(128);

        while (Interlocked.Read(ref _session) == session)
        {
            int read;
            try
            {
                read = link.Read(buffer);
            }
            catch (Exception ex)
            {
                OnLinkLost(session, ex.Message);
                return;
            }

            for (int i = 0; i < read; i++)
            {
                char c = (char)buffer[i];
                if (c == '\n')
                {
                    string text = line.ToString().Trim();
                    line.Clear();
                    if (text.Length > 0) HandleLine(text, session);
                }
                else if (c != '\r' && line.Length < 1024)
                {
                    line.Append(c);
                }
            }
        }
    }

    private void OnLinkLost(long session, string why)
    {
        ILink? link;
        lock (_gate)
        {
            if (_session != session) return;
            _session++;
            link = _link;
            _link = null;
            _connected = false;
            _ready = false;
            _homed = false;
            FaultJobLocked(new JobFault("Conexão com a máquina perdida durante o job.", -1, null), hold: false);
            AbandonAllLocked("Conexão perdida.");
            PublishLocked();
        }

        _poller?.Dispose();
        try { link?.Close(); } catch (Exception) { /* já caiu */ }
        Post(() => Message?.Invoke(new EngineMessage(MessageLevel.Error, $"Conexão perdida: {why}")));
        Post(() => ConnectionChanged?.Invoke(false));
    }

    private void HandleLine(string line, long session)
    {
        lock (_gate)
        {
            if (_session != session) return;

            if (line[0] == '<')
            {
                if (StatusReport.TryParse(line, out var report)) OnStatusLocked(report);
                else PostMessage(MessageLevel.Warning, $"Status ilegível ignorado: {line}");
            }
            else if (line == "ok")
            {
                OnOkLocked();
            }
            else if (GrblCodes.TryParseError(line, out int error))
            {
                OnErrorLocked(error);
            }
            else if (GrblCodes.TryParseAlarm(line, out int alarm))
            {
                OnAlarmLocked(alarm);
            }
            else if (GrblCodes.IsBanner(line))
            {
                OnBannerLocked();
            }
            else if (line.StartsWith('['))
            {
                OnBracketLocked(line);
            }
            else if (line.StartsWith('$'))
            {
                OnSettingLocked(line);
            }
        }

        Post(() => LineReceived?.Invoke(line));
    }

    private void OnStatusLocked(StatusReport report)
    {
        _statusCount++;
        _grbl = report.State;
        _sub = report.SubState;
        if (report.Wco is { } wco) _wco = wco;
        if (report.MPos is { } mpos) _mpos = mpos;
        else if (report.WPos is { } wpos) _mpos = wpos + _wco;
        if (report.Feed is { } feed) _feed = feed;
        if (report.Spindle is { } speed) _spindle = speed;
        _pins = report.Pins;

        if (report.Overrides is { } ov)
        {
            _ov = ov;
            if (ov.Feed > _options.MaxFeedOverridePercent)
            {
                // Nunca acima do teto, nem herdado de outra sessão.
                WriteRealtime(Realtime.FeedOverrideReset);
                _requestedFeed = 100;
                PostMessage(MessageLevel.Warning,
                    $"Override de avanço em {ov.Feed}% acima do teto de {_options.MaxFeedOverridePercent}%: voltou a 100%.");
            }
        }

        if (report.State == GrblState.Alarm && !_inFlight.Any(e => e.Homing)) _homed = false;

        bool wasReady = _ready;
        _ready = true;
        if (!wasReady) FlushLocked();

        EvaluateDrainLocked();
        PublishLocked();
    }

    private void EvaluateDrainLocked()
    {
        if (_job is not { Phase: JobPhase.Draining } job) return;
        if (job.InFlight > 0 || _statusCount <= _statusAtDrainReady) return;
        if (_grbl != GrblState.Idle) return;

        _statusAtDrainReady = long.MaxValue;

        if (job.DrainPause >= 0)
        {
            int index = job.DrainPause;
            job.DrainPause = -1;
            job.Next = index;
            job.Acked = index;
            job.Phase = JobPhase.Paused;
            var pause = new JobPause(job.Lines[index].Pause, index, job.Raw[index]);
            job.Pause = pause;
            Post(() => JobPaused?.Invoke(pause));
            return;
        }

        job.Acked = job.Lines.Length;
        job.Next = job.Lines.Length;
        job.Phase = JobPhase.Completed;
        Post(() => JobCompleted?.Invoke());
    }

    private void OnOkLocked()
    {
        if (!_inFlight.TryDequeue(out var entry))
        {
            PostMessage(MessageLevel.Warning, "A GRBL respondeu 'ok' sem linha pendente.");
            return;
        }

        _inFlightBytes -= entry.Bytes;

        if (entry.Homing)
        {
            _homed = true;
            _stoppedWhileCutting = false;
        }

        if (entry.Job is { } job)
        {
            job.InFlight--;
            if (ReferenceEquals(job, _job))
            {
                job.Acked = Math.Max(job.Acked, entry.JobIndex + 1);
                while (job.Acked < job.Next && job.Lines[job.Acked].Text.Length == 0) job.Acked++;
                if (job.InFlight == 0 && job.Phase == JobPhase.Draining) _statusAtDrainReady = _statusCount;
            }
        }

        entry.Reply?.TrySetResult(CommandReply.Ok);
        FlushLocked();
        PublishLocked();
    }

    private void OnErrorLocked(int code)
    {
        if (!_inFlight.TryDequeue(out var entry))
        {
            PostMessage(MessageLevel.Error, GrblCodes.DescribeError(code) + " (sem linha pendente)");
            return;
        }

        _inFlightBytes -= entry.Bytes;
        string description = GrblCodes.DescribeError(code);

        if (entry.Job is { } job)
        {
            job.InFlight--;
            if (ReferenceEquals(job, _job))
            {
                job.Acked = Math.Max(job.Acked, entry.JobIndex + 1);
                FaultJobLocked(new JobFault(
                    $"A GRBL recusou a linha {entry.JobIndex + 1} ({entry.Text}): {description}",
                    entry.JobIndex, job.Raw[entry.JobIndex], ErrorCode: code), hold: true);
            }
        }
        else if (_job is { IsStreaming: true })
        {
            FaultJobLocked(new JobFault($"A GRBL recusou '{entry.Text}' durante o job: {description}", -1, entry.Text,
                ErrorCode: code), hold: true);
        }
        else if (entry.LogErrors)
        {
            PostMessage(MessageLevel.Error, $"'{entry.Text}' recusado: {description}");
        }

        entry.Reply?.TrySetResult(new CommandReply(ReplyKind.Error, code));
        FlushLocked();
        PublishLocked();
    }

    private void OnAlarmLocked(int code)
    {
        // Não descarta as linhas pendentes: sem reset a GRBL ainda responde cada uma (error:9); com reset
        // o banner que vem em seguida as descarta.
        _grbl = GrblState.Alarm;
        _homed = false;
        string description = GrblCodes.DescribeAlarm(code);
        FaultJobLocked(new JobFault($"Alarme durante o job: {description}", -1, null, AlarmCode: code), hold: false);
        PostMessage(MessageLevel.Error, description);
        PublishLocked();
    }

    private void OnBannerLocked()
    {
        // Reset (nosso ou da placa): o buffer da GRBL foi esvaziado, nenhuma linha pendente terá resposta.
        AbandonAllLocked("A GRBL reiniciou.", keepWaiting: true);
        FaultJobLocked(new JobFault("A GRBL reiniciou durante o job.", -1, null), hold: false);
        _ready = true;
        FlushLocked();
        PublishLocked();
    }

    private void OnBracketLocked(string line)
    {
        if (ProbeReport.TryParse(line, out var probe))
        {
            foreach (var entry in _inFlight)
            {
                if (entry.CaptureProbe && entry.Probe is null)
                {
                    entry.Probe = probe;
                    break;
                }
            }

            return;
        }

        if (line.StartsWith("[G54:", StringComparison.Ordinal) && line.EndsWith(']'))
        {
            if (Num.TryParseTriple(line.AsSpan(5, line.Length - 6), out var g54))
            {
                _g54 = g54;
                PublishLocked();
            }

            return;
        }

        if (GrblCodes.IsLockMessage(line))
        {
            _homed = false;
            PublishLocked();
        }
    }

    private void OnSettingLocked(string line)
    {
        int eq = line.IndexOf('=');
        if (eq < 2) return;
        if (!int.TryParse(line.AsSpan(1, eq - 1), NumberStyles.None, CultureInfo.InvariantCulture, out int number)) return;
        if (!Num.TryParse(line.AsSpan(eq + 1), out double value)) return;
        _grblSettings[number] = value;
        PublishLocked();
    }

    // ===================================================================== job: falhas

    private void FaultJobLocked(JobFault fault, bool hold)
    {
        if (_job is not { } job) return;
        if (job.Phase is not (JobPhase.Running or JobPhase.Draining or JobPhase.Paused)) return;

        bool streaming = job.IsStreaming;
        if (hold && _connected) WriteRealtime(Realtime.FeedHold);

        job.Phase = JobPhase.Faulted;
        job.Fault = fault;
        _resumeLocked = true;
        if (streaming) _stoppedWhileCutting = true;
        _statusAtDrainReady = long.MaxValue;

        Post(() => JobFaulted?.Invoke(fault));
        PostMessage(MessageLevel.Error, fault.Message);
    }

    /// <param name="keepWaiting">Mantém os comandos ainda não transmitidos (um reset da GRBL não os viu).</param>
    private void AbandonAllLocked(string why, bool keepWaiting = false)
    {
        var reply = new CommandReply(ReplyKind.Abandoned, 0, why);
        while (_inFlight.TryDequeue(out var entry))
        {
            if (entry.Job is { } job) job.InFlight--;
            entry.Reply?.TrySetResult(reply);
        }

        _inFlightBytes = 0;
        if (keepWaiting) return;
        foreach (var entry in _waiting) entry.Reply?.TrySetResult(reply);
        _waiting.Clear();
    }

    // ===================================================================== publicação

    private void PublishLocked()
    {
        var job = _job;
        var state = !_connected ? EngineState.Disconnected
            : _grbl == GrblState.Alarm ? EngineState.Alarm
            : job?.Phase == JobPhase.Faulted ? EngineState.Error
            : _grbl is GrblState.Hold or GrblState.Door ? EngineState.Hold
            : job?.Phase == JobPhase.Paused ? EngineState.Paused
            : job?.IsStreaming == true ? EngineState.Sending
            : EngineState.Idle;

        Point3 rates = _grblSettings.TryGetValue(110, out double rx)
                       && _grblSettings.TryGetValue(111, out double ry)
                       && _grblSettings.TryGetValue(112, out double rz)
            ? new Point3(rx, ry, rz)
            : Point3.Unknown;

        var snapshot = new MachineSnapshot
        {
            State = state,
            Connected = _connected,
            Grbl = _connected ? _grbl : GrblState.Unknown,
            SubState = _sub,
            MPos = _mpos,
            WPos = _mpos.IsKnown ? _mpos - _wco : Point3.Unknown,
            Wco = _wco,
            G54 = _g54,
            Feed = _feed,
            Spindle = _spindle,
            Overrides = _ov,
            Pins = _pins,
            IsHomed = _homed,
            StoppedWhileCutting = _stoppedWhileCutting,
            ResumeLocked = _resumeLocked,
            StatusCount = _statusCount,
            Job = job?.ToStatus(),
            MaxRates = rates,
        };

        _snapshot = snapshot;
        Post(() => SnapshotChanged?.Invoke(snapshot));
    }

    private void PostMessage(MessageLevel level, string text) =>
        Post(() => Message?.Invoke(new EngineMessage(level, text)));

    private void Post(Action action)
    {
        try { _events.Add(action); }
        catch (InvalidOperationException) { /* encerrado */ }
    }

    private void Dispatch()
    {
        foreach (var action in _events.GetConsumingEnumerable())
        {
            try { action(); }
            catch (Exception) { /* um assinante com defeito não derruba o motor */ }
        }
    }

    // ===================================================================== tipos internos

    private sealed class Entry
    {
        public Entry(string text, int bytes)
        {
            Text = text;
            Bytes = bytes;
        }

        public string Text { get; }

        public int Bytes { get; }

        public Job? Job { get; init; }

        public int JobIndex { get; init; } = -1;

        public TaskCompletionSource<CommandReply>? Reply { get; init; }

        public bool CaptureProbe { get; init; }

        public bool Homing { get; init; }

        public bool LogErrors { get; init; }

        public bool Transmitted { get; set; }

        public ProbeReport? Probe { get; set; }
    }

    private sealed class Job
    {
        public Job(string[] raw, PreparedLine[] lines, int start)
        {
            Raw = raw;
            Lines = lines;
            Start = start;
            Next = start;
            Acked = start;
        }

        public string[] Raw { get; }

        public PreparedLine[] Lines { get; }

        public int Start { get; }

        public int Next { get; set; }

        public int Acked { get; set; }

        public int InFlight { get; set; }

        public int DrainPause { get; set; } = -1;

        public JobPhase Phase { get; set; } = JobPhase.Running;

        public JobPause? Pause { get; set; }

        public JobFault? Fault { get; set; }

        public bool IsActive => Phase is JobPhase.Running or JobPhase.Draining or JobPhase.Paused or JobPhase.Faulted;

        public bool IsStreaming => Phase is JobPhase.Running or JobPhase.Draining;

        public JobStatus ToStatus() => new(Lines.Length, Start, Next, Acked, Phase, Pause, Fault);
    }
}
