using System.Diagnostics;
using System.Globalization;
using coppercli.Core.Communication;
using coppercli.Core.Controllers;
using coppercli.Core.GCode;
using coppercli.Core.Settings;
using coppercli.Core.Util;
using Pulsar.App.ViewModels;
using Pulsar.Core.Jobs;
using Pulsar.Core.Safety;

namespace Pulsar.App.Services;

/// <summary>
/// Thin wrapper over the embedded machine core: connection, homing, zero, probing and file
/// streaming. The UI never sends an unchecked motion. Every motion that starts here is checked
/// against <see cref="Limits"/> first.
/// </summary>
public sealed class MachineService : IDisposable
{
    private Machine? _machine;
    private bool _simulation;
    private bool _simHomed;
    private double _simX, _simY, _simZ;
    private int _simFilePosition, _simFileCount;
    private CancellationTokenSource? _simRun;
    private bool _zeroX, _zeroY, _zeroZ;

    public Machine? Machine => _machine;
    public bool IsConnected => _simulation || _machine?.Connected == true;
    public bool IsSimulation => _simulation;
    public bool IsHomed => _simulation ? _simHomed : _machine?.IsHomed == true;
    public string Status => _simulation ? (_simRun is null ? "Idle (simulador)" : "Run (simulador)") : _machine?.Status ?? "Desconectado";
    public double SimX => _simX;
    public double SimY => _simY;
    public double SimZ => _simZ;
    public int SimFilePosition => _simFilePosition;
    public int SimFileCount => _simFileCount;
    public Vector3 WorkPosition => _simulation
        ? new Vector3(_simX, _simY, _simZ)
        : _machine?.WorkPosition ?? new Vector3(double.NaN, double.NaN, double.NaN);

    /// <summary>The work area from the machine profile; refreshed when the settings are saved.</summary>
    public MachineLimits Limits { get; set; } = SettingsViewModel.LoadOrDefault().ToLimits();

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

    private IReadOnlyList<ToolStop> _toolStops = Array.Empty<ToolStop>();
    private int _lastPausedLine = -1;
    private ToolStop? _pendingToolPause;
    private string? _pendingProgramReason;
    private int _pendingLine;
    private bool _pendingAutoResume;
    private bool _userDisconnect;
    private int _reconnectAttempt;

    public bool SpindleIsOn { get; private set; }

    /// <summary>O spindle está girando? O arquivo pode ter ligado com o próprio M3.</summary>
    public bool SpindleRunning => _machine is { Connected: true } m && m.SpindleSpeedRealtime > 0;

    public void ConnectSimulator()
    {
        Disconnect();
        _simulation = true;
        _simHomed = false;
        _simX = _simY = _simZ = 0;
        _simFilePosition = _simFileCount = 0;
        Message?.Invoke("Simulador CNC conectado. Nenhum movimento real será enviado.");
        Changed?.Invoke();
    }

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
    /// Liga/desliga o spindle. A GRBL não tem controle próprio: M3 S&lt;rpm&gt; e M5 são as únicas
    /// formas, e o retorno é conferido — um erro aqui significa que o eixo pode não estar girando.
    /// </summary>
    public async Task<string?> SpindleAsync(bool on, int rpm, CancellationToken ct = default)
    {
        var machine = _machine;
        if (machine is null || !machine.Connected) return "Máquina desconectada.";
        if (on && rpm <= 0) return "Informe o RPM antes de ligar o spindle.";

        string command = on ? "M3 S" + rpm.ToString(CultureInfo.InvariantCulture) : "M5";

        try
        {
            var reply = await machine.SendAsync(command, 5000, ct).ConfigureAwait(false);

            if (!reply.Ran)
            {
                return reply.Answer switch
                {
                    coppercli.Core.Communication.GrblAnswer.Refused =>
                        $"A GRBL recusou {command}: {reply.Rejection?.ToString() ?? "sem detalhe"}.",
                    coppercli.Core.Communication.GrblAnswer.NotSent =>
                        $"O comando {command} não foi enviado (a máquina não está em modo manual).",
                    coppercli.Core.Communication.GrblAnswer.NoAnswer =>
                        $"A GRBL não respondeu a {command}.",
                    _ => $"O comando {command} foi abandonado ({reply.Answer}).",
                };
            }

            SpindleIsOn = on;
            Changed?.Invoke();
            return null;
        }
        catch (Exception ex)
        {
            return "Falha ao comandar o spindle: " + ex.Message;
        }
    }

    /// <summary>Retoma o arquivo do ponto onde parou (o M6 deixou Mode em Manual).</summary>
    public bool ResumeFile()
    {
        var machine = _machine;
        if (machine is null || !machine.Connected) return false;

        // M6 na última linha: FileStart só trocaria o modo e não haveria linha para enviar — o stream
        // ficaria em SendFile para sempre e todo comando manual passaria a ser recusado.
        if (machine.FilePosition >= machine.File.Count) return false;

        return machine.FileStart();
    }

    private void OnFilePositionChanged()
    {
        Changed?.Invoke();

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

    public bool Connect(string port, int baud)
    {
        _userDisconnect = false;
        _reconnectAttempt = 0;

        // A second Connect would abandon the live instance and keep the port locked.
        if (_machine is not null)
        {
            Disconnect();
        }

        var settings = new MachineSettings
        {
            ConnectionType = ConnectionType.Serial,
            SerialPortName = port,
            SerialPortBaud = baud,
            SerialPortDTR = false,
        };

        var machine = new Machine(settings);
        machine.StatusChanged += OnStatusChanged;
        machine.PositionUpdateReceived += () => Changed?.Invoke();
        machine.ConnectionStateChanged += OnLinkChanged;
        machine.NonFatalException += m => Message?.Invoke("Grbl: " + m);
        machine.Info += m => Message?.Invoke(m);
        machine.OverrideChanged += () => Changed?.Invoke();
        machine.FilePositionChanged += OnFilePositionChanged;
        machine.PinStateChanged += () => Changed?.Invoke();

        machine.Connect();

        if (!machine.Connected)
        {
            Message?.Invoke($"A porta {port} não abriu. Verifique o cabo e se outro programa a está usando.");
            return false;
        }

        _machine = machine;
        ClearZero();
        Changed?.Invoke();
        return true;
    }

    public void Disconnect()
    {
        _userDisconnect = true;

        _simRun?.Cancel();
        _simRun = null;
        _simulation = false;
        try { _machine?.Disconnect(); } catch (Exception) { /* closing */ }
        _machine = null;
        SpindleIsOn = false;
        ResetToolPause();
        ClearZero();
        Changed?.Invoke();
    }

    private void OnStatusChanged()
    {
        Changed?.Invoke();
        TryRaisePause();
    }

    private void OnLinkChanged()
    {
        Changed?.Invoke();

        var machine = _machine;
        if (machine is null || machine.Connected || _userDisconnect) return;

        _ = Task.Run(() => TryReconnectAsync(machine));
    }

    /// <summary>
    /// Queda de USB: reabre a porta algumas vezes. Não retoma o job — no CH340 a abertura do port
    /// reinicia a placa, então posição, zero e mapa deixam de valer e o operador precisa homing.
    /// </summary>
    private async Task TryReconnectAsync(Machine machine)
    {
        for (int attempt = 1; attempt <= 5 && !_userDisconnect; attempt++)
        {
            _reconnectAttempt = attempt;

            if (!ReferenceEquals(machine, _machine)) return;
            if (machine.Connected) break;

            try
            {
                machine.Connect();
            }
            catch (Exception ex)
            {
                Message?.Invoke($"Reconexão {attempt}/5 falhou: {ex.Message}");
            }

            if (machine.Connected)
            {
                SpindleIsOn = false;
                ResetToolPause();
                ClearZero();
                Changed?.Invoke();
                Message?.Invoke("Porta reaberta. A GRBL reiniciou: faça homing e zere antes de executar.");
                LinkRecovered?.Invoke();
                return;
            }

            await Task.Delay(TimeSpan.FromSeconds(3)).ConfigureAwait(false);
        }

        if (!_userDisconnect)
        {
            Message?.Invoke("A porta não voltou. Reinste o cabo e clique em Conectar.");
        }
    }

    /// <summary>What the preflight needs to know about the machine right now.</summary>
    public MachineFacts Facts(bool heightMapApplied, bool heightMapComplete)
    {
        if (_simulation)
        {
            return new MachineFacts(true, _simRun is null, _simHomed, _zeroX, _zeroY, _zeroZ,
                heightMapApplied, heightMapComplete, false);
        }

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
            StoppedWhileCutting: connected && machine!.StoppedWhileCutting);
    }

    public void Send(string line)
    {
        if (_simulation) return;
        _machine?.SendLine(line);
    }

    public void Jog(char axis, double distance, double feed)
    {
        if (_simulation)
        {
            switch (char.ToUpperInvariant(axis))
            {
                case 'X': _simX += distance; break;
                case 'Y': _simY += distance; break;
                case 'Z': _simZ += distance; break;
            }
            Changed?.Invoke();
            return;
        }
        _machine?.Jog(axis, distance, feed);
    }

    /// <summary>Homes with the core's cycle, which is the only path that marks the machine homed.</summary>
    public async Task<HomingOutcome> HomeAsync(CancellationToken ct = default)
    {
        if (_simulation)
        {
            await Task.Delay(350, ct);
            _simX = _simY = _simZ = 0;
            _simHomed = true;
            Changed?.Invoke();
            return HomingOutcome.Homed;
        }

        if (_machine is null || !_machine.Connected)
        {
            return HomingOutcome.Interrupted("Máquina desconectada.");
        }

        return await MachineWait.HomeAsync(_machine, Constants.HomingTimeoutMs, ct);
    }

    /// <summary>
    /// Writes the work offset for the chosen axes at the current position (G10 L20) and waits for
    /// GRBL's answer. Returns null when it was written, otherwise the reason.
    /// </summary>
    public async Task<string?> ZeroAsync(bool x, bool y, bool z)
    {
        if (_simulation)
        {
            if (!_simHomed) return "Faça homing antes de zerar.";
            _zeroX |= x; _zeroY |= y; _zeroZ |= z;
            Changed?.Invoke();
            return null;
        }

        if (_machine is null || !_machine.Connected) return "Máquina desconectada.";
        if (!MachineWait.IsIdle(_machine)) return "A máquina precisa estar parada para zerar.";

        var axes = new List<string>();
        if (x) axes.Add("X0");
        if (y) axes.Add("Y0");
        if (z) axes.Add("Z0");
        if (axes.Count == 0) return null;

        string? error = await MachineWait.ZeroWorkOffsetAsync(_machine, string.Join(" ", axes));
        if (error is not null) return error;

        _zeroX |= x;
        _zeroY |= y;
        _zeroZ |= z;
        Changed?.Invoke();
        return null;
    }

    /// <summary>Moves to X/Y at the safe height, probes down and returns the work Z at contact.</summary>
    public async Task<(bool Touched, double Z)> ProbeAtAsync(double x, double y, double safeZ,
                                                             double maxDepth, double feed,
                                                             CancellationToken ct = default)
    {
        if (_simulation)
        {
            if (!_simHomed) return (false, 0);
            await Task.Delay(80, ct);
            double z = 0.18 * Math.Sin(x / 8) + 0.12 * Math.Cos(y / 11);
            _simX = x; _simY = y; _simZ = z;
            Changed?.Invoke();
            return (true, z);
        }

        if (_machine is null || !_machine.Connected) return (false, 0);
        if (!ProbeWithinLimits(x, y, safeZ, maxDepth)) return (false, 0);
        if (MachineWait.GetActivity(_machine) == MachineActivity.Alarm) return (false, 0);

        // The cycle has to open before any motion: opening it after the G0 would leave the first
        // move unprotected, and a double click could move the machine while another probe runs.
        if (!_machine.ProbeStart()) return (false, 0);

        var completion = new TaskCompletionSource<(bool Touched, double Z)>(
            TaskCreationOptions.RunContinuationsAsynchronously);

        // The event carries the contact position; reading the polled WorkPosition drifts by the
        // feed times the 100 ms status interval, which is a quarter of a 0.1 mm isolation cut.
        void OnProbe(Vector3 position, bool success) => completion.TrySetResult((success, position.Z));

        _machine.ProbeFinished += OnProbe;

        try
        {
            _machine.SendLine($"G0 Z{F(safeZ)}");
            if (!await WaitIdleAsync(ct).ConfigureAwait(false)) return (false, 0);

            _machine.SendLine($"G0 X{F(x)} Y{F(y)}");
            if (!await WaitIdleAsync(ct).ConfigureAwait(false)) return (false, 0);

            _machine.SendLine($"G21 G91 G38.2 Z-{F(maxDepth)} F{F(feed)}");

            bool finished = await Task.WhenAny(completion.Task, Task.Delay(TimeSpan.FromSeconds(20), ct))
                .ConfigureAwait(false) == completion.Task;

            if (!finished) return (false, 0);

            var (touched, z) = await completion.Task.ConfigureAwait(false);
            return touched ? (true, z) : (false, 0);
        }
        catch (OperationCanceledException)
        {
            return (false, 0);
        }
        finally
        {
            _machine.ProbeFinished -= OnProbe;

            // One exit for every path: a failed, timed out or cancelled probe used to leave the
            // tool buried at the maximum depth, with the next point starting inside the board.
            if (_machine.Connected)
            {
                _machine.SendLine("G90");
                _machine.SendLine($"G0 Z{F(Math.Max(safeZ, 1))}");
            }

            _machine.EnsureManualMode();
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
        if (_simulation)
        {
            if (!_simHomed) return "Faça homing antes de sondar.";
            await Task.Delay(250);
            _simZ = probeThickness;
            _zeroZ = true;
            Changed?.Invoke();
            return null;
        }

        if (_machine is null || !_machine.Connected) return "Máquina desconectada.";
        if (!MachineWait.IsIdle(_machine)) return "A máquina precisa estar parada para sondar.";
        if (maxDepth <= 0 || maxDepth > Limits.MaxDepthMm)
        {
            return $"Profundidade do probe acima do limite de {Limits.MaxDepthMm:0.###} mm.";
        }

        var completion = new TaskCompletionSource<(bool Touched, double Z)>(
            TaskCreationOptions.RunContinuationsAsynchronously);

        void OnProbe(Vector3 position, bool success) => completion.TrySetResult((success, position.Z));

        _machine.ProbeFinished += OnProbe;
        double safeZ = Math.Max(2, probeThickness + 1);

        try
        {
            if (!_machine.ProbeStart()) return "O ciclo de probe não abriu.";

            _machine.SendLine($"G21 G91 G38.2 Z-{F(maxDepth)} F{F(feed)}");

            bool finished = await Task.WhenAny(completion.Task, Task.Delay(TimeSpan.FromSeconds(25)))
                .ConfigureAwait(false) == completion.Task;

            var (touched, _) = finished ? await completion.Task.ConfigureAwait(false) : (false, 0);

            _machine.SendLine("G90");

            if (!touched) return "O probe não tocou a placa.";

            // Zero first, then lift: climbing before writing the offset would put Z0 above the contact.
            string? error = await MachineWait.ZeroWorkOffsetAsync(
                _machine, "Z" + F(Math.Max(0, probeThickness))).ConfigureAwait(false);

            if (error is not null) return error;

            _zeroZ = true;
            Changed?.Invoke();
            return null;
        }
        finally
        {
            _machine.ProbeFinished -= OnProbe;

            if (_machine.Connected)
            {
                _machine.SendLine("G90");
                _machine.SendLine($"G0 Z{F(safeZ)}");
            }

            _machine.EnsureManualMode();
        }
    }

    /// <summary>Queues the lines for streaming. The caller has already passed the preflight.</summary>
    public bool RunLines(IReadOnlyList<string> lines)
    {
        if (_simulation)
        {
            if (_simRun is not null || !_simHomed) return false;
            _simFileCount = lines.Count;
            _simFilePosition = 0;
            _simRun = new CancellationTokenSource();
            _ = SimulateRunAsync(lines, _simRun);
            Changed?.Invoke();
            return true;
        }

        if (_machine is null || !_machine.Connected) return false;

        // Sem reset, a segunda execução do mesmo arquivo cai no índice do M6 já confirmado e a pausa
        // é engolida: o job fica em Manual sem banner e sem botão de retomada.
        ResetToolPause();

        if (!_machine.SetFile(lines.ToList())) return false;
        return _machine.FileStart();
    }

    /// <summary>
    /// Retoma de uma linha: o prólogo sobe em Z, move para o XY da linha anterior e restaura os
    /// modais; só então o stream começa na linha pedida. Sem isso o primeiro G1 cortaria a partir
    /// de onde a máquina estivesse parada.
    /// </summary>
    public async Task<string?> RunFromAsync(IReadOnlyList<string> lines, RunFromPlan plan, int rpm, bool spindleAuto)
    {
        if (!plan.CanRun) return plan.Problem;

        if (_simulation)
        {
            if (_simRun is not null) return "Já existe um job em execução (simulador).";
            if (!_simHomed) return "Faça o homing do simulador antes de executar.";

            _simFileCount = lines.Count;
            _simFilePosition = plan.StartLine;
            _simRun = new CancellationTokenSource();
            _ = SimulateRunAsync(lines, _simRun, plan.StartLine);
            Changed?.Invoke();
            return null;
        }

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

            if (spindleAuto && rpm > 0)
            {
                var reply = await machine.SendAsync("M3 S" + rpm.ToString(CultureInfo.InvariantCulture), 5000)
                    .ConfigureAwait(false);

                if (!reply.Ran)
                {
                    return $"A GRBL recusou ligar o spindle: {reply.Rejection?.ToString() ?? reply.Answer.ToString()}.";
                }

                SpindleIsOn = true;
            }

            ResetToolPause();

            if (!machine.SetFile(lines.ToList(), plan.StartLine))
            {
                return "Não foi possível carregar o arquivo a partir dessa linha.";
            }

            if (!machine.FileStart())
            {
                return "Não foi possível iniciar a partir dessa linha.";
            }

            Changed?.Invoke();
            return null;
        }
        catch (Exception ex)
        {
            return "Falha ao retomar: " + ex.Message;
        }
    }

    private async Task SimulateRunAsync(IReadOnlyList<string> lines, CancellationTokenSource source, int startAt = 0)
    {
        try
        {
            for (_simFilePosition = startAt; _simFilePosition < lines.Count; _simFilePosition++)
            {
                source.Token.ThrowIfCancellationRequested();
                await Task.Delay(35, source.Token);
                Changed?.Invoke();
            }
        }
        catch (OperationCanceledException)
        {
        }
        finally
        {
            _simRun = null;
            Changed?.Invoke();
        }
    }

    public bool ZeroXSet => _zeroX;
    public bool ZeroYSet => _zeroY;
    public bool ZeroZSet => _zeroZ;

    public int FeedOverride => _machine?.FeedOverride ?? 100;
    public int RapidOverride => _machine?.RapidOverride ?? 100;
    public int SpindleOverride => _machine?.SpindleOverride ?? 100;

    public void FeedOverrideUp() => _machine?.FeedOverrideIncrease();
    public void FeedOverrideDown() => _machine?.FeedOverrideDecrease();
    public void FeedOverrideReset100() => _machine?.FeedOverrideReset();

    public void Pause() => _machine?.FeedHold();

    public void Resume() => _machine?.CycleStart();

    /// <summary>
    /// Soft reset. The work zero is no longer trusted after it, so every axis must be zeroed again.
    /// The probe loop listens to <see cref="StopRequested"/> and ends its own work: a token alone
    /// could not stop the G38.2 already in flight.
    /// </summary>
    public void Stop()
    {
        StopRequested?.Invoke();
        if (_simulation)
        {
            _simRun?.Cancel();
            _simRun = null;
            ClearZero();
            Changed?.Invoke();
            return;
        }
        _machine?.FeedHold();
        _machine?.SoftReset();
        SpindleIsOn = false;
        ResetToolPause();
        ClearZero();
        Changed?.Invoke();
    }

    /// <summary>M5 incondicional: o spindle pode ter sido ligado pelo M3 do próprio arquivo.</summary>
    public void ForceSpindleOff() => _machine?.SendLine("M5");

    public void Dispose() => Disconnect();

    private void ClearZero()
    {
        _zeroX = false;
        _zeroY = false;
        _zeroZ = false;
    }

    private bool ProbeWithinLimits(double x, double y, double safeZ, double maxDepth)
    {
        var limits = Limits;
        if (!limits.IsUsable) return false;
        if (!limits.ContainsXY(x, y)) return false;
        if (safeZ <= 0 || safeZ > limits.ZMm) return false;
        if (maxDepth <= 0 || maxDepth > limits.MaxDepthMm) return false;
        return true;
    }

    private async Task<bool> WaitIdleAsync(CancellationToken ct)
    {
        var elapsed = Stopwatch.StartNew();

        while (elapsed.ElapsedMilliseconds < 10000)
        {
            ct.ThrowIfCancellationRequested();

            if (_machine is null || !_machine.Connected) return false;
            if (MachineWait.IsIdle(_machine)) return true;

            await Task.Delay(40, ct);
        }

        return false;
    }

    private static string F(double value) => value.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture);
}
