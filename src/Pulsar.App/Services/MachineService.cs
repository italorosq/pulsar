using System.IO;
using Pulsar.App.ViewModels;
using Pulsar.Core.Jobs;
using Pulsar.Core.Probing;
using Pulsar.Core.Safety;
using Pulsar.Engine;
using Pulsar.Engine.Transport;
using Pulsar.Sim;

namespace Pulsar.App.Services;

public readonly record struct ZeroOutcome(bool Attempted, string? Error)
{
    public bool Ok => Attempted && Error is null;
}

/// <summary>O resultado do homing para a tela.</summary>
public sealed record HomingOutcome(bool Success, string? FailureMessage)
{
    public static HomingOutcome Interrupted(string why) => new(false, why);

    public override string ToString() => Success ? "Homing concluído." : FailureMessage ?? "Homing não concluído.";
}

/// <summary>
/// A camada do app sobre o motor (<see cref="GrblEngine"/>): conexão e reconexão, homing, zeros
/// persistidos, probe e o envio de arquivos. A segurança do envio (hold numa recusa, retomada travada,
/// jog recusado, teto de override, pausas só com a máquina parada) é do motor; aqui ficam as regras do
/// Pulsar: limites da máquina, zeros que o app conhece e o pedido de ferramenta em cada M6.
/// </summary>
public sealed class MachineService : IDisposable
{
    private GrblEngine? _engine;

    /// <summary>O GRBL simulado de "Simular CNC": o motor fala com ele por TCP local, pelo mesmo protocolo.</summary>
    private SimulatedGrbl? _sim;
    private bool _zeroX, _zeroY, _zeroZ;

    private static readonly string WorkZeroPath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Pulsar", "work-zero.json");

    private WorkZero? _savedZero;

    /// <summary>
    /// Teto do override de avanço. A GRBL vai até 200% e escala também o mergulho: a preflight valida os
    /// avanços do arquivo a 100%, e uma fresa V de 0,1 mm não aguenta o dobro.
    /// </summary>
    public const int MaxFeedOverridePercent = 120;

    private static readonly EngineOptions Options = new() { MaxFeedOverridePercent = MaxFeedOverridePercent };

    public MachineService()
    {
        _savedZero = WorkZero.Load(WorkZeroPath);
    }

    /// <summary>O motor da conexão atual, ou nulo.</summary>
    public GrblEngine? Engine => _engine;

    /// <summary>O estado mais recente (desconectado sem motor).</summary>
    public MachineSnapshot Snapshot => _engine?.Snapshot ?? MachineSnapshot.Disconnected;

    public bool IsConnected => Snapshot.Connected;
    public bool IsSimulation => _sim is not null;

    /// <summary>The simulator behind the current connection, or null on a real machine.</summary>
    public SimulatedGrbl? Simulator => _sim;

    /// <summary>Um job está sendo transmitido (ou esvaziando o buffer da GRBL).</summary>
    public bool IsStreaming => Snapshot.IsStreaming;
    public bool IsHomed => Snapshot.IsHomed;
    public string Status => Snapshot.StateText;
    public Point3 WorkPosition => Snapshot.WPos;
    public Point3 MachinePosition => Snapshot.MPos;

    /// <summary>O deslocamento de trabalho atual (WCO), zero desconectado.</summary>
    public Point3 WorkOffset => Snapshot.Wco;

    /// <summary>O último job enviou todas as linhas (ou terminou).</summary>
    public bool JobAtEnd => Snapshot.Job is { Total: > 0 } job && (job.Sent >= job.Total || job.Phase == JobPhase.Completed);

    public WorkZero? SavedZero => _savedZero;
    public bool HasSavedZero => _savedZero?.HasAnyAxis == true;

    /// <summary>The work area from the machine profile; refreshed when the settings are saved.</summary>
    public MachineLimits Limits { get; set; } = SettingsViewModel.LoadOrDefault().ToLimits();

    /// <summary>Machine travel in MPos, for the G53 moves of the probing routines.</summary>
    public MachineEnvelope Envelope { get; set; } = SettingsViewModel.LoadOrDefault().ToEnvelope();

    /// <summary>Side probe and touch plate settings; refreshed when the settings are saved.</summary>
    public ProbeSettings ProbeSettings { get; set; } = SettingsViewModel.LoadOrDefault().ToProbeSettings();

    /// <summary>Speed of the simulator's clock (1 = real time).</summary>
    public double SimulatorTimeScale { get; set; } = 4;

    public event Action? Changed;
    public event Action<string>? Message;

    /// <summary>Raised when the operator stops the machine, so a probe loop can end its own work.</summary>
    public event Action? StopRequested;

    /// <summary>O job pausou num M6 com a máquina parada: o operador troca a ferramenta para continuar.</summary>
    public event Action<ToolStop>? ToolChangePaused;

    /// <summary>O job pausou num M0/M1/M2: o operador decide continuar ou encerrar.</summary>
    public event Action<string, int>? ProgramPauseDetected;

    /// <summary>A porta caiu e voltou sozinha; a GRBL reiniciou, então nada de posição vale.</summary>
    public event Action? LinkRecovered;

    /// <summary>
    /// A GRBL recusou uma linha (error:N) ou alarmou durante o job. O motor já segurou a máquina e
    /// travou a retomada até o Stop.
    /// </summary>
    public event Action<string>? StreamRejected;

    private IReadOnlyList<ToolStop> _toolStops = Array.Empty<ToolStop>();
    private IReadOnlyList<string> _jobLines = Array.Empty<string>();
    private readonly object _linkGate = new();
    private object? _reconnectOwner;
    private volatile bool _userDisconnect;

    private const int ReconnectAttempts = 5;
    private static readonly TimeSpan ReconnectFirstDelay = TimeSpan.FromMilliseconds(1200);
    private static readonly TimeSpan ReconnectRetryDelay = TimeSpan.FromSeconds(3);

    /// <summary>
    /// Conecta a um GRBL simulado com uma placa conhecida (girada, inclinada e abaulada) sob um
    /// apalpador lateral 35 mm a +X do spindle. Nada chega a uma máquina real.
    /// </summary>
    public bool ConnectSimulator(SimWorkpiece? workpiece = null)
    {
        Disconnect();

        var sim = new SimulatedGrbl(workpiece ?? DefaultSimulatedBoard())
        {
            TimeScale = SimulatorTimeScale,
            HomingMs = 1500,
            NoiseMm = 0.002,
            ProbeOffsetX = ProbeSettings.OffsetX,
            ProbeOffsetY = ProbeSettings.OffsetY,
            PlateThicknessMm = ProbeSettings.PlateThicknessMm > 0 ? ProbeSettings.PlateThicknessMm : 1.5,
            ResetAfterAlarm = true,
        };

        if (!Connect(sim.ConnectionSettings()))
        {
            sim.Dispose();
            return false;
        }

        _sim = sim;
        Message?.Invoke("Simulador CNC conectado (GRBL simulado). Nenhum movimento real será enviado.");
        Changed?.Invoke();
        return true;
    }

    /// <summary>The simulator's board: 100 × 70 mm, rotated 1.5°, 0.15 mm of tilt and a 0.08 mm dome.</summary>
    public static SimWorkpiece DefaultSimulatedBoard() => new()
    {
        BoardX = -300,
        BoardY = -250,
        BoardWidth = 100,
        BoardHeight = 70,
        BoardAngleDeg = 1.5,
        TopZ = -60,
        TiltX = 0.0015,
        TiltY = -0.001,
        BowMm = 0.08,
    };

    /// <summary>
    /// The probe port for the routines in <c>Pulsar.Core.Probing</c>. Its abort goes through
    /// <see cref="Stop"/>, so a fault in a routine stops the machine the same way the button does.
    /// </summary>
    public IProbeMachine? CreateProbePort() =>
        _engine is { IsConnected: true } engine ? new GrblProbePort(engine, Stop) : null;

    /// <summary>A probe routine over the current connection and settings, or null when disconnected.</summary>
    public ProbeRoutine? CreateProbeRoutine(MapProbe probe = MapProbe.SideProbe) =>
        CreateProbePort() is { } port ? new ProbeRoutine(port, ProbeSettings.For(probe), Envelope) : null;

    /// <summary>Os stops do arquivo carregado; recalculados a cada troca de arquivo.</summary>
    public void SetToolStops(IReadOnlyList<ToolStop> stops) => _toolStops = stops;

    /// <summary>Mantido para os chamadores: o motor não guarda estado de pausa fora do job.</summary>
    public void ResetToolPause()
    {
    }

    /// <summary>
    /// Depois de uma troca de ferramenta a máquina pode estar em qualquer lugar (posição de troca,
    /// bolacha): sobe em Z seguro e volta ao XY em que o arquivo parou antes de retomar, para a linha
    /// seguinte nunca cortar em diagonal a partir dali.
    /// </summary>
    public async Task<string?> RepositionForResumeAsync(double safeZ, CancellationToken ct = default)
    {
        var engine = _engine;
        if (engine is null || !engine.IsConnected) return "Máquina desconectada.";
        if (engine.Snapshot.Job is not { Phase: JobPhase.Paused, Pause: { } pause }) return null;

        int next = pause.LineIndex + 1;
        if (next >= _jobLines.Count) return null;

        // Sem descer: depois do M6 a fresa é outra (zero novo) e depois do M0 a placa pode ter mudado.
        var plan = RunFromLinePlanner.Plan(_jobLines, next, safeZ, descend: false);
        if (!plan.CanRun) return plan.Problem;

        foreach (string line in plan.Prologue)
        {
            var reply = await engine.SendAsync(line, 60_000, ct).ConfigureAwait(false);
            if (!reply.Ran) return $"A GRBL recusou {line}: {reply.Describe()}.";
        }

        var sync = await engine.SyncAsync(120_000, ct).ConfigureAwait(false);
        return sync.Ran ? null : "A máquina não confirmou o reposicionamento.";
    }

    /// <summary>Continua o job depois de uma pausa de M6/M0.</summary>
    public bool ResumeFile() => _engine?.ContinueJob() == true;

    public bool Connect(string port, int baud) => Connect(LinkSettings.Serial(port, baud));

    /// <summary>Conecta ao destino dado; a sobrecarga serial delega aqui. Os testes usam o simulador por TCP.</summary>
    public bool Connect(LinkSettings settings)
    {
        lock (_linkGate)
        {
            // Keep teardown of a previous connection from being interpreted as a USB drop.
            _userDisconnect = true;
            if (_engine is not null) Disconnect();
            _userDisconnect = false;

            // Uma conexão nova encerra o simulador anterior: a DRO não pode seguir um sim invisível.
            var oldSim = _sim;
            _sim = null;
            oldSim?.Dispose();

            var engine = new GrblEngine(settings, Options);
            engine.SnapshotChanged += _ => Changed?.Invoke();
            engine.ConnectionChanged += up => OnLinkChanged(engine, up);
            engine.Message += m => Message?.Invoke(m.Text);
            engine.JobPaused += OnJobPaused;
            engine.JobFaulted += f => StreamRejected?.Invoke(f.Message);
            // Respostas a comandos digitados ($$, $G, $#). Durante um job o fluxo de "ok" é ruído.
            engine.LineReceived += reply =>
            {
                if (!engine.Snapshot.IsStreaming && reply.Length > 0 && reply[0] != '<' && reply != "ok")
                {
                    Message?.Invoke(reply);
                }
            };

            // Publicado antes de abrir: uma queda logo depois da abertura ainda tem dono para reconectar.
            _engine = engine;
            if (!engine.Connect(out string? error))
            {
                if (ReferenceEquals(_engine, engine)) _engine = null;
                engine.Dispose();
                Message?.Invoke($"{error} Verifique o cabo e se outro programa a está usando.");
                return false;
            }

            _savedZero = WorkZero.Load(WorkZeroPath);
            ClearZero();
            Changed?.Invoke();
            return true;
        }
    }

    public void Disconnect()
    {
        lock (_linkGate)
        {
            _userDisconnect = true;

            // Limpo antes do Disconnect do motor, para o evento de queda não agendar uma reconexão.
            var engine = _engine;
            _engine = null;

            try { engine?.Dispose(); } catch (Exception) { /* fechando */ }

            var sim = _sim;
            _sim = null;
            sim?.Dispose();

            ClearZero();
            Changed?.Invoke();
        }
    }

    private void OnJobPaused(JobPause pause)
    {
        if (pause.Kind == PauseKind.ToolChange)
        {
            var stop = _toolStops.FirstOrDefault(s => s.LineIndex == pause.LineIndex);
            if (stop is null)
            {
                // O mapa deduplica M6 adjacentes (T1/M6/M6), mas o motor pausa em cada um. A duplicata
                // não é troca nova: continua sozinha, sem pedir outra fresa nem outro zero.
                if (ToolChangeMap.PausedAt(_jobLines, pause.LineIndex) is not null && _engine?.ContinueJob() == true)
                {
                    return;
                }

                stop = new ToolStop(pause.LineIndex, 0, pause.Line);
            }

            ToolChangePaused?.Invoke(stop);
            return;
        }

        string reason = pause.Kind switch
        {
            PauseKind.ProgramStop => "M0 — parada de programa",
            PauseKind.OptionalStop => "M1 — parada opcional",
            _ => "M2/M30 — fim de programa",
        };
        ProgramPauseDetected?.Invoke(reason, pause.LineIndex);
    }

    private void OnLinkChanged(GrblEngine engine, bool up)
    {
        Changed?.Invoke();
        if (up || _userDisconnect || !ReferenceEquals(engine, Volatile.Read(ref _engine))) return;
        ScheduleReconnect(engine);
    }

    /// <summary>
    /// Uma tarefa de reconexão por vez. Ela mesma limpa o dono e se rearma quando o enlace caiu de
    /// novo enquanto terminava, para uma queda logo depois de reabrir não se perder.
    /// </summary>
    private void ScheduleReconnect(GrblEngine engine)
    {
        object owner = new();
        if (Interlocked.CompareExchange(ref _reconnectOwner, owner, null) is not null) return;

        _ = Task.Run(async () =>
        {
            bool exhausted = false;
            try
            {
                exhausted = await TryReconnectAsync(engine).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                Message?.Invoke("Reconexão falhou: " + ex.Message);
                exhausted = true;
            }
            finally
            {
                if (Interlocked.CompareExchange(ref _reconnectOwner, null, owner) == owner && !exhausted)
                {
                    var current = Volatile.Read(ref _engine);
                    if (current is not null && !current.IsConnected && !_userDisconnect) ScheduleReconnect(current);
                }
            }
        });
    }

    /// <summary>
    /// Queda de USB: reabre a porta algumas vezes. Não retoma o job — no CH340 a abertura da porta
    /// reinicia a placa, então posição, zero e mapa deixam de valer e o operador precisa de homing.
    /// </summary>
    /// <returns>True when every attempt failed and the reconnect gave up.</returns>
    private async Task<bool> TryReconnectAsync(GrblEngine engine)
    {
        for (int attempt = 1; attempt <= ReconnectAttempts; attempt++)
        {
            // Espera fixa: o Windows recusa reabrir a porta enquanto o fechamento anterior não termina.
            await Task.Delay(attempt == 1 ? ReconnectFirstDelay : ReconnectRetryDelay).ConfigureAwait(false);

            if (IsReconnectStale(engine)) return false;

            lock (_linkGate)
            {
                if (IsReconnectStale(engine)) return false;
                if (engine.IsConnected) return false;

                if (!engine.Connect(out string? error))
                {
                    Message?.Invoke($"Reconexão {attempt}/{ReconnectAttempts} falhou: {error}");
                    continue;
                }

                if (IsReconnectStale(engine))
                {
                    try { engine.Disconnect(); } catch (Exception) { /* fechando */ }
                    return false;
                }

                ClearZero();
                Changed?.Invoke();
                Message?.Invoke("Porta reaberta. A GRBL reiniciou: faça homing e zere antes de executar.");
                LinkRecovered?.Invoke();
                return false;
            }
        }

        if (IsReconnectStale(engine)) return false;
        Message?.Invoke("A porta não voltou. Reconecte o cabo e clique em Conectar.");
        return true;
    }

    private bool IsReconnectStale(GrblEngine engine) =>
        _userDisconnect || !ReferenceEquals(engine, Volatile.Read(ref _engine));

    /// <summary>What the preflight needs to know about the machine right now.</summary>
    public MachineFacts Facts(bool heightMapApplied, bool heightMapComplete)
    {
        var s = Snapshot;
        return new MachineFacts(
            Connected: s.Connected,
            Idle: s.IsIdle,
            Homed: s.Connected && s.IsHomed,
            ZeroX: _zeroX,
            ZeroY: _zeroY,
            ZeroZ: _zeroZ,
            HeightMapApplied: heightMapApplied,
            HeightMapComplete: heightMapComplete,
            StoppedWhileCutting: s.Connected && s.StoppedWhileCutting,
            MapRequired: MapRequired);
    }

    public void Send(string line) => _engine?.SendLine(line);

    /// <summary>False only in the "sender" path, where running without a height map is a confirmation
    /// instead of a block (ADR 0004).</summary>
    public bool MapRequired { get; set; } = true;

    /// <summary>
    /// Um comando digitado pelo operador. Recusado durante o job. Um comando que pode mover o zero de
    /// trabalho descarta os zeros que o app conhece.
    /// </summary>
    /// <returns>Por que não foi enviado, ou null.</returns>
    public string? SendManual(string text)
    {
        var engine = _engine;
        string line = text.Trim();

        if (line.Length == 0) return "Digite um comando.";
        if (line.Contains('\n') || line.Contains('\r')) return "Envie um comando por vez.";
        if (engine is null || !engine.IsConnected) return "Conecte a máquina antes de enviar.";
        if (IsStreaming) return "Há um job em curso: pare ou espere terminar.";

        string? refused = engine.SendLine(line);
        if (refused is not null) return refused;

        if (ManualCommand.ChangesZero(line)) ClearZero();
        return null;
    }

    /// <summary>Jog manual. O motor o recusa durante o envio do job.</summary>
    public bool Jog(char axis, double distance, double feed) => _engine?.Jog(axis, distance, feed) is null && _engine is not null;

    /// <summary>Homing pelo motor, o único caminho que marca a máquina como referenciada.</summary>
    public async Task<HomingOutcome> HomeAsync(CancellationToken ct = default)
    {
        var engine = _engine;
        if (engine is null || !engine.IsConnected) return HomingOutcome.Interrupted("Máquina desconectada.");

        var reply = await engine.HomeAsync(ct).ConfigureAwait(false);
        if (!reply.Ran) return HomingOutcome.Interrupted("Homing não concluído: " + reply.Describe());

        // O ok do $H chega antes do próximo status: espera o status novo sair do Alarm da partida.
        await engine.WaitUntilAsync(s => !s.Connected || !s.IsAlarm, 3000, ct).ConfigureAwait(false);

        await ReconcileSavedZeroAsync(ct).ConfigureAwait(false);
        return new HomingOutcome(true, null);
    }

    /// <summary>
    /// Grava o zero de trabalho dos eixos escolhidos na posição atual (G10 L20) e espera a resposta.
    /// </summary>
    public async Task<ZeroOutcome> ZeroAsync(bool x, bool y, bool z)
    {
        var engine = _engine;
        if (engine is null || !engine.IsConnected) return new(false, "Máquina desconectada.");
        if (!engine.Snapshot.IsHomed)
        {
            return new(false, "Faça homing antes de zerar: o zero de trabalho é gravado em relação ao zero de máquina.");
        }

        if (!engine.Snapshot.IsIdle) return new(false, "A máquina precisa estar parada para zerar.");

        var select = await engine.SendAsync("G54").ConfigureAwait(false);
        if (!select.Ran) return new(false, "A GRBL recusou selecionar G54.");

        var axes = new List<string>();
        if (x) axes.Add("X0");
        if (y) axes.Add("Y0");
        if (z) axes.Add("Z0");
        if (axes.Count == 0) return new(false, null);

        var reply = await engine.SendAsync("G10 L20 P1 " + string.Join(" ", axes)).ConfigureAwait(false);
        if (!reply.Ran) return new(true, "A GRBL recusou o zero: " + reply.Describe());
        if (!await engine.RefreshOffsetsAsync().ConfigureAwait(false)) return new(true, "A GRBL não confirmou o novo zero.");

        SaveZeroFromMachine(x, y, z);

        _zeroX |= x;
        _zeroY |= y;
        _zeroZ |= z;
        Changed?.Invoke();
        return new(true, null);
    }

    public async Task<ZeroOutcome> RestoreSavedZeroAsync(CancellationToken ct = default)
    {
        var zero = _savedZero;
        if (zero is null || !zero.HasAnyAxis) return new(false, "Nenhum zero salvo para restaurar.");

        var engine = _engine;
        if (engine is null || !engine.IsConnected) return new(false, "Máquina desconectada.");
        if (!engine.Snapshot.IsHomed) return new(false, "Faça homing antes de restaurar o zero.");
        if (!engine.Snapshot.IsIdle) return new(false, "A máquina precisa estar parada para restaurar o zero.");

        var limits = Limits;
        if (!zero.IsSane(limits.WidthMm, limits.HeightMm, limits.ZMm))
        {
            return new(false, "O zero salvo está fora do curso da máquina.");
        }

        var select = await engine.SendAsync("G54", 0, ct).ConfigureAwait(false);
        if (!select.Ran) return new(false, "A GRBL recusou selecionar G54.");

        var axes = new List<string>();
        if (zero.XSet) axes.Add("X" + Num.F(zero.X));
        if (zero.YSet) axes.Add("Y" + Num.F(zero.Y));
        if (zero.ZSet) axes.Add("Z" + Num.F(zero.Z));
        if (axes.Count == 0) return new(false, "Nenhum eixo no zero salvo.");

        var reply = await engine.SendAsync("G10 L2 P1 " + string.Join(" ", axes), 0, ct).ConfigureAwait(false);
        if (!reply.Ran) return new(true, "A GRBL recusou o zero salvo.");

        if (!await engine.RefreshOffsetsAsync(0, ct).ConfigureAwait(false))
        {
            return new(true, "A GRBL não confirmou o zero restaurado.");
        }

        if (!zero.Matches(engine.Snapshot.G54)) return new(true, "A GRBL não assumiu o zero salvo.");

        _zeroX |= zero.XSet;
        _zeroY |= zero.YSet;
        _zeroZ |= zero.ZSet;
        Changed?.Invoke();
        return new(true, null);
    }

    /// <summary>
    /// Uma rotina (bolacha, fresa no cobre) gravou o zero de Z: relê da GRBL, persiste e conta Z como zerado.
    /// </summary>
    public async Task<string?> AcceptRoutineZeroZAsync(CancellationToken ct = default)
    {
        var engine = _engine;
        if (engine is null || !engine.IsConnected) return "Máquina desconectada.";

        if (!await engine.RefreshOffsetsAsync(0, ct).ConfigureAwait(false))
        {
            return "A GRBL não confirmou o novo zero de Z.";
        }

        SaveZeroFromMachine(false, false, true);
        _zeroZ = true;
        Changed?.Invoke();
        return null;
    }

    /// <summary>
    /// Grava o G54 X/Y direto em coordenadas de máquina (G10 L2 P1), como a localização da placa o
    /// calcula, e conta X/Y como zerados. Z não muda.
    /// </summary>
    public async Task<string?> SetWorkXYMachineAsync(double x, double y, CancellationToken ct = default)
    {
        var engine = _engine;
        if (engine is null || !engine.IsConnected) return "Máquina desconectada.";
        if (!engine.Snapshot.IsHomed) return "Faça homing antes de definir o zero.";
        if (!engine.Snapshot.IsIdle) return "A máquina precisa estar parada para definir o zero.";
        if (!Envelope.ContainsXY(x, y)) return "O canto da placa está fora do curso da máquina.";

        var reply = await engine.SendAsync($"G10 L2 P1 X{Num.F(x)} Y{Num.F(y)}", 0, ct).ConfigureAwait(false);
        if (!reply.Ran) return "A GRBL recusou o novo zero X/Y.";

        if (!await engine.RefreshOffsetsAsync(0, ct).ConfigureAwait(false))
        {
            return "A GRBL não confirmou o novo zero X/Y.";
        }

        SaveZeroFromMachine(true, true, false);
        _zeroX = true;
        _zeroY = true;
        Changed?.Invoke();
        return null;
    }

    public void ForgetSavedZero()
    {
        _savedZero = null;
        WorkZero.Delete(WorkZeroPath);
        Changed?.Invoke();
    }

    public async Task<string?> SelectWorkCoordinatesAsync(CancellationToken ct = default)
    {
        var engine = _engine;
        if (engine is null || !engine.IsConnected) return "Máquina desconectada.";

        var reply = await engine.SendAsync("G54", 0, ct).ConfigureAwait(false);
        if (!reply.Ran) return "A GRBL recusou selecionar G54.";

        return await engine.WaitFreshStatusAsync(1, 2000, ct).ConfigureAwait(false)
            ? null
            : "A GRBL não confirmou a seleção de G54.";
    }

    /// <summary>
    /// Um probe de Z onde a ferramenta está. No contato o zero de Z é gravado com G10 L20 (o mesmo
    /// deslocamento em que o job roda), para o corte sair na profundidade que o probe mediu.
    /// </summary>
    /// <param name="probeThickness">
    /// Altura da placa de toque em mm: o contato acontece na face de cima, e zerar ali deixaria todo
    /// corte raso pela espessura dela.
    /// </param>
    /// <returns>Null on success, otherwise why it failed.</returns>
    public async Task<string?> ProbeZAsync(double maxDepth, double feed, double probeThickness = 0)
    {
        var engine = _engine;
        if (engine is null || !engine.IsConnected) return "Máquina desconectada.";
        if (!Limits.IsUsable) return "Perfil da máquina inválido (aba Configurações).";
        if (!engine.Snapshot.IsHomed) return "Faça homing antes de sondar e zerar o Z.";
        if (!engine.Snapshot.IsIdle) return "A máquina precisa estar parada para sondar.";
        if (!Limits.AcceptsProbeDepth(maxDepth))
        {
            return $"A busca do probe deve ser maior que {MachineLimits.MinimumProbeDepthMm:0.###} mm e no máximo {Limits.ProbeMaxDepthMm:0.###} mm.";
        }

        if (!double.IsFinite(feed) || feed <= 0) return "Avanço do probe inválido.";
        if (!double.IsFinite(probeThickness) || probeThickness < 0) return "Espessura da placa de toque inválida.";

        using var stop = new CancellationTokenSource();
        void OnStop() => stop.Cancel();
        StopRequested += OnStop;
        double safeZ = Math.Max(2, probeThickness + 1);

        try
        {
            var select = await engine.SendAsync("G54", 0, stop.Token).ConfigureAwait(false);
            if (!select.Ran) return "A GRBL recusou selecionar G54.";

            var outcome = await engine.ProbeAsync(
                $"G21 G91 G38.3 Z-{Num.F(maxDepth)} F{Num.F(feed)}",
                (int)ProbeTimeout(maxDepth, feed).TotalMilliseconds, stop.Token).ConfigureAwait(false);

            await engine.SendAsync("G90", 0, CancellationToken.None).ConfigureAwait(false);

            if (stop.IsCancellationRequested) return "Probe interrompido.";
            if (!outcome.Reply.Ran) return "O probe falhou: " + outcome.Reply.Describe();
            if (outcome.Report is not { Touched: true }) return "O probe não tocou a placa.";

            var zero = await engine.SendAsync("G10 L20 P1 Z" + Num.F(Math.Max(0, probeThickness))).ConfigureAwait(false);
            if (!zero.Ran) return "A GRBL recusou o zero de Z: " + zero.Describe();
            if (!await engine.RefreshOffsetsAsync().ConfigureAwait(false)) return "A GRBL não confirmou o zero de Z.";

            SaveZeroFromMachine(false, false, true);
            _zeroZ = true;
            Changed?.Invoke();
            return null;
        }
        catch (OperationCanceledException)
        {
            return "Probe interrompido.";
        }
        finally
        {
            StopRequested -= OnStop;

            // A retração é comandada sempre; numa emergência o Stop já descartou tudo e ela é recusada.
            if (engine.IsConnected && !stop.IsCancellationRequested)
            {
                await engine.SendAsync("G90", 0, CancellationToken.None).ConfigureAwait(false);
                await engine.SendAsync($"G0 Z{Num.F(safeZ)}", 0, CancellationToken.None).ConfigureAwait(false);
            }
        }
    }

    public async Task<string?> ReturnToWorkXYAsync(double x, double y, double safeZ, CancellationToken ct = default)
    {
        var engine = _engine;
        if (engine is null || !engine.IsConnected) return "Máquina desconectada.";
        if (!double.IsFinite(x) || !double.IsFinite(y) || !double.IsFinite(safeZ))
        {
            return "Posição de retorno inválida.";
        }

        if (!Limits.IsUsable || !Limits.ContainsXY(x, y)) return "O XY de retorno está fora da área da máquina.";
        if (safeZ <= 0 || safeZ > Limits.ZMm) return "Altura segura fora do curso Z.";

        var s = engine.Snapshot;
        if (s.IsDoor) return "Feche a porta antes de mover.";
        if (s.IsAlarm) return "A máquina está em alarme; destrave antes de mover.";
        if (!s.IsHomed) return "A máquina não está referenciada; faça homing antes de mover.";

        try
        {
            ct.ThrowIfCancellationRequested();

            if (!engine.Snapshot.IsIdle && !await engine.WaitForIdleAsync(15000, ct).ConfigureAwait(false))
            {
                return "A máquina precisa estar parada para voltar ao início.";
            }

            var plan = ProbeRecovery.ReturnPlan(x, y, safeZ);
            foreach (string line in plan)
            {
                var reply = await engine.SendAsync(line, 60_000, ct).ConfigureAwait(false);
                if (!reply.Ran) return "A GRBL recusou o retorno ao XY de início.";
            }

            var sync = await engine.SyncAsync(120_000, ct).ConfigureAwait(false);
            return sync.Ran ? null : "Não foi possível confirmar o retorno ao XY de início.";
        }
        catch (OperationCanceledException)
        {
            return "Retorno ao XY cancelado.";
        }
        catch (Exception ex)
        {
            return "Falha ao voltar ao XY: " + ex.Message;
        }
    }

    /// <summary>Começa o envio. O chamador já passou pela preflight.</summary>
    public bool RunLines(IReadOnlyList<string> lines)
    {
        var engine = _engine;
        if (engine is null || !engine.IsConnected) return false;

        var copy = lines.ToList();
        string? problem = engine.StartJob(copy);
        if (problem is not null)
        {
            Message?.Invoke("Job não iniciado: " + problem);
            return false;
        }

        _jobLines = copy;
        return true;
    }

    /// <summary>
    /// Retoma de uma linha: o prólogo sobe em Z, move para o XY da linha anterior e restaura os modais;
    /// só então o envio começa na linha pedida.
    /// </summary>
    public async Task<string?> RunFromAsync(IReadOnlyList<string> lines, RunFromPlan plan)
    {
        if (!plan.CanRun) return plan.Problem;

        var engine = _engine;
        if (engine is null || !engine.IsConnected) return "Máquina desconectada.";
        if (!engine.Snapshot.IsIdle) return "A máquina precisa estar parada para retomar de uma linha.";

        try
        {
            foreach (string line in plan.Prologue)
            {
                var reply = await engine.SendAsync(line, 60_000).ConfigureAwait(false);
                if (!reply.Ran) return $"A GRBL recusou {line}: {reply.Describe()}.";
            }

            var copy = lines.ToList();
            string? problem = engine.StartJob(copy, plan.StartLine);
            if (problem is not null) return "Não foi possível iniciar a partir dessa linha: " + problem;

            _jobLines = copy;
            Changed?.Invoke();
            return null;
        }
        catch (Exception ex)
        {
            return "Falha ao retomar: " + ex.Message;
        }
    }

    public bool ZeroXSet => _zeroX;
    public bool ZeroYSet => _zeroY;
    public bool ZeroZSet => _zeroZ;

    public int FeedOverride => Snapshot.Overrides.Feed;
    public int RapidOverride => Snapshot.Overrides.Rapid;
    public int SpindleOverride => Snapshot.Overrides.Spindle;

    /// <summary>Sobe 10%, até <see cref="MaxFeedOverridePercent"/>.</summary>
    public bool FeedOverrideUp() => _engine?.FeedOverrideUp() == true;

    public void FeedOverrideDown() => _engine?.FeedOverrideDown();

    public void FeedOverrideReset100() => _engine?.FeedOverrideReset();

    public void Pause() => _engine?.FeedHold();

    /// <summary>Cycle start. O motor recusa depois de uma recusa da GRBL no meio do job.</summary>
    public bool Resume() => _engine?.CycleStart() == true;

    /// <summary>A retomada está travada por uma recusa ou alarme durante o job, até o Stop.</summary>
    public bool ResumeLocked => Snapshot.ResumeLocked;

    /// <summary>
    /// Parada segura do motor (feed hold, espera, soft reset). O zero de trabalho deixa de valer. As
    /// rotinas de probe ouvem <see cref="StopRequested"/> e encerram o próprio trabalho.
    /// </summary>
    public void Stop()
    {
        StopRequested?.Invoke();

        var engine = _engine;
        if (engine is not null && engine.IsConnected)
        {
            // O spindle é manual: o banner de parada lembra o operador de desligá-lo.
            var stopping = engine.StopAsync();
            _ = stopping.ContinueWith(
                t => Message?.Invoke("Falha ao parar: " + t.Exception?.GetBaseException().Message),
                TaskContinuationOptions.OnlyOnFaulted);
        }

        ClearZero();
        Changed?.Invoke();
    }

    public void Dispose() => Disconnect();

    private void ClearZero()
    {
        _zeroX = false;
        _zeroY = false;
        _zeroZ = false;
    }

    private void SaveZeroFromMachine(bool x, bool y, bool z)
    {
        var g54 = Snapshot.G54;
        if (!g54.IsKnown) return;

        _savedZero = new WorkZero(
            g54.X,
            g54.Y,
            g54.Z,
            x || _savedZero?.XSet == true,
            y || _savedZero?.YSet == true,
            z || _savedZero?.ZSet == true,
            DateTimeOffset.Now.ToString("O"));

        try
        {
            _savedZero.Save(WorkZeroPath);
        }
        catch (Exception ex)
        {
            Message?.Invoke("Não foi possível salvar o zero: " + ex.Message);
        }
    }

    private async Task ReconcileSavedZeroAsync(CancellationToken ct)
    {
        var zero = _savedZero;
        var engine = _engine;

        if (zero is null || !zero.HasAnyAxis) return;
        if (engine is null || !engine.Snapshot.IsHomed || !engine.IsConnected) return;

        var select = await engine.SendAsync("G54", 0, ct).ConfigureAwait(false);
        if (!select.Ran) return;
        if (!await engine.RefreshOffsetsAsync(0, ct).ConfigureAwait(false)) return;
        if (!zero.Matches(engine.Snapshot.G54)) return;

        _zeroX |= zero.XSet;
        _zeroY |= zero.YSet;
        _zeroZ |= zero.ZSet;
        Changed?.Invoke();
    }

    private static TimeSpan ProbeTimeout(double maxDepth, double feed) =>
        TimeSpan.FromSeconds(Math.Clamp(maxDepth / Math.Max(feed, 1) * 60 * 1.5 + 5, 20, 180));
}
