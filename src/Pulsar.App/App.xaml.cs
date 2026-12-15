using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Media.Media3D;
using System.Windows.Threading;
using Pulsar.App.Services;
using Pulsar.App.Themes;
using Pulsar.App.ViewModels;

namespace Pulsar.App;

public partial class App : Application
{
    private Mutex? _instanceMutex;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        // V13 (artifacts/audit/06-vm-review.md): uma exceção de comando (async void incluído)
        // não pode derrubar o app com a máquina em operação — o operador precisa da DRO e da
        // parada de emergência vivas para segurar o estado. O erro aparece; o app continua.
        DispatcherUnhandledException += (_, args) =>
        {
            MessageBox.Show(
                "Erro inesperado: " + args.Exception.Message + Environment.NewLine +
                Environment.NewLine +
                "O app continua aberto — confira o estado da máquina antes de prosseguir.",
                "Pulsar",
                MessageBoxButton.OK,
                MessageBoxImage.Error);

            args.Handled = true;
        };

        // Uma segunda instância disputaria COM7 com a primeira. O modo de captura
        // (--screenshot) é usado em auditorias e pode rodar ao lado de uma sessão normal.
        if (!e.Args.Contains("--screenshot"))
        {
            _instanceMutex = new Mutex(true, @"Local\Pulsar.App.SingleInstance", out bool createdNew);

            if (!createdNew)
            {
                _instanceMutex.Dispose();
                _instanceMutex = null;
                MessageBox.Show(
                    "O Pulsar já está aberto. Feche a outra janela antes de abrir de novo.",
                    "Pulsar",
                    MessageBoxButton.OK,
                    MessageBoxImage.Information);
                Shutdown();
                return;
            }
        }

        // O viewport 3D abre preto em alguns drivers (o caminho por hardware do HelixToolkit falha
        // sem erro) — e RenderOptions.ProcessRenderMode é do PROCESSO inteiro, não só do
        // viewport: com SoftwareOnly a UI toda (DRO, cards, PulseLine) rasteriza na CPU.
        // SP3 (artifacts/audit/09-perf-review.md): Auto desenha um triângulo de teste e mede
        // o pixel; PULSAR_GPU=1/0 força; a escolha persiste nas Configurações.
        string env = Environment.GetEnvironmentVariable("PULSAR_GPU") ?? "";
        string mode = env switch
        {
            "1" => "gpu",
            "0" => "software",
            _ => SettingsViewModel.NormalizeRenderMode(SettingsViewModel.LoadOrDefault().RenderMode),
        };

        bool gpu = mode switch
        {
            "gpu" => true,
            "software" => false,
            _ => HardwareViewportRenders(),
        };

        RenderOptions.ProcessRenderMode = gpu ? RenderMode.Default : RenderMode.SoftwareOnly;

        ThemePalette.Current.Apply(ThemePalette.LoadSaved());

        var viewModel = new MainViewModel();
        var window = new MainWindow(viewModel);
        MainWindow = window;
        window.Show();

        string? file = null;
        string? page = null;
        string? screenshot = null;
        string? size = null;
        string? pgrid = null;
        string? camImport = null;
        string? view = null;
        int? toolStop = null;
        bool programPause = false;
        string? startPath = null;
        string? levelMap = null;
        bool simulate = false;

        for (int i = 0; i < e.Args.Length; i++)
        {
            if (e.Args[i] == "--file" && i + 1 < e.Args.Length)
            {
                file = e.Args[++i];
            }
            else if (e.Args[i] == "--cam" && i + 1 < e.Args.Length)
            {
                camImport = e.Args[++i];
            }
            else if (e.Args[i] == "--pgrid" && i + 1 < e.Args.Length)
            {
                pgrid = e.Args[++i];
            }
            else if (e.Args[i] == "--view" && i + 1 < e.Args.Length)
            {
                view = e.Args[++i];
            }
            else if (e.Args[i] == "--toolstop" && i + 1 < e.Args.Length)
            {
                if (int.TryParse(e.Args[++i], out int index)) toolStop = index;
            }
            else if (e.Args[i] == "--mode" && i + 1 < e.Args.Length)
            {
                startPath = e.Args[++i];
            }
            else if (e.Args[i] == "--level-map" && i + 1 < e.Args.Length)
            {
                levelMap = e.Args[++i];
            }
            else if (e.Args[i] == "--sim")
            {
                simulate = true;
            }
            else if (e.Args[i] == "--progpause")
            {
                programPause = true;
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

        // Sem argumentos o app abre na tela inicial; os ganchos caem no caminho PCB.
        page ??= file is not null ? "plate" : camImport is not null || pgrid is not null ? "import" : null;
        if (startPath is not null) viewModel.StartPathCommand.Execute(startPath);
        else if (page is not null and not "home") viewModel.StartPathCommand.Execute("pcb");

        page = page switch
        {
            "probe" => "plate",
            "file" => "files",
            "machine" => "mill",
            _ => page,
        };

        if (size is not null) ApplySize(window, size);
        if (file is not null) viewModel.File.LoadPath(file);
        if (pgrid is not null) viewModel.Probe.LoadMapPath(pgrid);
        if (camImport is not null) viewModel.Cam.Import(new[] { camImport });
        if (levelMap is not null)
        {
            viewModel.Level.UseMap(levelMap);
            if (file is not null) viewModel.Level.ApplyCommand.Execute(null);
        }
        if (simulate) viewModel.Machine.SimulateCommand.Execute(null);
        if (page is not null) viewModel.NavigateCommand.Execute(page);

        // Gancho de captura: mostra o banner de troca de ferramenta sem máquina conectada.
        if (toolStop is int stopIndex)
        {
            var stop = viewModel.Machine.ToolChanges.FirstOrDefault(t => t.LineIndex == stopIndex)
                       ?? new Pulsar.Core.Jobs.ToolStop(stopIndex, 1, $"T1 (linha {stopIndex + 1})");

            viewModel.Machine.ShowToolChangeForCapture(stop.ToolNumber, stop.LineIndex);
        }

        if (programPause) viewModel.Machine.ShowProgramPauseForCapture(0);

        if (screenshot is not null) Capture(window, screenshot, view);
    }

    protected override void OnExit(ExitEventArgs e)
    {
        // O worker serial é uma thread foreground: sem soltar a porta aqui, fechar a janela
        // deixa o processo vivo segurando COM7, e a próxima conexão recebe "porta em uso".
        AppServices.Machine.Dispose();

        if (_instanceMutex is not null)
        {
            try { _instanceMutex.ReleaseMutex(); } catch (ApplicationException) { /* not owner */ }
            _instanceMutex.Dispose();
            _instanceMutex = null;
        }

        base.OnExit(e);
    }

    /// <summary>
    /// SP3 (artifacts/audit/09-perf-review.md): desenha um triângulo num Viewport3D fora de
    /// qualquer janela e confere o pixel central. Drivers com o bug da tela preta deixam a
    /// cena vazia (tudo preto) mesmo com geometria e luz — nesses o app cai para SoftwareOnly
    /// na própria inicialização, em vez de condenar todo o processo por padrão.
    /// </summary>
    private static bool HardwareViewportRenders()
    {
        try
        {
            var viewport = new Viewport3D { Width = 32, Height = 32 };

            var mesh = new MeshGeometry3D();
            mesh.Positions.Add(new Point3D(-1, -1, 0));
            mesh.Positions.Add(new Point3D(1, -1, 0));
            mesh.Positions.Add(new Point3D(0, 1, 0));
            mesh.TriangleIndices.Add(0);
            mesh.TriangleIndices.Add(1);
            mesh.TriangleIndices.Add(2);

            var group = new Model3DGroup();
            group.Children.Add(new DirectionalLight(Colors.White, new Vector3D(0, 0, -1)));
            group.Children.Add(new GeometryModel3D(mesh, new DiffuseMaterial(Brushes.Lime)));

            viewport.Children.Add(new ModelVisual3D { Content = group });
            viewport.Camera = new PerspectiveCamera
            {
                Position = new Point3D(0, 0, 5),
                LookDirection = new Vector3D(0, 0, -1),
                UpDirection = new Vector3D(0, 1, 0),
                FieldOfView = 60,
            };

            viewport.Measure(new Size(32, 32));
            viewport.Arrange(new Rect(0, 0, 32, 32));
            viewport.UpdateLayout();

            var bitmap = new RenderTargetBitmap(32, 32, 96, 96, PixelFormats.Pbgra32);
            bitmap.Render(viewport);
            bitmap.Freeze();

            var pixel = new byte[4];
            bitmap.CopyPixels(new Int32Rect(16, 16, 1, 1), pixel, 4, 0);

            // Pbgra32 = BGRA; o interior do triângulo cobre o centro: sem verde dominante,
            // o driver não pintou a cena.
            return pixel[1] > 32 && pixel[1] > pixel[0] && pixel[1] > pixel[2];
        }
        catch
        {
            // Sem GPU acessível (driver em VM, sessão remota): o software sempre aparece.
            return false;
        }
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
    /// <summary>Renders the window to a PNG; used by the layout audit at several sizes and DPIs.</summary>
    private async void Capture(Window window, string path, string? view = null)
    {
        await Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
        await Task.Delay(900);

        // A vista só pode ser trocada depois do layout: antes disso a cena ainda tem o tamanho default.
        if (view is not null && window is MainWindow main)
        {
            main.ApplyView(view);
            await Task.Delay(300);
        }

        var dpi = VisualTreeHelper.GetDpi(window);
        int width = (int)Math.Round(window.ActualWidth * dpi.DpiScaleX);
        int height = (int)Math.Round(window.ActualHeight * dpi.DpiScaleY);

        var bitmap = new RenderTargetBitmap(width, height, 96 * dpi.DpiScaleX, 96 * dpi.DpiScaleY, PixelFormats.Pbgra32);
        bitmap.Render(window);

        var encoder = new PngBitmapEncoder();
        // O tamanho da janela inclui a moldura do Windows, que o render não desenha: recorta a área útil.
        BitmapSource image = bitmap;
        if (window.Content is FrameworkElement content)
        {
            image = new CroppedBitmap(bitmap, new Int32Rect(0, 0,
                Math.Min(width, (int)Math.Round(content.ActualWidth * dpi.DpiScaleX)),
                Math.Min(height, (int)Math.Round(content.ActualHeight * dpi.DpiScaleY))));
        }

        encoder.Frames.Add(BitmapFrame.Create(image));

        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        await using (var stream = File.Create(path))
        {
            encoder.Save(stream);
        }

        Shutdown();
    }
}
