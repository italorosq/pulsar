using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using coppercli.Core.Communication;
using coppercli.Core.Controllers;
using Pulsar.App.Controls;
using Pulsar.App.Services;
using Pulsar.App.ViewModels;
using Pulsar.App.Views;

namespace Pulsar.App;

public partial class MainWindow : Window
{
    private readonly MainViewModel _viewModel;
    private readonly Dictionary<string, UserControl> _pages = new();

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);

    public MainWindow(MainViewModel viewModel)
    {
        InitializeComponent();
        _viewModel = viewModel;
        DataContext = viewModel;

        viewModel.PageRequested += ShowPage;
        viewModel.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(MainViewModel.Mode)) ApplyMode();
        };

        ViewportHost.Content = new ViewportView { DataContext = viewModel };
        ShowPage(viewModel.CurrentStep);
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);

        var handle = new WindowInteropHelper(this).Handle;
        int enabled = 1;
        DwmSetWindowAttribute(handle, 20, ref enabled, sizeof(int));
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        // Fecha a serial antes da janela sumir; o OnExit do App é o segundo cinto de segurança.
        AppServices.Machine.Disconnect();
        base.OnClosing(e);
    }

    /// <summary>"Só gerar G-code" não tem máquina: a fila do job e o DRO saem da tela.</summary>
    private void ApplyMode()
    {
        bool cam = _viewModel.Mode == AppMode.Cam;
        QueueColumn.MinWidth = cam ? 0 : 220;
        QueueColumn.Width = new GridLength(cam ? 0 : 300);
        ReadoutRow.Height = new GridLength(cam ? 0 : 64);
    }

    private void ShowPage(string name)
    {
        if (name == "home") return;

        if (!_pages.TryGetValue(name, out var page))
        {
            page = name switch
            {
                "import" => new CamView(CamSection.Import) { DataContext = _viewModel.Cam },
                "layers" => new CamView(CamSection.Layers) { DataContext = _viewModel.Cam },
                "cam" => new CamView(CamSection.Cam) { DataContext = _viewModel.Cam },
                "plate" => new ProbeView { DataContext = _viewModel.Probe },
                "files" => new FileView { DataContext = _viewModel.File },
                "origin" => new OriginView { DataContext = _viewModel.Machine },
                "board" => new BoardView { DataContext = _viewModel.Board },
                "probe" => new ProbeView { DataContext = _viewModel.Probe },
                "mill" => new MillView { DataContext = _viewModel.Machine },
                "settings" => new SettingsView { DataContext = _viewModel.Settings },
                "level" => new LevelView { DataContext = _viewModel.Level },
                _ => new ConnectView { DataContext = _viewModel.Machine },
            };

            _pages[name] = page;
        }

        StepHost.Content = page;
    }

    /// <summary>Troca a vista do viewport por nome (top|iso|front) — usado pelo modo de captura.</summary>
    public void ApplyView(string name) => (ViewportHost.Content as ViewportView)?.SetView(name);

    private void OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        // Esc é a parada: vale até com o foco numa caixa de texto (comando manual, passo do jog).
        if (e.Key == Key.Escape)
        {
            ConfirmStop();
            e.Handled = true;
            return;
        }

        if (Keyboard.FocusedElement is TextBox) return;
        if ((Keyboard.Modifiers & (ModifierKeys.Control | ModifierKeys.Alt)) != 0) return;

        if (e.Key == Key.Space)
        {
            if (_viewModel.MachineState == PulseState.Running) _viewModel.Machine.PauseCommand.Execute(null);
            else if (_viewModel.MachineState == PulseState.Hold) _viewModel.Machine.ResumeCommand.Execute(null);

            e.Handled = true;
            return;
        }

        if (e.Key is >= Key.D1 and <= Key.D9)
        {
            double[] presets = { 0.01, 0.05, 0.1, 0.5, 1, 5, 10, 20, 50 };
            _viewModel.Machine.JogStep = presets[e.Key - Key.D1];
            e.Handled = true;
            return;
        }

        // P: zero da ferramenta com a bolacha (o assistente confirma antes de mover).
        if (e.Key == Key.P && _viewModel.CurrentStep is "plate" or "origin" or "mill")
        {
            _viewModel.Machine.PlateZeroCommand.Execute(null);
            e.Handled = true;
            return;
        }

        if (_viewModel.CurrentStep is not ("origin" or "mill" or "plate")) return;

        switch (e.Key)
        {
            case Key.W or Key.Up:
                _viewModel.Machine.JogYCommand.Execute("+");
                break;
            case Key.S or Key.Down:
                _viewModel.Machine.JogYCommand.Execute("-");
                break;
            case Key.A or Key.Left:
                _viewModel.Machine.JogXCommand.Execute("-");
                break;
            case Key.D or Key.Right:
                _viewModel.Machine.JogXCommand.Execute("+");
                break;
            case Key.Q or Key.PageUp:
                _viewModel.Machine.JogZCommand.Execute("+");
                break;
            case Key.E or Key.PageDown:
                _viewModel.Machine.JogZCommand.Execute("-");
                break;
            default:
                return;
        }

        e.Handled = true;
    }

    private void ConfirmStop()
    {
        // Segura a máquina ANTES de perguntar: com o diálogo aberto o job seguia cortando até a
        // segunda tecla. Feed hold é reversível; "Não" retoma só o que esta tecla segurou.
        // Com job em curso segura sempre: o status chega a cada poll e pode ainda dizer Idle no
        // começo do job ou entre linhas. Hold e cycle start numa máquina parada são inofensivos.
        var machine = AppServices.Machine.Machine;
        bool heldHere = machine is not null
            && (machine.Mode == Machine.OperatingMode.SendFile
                || MachineWait.GetActivity(machine) == MachineActivity.Running);
        if (heldHere) _viewModel.Machine.PauseCommand.Execute(null);

        var answer = MessageBox.Show(
            "Parar a máquina? O job será interrompido e os zeros de trabalho invalidados.",
            "Pulsar — parar",
            MessageBoxButton.YesNo,
            MessageBoxImage.Warning,
            MessageBoxResult.No);

        if (answer == MessageBoxResult.Yes) _viewModel.Machine.StopCommand.Execute(null);
        // Retoma só o que esta tecla segurou, e nunca depois de uma recusa da GRBL durante o
        // diálogo: o serviço trava a retomada nesse caso (ResumeLocked).
        else if (heldHere && !AppServices.Machine.ResumeLocked) _viewModel.Machine.ResumeCommand.Execute(null);
    }
}
