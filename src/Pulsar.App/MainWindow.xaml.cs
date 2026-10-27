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

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);

        // Ask the compositor for a dark title bar, so the frame matches the app.
        var handle = new WindowInteropHelper(this).Handle;
        int enabled = 1;
        DwmSetWindowAttribute(handle, 20, ref enabled, sizeof(int));
    }

    public MainWindow(MainViewModel viewModel)
    {
        InitializeComponent();
        _viewModel = viewModel;
        DataContext = viewModel;

        viewModel.PageRequested += ShowPage;
        viewModel.Cam.JobReady += (_, job) =>
        {
            viewModel.Preview.Job = job.Job;
            viewModel.Machine.SetJob(job.Job);
        };

        ShowPage("import");
    }

    private void ShowPage(string name)
    {
        if (!_pages.TryGetValue(name, out var page))
        {
            page = name switch
            {
                "cam" => new CamView { DataContext = _viewModel.Cam },
                "preview" => new PreviewView { DataContext = _viewModel.Preview },
                "machine" => new MachineView { DataContext = _viewModel.Machine },
                "settings" => new SettingsView { DataContext = _viewModel.Settings },
                _ => new ImportView { DataContext = _viewModel.Import },
            };

            _pages[name] = page;
        }

        ContentHost.Content = page;
    }
}


