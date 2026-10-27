using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Pulsar.App.ViewModels;

namespace Pulsar.App;

public partial class App : Application
{
    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        var viewModel = new MainViewModel();
        var window = new MainWindow(viewModel);
        MainWindow = window;
        window.Show();

        string? file = null;
        string page = "connect";
        string? screenshot = null;
        string? size = null;

        for (int i = 0; i < e.Args.Length; i++)
        {
            if (e.Args[i] == "--file" && i + 1 < e.Args.Length)
            {
                file = e.Args[++i];
                page = "probe";
            }
            else if (e.Args[i] == "--page" && i + 1 < e.Args.Length)
            {
                page = e.Args[++i];
            }
            else if (e.Args[i] == "--screenshot" && i + 1 < e.Args.Length)
            {
                screenshot = e.Args[++i];
            }
            else if (e.Args[i] == "--size" && i + 1 < e.Args.Length)
            {
                size = e.Args[++i];
            }
        }

        page = page switch
        {
            "file" => "files",
            "machine" => "mill",
            _ => page,
        };

        if (size is not null) ApplySize(window, size);
        if (file is not null) viewModel.File.LoadPath(file);
        viewModel.NavigateCommand.Execute(page);

        if (screenshot is not null) Capture(window, screenshot);
    }

    private static void ApplySize(Window window, string size)
    {
        var parts = size.Split('x');
        if (parts.Length != 2) return;
        if (!double.TryParse(parts[0], out double width) || !double.TryParse(parts[1], out double height)) return;

        window.Width = width;
        window.Height = height;
        window.WindowStartupLocation = WindowStartupLocation.Manual;
        window.Left = 0;
        window.Top = 0;
    }

    /// <summary>Renders the window to a PNG; used by the layout audit at several sizes and DPIs.</summary>
    private async void Capture(Window window, string path)
    {
        await Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
        await Task.Delay(900);

        var dpi = VisualTreeHelper.GetDpi(window);
        int width = (int)Math.Round(window.ActualWidth * dpi.DpiScaleX);
        int height = (int)Math.Round(window.ActualHeight * dpi.DpiScaleY);

        var bitmap = new RenderTargetBitmap(width, height, 96 * dpi.DpiScaleX, 96 * dpi.DpiScaleY, PixelFormats.Pbgra32);
        bitmap.Render(window);

        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));

        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        await using (var stream = File.Create(path))
        {
            encoder.Save(stream);
        }

        Shutdown();
    }
}
