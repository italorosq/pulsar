using System.Collections.ObjectModel;
using System.IO.Ports;
using System.Windows;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Pulsar.App.Services;
using Pulsar.Core.GCode;
using Pulsar.Core.Jobs;
using Pulsar.Core.Probing;
using Pulsar.Core.Safety;
using coppercli.Core.Controllers;
using coppercli.Core.GCode;
using coppercli.Core.Util;
using GrblVector3 = coppercli.Core.Util.Vector3;

namespace Pulsar.App.ViewModels;

public partial class MachineViewModel : ObservableObject
{
    private readonly MachineService _service = AppServices.Machine;
    private readonly Action<string> _status;
    private GCodeFile? _file;
    private IReadOnlyList<string>? _lines;
    private JobTimeline? _timeline;
    private JobPosition _jobPosition;
    private GrblVector3? _timelineTopSpeeds;
    private bool _heightMapApplied;
    private bool _jobCompleted;

    public ObservableCollection<string> Ports { get; } = new();

    [ObservableProperty] private string? selectedPort;
    [ObservableProperty] private int baud = 115200;
    [ObservableProperty] private bool connected;
    [ObservableProperty] private string status = "Desconectado";
    [ObservableProperty] private double jogStep = 1;
    [ObservableProperty] private double jogFeed = 1000;
    [ObservableProperty] private double probeDepth = SettingsViewModel.LoadOrDefault().ProbeMaxDepthMm;
    [ObservableProperty] private double probeFeed = 50;

    /// <summary>Espessura da placa de toque: o contato é na face de cima dela.</summary>
    [ObservableProperty] private double probeThickness = 0;
    [ObservableProperty] private string log = "";
    [ObservableProperty] private string jobInfo = "Nenhum G-code carregado.";
    [ObservableProperty] private string probeState = "Probe: sem leitura";
    [ObservableProperty] private string preflightMessage = "";

    /// <summary>Linhas recusadas pelo sanitizador (G91, G18, M98, ...): o job não pode rodar.</summary>
    [ObservableProperty] private string sanitizerMessage = "";
    [ObservableProperty] private double posX;
    [ObservableProperty] private double posY;
    [ObservableProperty] private double posZ;
    [ObservableProperty] private double machinePosX;
    [ObservableProperty] private double machinePosY;
    [ObservableProperty] private double machinePosZ;
    [ObservableProperty] private double feedRate;
    [ObservableProperty] private int lineCurrent;
    [ObservableProperty] private int lineTotal;
    [ObservableProperty] private bool isHomed;
    [ObservableProperty] private bool isZeroX;
    [ObservableProperty] private bool isZeroY;
    [ObservableProperty] private bool isZeroZ;
    [ObservableProperty] private bool hasHeightMap;
    [ObservableProperty] private int feedOverride = 100;
    [ObservableProperty] private int rapidOverride = 100;
    [ObservableProperty] private double jobProgress;
    [ObservableProperty] private int previewLine;
    [ObservableProperty] private bool previewActive;
    [ObservableProperty] private bool progressActive;
    [ObservableProperty] private bool useMachineCoordinates;
    [ObservableProperty] private string etaText = "—";

    public IReadOnlyList<int> BaudRates { get; } = new[] { 9600, 19200, 38400, 57600, 115200, 230400, 250000 };
    public IReadOnlyList<double> StepPresets { get; } = new[] { 0.05, 0.1, 0.5, 1.0, 5.0, 10.0 };

    public bool CanPreview => !Connected && _lines is { Count: > 0 };
    public int VisualLine => Connected ? (ProgressActive ? LineCurrent : -1) : (PreviewActive ? PreviewLine : -1);
    public int DisplayLine => Connected
        ? ProgressActive ? LineCurrent + 1 : 0
        : PreviewActive ? PreviewLine + 1 : 0;
    public string PositionModeLabel => UseMachineCoordinates ? "MPos" : "WPos";
    public double DroX => UseMachineCoordinates ? MachinePosX : PosX;
    public double DroY => UseMachineCoordinates ? MachinePosY : PosY;
    public double DroZ => UseMachineCoordinates ? MachinePosZ : PosZ;
    public bool PreflightBlocked => !string.IsNullOrEmpty(PreflightMessage);

    public bool HasSavedZero => _service.HasSavedZero;
    public string SavedZeroX => _service.SavedZero is { XSet: true } zx ? zx.X.ToString("0.000", System.Globalization.CultureInfo.InvariantCulture) : "—";
    public string SavedZeroY => _service.SavedZero is { YSet: true } zy ? zy.Y.ToString("0.000", System.Globalization.CultureInfo.InvariantCulture) : "—";
    public string SavedZeroZ => _service.SavedZero is { ZSet: true } zz ? zz.Z.ToString("0.000", System.Globalization.CultureInfo.InvariantCulture) : "—";
    public string SavedZeroStatus => HasSavedZero
        ? "Gravado em relação ao zero de máquina (homing)."
        : "Nenhum zero salvo ainda.";

    public bool IsZeroAll => IsZeroX && IsZeroY && IsZeroZ;

    partial void OnPreflightMessageChanged(string value)
    {
        OnPropertyChanged(nameof(PreflightBlocked));
        NotifyJobState();
    }

    // ============================ Estado do job (tela Fresar) ============================

    /// <summary>
    /// What the mill screen is about right now: empty, blocked, ready, running, hold, tool, pause or done.
    /// The screen shows one primary action per state.
    /// </summary>
    public string JobStateKind =>
        ToolChangePending ? "tool"
        : ProgramPausePending ? "pause"
        : _service.IsStreaming && Status.StartsWith("Hold", StringComparison.Ordinal) ? "hold"
        : _service.IsStreaming ? "running"
        : _file is null ? "empty"
        : PreflightBlocked ? "blocked"
        : _jobCompleted ? "done"
        : "ready";

    public string JobStateLabel => JobStateKind switch
    {
        "tool" => "TROCA DE FERRAMENTA",
        "pause" => "PAUSA NO PROGRAMA",
        "hold" => "PAUSADO",
        "running" => "FRESANDO",
        "empty" => "SEM ARQUIVO",
        "blocked" => "BLOQUEADO",
        "done" => "CONCLUÍDO",
        _ => "PRONTO",
    };

    public string JobStateHint => JobStateKind switch
    {
        "tool" => "Siga os passos do aviso abaixo; o job espera.",
        "pause" => "O programa parou num M0/M1. Confira e continue.",
        "hold" => "Movimento suspenso. Retome ou pare.",
        "running" => "Espaço pausa · Esc para. Desligue o spindle ao terminar.",
        "empty" => "Nenhum G-code aberto — gere na etapa CAM ou abra em Arquivo.",
        "blocked" => "O preflight bloqueou o job; o motivo está abaixo.",
        "done" => "Job concluído. Desligue o spindle. Próximo arquivo: troca → bolacha.",
        _ => "Ligue o spindle à mão quando o Pulsar pedir e clique em Executar.",
    };

    private void NotifyJobState()
    {
        OnPropertyChanged(nameof(JobStateKind));
        OnPropertyChanged(nameof(JobStateLabel));
        OnPropertyChanged(nameof(JobStateHint));
    }

    partial void OnToolChangePendingChanged(bool value) => NotifyJobState();
    partial void OnProgramPausePendingChanged(bool value) => NotifyJobState();
    partial void OnStatusChanged(string value) => NotifyJobState();
    partial void OnJobInfoChanged(string value) => NotifyJobState();

    partial void OnConnectedChanged(bool value)
    {
        OnPropertyChanged(nameof(CanPreview));
        OnPropertyChanged(nameof(VisualLine));
        OnPropertyChanged(nameof(DisplayLine));
        UpdateEstimate();
    }

    partial void OnUseMachineCoordinatesChanged(bool value)
    {
        OnPropertyChanged(nameof(PositionModeLabel));
        OnPropertyChanged(nameof(DroX));
        OnPropertyChanged(nameof(DroY));
        OnPropertyChanged(nameof(DroZ));
    }

    partial void OnPosXChanged(double value) { if (!UseMachineCoordinates) OnPropertyChanged(nameof(DroX)); }
    partial void OnPosYChanged(double value) { if (!UseMachineCoordinates) OnPropertyChanged(nameof(DroY)); }
    partial void OnPosZChanged(double value) { if (!UseMachineCoordinates) OnPropertyChanged(nameof(DroZ)); }
    partial void OnMachinePosXChanged(double value) { if (UseMachineCoordinates) OnPropertyChanged(nameof(DroX)); }
    partial void OnMachinePosYChanged(double value) { if (UseMachineCoordinates) OnPropertyChanged(nameof(DroY)); }
    partial void OnMachinePosZChanged(double value) { if (UseMachineCoordinates) OnPropertyChanged(nameof(DroZ)); }

    partial void OnLineCurrentChanged(int value)
    {
        OnPropertyChanged(nameof(VisualLine));
        OnPropertyChanged(nameof(DisplayLine));
        UpdateEstimate();
    }

    partial void OnPreviewLineChanged(int value)
    {
        int clamped = Math.Clamp(value, 0, Math.Max(0, LineTotal));
        if (clamped != value)
        {
            PreviewLine = clamped;
            return;
        }

        if (!Connected) PreviewActive = true;
        OnPropertyChanged(nameof(VisualLine));
        OnPropertyChanged(nameof(DisplayLine));
        UpdateEstimate();
    }

    partial void OnPreviewActiveChanged(bool value)
    {
        OnPropertyChanged(nameof(VisualLine));
        OnPropertyChanged(nameof(DisplayLine));
        UpdateEstimate();
    }

    partial void OnProgressActiveChanged(bool value)
    {
        OnPropertyChanged(nameof(VisualLine));
        NotifyJobState();
    }

    partial void OnIsZeroXChanged(bool value) => OnPropertyChanged(nameof(IsZeroAll));
    partial void OnIsZeroYChanged(bool value) => OnPropertyChanged(nameof(IsZeroAll));
    partial void OnIsZeroZChanged(bool value) => OnPropertyChanged(nameof(IsZeroAll));

    public MachineViewModel(Action<string> status)
    {
        _status = status;
        _refresh = new UiCoalescer(RefreshFromMachine);
        _logFlush = new UiCoalescer(FlushLog);
        _service.Changed += _refresh.Request;
        _service.Message += AppendLog;
        _service.ToolChangePaused += OnToolChangePaused;
        _service.ProgramPauseDetected += OnProgramPause;
        _service.LinkRecovered += OnLinkRecovered;
        _service.StreamRejected += OnStreamRejected;
        RefreshPorts();
    }

    /// <summary>Um refresh pendente por vez: o serviço ergue Changed a cada "ok" durante o stream.</summary>
    private readonly UiCoalescer _refresh;

    private void RefreshFromMachine()
    {
        var machine = _service.Machine;
        Connected = _service.IsConnected;

        IsZeroX = _service.ZeroXSet;
        IsZeroY = _service.ZeroYSet;
        IsZeroZ = _service.ZeroZSet;
        OnPropertyChanged(nameof(HasSavedZero));
        OnPropertyChanged(nameof(SavedZeroX));
        OnPropertyChanged(nameof(SavedZeroY));
        OnPropertyChanged(nameof(SavedZeroZ));
        OnPropertyChanged(nameof(SavedZeroStatus));
        FeedOverride = _service.FeedOverride;
        RapidOverride = _service.RapidOverride;

        if (!_service.IsConnected)
        {
            Status = "Desconectado";
            ProbeState = "Probe: sem leitura";
            IsHomed = false;
            ProgressActive = false;
            UpdateEstimate();
            return;
        }

        Status = _service.IsSimulation ? _service.Status + " (simulador)" : _service.Status;
        if (machine is null) return;
        var p = machine.WorkPosition;
        PosX = p.X;
        PosY = p.Y;
        PosZ = p.Z;
        var m = machine.MachinePosition;
        MachinePosX = m.X;
        MachinePosY = m.Y;
        MachinePosZ = m.Z;
        FeedRate = machine.FeedRateRealtime;
        LineTotal = _lines?.Count ?? machine.File.Count;
        ProgressActive = MachineWait.GetActivity(machine) is MachineActivity.Running or MachineActivity.Hold
            || machine.FilePosition > 0;

        if (_lines is not null && _timeline is not null)
        {
            if (machine.TopSpeeds != _timelineTopSpeeds)
            {
                _timelineTopSpeeds = machine.TopSpeeds;
                _timeline = JobTimeline.Of(_lines, _timelineTopSpeeds);
            }

            _jobPosition = _timeline.Locate(new GrblVector3(p.X, p.Y, p.Z), _jobPosition, machine.FilePosition);
            LineCurrent = Math.Clamp(_jobPosition.Line, 0, LineTotal);
            JobProgress = _timeline.FractionDone(_jobPosition);
        }
        else
        {
            LineCurrent = machine.FilePosition;
            JobProgress = machine.File.Count == 0
                ? 0
                : Math.Clamp((double)machine.FilePosition / machine.File.Count, 0, 1);
        }

        IsHomed = machine.IsHomed;
        ProbeState = machine.PinStateProbe ? "Probe: fechado (encostado)" : "Probe: aberto";

        // Fim do arquivo: sem isso o app fica para sempre em "executando", com a barra cheia e a
        // ferramenta marcada como atual.
        if (!_jobCompleted && ProgressActive && machine.File.Count > 0
            && machine.FilePosition >= machine.File.Count
            && MachineWait.GetActivity(machine) == MachineActivity.Idle)
        {
            _jobCompleted = true;
            ProgressActive = false;
            JobProgress = 1;
            // O spindle é ligado à mão: o fim do job não o desliga, então o lembrete é obrigatório.
            ToolZeroRequiredForNextJob = true;
            _status("Job concluído. Desligue o spindle. Próximo arquivo: Ir para troca → trocar a fresa → Zerar com a bolacha.");
        }

        UpdateEstimate();
    }

    private readonly System.Collections.Concurrent.ConcurrentQueue<string> _pendingLog = new();
    private readonly UiCoalescer _logFlush;

    /// <summary>
    /// Enfileira e junta: antes cada mensagem era um BeginInvoke em prioridade Normal que
    /// recriava a string de até 8000 caracteres duas vezes — uma rajada de erros/alarme travava a UI.
    /// </summary>
    private void AppendLog(string message)
    {
        _pendingLog.Enqueue(message);
        _logFlush.Request();
    }

    private void FlushLog()
    {
        if (_pendingLog.IsEmpty) return;

        var newest = new System.Text.StringBuilder();
        while (_pendingLog.TryDequeue(out var message))
        {
            newest.Insert(0, message + Environment.NewLine);
        }

        newest.Append(Log);
        Log = newest.Length > 8000 ? newest.ToString(0, 8000) : newest.ToString();
    }

    [RelayCommand]
    private void RefreshPorts()
    {
        Ports.Clear();
        foreach (var port in SerialPort.GetPortNames().OrderBy(p => p)) Ports.Add(port);
        SelectedPort ??= Ports.FirstOrDefault();
    }

    [RelayCommand]
    private void Connect()
    {
        if (string.IsNullOrWhiteSpace(SelectedPort))
        {
            _status("Escolha uma porta serial.");
            return;
        }

        try
        {
            if (!_service.Connect(SelectedPort!, Baud))
            {
                _status(SerialPort.GetPortNames().Contains(SelectedPort!)
                    ? $"A porta {SelectedPort} não abriu. Feche outro programa que esteja usando a porta e tente de novo."
                    : $"{SelectedPort} não está presente. Conecte o cabo USB e clique em Atualizar portas.");
                return;
            }

            _status($"Conectado em {SelectedPort}.");
        }
        catch (Exception ex)
        {
            _status("Falha ao conectar: " + ex.Message);
        }
    }

    [RelayCommand]
    private void Simulate()
    {
        // V14 (artifacts/audit/06-vm-review.md): entrar no simulador encerra a conexão real —
        // com job ou probe em curso isso abandona a máquina (o buffer da GRBL continua e o
        // spindle não recebe o M5 daqui).
        if (!_service.IsSimulation && _service.IsConnected)
        {
            string estado = _service.IsStreaming ? "com um job EM EXECUÇÃO" : "conectada";
            var answer = MessageBox.Show(
                "Entrar no simulador encerra a conexão real (" + estado + ").\n\n" +
                "Se um job estiver rodando, pare-o antes. Continuar?",
                "Pulsar: simulador",
                MessageBoxButton.YesNo,
                MessageBoxImage.Warning,
                MessageBoxResult.No);

            if (answer != MessageBoxResult.Yes)
            {
                _status("Simulador cancelado; a conexão real continua.");
                return;
            }
        }

        _status(_service.ConnectSimulator()
            ? "Simulador CNC conectado (GRBL simulado, placa conhecida). Faça homing para começar."
            : "O simulador não abriu a conexão local.");
    }

    [RelayCommand]
    private void Disconnect()
    {
        _service.Disconnect();

        // T10 (auditoria 08): banners órfãos de um job morto — "Trocar e continuar" só
        // poderia falhar; e o ConfirmToolChange declarava "Job concluído" de um arquivo
        // vazio (File.Count 0 >= FilePosition 0).
        ToolChangePending = false;
        ToolChangeMessage = "";
        ProgramPausePending = false;
        ProgramPauseMessage = "";
        OnPropertyChanged(nameof(CanConfirmToolChange));

        _status("Desconectado.");
    }

    [RelayCommand]
    private async Task Home()
    {
        _status("Fazendo homing...");
        var outcome = await _service.HomeAsync();
        _status(outcome.Success ? "Homing concluído." : outcome.FailureMessage ?? "Homing não concluído.");

        if (outcome.Success) InvalidateHeightMap("O homing mudou o zero de máquina");
    }

    [RelayCommand] private void Unlock() => _service.Send("$X");

    /// <summary>A command typed by the operator, as in any G-code sender.</summary>
    [ObservableProperty] private string consoleInput = "";

    [RelayCommand]
    private void SendConsole()
    {
        string line = ConsoleInput.Trim();
        string? refused = _service.SendManual(line);
        if (refused is not null)
        {
            _status(refused);
            return;
        }

        AppendLog("> " + line);
        ConsoleInput = "";
        if (ManualCommand.ChangesZero(line)) InvalidateHeightMap("O comando muda o zero de trabalho");
        _status("Enviado: " + line);
    }

    [RelayCommand] private Task ZeroAll() => ZeroAxes(true, true, true);
    [RelayCommand] private Task ZeroXY() => ZeroAxes(true, true, false);
    [RelayCommand] private Task ZeroZ() => ZeroAxes(false, false, true);

    private async Task ZeroAxes(bool x, bool y, bool z)
    {
        var outcome = await _service.ZeroAsync(x, y, z);
        _status(outcome.Error ?? "Zero de trabalho definido.");

        // X/Y move the program over the machine-coordinate map, so it must be applied again. Z alone
        // does not touch a map relative to the reference point: zeroing there is the intended flow.
        if (outcome.Attempted) InvalidateHeightMap("O zero de trabalho mudou", zOnly: !x && !y);

        // Zerar Z na própria fresa é o método clássico depois de trocar a ferramenta; sem isto o
        // banner de troca continuaria travado mesmo com o zero feito a mão.
        if (outcome.Ok && z) MarkZeroed();
    }

    [RelayCommand]
    private async Task RestoreSavedZero()
    {
        var outcome = await _service.RestoreSavedZeroAsync();
        _status(outcome.Error ?? "Zero salvo restaurado.");
        if (outcome.Attempted) InvalidateHeightMap("O zero de trabalho mudou");
    }

    [RelayCommand]
    private void ForgetSavedZero()
    {
        _service.ForgetSavedZero();
        _status("Zero salvo apagado.");
    }

    /// <summary>Registra um zero de Z novo e libera o botão de retomada da troca.</summary>
    private void MarkZeroed()
    {
        _zeroEpoch++;
        OnPropertyChanged(nameof(CanConfirmToolChange));
        ConfirmToolChangeCommand.NotifyCanExecuteChanged();
    }

    /// <summary>The applied map is relative to a reference point (Z re-zero keeps it valid).</summary>
    private bool _heightMapRelative;

    /// <summary>Drops the applied map: it belongs to a specific file and work zero.</summary>
    private void InvalidateHeightMap(string why, bool zOnly = false)
    {
        if (zOnly && _heightMapRelative) return;
        if (!_heightMapApplied && !HasHeightMap) return;

        _heightMapApplied = false;
        HasHeightMap = false;
        _status($"{why}; o mapa de altura foi descartado. Sonde antes de executar.");
    }

    [RelayCommand]
    private void SetStep(double value)
    {
        if (value > 0) JogStep = value;
    }

    [RelayCommand] private void JogX(string direction) => Jog('X', direction);
    [RelayCommand] private void JogY(string direction) => Jog('Y', direction);
    [RelayCommand] private void JogZ(string direction) => Jog('Z', direction);

    private void Jog(char axis, string direction)
    {
        double sign = direction == "-" ? -1 : 1;
        if (!_service.Jog(axis, sign * JogStep, JogFeed))
        {
            _status(_service.IsStreaming
                ? "Jog bloqueado durante o job: pause e pare, ou espere uma troca de ferramenta."
                : "Jog não enviado: verifique a conexão, o passo e o avanço.");
        }
    }

    [RelayCommand]
    private async Task ProbeZ()
    {
        _status("Sondando Z...");
        string? error = await _service.ProbeZAsync(ProbeDepth, ProbeFeed, ProbeThickness);

        if (error is null)
        {
            MarkZeroed();
            InvalidateHeightMap("O zero de Z mudou", zOnly: true);
        }

        _status(error ?? "Probe tocou a placa; Z zerado no contato.");
    }

    /// <param name="heightMapApplied">
    /// True when the lines come from <see cref="GCodeFile.ApplyProbeGrid"/>. That path only runs on a
    /// complete grid, so the applied map is complete by construction.
    /// </param>
    public void SetFile(GCodeFile file, bool heightMapApplied = false, bool relativeMap = false)
    {
        // T3/V12: trocar o arquivo (ou aplicar o mapa) sob o stream em curso corrompe o job
        // ativo — FilePosition passa a casar com a lista nova e os stops de M6 apontam para
        // linhas que não existem. O load recusa antes de chegar aqui (FileViewModel.LoadGuard);
        // este gate é a defesa de profundidade para qualquer outro caminho.
        if (_service.IsStreaming)
        {
            _status("Pare o job antes de trocar o arquivo ou aplicar o mapa.");
            return;
        }

        _file = file;
        _heightMapRelative = heightMapApplied && relativeMap;

        // O parser vendorizado perde `X.5`, ignora `G4` sem P e devolve travel como G1; o sanitizador
        // conserta a lista antes de qualquer envio. Bloqueios (G91, G18, M98...) impedem o job.
        var sanitized = GCodeSanitizer.Apply(file.GetGCode(), Math.Max(1, RemillSafeZ));
        _lines = sanitized.Lines;
        SanitizerMessage = sanitized.Blocks.Count == 0
            ? string.Empty
            : string.Join(Environment.NewLine, sanitized.Blocks.Select(b => "• " + b));

        _timelineTopSpeeds = _service.Machine?.TopSpeeds;
        _timeline = JobTimeline.Of(_lines, _timelineTopSpeeds);

        // Stops de M6 do arquivo: o core para o stream no M6 e a UI precisa saber qual ferramenta pedir.
        ToolChanges = ToolChangeMap.Scan(_lines);
        _service.SetToolStops(ToolChanges);
        _jobPosition = new JobPosition(0, 0);
        _heightMapApplied = heightMapApplied;
        HasHeightMap = heightMapApplied;
        JobInfo = $"{file.FileName} · {file.Toolpath.Count} comandos · {file.TotalTime:hh\\:mm}";
        LineCurrent = 0;
        LineTotal = _lines.Count;
        PreviewLine = 0;
        PreviewActive = false;
        ProgressActive = false;
        JobProgress = 0;
        _jobCompleted = false;
        OnPropertyChanged(nameof(CanPreview));
        OnPropertyChanged(nameof(VisualLine));
        OnPropertyChanged(nameof(DisplayLine));
        UpdateEstimate();
        PreflightMessage = "";
    }

    /// <summary>
    /// S12 (artifacts/audit/06-vm-review.md): quando a carga de um novo arquivo falha, o Mill
    /// precisa esquecer o anterior — antes, Executar rodava o arquivo velho enquanto a aba
    /// Arquivos dizia que não havia nenhum. Um job em curso é o dono do estado e não é perturbado.
    /// </summary>
    public void ClearFile()
    {
        if (_service.IsStreaming) return;

        _file = null;
        _lines = null;
        _timeline = null;
        _heightMapApplied = false;
        HasHeightMap = false;
        ToolChanges = ToolChangeMap.Scan(Array.Empty<string>());
        _service.SetToolStops(ToolChanges);
        SanitizerMessage = string.Empty;
        JobInfo = "Nenhum G-code carregado.";
        LineCurrent = 0;
        LineTotal = 0;
        PreviewLine = 0;
        PreviewActive = false;
        ProgressActive = false;
        JobProgress = 0;
        _jobCompleted = false;
        _remillPlan = null;
        OnPropertyChanged(nameof(CanPreview));
        OnPropertyChanged(nameof(VisualLine));
        OnPropertyChanged(nameof(DisplayLine));
        UpdateEstimate();
        PreflightMessage = "";
    }

    private void UpdateEstimate()
    {
        if (_timeline is null)
        {
            EtaText = "—";
            return;
        }

        JobPosition at = Connected
            ? _jobPosition
            : PreviewActive ? new JobPosition(PreviewLine, 0) : new JobPosition(0, 0);
        int feed = Connected ? FeedOverride : 100;
        int rapid = Connected ? RapidOverride : 100;
        TimeSpan remaining = _timeline.TimeLeft(at, feed, rapid);
        string prefix = _timelineTopSpeeds is null ? "≈ " : "";
        EtaText = prefix + (remaining.TotalHours >= 1
            ? remaining.ToString("h\\:mm\\:ss")
            : remaining.ToString("m\\:ss"));
    }

    [RelayCommand]
    private async Task Run()
    {
        // V5/T9 (auditoria 06): um banner de pausa em pé não pode ser deixado para trás —
        // o Executar reiniciaria o arquivo do topo com o pendente órfão.
        if (ToolChangePending || ProgramPausePending)
        {
            _status("Termine ou aborte a pausa antes de executar.");
            return;
        }

        if (_file is null || _lines is null)
        {
            _status("Abra um G-code primeiro.");
            return;
        }

        if (!string.IsNullOrEmpty(SanitizerMessage))
        {
            PreflightMessage = SanitizerMessage;
            _status("Job bloqueado: o arquivo tem comandos que o Pulsar não executa com segurança.");
            return;
        }

        var facts = _service.Facts(_heightMapApplied, heightMapComplete: _heightMapApplied);
        var extents = BuildExtents(_file, _lines);
        var result = JobPreflight.Check(facts, _service.Limits, extents);

        if (!result.CanRun)
        {
            PreflightMessage = string.Join(Environment.NewLine, result.Blocks.Select(b => "• " + b));
            _status("Job bloqueado: " + result.Blocks[0]);
            return;
        }

        if (!ConfirmPreflight(result))
        {
            PreflightMessage = "";
            _status("Execução cancelada.");
            return;
        }

        PreflightMessage = "";

        // Sem isto o bloco de fim de job não dispara no segundo job: sem "Job concluído" e sem M5.
        _jobCompleted = false;

        // T1 (auditoria 08): a re-fresagem troca os stops do serviço pelos do plano dela; sem
        // ressincronizar aqui, um M6 do arquivo principal caía no fallback de "duplicado" e
        // era engolido — auto-resume sem banner, sem M5 e sem zero novo.
        _service.SetToolStops(ToolChanges);

        if (ToolZeroRequiredForNextJob)
        {
            if (!Confirm("O job anterior terminou. Este arquivo usa A MESMA fresa, já zerada?" + Environment.NewLine
                         + Environment.NewLine + "Não: vá para a posição de troca, troque a fresa e zere com a bolacha."))
            {
                _status("Troque a ferramenta: Ir para troca → trocar → Zerar com a bolacha.");
                return;
            }

            ToolZeroRequiredForNextJob = false;
        }

        if (!ConfirmSpindleRunning())
        {
            _status("Execução cancelada: ligue o spindle antes de fresar.");
            return;
        }

        if (!StillSafeToStart(extents)) return;

        _status(_service.RunLines(_lines)
            ? "Executando o G-code."
            : "Não foi possível iniciar: verifique a conexão e o arquivo.");
        await Task.CompletedTask;
    }

    private static JobExtents BuildExtents(GCodeFile file, IReadOnlyList<string> lines) => new(
        HasMotion: file.ContainsMotion,
        MinX: file.Min.X,
        MinY: file.Min.Y,
        MinZ: file.Min.Z,
        MaxX: file.Max.X,
        MaxY: file.Max.Y,
        MaxZ: file.Max.Z,
        ConfirmableWarnings: file.WarningsToConfirm,
        Lines: lines);

    /// <summary>Pede ao operador que aceite as confirmações da preflight; true sem nenhuma.</summary>
    private static bool ConfirmPreflight(PreflightResult result)
    {
        if (!result.NeedsConfirmation) return true;

        string question = "Confirme antes de executar:" + Environment.NewLine + Environment.NewLine
            + string.Join(Environment.NewLine, result.Confirmations.Select(c => "• " + c))
            + Environment.NewLine + Environment.NewLine + "Executar mesmo assim?";

        return MessageBox.Show(question, "Pulsar: confirmar job",
            MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) == MessageBoxResult.Yes;
    }

    /// <summary>
    /// Refaz os bloqueios da preflight logo antes do stream. Entre a primeira checagem e aqui há
    /// até três diálogos modais: a USB pode cair e voltar (zeros e homing perdidos), um alarme
    /// pode disparar ou a máquina pode começar a andar.
    /// </summary>
    private bool StillSafeToStart(JobExtents extents)
    {
        var facts = _service.Facts(_heightMapApplied, heightMapComplete: _heightMapApplied);
        var recheck = JobPreflight.Check(facts, _service.Limits, extents);
        if (recheck.CanRun) return true;

        PreflightMessage = string.Join(Environment.NewLine, recheck.Blocks.Select(b => "• " + b));
        _status("Job não iniciado: o estado da máquina mudou durante a confirmação. " + recheck.Blocks[0]);
        return false;
    }

    [RelayCommand] private void Pause() => _service.Pause();
    [RelayCommand]
    private void Resume()
    {
        if (!_service.Resume())
            _status("Retomada recusada: a GRBL recusou um comando no meio do job. Pare (Esc), suba o Z e faça homing.");
    }

    [RelayCommand]
    private void FeedUp()
    {
        if (!_service.FeedOverrideUp())
            _status($"Avanço limitado a {MachineService.MaxFeedOverridePercent}%: acima disso a fresa fina quebra.");
    }
    [RelayCommand] private void FeedDown() => _service.FeedOverrideDown();
    [RelayCommand] private void FeedReset() => _service.FeedOverrideReset100();

    [RelayCommand]
    private void ToggleCoordinateMode() => UseMachineCoordinates = !UseMachineCoordinates;

    // ============================ Spindle manual e troca de ferramenta ============================

    /// <summary>
    /// O spindle de 800 W é ligado à mão e o Pulsar não o comanda (M3/M5 saem do stream). Antes de
    /// qualquer corte o operador confirma que ele está girando. Substituível nos testes.
    /// </summary>
    public Func<string, bool> Confirm { get; set; } = question =>
        MessageBox.Show(question, "Pulsar: spindle manual",
            MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) == MessageBoxResult.Yes;

    private bool ConfirmSpindleRunning() => Confirm(
        "O spindle é ligado à mão." + Environment.NewLine + Environment.NewLine
        + "• Fresa certa presa na pinça e zerada (bolacha ou toque no cobre)" + Environment.NewLine
        + "• Bolacha e garras retiradas de cima da placa" + Environment.NewLine
        + "• Spindle LIGADO e na rotação certa" + Environment.NewLine + Environment.NewLine
        + "O spindle está girando?");

    // ============================ Zero com a bolacha ============================

    /// <summary>Machine XY of the height map's reference point (where the plate goes), when known.</summary>
    public Func<(double X, double Y)?>? ReferenceMachineXY { get; set; }

    /// <summary>
    /// A job finished: the next file of the sequence (isolation → drilling → contour) usually needs
    /// another tool, so Run asks for a new plate zero or an explicit "same tool".
    /// </summary>
    [ObservableProperty] private bool toolZeroRequiredForNextJob;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(PlateZeroCommand), nameof(CopperZeroCommand), nameof(GoToToolChangeCommand), nameof(GoToReferenceCommand))]
    private bool routineBusy;

    private bool CanRunRoutine() => !RoutineBusy;

    private CancellationTokenSource? _routineCts;

    private async Task<bool> RunToolRoutine(Func<ToolZeroRoutine, CancellationToken, Task<string?>> work,
                                            MapProbe probe = MapProbe.SideProbe)
    {
        var routine = _service.CreateProbeRoutine(probe);
        if (routine is null)
        {
            _status("Conecte a máquina (ou o simulador) e faça homing.");
            return false;
        }

        RoutineBusy = true;
        _routineCts = new CancellationTokenSource();
        void OnStop() => _routineCts?.Cancel();
        _service.StopRequested += OnStop;
        try
        {
            var tool = new ToolZeroRoutine(routine);
            var result = await ProbeGuard.RunAsync(routine.Machine, ct => work(tool, ct), _routineCts.Token);
            string? error = result.Error ?? result.Value;
            if (error is not null)
            {
                _status(error);
                return false;
            }

            return true;
        }
        finally
        {
            _service.StopRequested -= OnStop;
            _routineCts.Dispose();
            _routineCts = null;
            RoutineBusy = false;
        }
    }

    [RelayCommand(CanExecute = nameof(CanRunRoutine))]
    private async Task GoToToolChange()
    {
        if (await RunToolRoutine((tool, ct) => tool.MoveToToolChangeAsync(ct)))
        {
            _status("Na posição de troca. Spindle DESLIGADO: troque a fresa e depois zere com a bolacha.");
        }
    }

    [RelayCommand(CanExecute = nameof(CanRunRoutine))]
    private async Task GoToReference()
    {
        if (ReferenceMachineXY?.Invoke() is not (double rx, double ry))
        {
            _status("Sem ponto de referência: meça o mapa (Probe) ou escolha a referência antes.");
            return;
        }

        // Nunca andar em X/Y na altura atual: logo após um job ou uma parada a fresa pode estar no
        // cobre. Sobe a 10 mm acima do zero de trabalho (ou ao topo, sem zero Z) e fica lá.
        double here = _service.MachinePosition.Z;
        double top = _service.Envelope.ZMax - 1;
        double workZ = _service.WorkPosition.Z;
        double travel = _service.ZeroZSet && double.IsFinite(workZ)
            ? Math.Min(top, here - workZ + ReferenceTravelAboveWorkMm)
            : top;
        double z = Math.Max(here, travel);
        if (await RunToolRoutine((tool, ct) => tool.MoveToAsync(rx, ry, z, ct, "Ponto de referência")))
        {
            _status("Fresa sobre o ponto de referência. Coloque a bolacha embaixo e desça com o jog até 2–5 mm dela.");
        }
    }

    /// <summary>Altura de deslocamento até o ponto de referência, acima do zero de trabalho.</summary>
    private const double ReferenceTravelAboveWorkMm = 10;

    [RelayCommand(CanExecute = nameof(CanRunRoutine))]
    private async Task PlateZero()
    {
        if (!Confirm(
                "Zero da fresa com a bolacha:" + Environment.NewLine + Environment.NewLine
                + "• Bolacha sobre o cobre, no ponto de referência" + Environment.NewLine
                + "• Garra presa na fresa (garra conectada)" + Environment.NewLine
                + "• Ponta da fresa 2 a 5 mm acima da bolacha" + Environment.NewLine
                + "• Spindle DESLIGADO" + Environment.NewLine + Environment.NewLine
                + "Sondar agora?"))
        {
            return;
        }

        if (_service.Simulator is { } sim)
        {
            sim.ToolInstalled = true;
            sim.PlateClipped = true;
        }

        string message = "";
        bool ok = await RunToolRoutine(async (tool, ct) =>
        {
            var zero = await tool.ZeroOnPlateAsync(ct);
            message = zero.Message;
            return zero.Ok ? null : zero.Message;
        });

        if (_service.Simulator is { } after) after.PlateClipped = false;
        if (!ok) return;

        string? accept = await _service.AcceptRoutineZeroZAsync();
        if (accept is not null)
        {
            _status(accept);
            return;
        }

        MarkZeroed();
        ToolZeroRequiredForNextJob = false;
        _status(message);
        Confirm(message + Environment.NewLine + Environment.NewLine + "Bolacha e garra retiradas?");
    }

    /// <summary>
    /// Zero da fresa tocando o próprio cobre (sem bolacha), no fluxo "mapa com a fresa" (ADR 0005):
    /// depois de trocar a fresa, no ponto de referência, recoloca o Z0 onde o mapa relativo espera.
    /// </summary>
    [RelayCommand(CanExecute = nameof(CanRunRoutine))]
    private async Task CopperZero()
    {
        var feeds = _service.ProbeSettings;
        if (!Confirm(
                "Zero da fresa no cobre (sem bolacha):" + Environment.NewLine + Environment.NewLine
                + "• Fresa sobre o ponto de referência do mapa (cobre limpo)" + Environment.NewLine
                + "• Garra/jacaré na fresa ou na pinça; placa de cobre ligada à entrada de probe" + Environment.NewLine
                + "• Ponta da fresa 1 a 3 mm acima do cobre" + Environment.NewLine
                + "• Spindle DESLIGADO" + Environment.NewLine
                + $"• Descida lenta ({feeds.ToolFastFeed:0} e {feeds.ToolSlowFeed:0} mm/min): fresa V é frágil" + Environment.NewLine + Environment.NewLine
                + "Sondar agora?"))
        {
            return;
        }

        if (_service.Simulator is { } sim)
        {
            sim.SideProbeMounted = false;
            sim.ToolInstalled = true;
            sim.PlateClipped = false;
            sim.CopperClipped = true;
        }

        string message = "";
        bool ok = await RunToolRoutine(async (tool, ct) =>
        {
            var zero = await tool.ZeroOnCopperAsync(ct);
            message = zero.Message;
            return zero.Ok ? null : zero.Message;
        }, MapProbe.Tool);

        if (_service.Simulator is { } after) after.CopperClipped = false;
        if (!ok) return;

        if (await AcceptToolZero(message))
        {
            Confirm(message + Environment.NewLine + Environment.NewLine + "Garra retirada?");
        }
    }

    /// <summary>
    /// Depois de um mapa medido com a fresa: o toque da referência vira o zero de Z desta fresa
    /// (G10 L20 P1, sem mover). Retorna null quando deu certo, ou o motivo.
    /// </summary>
    public async Task<string?> ZeroFromToolMapAsync(Pulsar.Core.Leveling.HeightMap map)
    {
        string message = "";
        bool ok = await RunToolRoutine(async (tool, ct) =>
        {
            var zero = await tool.ZeroFromToolMapAsync(map, ct);
            message = zero.Message;
            return zero.Ok ? null : zero.Message;
        }, MapProbe.Tool);

        if (!ok) return string.IsNullOrEmpty(message) ? "O zero de Z pelo mapa não foi gravado." : message;
        return await AcceptToolZero(message) ? null : "A GRBL não confirmou o novo zero de Z.";
    }

    private async Task<bool> AcceptToolZero(string message)
    {
        string? accept = await _service.AcceptRoutineZeroZAsync();
        if (accept is not null)
        {
            _status(accept);
            return false;
        }

        MarkZeroed();
        ToolZeroRequiredForNextJob = false;
        _status(message);
        return true;
    }

    [ObservableProperty] private bool toolChangePending;
    [ObservableProperty] private string toolChangeMessage = "";
    [ObservableProperty] private bool requireZeroAfterToolChange = true;

    /// <summary>Stops de M6 do arquivo carregado, na ordem.</summary>
    public IReadOnlyList<ToolStop> ToolChanges { get; private set; } = Array.Empty<ToolStop>();

    private int _zeroEpoch;
    private int _zeroEpochAtPause = -1;

    /// <summary>A troca só libera depois de um zero de Z novo: o comprimento da ferramenta mudou.</summary>
    public bool CanConfirmToolChange => ToolChangePending
        && (!RequireZeroAfterToolChange || _zeroEpoch > _zeroEpochAtPause);

    partial void OnRequireZeroAfterToolChangeChanged(bool value)
        => OnPropertyChanged(nameof(CanConfirmToolChange));

    private void OnToolChangePaused(ToolStop stop)
    {
        // O evento vem da thread do worker serial do core: mexer em propriedades ligadas à UI fora
        // dela funciona por sorte com escalares e quebra na primeira coleção observável.
        var dispatcher = Application.Current?.Dispatcher;

        if (dispatcher is not null && !dispatcher.CheckAccess())
        {
            dispatcher.BeginInvoke(() => OnToolChangePaused(stop));
            return;
        }

        ToolChangePending = true;
        _zeroEpochAtPause = _zeroEpoch;
        ToolChangeMessage = $"Desligue o spindle e troque para T{stop.ToolNumber} (linha {stop.LineIndex + 1}).";
        OnPropertyChanged(nameof(CanConfirmToolChange));

        _status("Job pausado para troca de ferramenta.");
    }

    [RelayCommand]
    private async Task ConfirmToolChange()
    {
        if (!ToolChangePending) return;

        if (!CanConfirmToolChange)
        {
            _status("Meça o Z da ferramenta nova (Origem → Sondar Z) antes de continuar.");
            return;
        }

        if (!Connected)
        {
            _status("A máquina desconectou durante a troca; reconecte e faça homing.");
            return;
        }

        // O arquivo terminou num M6: não há linha para retomar, o job acabou de fato.
        // T10: sem arquivo carregado (desconectou e reconectou), Count 0 e Position 0
        // casavam como "concluído" — só vale com um arquivo de verdade em curso.
        if (_service.Machine is { } m && m.File.Count > 0 && m.FilePosition >= m.File.Count)
        {
            ToolChangePending = false;
            ToolChangeMessage = "";
            _jobCompleted = true;
            ProgressActive = false;
            JobProgress = 1;
            OnPropertyChanged(nameof(CanConfirmToolChange));
            _status("Job concluído (terminou numa troca de ferramenta).");
            return;
        }

        if (!ConfirmSpindleRunning())
        {
            _status("Troca não retomada: ligue o spindle antes de continuar.");
            return;
        }

        string? reposition = await _service.RepositionForResumeAsync(Math.Max(1, RemillSafeZ));
        if (reposition is not null)
        {
            _status("Não foi possível voltar ao ponto do job: " + reposition);
            return;
        }

        if (!_service.ResumeFile())
        {
            _status("Não foi possível retomar o arquivo.");
            return;
        }

        await Task.CompletedTask;
        ToolChangePending = false;
        ToolChangeMessage = "";
        OnPropertyChanged(nameof(CanConfirmToolChange));
        _status("Job retomado.");
    }

    /// <summary>Mostra o estado de troca para a captura de tela (não mexe na máquina).</summary>
    public void ShowToolChangeForCapture(int toolNumber, int lineIndex)
    {
        ToolChangePending = true;
        _zeroEpochAtPause = _zeroEpoch;
        ToolChangeMessage = $"Desligue o spindle e troque para T{toolNumber} (linha {lineIndex + 1}).";
        OnPropertyChanged(nameof(CanConfirmToolChange));
    }

    [RelayCommand]
    private void AbortToolChange()
    {
        _service.Stop();
        ToolChangePending = false;
        ToolChangeMessage = "";
        OnPropertyChanged(nameof(CanConfirmToolChange));
        _status("Job abortado na troca de ferramenta.");
    }

    // ============================ Pausa de programa e retomada ============================

    [ObservableProperty] private bool programPausePending;
    [ObservableProperty] private string programPauseMessage = "";

    /// <summary>Linha (1-based) de onde "Executar daqui" começa.</summary>
    [ObservableProperty] private int runFromStartLine = 1;

    private void OnProgramPause(string reason, int line)
    {
        var dispatcher = Application.Current?.Dispatcher;

        if (dispatcher is not null && !dispatcher.CheckAccess())
        {
            dispatcher.BeginInvoke(() => OnProgramPause(reason, line));
            return;
        }

        // S11: com o spindle manual, a pausa de programa só pode lembrar o operador de desligá-lo.
        ProgramPausePending = true;
        ProgramPauseMessage = $"{reason} na linha {line + 1}. Desligue o spindle se for mexer na máquina.";
        _status("Job pausado pelo programa.");
    }

    [RelayCommand]
    private async Task ContinueProgram()
    {
        if (!ProgramPausePending) return;

        if (!Connected)
        {
            _status("A máquina desconectou; reconecte e faça homing.");
            return;
        }

        // O arquivo terminou (M2/M30 na última linha): não há o que retomar.
        // T10: sem arquivo carregado, Count 0 e Position 0 casavam como "terminado".
        if (_service.Machine is { } m && m.File.Count > 0 && m.FilePosition >= m.File.Count)
        {
            ProgramPausePending = false;
            ProgramPauseMessage = "";
            _jobCompleted = true;
            ProgressActive = false;
            JobProgress = 1;
            _status("Programa terminado (M2/M30).");
            return;
        }

        if (!ConfirmSpindleRunning())
        {
            _status("Programa não retomado: ligue o spindle antes de continuar.");
            return;
        }

        // Como na troca de ferramenta: durante o M0 o operador pode ter descido o Z com o jog para
        // inspecionar. Sem reposicionar, o próximo G0 X Y andaria baixo ou o G1 cortaria na
        // diagonal a partir de onde a fresa ficou.
        string? reposition = await _service.RepositionForResumeAsync(Math.Max(1, RemillSafeZ));
        if (reposition is not null)
        {
            _status("Não foi possível voltar ao ponto do job: " + reposition);
            return;
        }

        if (!_service.ResumeFile())
        {
            // V5: o banner não sobrevive a uma retomada que não aconteceu.
            ProgramPausePending = false;
            ProgramPauseMessage = "";

            _status("Não foi possível continuar o arquivo.");
            return;
        }

        ProgramPausePending = false;
        ProgramPauseMessage = "";
        _status("Job retomado.");
    }

    /// <summary>Mostra o estado de pausa para a captura de tela (não mexe na máquina).</summary>
    public void ShowProgramPauseForCapture(int lineIndex)
    {
        ProgramPausePending = true;
        ProgramPauseMessage = $"M0 — parada de programa na linha {lineIndex + 1}.";
    }

    [RelayCommand]
    private void AbortProgramPause() => Stop();

    /// <summary>
    /// A GRBL recusou uma linha ou alarmou no meio do job; o serviço já segurou a máquina.
    /// O job não pode continuar daqui: as linhas que a GRBL tinha no buffer ficaram em hold.
    /// </summary>
    private void OnStreamRejected(string message)
    {
        var dispatcher = Application.Current?.Dispatcher;
        if (dispatcher is null || dispatcher.HasShutdownStarted) return;

        if (!dispatcher.CheckAccess())
        {
            dispatcher.BeginInvoke(() => OnStreamRejected(message));
            return;
        }

        PreflightMessage = "• A GRBL recusou um comando no meio do job: " + message + Environment.NewLine
            + "• A máquina foi colocada em pausa (feed hold). Pare (Esc), suba o Z com o jog e faça homing antes de outro job.";
        _status("Job interrompido: a GRBL recusou um comando. Máquina em pausa — pare e faça homing.");
    }

    /// <summary>Queda de USB: a porta voltou, mas a GRBL reiniciou — nada de posição vale.</summary>
    private void OnLinkRecovered()
    {
        var dispatcher = Application.Current?.Dispatcher;

        if (dispatcher is not null && !dispatcher.CheckAccess())
        {
            dispatcher.BeginInvoke(OnLinkRecovered);
            return;
        }

        bool wasRunning = ProgressActive || ToolChangePending || ProgramPausePending;

        ToolChangePending = false;
        ToolChangeMessage = "";
        ProgramPausePending = false;
        ProgramPauseMessage = "";
        OnPropertyChanged(nameof(CanConfirmToolChange));

        _heightMapApplied = false;
        HasHeightMap = false;
        ProgressActive = false;
        _jobCompleted = false;

        _status(wasRunning
            ? "USB caiu e voltou: a GRBL reiniciou e o job foi interrompido. Faça homing, zere e sonde de novo."
            : "Porta reaberta após queda de USB. Faça homing antes de executar.");
    }

    [RelayCommand]
    private async Task RunFromLine()
    {
        if (ToolChangePending || ProgramPausePending)
        {
            _status("Termine a pausa pendente antes de executar.");
            return;
        }

        if (_file is null || _lines is null)
        {
            _status("Abra um G-code primeiro.");
            return;
        }

        if (!string.IsNullOrEmpty(SanitizerMessage))
        {
            PreflightMessage = SanitizerMessage;
            _status("Job bloqueado: o arquivo tem comandos que o Pulsar não executa com segurança.");
            return;
        }

        var plan = RunFromLinePlanner.Plan(_lines, RunFromStartLine - 1, RemillSafeZ);

        if (!plan.CanRun)
        {
            _status(plan.Problem!);
            return;
        }

        var facts = _service.Facts(_heightMapApplied, heightMapComplete: _heightMapApplied);
        // O texto checado é o que vai para a máquina: o prólogo e as linhas a partir da escolhida.
        // Checar o arquivo inteiro deixava passar, por exemplo, um G1 sem F na retomada.
        var streamed = plan.Prologue.Concat(_lines.Skip(plan.StartLine)).ToList();
        var extents = BuildExtents(_file, streamed);
        var result = JobPreflight.Check(facts, _service.Limits, extents);

        if (!result.CanRun)
        {
            PreflightMessage = string.Join(Environment.NewLine, result.Blocks.Select(b => "• " + b));
            _status("Retomada bloqueada: " + result.Blocks[0]);
            return;
        }

        if (!ConfirmPreflight(result))
        {
            PreflightMessage = "";
            _status("Retomada cancelada.");
            return;
        }

        PreflightMessage = "";

        if (ToolZeroRequiredForNextJob)
        {
            if (!Confirm("O job anterior terminou. A fresa na pinça é a deste trecho, já zerada?" + Environment.NewLine
                         + Environment.NewLine + "Não: vá para a posição de troca, troque a fresa e zere com a bolacha."))
            {
                _status("Troque a ferramenta: Ir para troca → trocar → Zerar com a bolacha.");
                return;
            }

            ToolZeroRequiredForNextJob = false;
        }

        _jobCompleted = false;

        if (!ConfirmSpindleRunning())
        {
            _status("Retomada cancelada: ligue o spindle antes de fresar.");
            return;
        }

        if (!StillSafeToStart(extents)) return;

        if (plan.IsPlainRun)
        {
            // T1: ressincroniza os stops — a re-fresagem pode ter deixado os do plano dela.
            _service.SetToolStops(ToolChanges);

            _status(_service.RunLines(_lines)
                ? "Executando o G-code."
                : "Não foi possível iniciar: verifique a conexão e o arquivo.");
            return;
        }

        string? error = await _service.RunFromAsync(_lines, plan);

        _status(error is null ? $"Retomando da linha {RunFromStartLine}." : "Não retomou: " + error);
    }

    // ============================ Refresar mais fundo ============================

    /// <summary>The program as loaded (nominal depths), before any map correction.</summary>
    public Func<IReadOnlyList<string>?>? OriginalLines { get; set; }

    /// <summary>Applies the current height map to a program again; null when no map is applied.</summary>
    public Func<IReadOnlyList<string>, IReadOnlyList<string>?>? Relevel { get; set; }

    /// <summary>The deeper program went to the machine; the shell shows it in the preview.</summary>
    public event Action<GCodeFile>? DeepenedFileReady;

    private DeepenSession? _deepen;

    [ObservableProperty] private double deepenStepMm = 0.02;
    [ObservableProperty] private double deepenTipMm = 0.1;
    [ObservableProperty] private double deepenAngleDeg = 30;
    [ObservableProperty] private string deepenPreview = "Abra o isolamento para refresar mais fundo.";
    [ObservableProperty] private string deepenHistory = "";

    partial void OnDeepenStepMmChanged(double value) => UpdateDeepenPreview();
    partial void OnDeepenTipMmChanged(double value) => UpdateDeepenPreview();
    partial void OnDeepenAngleDegChanged(double value) => UpdateDeepenPreview();

    /// <summary>A new program was loaded: the deeper passes start over from its depth.</summary>
    public void ResetDeepen()
    {
        var original = OriginalLines?.Invoke();
        _deepen = original is null ? null : new DeepenSession(DeepenTransform.DeepestCut(original));
        DeepenHistory = _deepen is null ? "" : "Passadas: " + _deepen.History;
        UpdateDeepenPreview();
    }

    private double VWidth(double depth) =>
        Math.Max(0, DeepenTipMm) + 2 * Math.Abs(depth) * Math.Tan(Math.Clamp(DeepenAngleDeg, 1, 179) * Math.PI / 360);

    private void UpdateDeepenPreview()
    {
        if (_deepen is null || _deepen.BaseDepthMm <= 0)
        {
            DeepenPreview = "Abra o isolamento para refresar mais fundo.";
            return;
        }

        var pt = System.Globalization.CultureInfo.GetCultureInfo("pt-BR");
        double next = _deepen.NextDepth(DeepenStepMm);
        DeepenPreview = string.Format(pt,
            "Próxima passada: {0:0.00} → {1:0.00} mm · corte {2:0.000} → {3:0.000} mm (V {4:0.##} mm, {5:0}°). Zero e mapa continuam valendo.",
            _deepen.CurrentDepthMm, next, VWidth(_deepen.CurrentDepthMm), VWidth(next), DeepenTipMm, DeepenAngleDeg);
    }

    [RelayCommand]
    private void SetDeepenStep(string value)
    {
        if (double.TryParse(value, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out double step))
        {
            DeepenStepMm = step;
        }
    }

    [RelayCommand]
    private async Task RunDeepen()
    {
        if (ToolChangePending || ProgramPausePending || _service.IsStreaming)
        {
            _status("Termine o job ou a pausa antes de refresar.");
            return;
        }

        var original = OriginalLines?.Invoke();
        if (original is null || _deepen is null || _deepen.BaseDepthMm <= 0)
        {
            _status("Abra o G-code do isolamento antes de refresar.");
            return;
        }

        double step = Math.Abs(DeepenStepMm);
        if (step <= 0 || step > 0.3)
        {
            _status("O passo de refresar deve ficar entre 0 e 0,3 mm.");
            return;
        }

        IReadOnlyList<string> lines;
        try
        {
            lines = DeepenTransform.Apply(original, _deepen.ExtraFor(step));
            if (_heightMapApplied)
            {
                var levelled = Relevel?.Invoke(lines);
                if (levelled is null)
                {
                    _status("O mapa aplicado não pôde ser reaplicado; aplique o mapa de novo antes de refresar.");
                    return;
                }

                lines = levelled;
            }
        }
        catch (Exception ex) when (ex is InvalidOperationException or ArgumentOutOfRangeException)
        {
            _status("Não foi possível refresar: " + ex.Message);
            return;
        }

        var pt = System.Globalization.CultureInfo.GetCultureInfo("pt-BR");
        double next = _deepen.NextDepth(step);
        if (!Confirm(string.Format(pt,
                "Refresar o mesmo percurso mais fundo:{0}{0}• Profundidade acumulada: {1:0.00} → {2:0.00} mm{0}• Largura nova do corte: {3:0.000} mm{0}• Só o Z dos cortes muda; zero e mapa continuam{0}{0}Enviar?",
                Environment.NewLine, _deepen.CurrentDepthMm, next, VWidth(next))))
        {
            return;
        }

        var file = GCodeFile.FromList(lines);
        bool relative = _heightMapRelative;
        SetFile(file, heightMapApplied: _heightMapApplied, relativeMap: relative);
        DeepenedFileReady?.Invoke(file);

        bool wasRunning = _service.IsStreaming;
        await Run();
        if (_service.IsStreaming && !wasRunning)
        {
            _deepen.Record(step);
            DeepenHistory = "Passadas: " + _deepen.History;
            UpdateDeepenPreview();
        }
    }

    // ============================ Re-fresagem por área ============================

    /// <summary>Deslocamento de Z do mapa de altura (mm) na posição XY, quando há mapa aplicável.</summary>
    public Func<double, double, double>? SurfaceOffset { get; set; }

    [ObservableProperty] private double remillX1;
    [ObservableProperty] private double remillY1;
    [ObservableProperty] private double remillX2;
    [ObservableProperty] private double remillY2;
    [ObservableProperty] private double remillMargin = 0.5;
    [ObservableProperty] private double remillExtraDepth;
    [ObservableProperty] private double remillSafeZ = 5;
    [ObservableProperty] private string remillSummary = "Sem área selecionada.";

    private RemillPlan? _remillPlan;

    /// <summary>Copies the file's cutting bounds into the remill area: the whole board by default.</summary>
    [RelayCommand]
    private void RemillUseFileBounds()
    {
        if (_file is null)
        {
            RemillSummary = "Abra um G-code primeiro.";
            return;
        }

        var (min, max) = _file.CuttingBounds;
        RemillX1 = min.X;
        RemillY1 = min.Y;
        RemillX2 = max.X;
        RemillY2 = max.Y;
        PreviewRemill();
    }

    [RelayCommand]
    private void PreviewRemill()
    {
        var plan = BuildRemillPlan();
        _remillPlan = plan;

        RemillSummary = plan is null
            ? "Abra um G-code primeiro."
            : plan.CanRun
                ? $"{plan.Moves} movimentos · {plan.LengthMm:0.#} mm · Z até {plan.DeepestZ:0.###} mm"
                : plan.Problem ?? "Nada selecionado.";
    }

    private RemillPlan? BuildRemillPlan()
    {
        if (_file is null) return null;

        var area = RemillArea.FromCorners(RemillX1, RemillY1, RemillX2, RemillY2).Grow(RemillMargin);
        var options = new RemillOptions(SafeZ: RemillSafeZ, ExtraDepth: RemillExtraDepth);

        // Com o mapa aplicado o _file JÁ vem nivelado (Probe.Applied → SetFile(levelled)):
        // somar o SurfaceOffset de novo compensaria o relevo DUAS vezes — corte fundo demais
        // onde a placa afunda, raso demais onde ela sobe. Sem mapa aplicado o preflight
        // bloqueia o job de qualquer forma; a prévia não compensa.
        return RemillPlanner.Plan(_file, area, options, _heightMapApplied ? null : SurfaceOffset);
    }

    /// <summary>Runs only the cuts inside the chosen area, through the same preflight as a full job.</summary>
    [RelayCommand]
    private async Task RunRemill()
    {
        if (_file is null)
        {
            _status("Abra um G-code primeiro.");
            return;
        }

        // V6/T9 (auditoria 06/08): banners pendentes significam ferramenta errada no
        // mandril ou decisão ainda em aberto — re-fresar aqui passa pelo preflight com os
        // zeros intactos e mergulha com a fresa antiga.
        if (ToolChangePending || ProgramPausePending)
        {
            _status("Termine a troca ou a pausa antes de re-fresar.");
            return;
        }

        var plan = BuildRemillPlan() ?? RemillPlan.Failed("Nenhum G-code carregado.");
        _remillPlan = plan;

        if (!plan.CanRun)
        {
            PreflightMessage = plan.Problem ?? "Nada selecionado para re-fresar.";
            RemillSummary = PreflightMessage;
            return;
        }

        // C1 (artifacts/audit/05-core-review.md): o preflight valida os bounds do movimento que
        // o plano realmente emite — segmentos que cruzam a área saem inteiros, então podem passar
        // do retângulo selecionado.
        var extents = new JobExtents(
            HasMotion: true,
            MinX: plan.MinX,
            MinY: plan.MinY,
            MinZ: plan.DeepestZ,
            MaxX: plan.MaxX,
            MaxY: plan.MaxY,
            MaxZ: Math.Max(RemillSafeZ, 1),
            ConfirmableWarnings: Array.Empty<string>(),
            Lines: plan.Lines);

        var facts = _service.Facts(_heightMapApplied, heightMapComplete: _heightMapApplied);
        var result = JobPreflight.Check(facts, _service.Limits, extents);

        if (!result.CanRun)
        {
            PreflightMessage = string.Join(Environment.NewLine, result.Blocks.Select(b => "• " + b));
            _status("Re-fresagem bloqueada: " + result.Blocks[0]);
            return;
        }
        if (result.NeedsConfirmation)
        {
            string question = "Confirme antes de re-fresar:" + Environment.NewLine + Environment.NewLine
                + string.Join(Environment.NewLine, result.Confirmations.Select(c => "• " + c))
                + Environment.NewLine + Environment.NewLine + "Executar mesmo assim?";

            if (MessageBox.Show(question, "Pulsar: re-fresagem",
                    MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) != MessageBoxResult.Yes)
            {
                _status("Re-fresagem cancelada.");
                return;
            }
        }

        PreflightMessage = "";
        RemillSummary = $"{plan.Moves} movimentos · {plan.LengthMm:0.#} mm · Z até {plan.DeepestZ:0.###} mm";

        // A re-fresagem envia outra lista: sem reescanear, um índice daqui casa um M6 do arquivo
        // principal e mostra uma troca de ferramenta que não existe.
        _service.SetToolStops(ToolChangeMap.Scan(plan.Lines));
        _jobCompleted = false;

        if (!ConfirmSpindleRunning())
        {
            _status("Re-fresagem cancelada: ligue o spindle antes de fresar.");
            return;
        }

        await Task.CompletedTask;
        if (!StillSafeToStart(extents)) return;

        _status(_service.RunLines(plan.Lines)
            ? "Re-fresando a área selecionada."
            : "Não foi possível iniciar a re-fresagem.");
    }

    [RelayCommand]
    private void Stop()
    {
        _service.Stop();
        _heightMapApplied = false;
        HasHeightMap = false;
        _jobCompleted = false;

        // Sem limpar o pendente, o banner fica na tela depois do reset e "Trocar e continuar"
        // retomaria o arquivo sem homing e sem zero — o pior caminho possível.
        ToolChangePending = false;
        ToolChangeMessage = "";

        // V5 (auditoria 06): o mesmo vale para a pausa de programa — "Abortar" passava por
        // aqui e o banner ciano sobrevivia ao soft reset, com "Continuar" retomando o stream
        // sem homing, sem zero e sem preflight depois do $X.
        ProgramPausePending = false;
        ProgramPauseMessage = "";
        OnPropertyChanged(nameof(CanConfirmToolChange));

        _status("PARADA: desligue o spindle. Job interrompido. Os zeros e o mapa de altura foram invalidados: faça homing, zere e sonde antes do próximo job.");
    }
}
