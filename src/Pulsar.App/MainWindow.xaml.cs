using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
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
        ShowPage("file");
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);

        var handle = new WindowInteropHelper(this).Handle;
        int enabled = 1;
        DwmSetWindowAttribute(handle, 20, ref enabled, sizeof(int));
    }

    private void ShowPage(string name)
    {
        if (!_pages.TryGetValue(name, out var page))
        {
            page = name switch
            {
                "probe" => new ProbeView { DataContext = _viewModel.Probe },
                "machine" => new MachineView { DataContext = _viewModel.Machine },
                "settings" => new SettingsView { DataContext = _viewModel.Settings },
                _ => new FileView { DataContext = _viewModel.File },
            };

            _pages[name] = page;
        }

        ContentHost.Content = page;
    }
}
