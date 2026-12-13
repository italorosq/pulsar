using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Media;
using System.Windows.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Pulsar.App.Controls;
using Pulsar.App.Services;
using coppercli.Core.Controllers;
using coppercli.Core.GCode;

namespace Pulsar.App.ViewModels;

public partial class StepItem : ObservableObject
{
    public required string Key { get; init; }
    public required string Label { get; init; }
    public required int Number { get; init; }

    [ObservableProperty] private bool isCurrent;
    [ObservableProperty] private bool isDone;
    [ObservableProperty] private string reason = "";

    public bool IsBlocked => !string.IsNullOrEmpty(Reason);

    partial void OnReasonChanged(string value) => OnPropertyChanged(nameof(IsBlocked));
}

public sealed record QueueItem(
    string Name,
    string Kind,
    string Meta,
    Brush Accent,
    string Bounds,
    string Tools,
    string CutLength,
    string RapidLength,
    string Depth,
    string Depths,
    string Phases,
    int WarningCount);

public partial class MainViewModel : ObservableObject
{
    private static readonly Dictionary<string, (string Title, string Hint)> StepText = new()
    {
        ["import"] = ("Importar", "Gerbers e furação: arquivos soltos, uma pasta ou o .zip do fabricante."),
        ["layers"] = ("Camadas", "Confirme a função de cada arquivo; a prévia mostra cada uma com sua cor."),
        ["plate"] = ("Placa & mapa", "Homing → localizar a placa → referência → mapear sem fresa → zerar com a bolacha."),
        ["connect"] = ("Máquina", "Porta, velocidade ou o simulador. Faça homing antes de qualquer rotina."),
        ["cam"] = ("CAM", "Um perfil por tarefa gera o G-code de cada etapa da sequência."),
        ["files"] = ("Arquivos", "Abra o G-code da etapa (gerado aqui ou externo)."),
        ["origin"] = ("Origem", "Zere X, Y e Z na posição da placa."),
        ["board"] = ("Duas faces", "Prepare, vire e alinhe a face da placa."),
        ["probe"] = ("Probe", "Sonde a superfície e aplique o mapa de altura."),
        ["mill"] = ("Fresar", "Spindle ligado à mão, job, troca de ferramenta e refresar mais fundo."),
        ["settings"] = ("Configurações", "Curso, origem e limites da máquina."),
    };

    public FileViewModel File { get; }
    public ProbeViewModel Probe { get; }
    public MachineViewModel Machine { get; }
    public BoardViewModel Board { get; }
    public SettingsViewModel Settings { get; }
    public CamViewModel Cam { get; }

    /// <summary>O5 (auditoria 09): coalesce a rajada de PropertyChanged/Changed num único
    /// refresh do shell a cada 200 ms, em vez de ~100-200 chamadas/s.</summary>
    private readonly DispatcherTimer _shellRefresh = new(DispatcherPriority.Background)
    {
        Interval = TimeSpan.FromMilliseconds(200),
    };

    public ObservableCollection<StepItem> Steps { get; } = new();
    public ObservableCollection<QueueItem> Queue { get; } = new();

    [ObservableProperty] private string currentStep = "connect";
    [ObservableProperty] private string currentStepTitle = "Conectar";
    [ObservableProperty] private string currentStepHint = "Porta, velocidade e perfil da máquina.";
    [ObservableProperty] private string statusMessage = "Pronto.";
    [ObservableProperty] private PulseState machineState = PulseState.Disconnected;
    [ObservableProperty] private double jobProgress;
    [ObservableProperty] private double feedSpeed;

    public event Action<string>? PageRequested;

    public MainViewModel()
    {
        File = new FileViewModel();
        Probe = new ProbeViewModel();
        Machine = new MachineViewModel(SetStatus);
        Board = new BoardViewModel();
        Settings = new SettingsViewModel();
        Cam = new CamViewModel();
        Cam.OpenRequested += path =>
        {
            _ = File.LoadPathAsync(path);
            CurrentStep = "files";
        };

        Settings.Saved += () =>
        {
            double limit = AppServices.Machine.Limits.ProbeMaxDepthMm;
            if (Machine.ProbeDepth > limit) Machine.ProbeDepth = limit;
            if (Probe.MaxDepth > limit) Probe.MaxDepth = limit;
        };

        // O re-mill usa o mesmo mapa que nivelou o G-code — mas só uma grade COMPLETA serve:
        // uma parcial (re-probe em andamento, mapa incompleto) faz InterpolateZ lançar e o
        // re-mill crashava o app (V1). Grade incompleta não compensa.
        Machine.SurfaceOffset = (x, y) => Probe.Grid is { HasCompleteData: true } grid
            ? grid.InterpolateZ(x, y)
            : 0;

        // A bolacha vai no ponto de referência do mapa (coordenadas de máquina da ponta da fresa).
        Machine.ReferenceMachineXY = () => Probe.Map is { } map ? (map.ReferenceX, map.ReferenceY) : null;

        // Linha de produção: uma barra fixa com as cinco etapas. Máquina, Origem, Arquivo, Duas faces
        // e Configurações são ferramentas do cabeçalho, acessíveis de qualquer etapa.
        Steps.Add(new StepItem { Key = "import", Label = "Importar", Number = 1 });
        Steps.Add(new StepItem { Key = "layers", Label = "Camadas", Number = 2 });
        Steps.Add(new StepItem { Key = "cam", Label = "CAM", Number = 3 });
        Steps.Add(new StepItem { Key = "plate", Label = "Placa & mapa", Number = 4 });
        Steps.Add(new StepItem { Key = "mill", Label = "Fresar", Number = 5 });

        Probe.Machine = Machine;
        Machine.OriginalLines = () => File.File?.GetGCode();
        Machine.Relevel = lines => Probe.Relevel(lines);
        Machine.DeepenedFileReady += file => File.SetLevelled(file);

        File.FileChanged += (_, file) =>
        {
            Probe.SetFile(file);
            Machine.SetFile(file);
            Machine.ResetDeepen();
            BuildQueue(file);
            SetStatus($"G-code carregado: {file.FileName}");
            RefreshSteps();
        };

        // T3/V12: nada de trocar arquivo com um job em curso — o stream ativo é o dono do
        // estado. S12: quando a carga falha, o Mill esquece o anterior.
        File.LoadGuard = () => AppServices.Machine.IsStreaming
            ? "Pare o job antes de trocar o arquivo."
            : null;

        File.LoadFailed += (name, reason) =>
        {
            if (AppServices.Machine.IsStreaming) return;
            Machine.ClearFile();
            SetStatus($"Falha ao abrir {name}: {reason}");
        };

        Probe.Applied += (_, levelled) =>
        {
            Machine.SetFile(levelled, heightMapApplied: true, relativeMap: Probe.Map is not null);
            File.SetLevelled(levelled);
            SetStatus("Mapa aplicado; o G-code corrigido está na prévia e pronto para executar.");
            RefreshSteps();
        };

        // A map dropped by the machine (new XY zero, homing, stop) takes the corrected preview with it.
        Machine.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(MachineViewModel.HasHeightMap) && !Machine.HasHeightMap)
            {
                File.SetLevelled(null);
            }
        };

        Probe.MapUpdated += RefreshSteps;
        Probe.PlacedFileReady += path => _ = File.LoadPathAsync(path);

        _shellRefresh.Tick += (_, _) =>
        {
            _shellRefresh.Stop();
            RefreshMachineState();
            RefreshSteps();
        };

        // O5 (auditoria 09): o DRO muda ~10 propriedades por status report e cada uma
        // disparava estes dois refreshes — com o Changed do serviço fazendo o mesmo de
        // novo, ~100-200 chamadas/s. Coalescido num timer de 200 ms.
        Machine.PropertyChanged += (_, _) => ScheduleShellRefresh();

        AppServices.Machine.Changed += OnServiceChanged;

        Cam.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName is nameof(CamViewModel.HasBoard) or nameof(CamViewModel.Summary)) RefreshSteps();
        };

        CurrentStep = "import";
        ApplyStep("import");
        RefreshSteps();
    }

    /// <summary>Label of the "advance" button: the next production step, or empty on the last.</summary>
    [ObservableProperty] private string nextStepLabel = "Avançar: Camadas";

    [ObservableProperty] private bool hasNextStep = true;

    [RelayCommand]
    private void NextStep()
    {
        int index = Steps.ToList().FindIndex(s => s.Key == CurrentStep);
        if (index >= 0 && index < Steps.Count - 1) CurrentStep = Steps[index + 1].Key;
        else if (index < 0) CurrentStep = Steps[0].Key;
    }

    [RelayCommand]
    private void Navigate(string key)
    {
        CurrentStep = key;
    }

    partial void OnCurrentStepChanged(string value)
    {
        ApplyStep(value);
        RefreshSteps();
        PageRequested?.Invoke(value);
    }

    private void ApplyStep(string key)
    {
        if (!StepText.TryGetValue(key, out var text))
        {
            text = ("Máquina", "");
        }

        CurrentStepTitle = text.Title;
        CurrentStepHint = text.Hint;

        int index = Steps.ToList().FindIndex(s => s.Key == key);
        HasNextStep = index < Steps.Count - 1;
        NextStepLabel = index < 0
            ? "Voltar ao fluxo: " + Steps[0].Label
            : HasNextStep ? "Avançar: " + Steps[index + 1].Label : "";
    }

    private void OnServiceChanged()
    {
        var dispatcher = Application.Current?.Dispatcher;
        if (dispatcher is null) return;

        dispatcher.BeginInvoke(ScheduleShellRefresh);
    }

    /// <summary>O5: reagrupa a rajada de PropertyChanged/Changed num único refresh a cada 200 ms.</summary>
    private void ScheduleShellRefresh()
    {
        _shellRefresh.Stop();
        _shellRefresh.Start();
    }

    private void RefreshMachineState()
    {
        var machine = AppServices.Machine.Machine;

        if (machine is null || !machine.Connected)
        {
            MachineState = PulseState.Disconnected;
            JobProgress = 0;
            FeedSpeed = 0;
            return;
        }

        MachineState = MachineWait.GetActivity(machine) switch
        {
            MachineActivity.Alarm => PulseState.Alarm,
            MachineActivity.Hold => PulseState.Hold,
            MachineActivity.Running => PulseState.Running,
            MachineActivity.Disconnected => PulseState.Disconnected,
            _ => PulseState.Idle,
        };

        JobProgress = Machine.JobProgress;
        FeedSpeed = Math.Clamp(Machine.FeedRate / 2500.0, 0, 1);
    }

    private void RefreshSteps()
    {
        bool connected = Machine.Connected;
        bool homed = Machine.IsHomed;
        bool zeroed = Machine.IsZeroAll;

        foreach (var step in Steps)
        {
            step.IsCurrent = step.Key == CurrentStep;

            switch (step.Key)
            {
                case "import":
                    step.IsDone = Cam.HasBoard || File.HasFile;
                    step.Reason = "";
                    break;

                case "layers":
                    step.IsDone = Cam.HasBoard && Cam.Layers.Any(l => l.File.Role != Pulsar.Core.Import.LayerRole.Ignore);
                    step.Reason = Cam.HasBoard ? "" : "Importe os Gerbers primeiro.";
                    break;

                case "cam":
                    step.IsDone = Cam.Outputs.Count > 0 || File.HasFile;
                    step.Reason = Cam.HasBoard || File.HasFile ? "" : "Importe os Gerbers ou abra um G-code.";
                    break;

                case "plate":
                    step.IsDone = Probe.HasMap && Machine.HasHeightMap && Machine.IsZeroZ;
                    step.Reason = !connected
                        ? "Conecte a máquina (cabeçalho → Máquina)."
                        : !homed ? "Faça homing." : "";
                    break;

                case "connect":
                    step.IsDone = connected;
                    step.Reason = "";
                    break;

                case "files":
                    step.IsDone = File.HasFile;
                    step.Reason = "";
                    break;

                case "origin":
                    step.IsDone = zeroed;
                    step.Reason = !connected
                        ? "Conecte a máquina."
                        : !homed
                            ? "Faça o homing antes de zerar."
                            : "";
                    break;

                case "probe":
                    step.IsDone = Probe.HasMap && Machine.HasHeightMap;
                    step.Reason = !File.HasFile
                        ? "Abra um G-code primeiro."
                        : !connected
                            ? "Conecte a máquina."
                            : "";
                    break;

                case "board":
                    step.IsDone = Board.IsAlignmentValid;
                    step.Reason = Board.Side == Pulsar.Core.Jobs.BoardSide.Bottom && !Board.BoardFlipped
                        ? "Confirme a placa virada."
                        : !Board.IsAlignmentValid
                            ? "Meça os dois fiduciais dentro da tolerância."
                            : "";
                    break;

                case "mill":
                    step.IsDone = false;
                    step.Reason = Machine.PreflightBlocked ? "O job está bloqueado: veja o motivo em Fresar." : "";
                    break;
            }
        }
    }

    private void BuildQueue(GCodeFile file)
    {
        Queue.Clear();

        Queue.Add(new QueueItem(
            file.FileName,
            KindOf(file.FileName),
            $"{file.Toolpath.Count} blocos · {file.TotalTime:hh\\:mm}",
            AccentOf(file.FileName),
            File.BoundsInfo,
            File.ToolsInfo,
            File.CutLengthInfo,
            File.RapidLengthInfo,
            File.DepthInfo,
            File.DepthsInfo,
            File.PhasesInfo,
            File.WarningCount));
    }

    private static string KindOf(string name)
    {
        string lower = name.ToLowerInvariant();

        if (lower.Contains("isol")) return "Isolamento";
        if (lower.Contains("drill") || lower.Contains("fura")) return "Furação";
        if (lower.Contains("contour") || lower.Contains("contorno") || lower.Contains("outline")) return "Contorno";

        return "Arquivo";
    }

    private static Brush AccentOf(string name)
    {
        string lower = name.ToLowerInvariant();
        string key = lower.Contains("isol") ? "Brush.Isolation"
            : lower.Contains("drill") || lower.Contains("fura") ? "Brush.Drill"
            : "Brush.Contour";

        return (Brush)(Application.Current?.TryFindResource(key) ?? Brushes.Gray);
    }

    private void SetStatus(string message) => StatusMessage = message;
}
