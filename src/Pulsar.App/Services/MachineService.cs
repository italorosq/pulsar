using System.Diagnostics;
using System.Globalization;
using System.IO;
using coppercli.Core.Communication;
using coppercli.Core.Controllers;
using coppercli.Core.GCode;
using coppercli.Core.Settings;
using coppercli.Core.Util;
using Pulsar.App.ViewModels;
using Pulsar.Core.Jobs;
using Pulsar.Core.Probing;
using Pulsar.Core.Safety;
using Pulsar.Sim;

namespace Pulsar.App.Services;

/// <summary>
/// Thin wrapper over the embedded machine core: connection, homing, zero, probing and file
/// streaming. The UI never sends an unchecked motion. Every motion that starts here is checked
/// against <see cref="Limits"/> first.
/// </summary>
public readonly record struct ZeroOutcome(bool Attempted, string? Error)
{
    public bool Ok => Attempted && Error is null;
}

public sealed class MachineService : IDisposable
{
    private Machine? _machine;

    /// <summary>
    /// The simulated GRBL "Simular CNC" connects to. The real <see cref="Machine"/> talks to it over
    /// loopback TCP, so every routine runs through the same protocol as on the TTC450.
    /// </summary>
    private SimulatedGrbl? _sim;
    private bool _zeroX, _zeroY, _zeroZ;

    private static readonly string WorkZeroPath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Pulsar", "work-zero.json");

    private WorkZero? _savedZero;

    public MachineService()
    {
        _savedZero = WorkZero.Load(WorkZeroPath);
    }

    public Machine? Machine => _machine;
    public bool IsConnected => _machine?.Connected == true;
    public bool IsSimulation => _sim is not null;

    /// <summary>The simulator behind the current connection, or null on a real machine.</summary>
    public SimulatedGrbl? Simulator => _sim;

    /// <summary>
    /// T3/V12 (artifacts/audit/08-click-path.md): um job está sendo transmitido agora — o stream
    /// do arquivo na máquina real ou a simulação em curso. Gates de troca de arquivo e de
    /// aplicação de mapa consultam isto.
    /// </summary>
    public bool IsStreaming => _machine is { Mode: Machine.OperatingMode.SendFile };
    public bool IsHomed => _machine?.IsHomed == true;
    public string Status => _machine?.Status ?? "Desconectado";
    public Vector3 WorkPosition => _machine?.WorkPosition ?? new Vector3(double.NaN, double.NaN, double.NaN);
    public Vector3 MachinePosition => _machine?.MachinePosition ?? new Vector3(double.NaN, double.NaN, double.NaN);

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

    /// <summary>O stream parou num M6: o operador precisa trocar a ferramenta para continuar.</summary>
    public event Action<ToolStop>? ToolChangePaused;

    /// <summary>O stream parou num M0/M1/M2: o operador decide continuar ou encerrar.</summary>
    public event Action<string, int>? ProgramPauseDetected;

    /// <summary>A porta caiu e voltou sozinha; a GRBL reiniciou, então nada de posição vale.</summary>
    public event Action? LinkRecovered;

    /// <summary>
    /// A GRBL recusou uma linha (error:N) ou alarmou no meio do stream. O núcleo só para de
    /// enviar: as linhas já no buffer da GRBL continuariam rodando — se a recusada era o
    /// <c>G0 Z</c> de subida, o <c>G0 X Y</c> seguinte andaria com a fresa no cobre. O serviço
    /// segura a máquina (feed hold) e arma o gate de homing antes de erguer isto.
    /// </summary>
    public event Action<string>? StreamRejected;

    /// <summary>
    /// Teto do override de avanço. A GRBL vai até 200% e escala também o mergulho: a preflight
    /// valida os avanços do arquivo a 100%, e uma fresa V de 0,1 mm não aguenta o dobro.
    /// </summary>
    public const int MaxFeedOverridePercent = 120;

    private IReadOnlyList<ToolStop> _toolStops = Array.Empty<ToolStop>();
    private int _lastPausedLine = -1;
    private ToolStop? _pendingToolPause;
    private string? _pendingProgramReason;
    private int _pendingLine;
    private bool _pendingAutoResume;
    private readonly object _linkGate = new();
    private object? _reconnectOwner;
    private volatile bool _userDisconnect;

    private const int ReconnectAttempts = 5;
    private static readonly TimeSpan ReconnectFirstDelay = TimeSpan.FromMilliseconds(1200);
    private static readonly TimeSpan ReconnectRetryDelay = TimeSpan.FromSeconds(3);

    /// <summary>
    /// Connects to a simulated GRBL with a known board (rotated, tilted and bowed) under a side probe
    /// 35 mm to +X of the spindle. Nothing reaches a real machine.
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
        };

        var settings = sim.ConnectionSettings();
        if (!Connect(settings))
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
        _machine is { Connected: true } machine ? new GrblProbePort(machine, Stop) : null;

    /// <summary>A probe routine over the current connection and settings, or null when disconnected.</summary>
    public ProbeRoutine? CreateProbeRoutine(MapProbe probe = MapProbe.SideProbe) =>
        CreateProbePort() is { } port ? new ProbeRoutine(port, ProbeSettings.For(probe), Envelope) : null;

    /// <summary>Os stops do arquivo carregado; recalculados a cada troca de arquivo.</summary>
    public void SetToolStops(IReadOnlyList<ToolStop> stops)
    {
        _toolStops = stops;
        ResetToolPause();
    }

    /// <summary>Libera o gate de pausa para o próximo job/arquivo.</summary>
    public void ResetToolPause()
    {
        _lastPausedLine = -1;
        _pendingToolPause = null;
        _pendingProgramReason = null;
        _pendingAutoResume = false;
    }

    /// <summary>
    /// Depois de uma troca de ferramenta a máquina pode estar em qualquer lugar (posição de troca,
    /// bolacha): sobe em Z seguro e volta ao XY em que o arquivo parou antes de retomar, para a linha
    /// seguinte nunca cortar em diagonal a partir dali.
    /// </summary>
    public async Task<string?> RepositionForResumeAsync(double safeZ, CancellationToken ct = default)
    {
        var machine = _machine;
        if (machine is null || !machine.Connected) return "Máquina desconectada.";
        if (machine.FilePosition >= machine.File.Count) return null;

        // Sem descer: depois do M6 a fresa é outra (zero novo) e depois do M0 a placa pode ter mudado.
        var plan = RunFromLinePlanner.Plan(machine.File, machine.FilePosition, safeZ, descend: false);
        if (!plan.CanRun) return plan.Problem;

        foreach (string line in plan.Prologue)
        {
            var reply = await machine.SendAsync(line, 60_000, ct).ConfigureAwait(false);
            if (!reply.Ran) return $"A GRBL recusou {line}: {reply.Rejection?.ToString() ?? reply.Answer.ToString()}.";
        }

        var sync = await machine.SendAsync("G4 P0", 120_000, ct).ConfigureAwait(false);
        return sync.Ran ? null : "A máquina não confirmou o reposicionamento.";
    }

    /// <summary>Retoma o arquivo do ponto onde parou (o M6 deixou Mode em Manual).</summary>
    public bool ResumeFile()
    {
        var machine = _machine;
        if (machine is null || !machine.Connected) return false;

        // M6 na última linha: FileStart só trocaria o modo e não haveria linha para enviar — o stream
        // ficaria em SendFile para sempre e todo comando manual passaria a ser recusado.
        if (machine.FilePosition >= machine.File.Count) return false;
        if (ResumeLocked) return false;

        bool started = machine.FileStart();
        if (started) _jobActive = true;
        return started;
    }

    /// <summary>
    /// V4 (artifacts/audit/06-vm-review.md): erguido em volta do SetFile de RunLines/RunFromAsync.
    /// O core ergue FilePositionChanged com Mode == Manual no carregamento — indistinguível de
    /// uma pausa real de stream; sem este flag, retomar da linha seguinte a um M6/M0 erguia um
    /// banner fantasma (com M5) no instante em que o spindle acabara de ser ligado.
    /// </summary>
    private bool _loadingFile;

    private void OnFilePositionChanged()
    {
        Changed?.Invoke();

        // O evento sintético do carregamento não é pausa de stream.
        if (_loadingFile) return;

        var machine = _machine;
        if (machine is null || machine.File.Count == 0) return;
        if (machine.Mode != Machine.OperatingMode.Manual) return;

        // O core incrementa FilePosition antes de pausar, então a linha da pausa é a anterior.
        int index = machine.FilePosition - 1;
        if (index < 0 || index >= machine.File.Count || index == _lastPausedLine) return;

        // O mesmo classificador que faz o core parar o stream, para os dois nunca discordarem.
        var kind = GCodeParser.ClassifyPauseLine(machine.File[index]);

        if (kind == GCodeNumbers.PauseMCode.ToolChange)
        {
            // Scan deduplica M6 adjacentes (T1/M6/M6), mas o core pausa em cada um. A duplicata não
            // é uma troca nova: retoma sozinha, sem pedir outra fresa nem outro zero.
            var stop = _toolStops.FirstOrDefault(s => s.LineIndex == index);

            if (stop is null)
            {
                var duplicate = ToolChangeMap.PausedAt(machine.File, machine.FilePosition);
                if (duplicate is null) return;

                _lastPausedLine = index;
                _pendingToolPause = duplicate;
                _pendingAutoResume = true;
                TryRaisePause();
                return;
            }

            _lastPausedLine = index;
            _pendingToolPause = stop;
            _pendingAutoResume = false;
            TryRaisePause();
            return;
        }

        if (kind is GCodeNumbers.PauseMCode.ProgramStop
            or GCodeNumbers.PauseMCode.OptionalStop
            or GCodeNumbers.PauseMCode.ProgramEnd)
        {
            _lastPausedLine = index;
            _pendingToolPause = null;
            _pendingProgramReason = kind switch
            {
                GCodeNumbers.PauseMCode.ProgramStop => "M0 — parada de programa",
                GCodeNumbers.PauseMCode.OptionalStop => "M1 — parada opcional",
                _ => "M2/M30 — fim de programa",
            };
            _pendingLine = index;
            _pendingAutoResume = false;
            TryRaisePause();
        }
    }

    /// <summary>
    /// O core para de enviar no M6, mas o que já está no buffer da GRBL continua executando. Trocar a
    /// fresa com o eixo andando é o acidente clássico — o aviso só sai com a máquina parada.
    /// </summary>
    private void TryRaisePause()
    {
        var machine = _machine;
        if (machine is null) return;
        if (_pendingToolPause is null && _pendingProgramReason is null) return;
        if (MachineWait.GetActivity(machine) != MachineActivity.Idle) return;

        var tool = _pendingToolPause;
        var reason = _pendingProgramReason;
        int line = _pendingLine;

        _pendingToolPause = null;
        _pendingProgramReason = null;

        if (_pendingAutoResume)
        {
            _pendingAutoResume = false;
            ResumeFile();
            return;
        }

        if (tool is not null) ToolChangePaused?.Invoke(tool);
        else ProgramPauseDetected?.Invoke(reason!, line);
    }

    public bool Connect(string port, int baud) =>
        Connect(new MachineSettings
        {
            ConnectionType = ConnectionType.Serial,
            SerialPortName = port,
            SerialPortBaud = baud,
            SerialPortDTR = false,
        });

    /// <summary>
    /// Conecta com settings explícitos; a sobrecarga serial delega aqui. Os testes usam este
    /// caminho com o <c>FakeGrbl</c> do upstream (loopback TCP, ConnectionType.Ethernet).
    /// </summary>
    public bool Connect(MachineSettings settings)
    {
        lock (_linkGate)
        {
            // Keep teardown of a previous connection from being interpreted as a USB drop.
            _userDisconnect = true;

            // A second Connect would abandon the live instance and keep the port locked.
            if (_machine is not null)
            {
                Disconnect();
            }

            _userDisconnect = false;

            // T2: uma conexão nova encerra o simulador anterior — a DRO/homing/zero não podem
            // seguir um sim invisível enquanto outra conexão atende por baixo.
            var oldSim = _sim;
            _sim = null;
            oldSim?.Dispose();

            var machine = new Machine(settings);
            machine.StatusChanged += OnStatusChanged;
            machine.PositionUpdateReceived += () => Changed?.Invoke();
            machine.ConnectionStateChanged += OnLinkChanged;
            machine.NonFatalException += m =>
            {
                Message?.Invoke("Grbl: " + m);
                OnNonFatal(machine, m);
            };
            machine.Info += m => Message?.Invoke(m);
            // Respostas do GRBL a comandos digitados ($$, $G, $#). Durante um job o fluxo de "ok" é ruído.
            machine.LineReceived += reply =>
            {
                if (!IsStreaming && reply.Length > 0 && reply[0] != '<' && reply != "ok") Message?.Invoke(reply);
            };
            machine.OverrideChanged += () => Changed?.Invoke();
            machine.FilePositionChanged += OnFilePositionChanged;
            machine.PinStateChanged += () => Changed?.Invoke();

            // Published before the open: a link that drops immediately after opening still
            // has an owner to reconnect. A failed open takes it back below.
            _machine = machine;
            machine.Connect();

            if (!machine.Connected)
            {
                if (ReferenceEquals(_machine, machine)) _machine = null;
                string target = settings.ConnectionType == ConnectionType.Serial
                    ? $"a porta {settings.SerialPortName}"
                    : "a conexão";
                Message?.Invoke($"Não abriu {target}. Verifique o cabo e se outro programa a está usando.");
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

            // Cleared before Machine.Disconnect so its ConnectionStateChanged handler does
            // not schedule a reconnect for a link the operator is closing.
            var machine = _machine;
            _machine = null;

            try { machine?.Disconnect(); } catch (Exception) { /* closing */ }

            var sim = _sim;
            _sim = null;
            sim?.Dispose();

            ResetToolPause();
            ClearZero();
            Changed?.Invoke();
        }
    }

    private void OnStatusChanged()
    {
        // O job "termina" para o hold só quando a GRBL esvaziou o buffer: modo Manual e parada.
        var machine = _machine;
        if (_jobActive && machine is not null && machine.Mode == Machine.OperatingMode.Manual
            && MachineWait.GetActivity(machine) == MachineActivity.Idle)
        {
            _jobActive = false;
        }

        Changed?.Invoke();
        TryRaisePause();
    }

    private void OnLinkChanged()
    {
        Changed?.Invoke();

        var machine = Volatile.Read(ref _machine);
        if (machine is null || machine.Connected || _userDisconnect) return;

        ScheduleReconnect(machine);
    }

    /// <summary>
    /// One reconnect task at a time. The owner token is cleared by the task itself, and it
    /// re-arms when the link dropped again while the task was finishing, so a drop right
    /// after a successful reopen is not lost.
    /// </summary>
    private void ScheduleReconnect(Machine machine)
    {
        object owner = new();
        if (Interlocked.CompareExchange(ref _reconnectOwner, owner, null) is not null) return;

        _ = Task.Run(async () =>
        {
            bool exhausted = false;

            try
            {
                exhausted = await TryReconnectAsync(machine).ConfigureAwait(false);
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
                    var current = Volatile.Read(ref _machine);
                    if (current is not null && !current.Connected && !_userDisconnect)
                    {
                        ScheduleReconnect(current);
                    }
                }
            }
        });
    }

    /// <summary>
    /// Queda de USB: reabre a porta algumas vezes. Não retoma o job — no CH340 a abertura do port
    /// reinicia a placa, então posição, zero e mapa deixam de valer e o operador precisa homing.
    /// </summary>
    /// <returns>True when every attempt failed and the reconnect gave up.</returns>
    private async Task<bool> TryReconnectAsync(Machine machine)
    {
        for (int attempt = 1; attempt <= ReconnectAttempts; attempt++)
        {
            // The drop's Machine.Disconnect runs on the serial worker and only closes the
            // port after its stop sequence (CommandDelayMs + ResetWaitMs). Opening before
            // that is what made Windows report the port as busy. A fixed wait is safer than
            // watching Status: just after a reopen Status is still "Disconnected" until the
            // first status report arrives, so it cannot prove the teardown finished.
            await Task.Delay(attempt == 1 ? ReconnectFirstDelay : ReconnectRetryDelay)
                .ConfigureAwait(false);

            if (IsReconnectStale(machine)) return false;

            lock (_linkGate)
            {
                // The operator may have connected or disconnected while the delay ran; the
                // machine this task was created for is no longer ours in that case.
                if (IsReconnectStale(machine)) return false;

                if (machine.Connected) return false;

                try
                {
                    machine.Connect();
                }
                catch (Exception ex)
                {
                    Message?.Invoke($"Reconexão {attempt}/{ReconnectAttempts} falhou: {ex.Message}");
                }

                if (!machine.Connected) continue;

                // A connection opened after the operator gave up on it would hold the port
                // with no owner and no UI able to close it.
                if (IsReconnectStale(machine))
                {
                    try { machine.Disconnect(); } catch (Exception) { /* closing */ }
                    return false;
                }

                ResetToolPause();
                ClearZero();
                Changed?.Invoke();
                Message?.Invoke("Porta reaberta. A GRBL reiniciou: faça homing e zere antes de executar.");
                LinkRecovered?.Invoke();
                return false;
            }
        }

        if (IsReconnectStale(machine)) return false;

        Message?.Invoke("A porta não voltou. Reconecte o cabo e clique em Conectar.");
        return true;
    }

    private bool IsReconnectStale(Machine machine) =>
        _userDisconnect || !ReferenceEquals(machine, Volatile.Read(ref _machine));

    /// <summary>What the preflight needs to know about the machine right now.</summary>
    public MachineFacts Facts(bool heightMapApplied, bool heightMapComplete)
    {
        var machine = _machine;
        bool connected = machine?.Connected == true;

        return new MachineFacts(
            Connected: connected,
            Idle: connected && MachineWait.IsIdle(machine!),
            Homed: connected && machine!.IsHomed,
            ZeroX: _zeroX,
            ZeroY: _zeroY,
            ZeroZ: _zeroZ,
            HeightMapApplied: heightMapApplied,
            HeightMapComplete: heightMapComplete,
            StoppedWhileCutting: connected && machine!.StoppedWhileCutting,
            MapRequired: MapRequired);
    }

    public void Send(string line) => _machine?.SendLine(line);

    /// <summary>False only in the "sender" path, where running without a height map is a confirmation
    /// instead of a block (ADR 0004).</summary>
    public bool MapRequired { get; set; } = true;

    /// <summary>
    /// A command typed by the operator. Refused while a job is streaming. A command that can move the
    /// work zero drops the zeros the app knows about.
    /// </summary>
    /// <returns>Why it was not sent, or null.</returns>
    public string? SendManual(string text)
    {
        var machine = _machine;
        string line = text.Trim();

        if (line.Length == 0) return "Digite um comando.";
        if (line.Contains('\n') || line.Contains('\r')) return "Envie um comando por vez.";
        if (machine?.Connected != true) return "Conecte a máquina antes de enviar.";
        if (IsStreaming) return "Há um job em curso: pare ou espere terminar.";

        machine.SendLine(line);

        if (ManualCommand.ChangesZero(line)) ClearZero();
        return null;
    }

    /// <summary>
    /// Jog manual. Recusado durante o stream (inclusive em feed hold): o núcleo enfileira o
    /// <c>$J=</c> e só o envia quando o modo volta a Manual — no próximo M0/M6/erro um jog velho
    /// dispararia sozinho, com a fresa no meio do corte.
    /// </summary>
    public bool Jog(char axis, double distance, double feed)
    {
        var machine = _machine;
        if (machine is null || IsStreaming) return false;
        if (!double.IsFinite(distance) || !double.IsFinite(feed) || feed <= 0) return false;

        machine.Jog(axis, distance, feed);
        return true;
    }

    /// <summary>Homes with the core's cycle, which is the only path that marks the machine homed.</summary>
    public async Task<HomingOutcome> HomeAsync(CancellationToken ct = default)
    {
        if (_machine is null || !_machine.Connected)
        {
            return HomingOutcome.Interrupted("Máquina desconectada.");
        }

        var machine = _machine;

        // Right after a connect GRBL's banner is still on its way; when it lands it abandons every
        // line already sent, the $H included. The first status report comes after the banner.
        var sinceConnect = Stopwatch.StartNew();
        while (machine.Connected && machine.StatusReportCount == 0 && sinceConnect.ElapsedMilliseconds < 3000)
        {
            await Task.Delay(20, ct).ConfigureAwait(false);
        }

        var outcome = await MachineWait.HomeAsync(machine, Constants.HomingTimeoutMs, ct);
        if (!outcome.Success) return outcome;

        // The $H ok arrives before the next status report: until it does, Status still reads the
        // Alarm of the power-up, and every routine that checks for an alarm would refuse to start.
        var elapsed = Stopwatch.StartNew();
        while (machine.Connected && MachineWait.IsAlarm(machine) && elapsed.ElapsedMilliseconds < 3000)
        {
            await Task.Delay(20, ct).ConfigureAwait(false);
        }

        await ReconcileSavedZeroAsync(ct).ConfigureAwait(false);
        return outcome;
    }

    /// <summary>
    /// Writes the work offset for the chosen axes at the current position (G10 L20) and waits for
    /// GRBL's answer. Returns null when it was written, otherwise the reason.
    /// </summary>
    public async Task<ZeroOutcome> ZeroAsync(bool x, bool y, bool z)
    {
        if (_machine is null || !_machine.Connected) return new(false, "Máquina desconectada.");
        if (!_machine.IsHomed)
        {
            return new(false, "Faça homing antes de zerar: o zero de trabalho é gravado em relação ao zero de máquina.");
        }

        if (!MachineWait.IsIdle(_machine)) return new(false, "A máquina precisa estar parada para zerar.");

        var select = await _machine.SendAsync("G54", Constants.CommandAnswerTimeoutMs).ConfigureAwait(false);
        if (!select.Ran) return new(false, "A GRBL recusou selecionar G54.");

        var axes = new List<string>();
        if (x) axes.Add("X0");
        if (y) axes.Add("Y0");
        if (z) axes.Add("Z0");
        if (axes.Count == 0) return new(false, null);

        string? error = await MachineWait.ZeroWorkOffsetAsync(_machine, string.Join(" ", axes));
        if (error is not null) return new(true, error);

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

        var machine = _machine;
        if (machine is null || !machine.Connected) return new(false, "Máquina desconectada.");
        if (!machine.IsHomed) return new(false, "Faça homing antes de restaurar o zero.");
        if (!MachineWait.IsIdle(machine)) return new(false, "A máquina precisa estar parada para restaurar o zero.");

        var limits = Limits;
        if (!zero.IsSane(limits.WidthMm, limits.HeightMm, limits.ZMm))
        {
            return new(false, "O zero salvo está fora do curso da máquina.");
        }

        var select = await machine.SendAsync("G54", Constants.CommandAnswerTimeoutMs, ct).ConfigureAwait(false);
        if (!select.Ran) return new(false, "A GRBL recusou selecionar G54.");

        var axes = new List<string>();
        if (zero.XSet) axes.Add("X" + F(zero.X));
        if (zero.YSet) axes.Add("Y" + F(zero.Y));
        if (zero.ZSet) axes.Add("Z" + F(zero.Z));
        if (axes.Count == 0) return new(false, "Nenhum eixo no zero salvo.");

        var reply = await machine.SendAsync(
            GrblProtocol.CmdSetWorkOffset + " " + string.Join(" ", axes),
            Constants.CommandAnswerTimeoutMs, ct).ConfigureAwait(false);

        if (!reply.Ran) return new(true, "A GRBL recusou o zero salvo.");

        if (!await machine.RefreshWorkOffsetsAsync(Constants.WorkOffsetQueryTimeoutMs, ct).ConfigureAwait(false))
        {
            return new(true, "A GRBL não confirmou o zero restaurado.");
        }

        if (!zero.Matches(machine.G54Offset)) return new(true, "A GRBL não assumiu o zero salvo.");

        _zeroX |= zero.XSet;
        _zeroY |= zero.YSet;
        _zeroZ |= zero.ZSet;
        Changed?.Invoke();
        return new(true, null);
    }

    /// <summary>
    /// A routine (touch plate) wrote the Z work offset itself: read it back from GRBL, persist it and
    /// count Z as zeroed.
    /// </summary>
    public async Task<string?> AcceptRoutineZeroZAsync(CancellationToken ct = default)
    {
        var machine = _machine;
        if (machine is null || !machine.Connected) return "Máquina desconectada.";

        if (!await machine.RefreshWorkOffsetsAsync(Constants.WorkOffsetQueryTimeoutMs, ct).ConfigureAwait(false))
        {
            return "A GRBL não confirmou o novo zero de Z.";
        }

        SaveZeroFromMachine(false, false, true);
        _zeroZ = true;
        Changed?.Invoke();
        return null;
    }

    /// <summary>
    /// Writes the G54 X/Y offset directly in machine coordinates (G10 L2 P1), as the board placement
    /// computes it, and counts X/Y as zeroed. Z is not touched.
    /// </summary>
    public async Task<string?> SetWorkXYMachineAsync(double x, double y, CancellationToken ct = default)
    {
        var machine = _machine;
        if (machine is null || !machine.Connected) return "Máquina desconectada.";
        if (!machine.IsHomed) return "Faça homing antes de definir o zero.";
        if (!MachineWait.IsIdle(machine)) return "A máquina precisa estar parada para definir o zero.";
        if (!Envelope.ContainsXY(x, y)) return "O canto da placa está fora do curso da máquina.";

        var reply = await machine.SendAsync($"G10 L2 P1 X{F(x)} Y{F(y)}", Constants.CommandAnswerTimeoutMs, ct)
            .ConfigureAwait(false);
        if (!reply.Ran) return "A GRBL recusou o novo zero X/Y.";

        if (!await machine.RefreshWorkOffsetsAsync(Constants.WorkOffsetQueryTimeoutMs, ct).ConfigureAwait(false))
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
        var machine = _machine;
        if (machine is null || !machine.Connected) return "Máquina desconectada.";

        long before = machine.StatusReportCount;

        var reply = await machine.SendAsync("G54", Constants.CommandAnswerTimeoutMs, ct).ConfigureAwait(false);
        if (!reply.Ran) return "A GRBL recusou selecionar G54.";

        var elapsed = Stopwatch.StartNew();

        while (machine.Connected && machine.StatusReportCount <= before && elapsed.ElapsedMilliseconds < 2000)
        {
            ct.ThrowIfCancellationRequested();
            await Task.Delay(20, ct).ConfigureAwait(false);
        }

        return machine.StatusReportCount > before
            ? null
            : "A GRBL não confirmou a seleção de G54.";
    }

    /// <summary>Moves to X/Y at the safe height, probes down and returns the work Z at contact.</summary>
    public async Task<(bool Touched, double Z)> ProbeAtAsync(double x, double y, double safeZ,
                                                             double maxDepth, double feed,
                                                             CancellationToken ct = default)
    {
        var machine = _machine;
        if (machine is null || !machine.Connected) return (false, 0);
        if (!machine.IsHomed) return (false, 0);
        if (!ProbeWithinLimits(x, y, safeZ, maxDepth, feed)) return (false, 0);
        if (MachineWait.GetActivity(machine) == MachineActivity.Alarm) return (false, 0);

        if (!machine.ProbeStart()) return (false, 0);

        var completion = new TaskCompletionSource<(bool Touched, double Z)>(
            TaskCreationOptions.RunContinuationsAsynchronously);

        void OnProbe(Vector3 position, bool success) => completion.TrySetResult((success, position.Z));

        machine.ProbeFinished += OnProbe;

        try
        {
            machine.SendLine("G54");
            machine.SendLine($"G0 Z{F(safeZ)}");
            if (!await MachineWait.WaitForArrivalAsync(
                    machine, new MoveTarget(Z: safeZ), 30000, ct).ConfigureAwait(false))
            {
                return (false, 0);
            }

            machine.SendLine($"G0 X{F(x)} Y{F(y)}");
            if (!await MachineWait.WaitForArrivalAsync(
                    machine, new MoveTarget(x, y), 60000, ct).ConfigureAwait(false))
            {
                return (false, 0);
            }

            machine.SendLine("G21 G91 " + GrblProtocol.CmdProbeToward + $" Z-{F(maxDepth)} F{F(feed)}");

            bool finished = await Task.WhenAny(completion.Task, Task.Delay(ProbeTimeout(maxDepth, feed), ct))
                .ConfigureAwait(false) == completion.Task;

            if (!finished)
            {
                throw new TimeoutException("O probe não respondeu a tempo. Verifique a máquina.");
            }

            var (touched, z) = await completion.Task.ConfigureAwait(false);
            return touched ? (true, z) : (false, 0);
        }
        catch (OperationCanceledException)
        {
            return (false, 0);
        }
        finally
        {
            machine.ProbeFinished -= OnProbe;

            double retractZ = Math.Max(safeZ, 1);

            if (machine.Connected)
            {
                machine.SendLine("G90");
                machine.SendLine($"G0 Z{F(retractZ)}");

                // V10 (auditoria 06): a retração foi COMANDADA; a confirmação de chegada não
                // pode pendurar 60 s após a emergência — o soft reset descartou o alvo e o
                // relatório de posição nunca vai casar. O ct do loop destrava na hora, e a
                // exceção cancelada não pode mascarar a original do try.
                try
                {
                    await MachineWait.WaitForArrivalAsync(
                        machine, new MoveTarget(Z: retractZ), 60000, ct).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    // Emergência: a linha de retração já tinha sido enviada.
                }
            }

            if (machine.Mode == Machine.OperatingMode.Probe) machine.ProbeStop();
            machine.EnsureManualMode();
        }
    }

    /// <summary>
    /// A single Z probe where the tool already is. On contact the work offset for Z is written with
    /// G10 L20 (the same offset a job runs in), not G92, so the job cuts at the depth the probe measured.
    /// </summary>
    /// <param name="probeThickness">
    /// Height of the touch plate in mm: the contact happens on its top face, so zeroing there would
    /// make every cut shallow by the plate's thickness.
    /// </param>
    /// <returns>Null on success, otherwise why it failed.</returns>
    public async Task<string?> ProbeZAsync(double maxDepth, double feed, double probeThickness = 0)
    {
        var machine = _machine;
        if (machine is null || !machine.Connected) return "Máquina desconectada.";
        if (!Limits.IsUsable) return "Perfil da máquina inválido (aba Configurações).";
        if (!machine.IsHomed) return "Faça homing antes de sondar e zerar o Z.";
        if (!MachineWait.IsIdle(machine)) return "A máquina precisa estar parada para sondar.";
        if (!Limits.AcceptsProbeDepth(maxDepth))
        {
            return $"A busca do probe deve ser maior que {MachineLimits.MinimumProbeDepthMm:0.###} mm e no máximo {Limits.ProbeMaxDepthMm:0.###} mm.";
        }

        if (!double.IsFinite(feed) || feed <= 0) return "Avanço do probe inválido.";
        if (!double.IsFinite(probeThickness) || probeThickness < 0) return "Espessura da placa de toque inválida.";

        var stop = new CancellationTokenSource();
        void OnStop() => stop.Cancel();
        StopRequested += OnStop;

        var completion = new TaskCompletionSource<(bool Touched, double Z)>(
            TaskCreationOptions.RunContinuationsAsynchronously);

        void OnProbe(Vector3 position, bool success) => completion.TrySetResult((success, position.Z));

        machine.ProbeFinished += OnProbe;
        double safeZ = Math.Max(2, probeThickness + 1);

        try
        {
            if (!machine.ProbeStart()) return "O ciclo de probe não abriu.";

            machine.SendLine("G54");
            machine.SendLine("G21 G91 " + GrblProtocol.CmdProbeToward + $" Z-{F(maxDepth)} F{F(feed)}");

            bool finished = await Task.WhenAny(completion.Task, Task.Delay(ProbeTimeout(maxDepth, feed), stop.Token))
                .ConfigureAwait(false) == completion.Task;

            if (!finished)
            {
                return stop.IsCancellationRequested
                    ? "Probe interrompido."
                    : "O probe não respondeu a tempo. Verifique a máquina.";
            }

            var (touched, _) = await completion.Task.ConfigureAwait(false);

            machine.SendLine("G90");

            if (stop.IsCancellationRequested) return "Probe interrompido.";
            if (!touched) return "O probe não tocou a placa.";

            string? error = await MachineWait.ZeroWorkOffsetAsync(
                machine, "Z" + F(Math.Max(0, probeThickness))).ConfigureAwait(false);

            if (error is not null) return error;

            SaveZeroFromMachine(false, false, true);

            _zeroZ = true;
            Changed?.Invoke();
            return null;
        }
        finally
        {
            StopRequested -= OnStop;
            machine.ProbeFinished -= OnProbe;

            if (machine.Connected)
            {
                machine.SendLine("G90");
                machine.SendLine($"G0 Z{F(safeZ)}");

                // V10: idem ao ProbeAtAsync — o token do StopRequested destrava na emergência
                // em vez de pendurar 60 s num alvo que o soft reset descartou.
                try
                {
                    await MachineWait.WaitForArrivalAsync(
                        machine, new MoveTarget(Z: safeZ), 60000, stop.Token).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    // Emergência: a linha de retração já tinha sido enviada.
                }
            }

            if (machine.Mode == Machine.OperatingMode.Probe) machine.ProbeStop();
            machine.EnsureManualMode();

            stop.Dispose();
        }
    }

    public async Task<string?> ReturnToWorkXYAsync(double x, double y, double safeZ, CancellationToken ct = default)
    {
        var machine = _machine;
        if (machine is null || !machine.Connected) return "Máquina desconectada.";
        if (!double.IsFinite(x) || !double.IsFinite(y) || !double.IsFinite(safeZ))
        {
            return "Posição de retorno inválida.";
        }

        if (!Limits.IsUsable || !Limits.ContainsXY(x, y)) return "O XY de retorno está fora da área da máquina.";
        if (safeZ <= 0 || safeZ > Limits.ZMm) return "Altura segura fora do curso Z.";
        if (MachineWait.IsDoor(machine)) return "Feche a porta antes de mover.";
        if (MachineWait.IsAlarm(machine)) return "A máquina está em alarme; destrave antes de mover.";
        if (!machine.IsHomed) return "A máquina não está referenciada; faça homing antes de mover.";

        try
        {
            ct.ThrowIfCancellationRequested();

            if (!MachineWait.IsIdle(machine) && !await WaitIdleAsync(ct, 15000, machine).ConfigureAwait(false))
            {
                return "A máquina precisa estar parada para voltar ao início.";
            }

            machine.EnsureManualMode();

            var plan = ProbeRecovery.ReturnPlan(x, y, safeZ);

            var select = await machine.SendAsync(
                plan[0], Constants.CommandAnswerTimeoutMs, ct).ConfigureAwait(false);

            if (!select.Ran) return "A GRBL recusou o retorno ao XY de início.";

            machine.SendLine(plan[1]);

            if (!await MachineWait.WaitForArrivalAsync(
                    machine, new MoveTarget(Z: safeZ), 60000, ct).ConfigureAwait(false))
            {
                return "Não foi possível confirmar a retração em Z.";
            }

            machine.SendLine(plan[2]);

            if (!await MachineWait.WaitForArrivalAsync(
                    machine, new MoveTarget(x, y), 60000, ct).ConfigureAwait(false))
            {
                return "Não foi possível confirmar o retorno ao XY de início.";
            }

            return null;
        }
        catch (OperationCanceledException)
        {
            return "Retorno ao XY cancelado.";
        }
        catch (Exception ex)
        {
            return "Falha ao voltar ao XY: " + ex.Message;
        }
        finally
        {
            machine.EnsureManualMode();
        }
    }

    /// <summary>Queues the lines for streaming. The caller has already passed the preflight.</summary>
    public bool RunLines(IReadOnlyList<string> lines)
    {
        if (_machine is null || !_machine.Connected) return false;

        // T3: um segundo stream sobre o ativo corrompe FilePosition e as paradas de M6 —
        // o FileStart anterior é o dono da lista até o job acabar.
        if (_machine.Mode == Machine.OperatingMode.SendFile) return false;

        // Sem reset, a segunda execução do mesmo arquivo cai no índice do M6 já confirmado e a pausa
        // é engolida: o job fica em Manual sem banner e sem botão de retomada.
        ResetToolPause();

        // O override do job anterior não pode valer para este: a preflight validou os avanços a 100%.
        ResetFeedOverride();

        // V4: o evento sintético do SetFile não pode ser classificado como pausa.
        _loadingFile = true;
        try
        {
            if (!_machine.SetFile(lines.ToList())) return false;
        }
        finally
        {
            _loadingFile = false;
        }

        ResumeLocked = false;
        bool started = _machine.FileStart();
        _jobActive = started;
        return started;
    }

    /// <summary>
    /// Retoma de uma linha: o prólogo sobe em Z, move para o XY da linha anterior e restaura os
    /// modais; só então o stream começa na linha pedida. Sem isso o primeiro G1 cortaria a partir
    /// de onde a máquina estivesse parada.
    /// </summary>
    public async Task<string?> RunFromAsync(IReadOnlyList<string> lines, RunFromPlan plan)
    {
        if (!plan.CanRun) return plan.Problem;

        var machine = _machine;
        if (machine is null || !machine.Connected) return "Máquina desconectada.";
        if (!MachineWait.IsIdle(machine)) return "A máquina precisa estar parada para retomar de uma linha.";

        try
        {
            foreach (string line in plan.Prologue)
            {
                var reply = await machine.SendAsync(line, 5000).ConfigureAwait(false);

                if (!reply.Ran)
                {
                    return $"A GRBL recusou {line}: {reply.Rejection?.ToString() ?? reply.Answer.ToString()}.";
                }
            }

            ResetToolPause();
            ResetFeedOverride();

            // V4: sem o flag, o FilePositionChanged sintético do SetFile classificava a linha
            // ANTERIOR à retomada (um M6/M0, no caso canônico) como pausa real — banner
            // fantasma no instante da retomada.
            _loadingFile = true;
            try
            {
                if (!machine.SetFile(lines.ToList(), plan.StartLine))
                {
                    return "Não foi possível carregar o arquivo a partir dessa linha.";
                }
            }
            finally
            {
                _loadingFile = false;
            }

            ResumeLocked = false;
            if (!machine.FileStart())
            {
                return "Não foi possível iniciar a partir dessa linha.";
            }

            _jobActive = true;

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

    public int FeedOverride => _machine?.FeedOverride ?? 100;
    public int RapidOverride => _machine?.RapidOverride ?? 100;
    public int SpindleOverride => _machine?.SpindleOverride ?? 100;

    /// <summary>
    /// O override pedido e ainda não refletido no status: o FeedOverride da máquina só muda no
    /// próximo relatório, então cliques rápidos liam todos 100% e furavam o teto.
    /// </summary>
    private int _requestedFeedOverride = 100;

    /// <summary>Sobe 10%, até <see cref="MaxFeedOverridePercent"/>.</summary>
    public bool FeedOverrideUp()
    {
        var machine = _machine;
        if (machine is null) return false;

        int next = Math.Max(machine.FeedOverride, _requestedFeedOverride) + 10;
        if (next > MaxFeedOverridePercent) return false;

        _requestedFeedOverride = next;
        machine.FeedOverrideIncrease();
        return true;
    }
    public void FeedOverrideDown()
    {
        var machine = _machine;
        if (machine is null) return;

        _requestedFeedOverride = Math.Max(10, Math.Min(machine.FeedOverride, _requestedFeedOverride) - 10);
        machine.FeedOverrideDecrease();
    }

    public void FeedOverrideReset100() => ResetFeedOverride();

    private void ResetFeedOverride()
    {
        _requestedFeedOverride = 100;
        _machine?.FeedOverrideReset();
    }

    public void Pause() => _machine?.FeedHold();

    /// <summary>Cycle start. Recusado depois de uma recusa da GRBL no meio do job (<see cref="ResumeLocked"/>).</summary>
    public bool Resume()
    {
        var machine = _machine;
        if (machine is null || ResumeLocked) return false;

        machine.CycleStart();
        return true;
    }

    /// <summary>
    /// Mensagens do núcleo que NÃO são recusa nem alarme da GRBL: ruído na linha serial (status,
    /// probe ou [G54:]/[TLO:] mal formados), log, porta, comando manual com caractere de controle,
    /// linha fora do arquivo. Lista completa para o núcleo vendorizado (commit 609e8ee, nunca
    /// editado aqui): todo o resto que passa por NonFatalException vem de ReportError — error:N,
    /// ALARM:N ou falha do laço de trabalho — e merece o hold.
    /// </summary>
    private static readonly string[] BenignCoreMessages =
    {
        "Received Bad",
        "Error while Parsing Status Message",
        "could not open logfile",
        "Refused a command containing control characters",
        "Cannot access ",
        "Cannot open ",
        "Serial connection failed",
        "Invalid address or port",
        "Connection failure",
        coppercli.Core.Util.Constants.ErrorLineOutsideFile,
    };

    public static bool IsRejection(string message) =>
        !BenignCoreMessages.Any(benign => message.StartsWith(benign, StringComparison.Ordinal));

    /// <summary>
    /// Verdadeiro do início do stream até a GRBL esvaziar o buffer. No M0/M6 e na última linha o
    /// núcleo já volta a Manual com até ~128 bytes de linhas ainda na GRBL; uma recusa de uma
    /// delas (o G0 Z de subida final, por exemplo) também precisa do hold.
    /// </summary>
    private volatile bool _jobActive;

    /// <summary>
    /// Depois de uma recusa no meio do job a máquina fica em hold até o Stop: retomar (~) faria a
    /// GRBL executar as linhas que vinham depois da recusada.
    /// </summary>
    public bool ResumeLocked { get; private set; }

    /// <summary>
    /// O núcleo ergue o erro ANTES de trocar o modo para Manual (mesma thread), então aqui o modo
    /// ainda diz se a recusa caiu no meio do stream.
    /// </summary>
    private void OnNonFatal(Machine machine, string message)
    {
        bool streaming = machine.Mode == Machine.OperatingMode.SendFile || _jobActive;
        if (!streaming || !IsRejection(message)) return;

        ResumeLocked = true;
        machine.FeedHold();
        machine.NoteStoppedWhileCutting();
        StreamRejected?.Invoke(message);
    }

    /// <summary>
    /// Soft reset. The work zero is no longer trusted after it, so every axis must be zeroed again.
    /// The probe loop listens to <see cref="StopRequested"/> and ends its own work: a token alone
    /// could not stop the G38.x already in flight.
    /// </summary>
    public void Stop()
    {
        StopRequested?.Invoke();

        var machine = _machine;

        // T6: leia o modo ANTES do soft reset, que devolve a máquina ao Manual e limpa o arquivo.
        // Uma parada com o stream em curso pode ter seguido um travamento que o GRBL não detecta
        // (passos perdidos); o preflight então exige homing antes de outro job. Nas pausas de M6
        // o modo já é Manual, então parar durante a troca de ferramenta não arma o gate.
        if (machine is not null && machine.Mode == Machine.OperatingMode.SendFile)
        {
            machine.NoteStoppedWhileCutting();
        }

        if (machine is not null && machine.Connected)
        {
            // Feed hold agora; o soft reset vem quando o eixo parou (ou em 0,5 s). O reset do núcleo
            // limpa a fila de prioridade, então mandar os dois juntos podia engolir o hold — e com o
            // hold completo a GRBL conserva a posição através do reset. O spindle é manual: o banner
            // de parada lembra o operador de desligá-lo.
            machine.FeedHold();
            _ = Task.Run(() =>
            {
                try { GrblProbePort.SafeStop(machine); }
                catch (Exception ex) { Message?.Invoke("Falha ao parar: " + ex.Message); }
            });
        }

        ResetToolPause();
        ClearZero();
        _jobActive = false;
        ResumeLocked = false;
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
        if (_machine is null) return;

        var g54 = _machine.G54Offset;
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
        var machine = _machine;

        if (zero is null || !zero.HasAnyAxis) return;
        if (machine is null || !machine.IsHomed || !machine.Connected) return;

        var select = await machine.SendAsync("G54", Constants.CommandAnswerTimeoutMs, ct).ConfigureAwait(false);
        if (!select.Ran) return;

        if (!await machine.RefreshWorkOffsetsAsync(Constants.WorkOffsetQueryTimeoutMs, ct).ConfigureAwait(false))
        {
            return;
        }

        if (!zero.Matches(machine.G54Offset)) return;

        _zeroX |= zero.XSet;
        _zeroY |= zero.YSet;
        _zeroZ |= zero.ZSet;
        Changed?.Invoke();
    }

    private bool ProbeWithinLimits(double x, double y, double safeZ, double maxDepth, double feed)
    {
        var limits = Limits;
        if (!limits.IsUsable) return false;
        if (!double.IsFinite(x) || !double.IsFinite(y) || !double.IsFinite(safeZ)) return false;
        if (!limits.ContainsXY(x, y)) return false;
        if (safeZ <= 0 || safeZ > limits.ZMm) return false;
        if (!limits.AcceptsProbeDepth(maxDepth)) return false;
        if (!double.IsFinite(feed) || feed <= 0) return false;
        return true;
    }

    private static TimeSpan ProbeTimeout(double maxDepth, double feed) =>
        TimeSpan.FromSeconds(Math.Clamp(maxDepth / Math.Max(feed, 1) * 60 * 1.5 + 5, 20, 180));

    private async Task<bool> WaitIdleAsync(CancellationToken ct, int timeoutMs = 10000, IMachine? machine = null)
    {
        var elapsed = Stopwatch.StartNew();
        var target = machine ?? _machine;

        while (elapsed.ElapsedMilliseconds < timeoutMs)
        {
            ct.ThrowIfCancellationRequested();

            if (target is null || !target.Connected) return false;
            if (machine is not null && !ReferenceEquals(machine, Volatile.Read(ref _machine))) return false;
            if (MachineWait.IsIdle(target)) return true;

            await Task.Delay(40, ct);
        }

        return false;
    }

    private static string F(double value) => value.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture);
}
