using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Media3D;
using System.Windows.Threading;
using HelixToolkit.Wpf;
using Pulsar.App.ViewModels;

namespace Pulsar.App.Views;

/// <summary>
/// The 3D scene: the board as a slab with its top face on Z=0, the work grid, the job toolpath and
/// the tool marker. Coordinates are work coordinates, so the G-code reads as it is.
/// </summary>
public partial class ViewportView : UserControl
{
    private const double BoardThickness = 1.6;
    private const double TravelDashMm = 1.6;
    private const double TravelGapMm = 1.4;

    private readonly List<Visual3D> _scene = new();

    private MainViewModel? _viewModel;
    private LinesVisual3D? _tool;
    private double _minX;
    private double _minY;
    private double _width = 100;
    private double _height = 80;
    private bool _fitPending = true;

    public ViewportView()
    {
        InitializeComponent();

        DataContextChanged += (_, _) => Attach();
        Loaded += (_, _) => TryFit();
        SizeChanged += (_, _) => TryFit();
        Unloaded += (_, _) => Detach();
    }

    private void Attach()
    {
        Detach();

        _viewModel = DataContext as MainViewModel;

        if (_viewModel is null)
        {
            BuildScene();
            return;
        }

        _viewModel.File.PropertyChanged += OnFileChanged;
        _viewModel.Machine.PropertyChanged += OnMachineChanged;

        BuildScene();
    }

    private void Detach()
    {
        if (_viewModel is null) return;

        _viewModel.File.PropertyChanged -= OnFileChanged;
        _viewModel.Machine.PropertyChanged -= OnMachineChanged;
        _viewModel = null;
    }

    private void OnFileChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName != nameof(FileViewModel.Segments)) return;

        // The queue (and its process colour) is rebuilt after the file event, so the scene waits
        // for the dispatcher to drain.
        Dispatcher.BeginInvoke(BuildScene, DispatcherPriority.Background);
    }

    private void OnMachineChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(MachineViewModel.PosX)
            or nameof(MachineViewModel.PosY)
            or nameof(MachineViewModel.PosZ))
        {
            UpdateTool();
        }
    }

    private void BuildScene()
    {
        foreach (var visual in _scene) Viewport.Children.Remove(visual);
        _scene.Clear();

        var segments = _viewModel?.File.Segments ?? Array.Empty<MotionLine>();

        if (segments.Count > 0)
        {
            _minX = segments.Min(s => Math.Min(s.A.X, s.B.X));
            _minY = segments.Min(s => Math.Min(s.A.Y, s.B.Y));
            _width = Math.Max(1, segments.Max(s => Math.Max(s.A.X, s.B.X)) - _minX);
            _height = Math.Max(1, segments.Max(s => Math.Max(s.A.Y, s.B.Y)) - _minY);
        }
        else
        {
            _minX = 0;
            _minY = 0;
            _width = 100;
            _height = 80;
        }
        Add(Board());
        Add(Grid());
        Add(Outline());
        Add(Tracks(segments));

        _tool = ToolMarker();
        Add(_tool);
        UpdateTool();
        SetIso();
    }

    private void Add(Visual3D visual)
    {
        _scene.Add(visual);
        Viewport.Children.Add(visual);
    }

    private BoxVisual3D Board() => new()
    {
        Center = new Point3D(_width / 2, _height / 2, -BoardThickness / 2),
        Length = _width,
        Width = _height,
        Height = BoardThickness,
        Material = new DiffuseMaterial(new SolidColorBrush(ThemeColor("Brush.Bg2", Color.FromRgb(0x12, 0x32, 0x2A)))),
    };

    private LinesVisual3D Grid()
    {
        var lines = new LinesVisual3D
        {
            Color = ThemeColor("Color.Line", Color.FromRgb(0x24, 0x40, 0x2F)),
            Thickness = 1,
        };

        double step = 10;

        for (double x = 0; x <= _width; x += step)
        {
            lines.Points.Add(new Point3D(x, 0, 0.01));
            lines.Points.Add(new Point3D(x, _height, 0.01));
        }

        for (double y = 0; y <= _height; y += step)
        {
            lines.Points.Add(new Point3D(0, y, 0.01));
            lines.Points.Add(new Point3D(_width, y, 0.01));
        }

        return lines;
    }

    private LinesVisual3D Outline()
    {
        var outline = new LinesVisual3D
        {
            Color = ThemeColor("Color.Isolation", Color.FromRgb(0x5E, 0xE6, 0xE0)),
            Thickness = 1.5,
        };

        outline.Points.Add(new Point3D(0, 0, 0.02));
        outline.Points.Add(new Point3D(_width, 0, 0.02));
        outline.Points.Add(new Point3D(_width, _height, 0.02));
        outline.Points.Add(new Point3D(0, _height, 0.02));
        outline.Points.Add(new Point3D(0, 0, 0.02));

        return outline;
    }

    private LinesVisual3D Tracks(IReadOnlyList<MotionLine> segments)
    {
        var cuts = new LinesVisual3D
        {
            Color = ProcessColor(),
            Thickness = 1.4,
        };

        var travel = new LinesVisual3D
        {
            Color = ThemeColor("Color.LineHi", Color.FromRgb(0x35, 0x5A, 0x44)),
            Thickness = 1,
        };

        foreach (var segment in segments)
        {
            if (segment.Cut)
            {
                cuts.Points.Add(ToPoint(segment.A));
                cuts.Points.Add(ToPoint(segment.B));
            }
            else
            {
                AddDashed(travel, segment.A, segment.B);
            }
        }

        if (cuts.Points.Count == 0 && travel.Points.Count == 0)
        {
            return cuts;
        }

        // A single visual per layer: the geometry is built once per file and then left alone.
        Viewport.Children.Add(travel);
        _scene.Add(travel);

        return cuts;
    }

    private void AddDashed(LinesVisual3D lines, Point a, Point b)
    {
        double dx = b.X - a.X;
        double dy = b.Y - a.Y;
        double length = Math.Sqrt(dx * dx + dy * dy);

        if (length < 1e-6) return;

        double ux = dx / length;
        double uy = dy / length;

        for (double at = 0; at < length; at += TravelDashMm + TravelGapMm)
        {
            double end = Math.Min(length, at + TravelDashMm);
            lines.Points.Add(ToPoint(new Point(a.X + ux * at, a.Y + uy * at)));
            lines.Points.Add(ToPoint(new Point(a.X + ux * end, a.Y + uy * end)));
        }
    }

    private LinesVisual3D ToolMarker()
    {
        var marker = new LinesVisual3D
        {
            Color = ThemeColor("Color.Gold", Color.FromRgb(0xD9, 0xA9, 0x3E)),
            Thickness = 1.5,
        };

        return marker;
    }

    private void UpdateTool()
    {
        if (_tool is null) return;

        _tool.Points.Clear();

        double x = (_viewModel?.Machine.PosX ?? 0) - _minX;
        double y = (_viewModel?.Machine.PosY ?? 0) - _minY;
        double z = Math.Clamp(_viewModel?.Machine.PosZ ?? 30, 0, 60);

        _tool.Points.Add(new Point3D(x, y, z + 25));
        _tool.Points.Add(new Point3D(x, y, z));

        double radius = 2.5;

        for (int i = 0; i <= 48; i++)
        {
            double angle = i * Math.PI * 2 / 48;
            _tool.Points.Add(new Point3D(x + radius * Math.Cos(angle), y + radius * Math.Sin(angle), 0.05));
        }
    }

    private Point3D ToPoint(Point p) => new(p.X - _minX, p.Y - _minY, 0.05);

    private Color ProcessColor()
    {
        if (_viewModel?.Queue.Count > 0 && _viewModel.Queue[0].Accent is SolidColorBrush brush)
        {
            return brush.Color;
        }

        return ThemeColor("Color.Isolation", Color.FromRgb(0x5E, 0xE6, 0xE0));
    }

    private Color ThemeColor(string key, Color fallback) =>
        TryFindResource(key) is SolidColorBrush brush ? brush.Color : fallback;

    private void OnTop(object sender, RoutedEventArgs e)
    {
        Viewport.Camera = new OrthographicCamera(
            new Point3D(_width / 2, _height / 2, Math.Max(_width, _height) * 1.8),
            new Vector3D(0, 0, -1), new Vector3D(0, 1, 0), 1);
        RequestFit();
    }

    private void OnIso(object sender, RoutedEventArgs e) => SetIso();

    private void OnFront(object sender, RoutedEventArgs e)
    {
        Viewport.Camera = new PerspectiveCamera(
            new Point3D(_width / 2, -Math.Max(_width, _height) * 1.6, _height / 2),
            new Vector3D(0, 1, 0), new Vector3D(0, 0, 1), 45);
        RequestFit();
    }

    private void OnFit(object sender, RoutedEventArgs e) => RequestFit();

    private void SetIso()
    {
        double span = Math.Max(_width, _height);

        Viewport.Camera = new PerspectiveCamera(
            new Point3D(_width / 2 - span * 0.9, _height / 2 - span * 1.2, span * 1.3),
            new Vector3D(span * 0.9, span * 1.2, -span * 1.3),
            new Vector3D(0, 0, 1), 45);
        RequestFit();
    }

    private void RequestFit()
    {
        _fitPending = true;
        TryFit();
    }

    /// <summary>Frames the scene once the viewport has a size; ZoomExtents before layout frames nothing.</summary>
    private void TryFit()
    {
        if (!_fitPending || !IsLoaded || ActualWidth < 10 || ActualHeight < 10) return;

        _fitPending = false;
        Viewport.ZoomExtents(0);
    }
}
