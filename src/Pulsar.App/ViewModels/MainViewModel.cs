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
        ["connect"] = ("Conectar", "Porta, velocidade e perfil da máquina."),
        ["cam"] = ("Camadas e CAM", "Importe os Gerbers, confirme as camadas e gere o G-code por perfil."),
        ["files"] = ("Arquivos", "Abra o G-code da etapa (gerado aqui ou externo)."),
        ["origin"] = ("Origem", "Zere X, Y e Z na posição da placa."),
        ["board"] = ("Duas faces", "Prepare, vire e alinhe a face da placa."),
        ["probe"] = ("Probe", "Sonde a superfície e aplique o mapa de altura."),
        ["mill"] = ("Fresar", "Execute o job, pause, retome e ajuste o Z."),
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

        Steps.Add(new StepItem { Key = "connect", Label = "Conectar", Number = 1 });
        Steps.Add(new StepItem { Key = "cam", Label = "CAM", Number = 2 });
        Steps.Add(new StepItem { Key = "files", Label = "Arquivos", Number = 3 });
        Steps.Add(new StepItem { Key = "origin", Label = "Origem", Number = 4 });
        Steps.Add(new StepItem { Key = "board", Label = "Duas faces", Number = 5 });
        Steps.Add(new StepItem { Key = "probe", Label = "Probe", Number = 6 });
        Steps.Add(new StepItem { Key = "mill", Label = "Fresar", Number = 7 });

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

        ApplyStep("connect");
        RefreshSteps();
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
            text = ("Conectar", "");
        }

        CurrentStepTitle = text.Title;
        CurrentStepHint = text.Hint;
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
