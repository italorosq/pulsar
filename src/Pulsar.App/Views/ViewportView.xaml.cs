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
/// Top-down CAM view by default, with an optional exaggerated 3D view. Rapid, feed, arc and cut
/// geometry are separate so the board and the actual work do not collapse into one indistinct mesh.
/// </summary>
public partial class ViewportView : UserControl
{
    private const double BoardThicknessMm = 1.6;

    private readonly Dictionary<string, List<Visual3D>> _layers = new(StringComparer.Ordinal);
    private readonly Dictionary<string, bool> _layerVisibility = new(StringComparer.Ordinal)
    {
        ["board"] = true,
        ["grid"] = true,
        ["axes"] = true,
        ["cuts"] = true,
        ["rapids"] = true,
        ["tool"] = true,
    };

    private readonly DispatcherTimer _progressTimer;
    private MainViewModel? _viewModel;
    private IReadOnlyList<MotionSegment> _segments = Array.Empty<MotionSegment>();
    private LinesVisual3D? _toolMarker;

    private double _sceneMinX;
    private double _sceneMinY;
    private double _width = 100;
    private double _height = 80;
    private double _gridStep = 10;
    private double _zExaggeration = 10;
    private bool _topView = true;
    private bool _fitPending = true;
    private bool _pathRefreshPending;

    public ViewportView()
    {
        InitializeComponent();

        _progressTimer = new DispatcherTimer(DispatcherPriority.Render)
        {
            Interval = TimeSpan.FromMilliseconds(180),
        };
        _progressTimer.Tick += (_, _) =>
        {
            _progressTimer.Stop();
            _pathRefreshPending = false;
            UpdatePathLayers();
            UpdateToolMarker();
        };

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
        _segments = _viewModel.File.Segments;
        BuildScene();
    }

    private void Detach()
    {
        if (_viewModel is not null)
        {
            _viewModel.File.PropertyChanged -= OnFileChanged;
            _viewModel.Machine.PropertyChanged -= OnMachineChanged;
        }

        _progressTimer.Stop();
        _viewModel = null;
    }

    private void OnFileChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName != nameof(FileViewModel.Segments)) return;

        // Queue/process metadata is updated in the same file-load event; rebuild after that event.
        Dispatcher.BeginInvoke(() =>
        {
            _segments = _viewModel?.File.Segments ?? Array.Empty<MotionSegment>();
            BuildScene();
        }, DispatcherPriority.Background);
    }

    private void OnMachineChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(MachineViewModel.VisualLine)
            or nameof(MachineViewModel.ProgressActive)
            or nameof(MachineViewModel.PreviewActive)
            or nameof(MachineViewModel.Connected)
            or nameof(MachineViewModel.PosX)
            or nameof(MachineViewModel.PosY)
            or nameof(MachineViewModel.PosZ))
        {
            ScheduleProgressRefresh();
        }
    }

    private void ScheduleProgressRefresh()
    {
        _pathRefreshPending = true;
        if (!_progressTimer.IsEnabled) _progressTimer.Start();
    }

    private void BuildScene()
    {
        ClearScene();
        CalculateBounds();

        AddVisual("board", Board());
        AddVisual("grid", Grid());
        AddVisual("board", Outline());
        AddVisual("axes", Axes());

        _toolMarker = ToolMarker();
        AddVisual("tool", _toolMarker);

        UpdatePathLayers();
        UpdateToolMarker();
        SetTop();
    }

    private void CalculateBounds()
    {
        if (_segments.Count == 0)
        {
            _sceneMinX = -5;
            _sceneMinY = -5;
            _width = 110;
            _height = 90;
            _gridStep = 10;
            return;
        }

        double minX = _segments.Min(s => Math.Min(s.Start.X, s.End.X));
        double minY = _segments.Min(s => Math.Min(s.Start.Y, s.End.Y));
        double maxX = _segments.Max(s => Math.Max(s.Start.X, s.End.X));
        double maxY = _segments.Max(s => Math.Max(s.Start.Y, s.End.Y));

        // Include work zero in the view and add visual breathing room around the toolpath.
        minX = Math.Min(0, minX);
        minY = Math.Min(0, minY);
        maxX = Math.Max(0, maxX);
        maxY = Math.Max(0, maxY);

        double rawWidth = Math.Max(1, maxX - minX);
        double rawHeight = Math.Max(1, maxY - minY);
        double margin = Math.Clamp(Math.Max(rawWidth, rawHeight) * 0.05, 2, 10);

        _sceneMinX = minX - margin;
        _sceneMinY = minY - margin;
        _width = rawWidth + margin * 2;
        _height = rawHeight + margin * 2;
        _gridStep = NiceGridStep(Math.Max(_width, _height));
    }

    private void ClearScene()
    {
        foreach (var visuals in _layers.Values)
        {
            foreach (var visual in visuals) Viewport.Children.Remove(visual);
        }

        _layers.Clear();
        _toolMarker = null;
    }

    private void AddVisual(string layer, Visual3D visual)
    {
        if (!_layers.TryGetValue(layer, out var visuals))
        {
            visuals = new List<Visual3D>();
            _layers.Add(layer, visuals);
        }

        visuals.Add(visual);
        if (_layerVisibility.GetValueOrDefault(layer, true)) Viewport.Children.Add(visual);
    }

    private void ClearLayer(string layer)
    {
        if (!_layers.TryGetValue(layer, out var visuals)) return;
        foreach (var visual in visuals) Viewport.Children.Remove(visual);
        visuals.Clear();
    }

    private void SetLayerVisibility(string layer, bool visible)
    {
        _layerVisibility[layer] = visible;
        if (!_layers.TryGetValue(layer, out var visuals)) return;

        foreach (var visual in visuals)
        {
            bool shown = Viewport.Children.Contains(visual);
            if (visible && !shown) Viewport.Children.Add(visual);
            else if (!visible && shown) Viewport.Children.Remove(visual);
        }
    }

    private BoxVisual3D Board()
    {
        return new BoxVisual3D
        {
            Center = new Point3D(_width / 2, _height / 2, -BoardThicknessMm / 2),
            Length = _width,
            Width = _height,
            Height = BoardThicknessMm,
            Material = new DiffuseMaterial(new SolidColorBrush(Color.FromRgb(0x0B, 0x1C, 0x13))),
        };
    }

    private LinesVisual3D Grid()
    {
        var gridColor = ThemeColor("Color.Line", Color.FromRgb(0x24, 0x40, 0x2F));
        gridColor.A = 105;
        var lines = NewLines(gridColor, 0.65);

        for (double x = 0; x <= _width + 1e-6; x += _gridStep)
        {
            lines.Points.Add(new Point3D(x, 0, 0.006));
            lines.Points.Add(new Point3D(x, _height, 0.006));
        }

        for (double y = 0; y <= _height + 1e-6; y += _gridStep)
        {
            lines.Points.Add(new Point3D(0, y, 0.006));
            lines.Points.Add(new Point3D(_width, y, 0.006));
        }

        return lines;
    }

    private LinesVisual3D Outline()
    {
        var lines = NewLines(ThemeColor("Color.LineHi", Color.FromRgb(0x35, 0x5A, 0x44)), 1.3);
        AddLoop(lines, new[]
        {
            new Point3D(0, 0, 0.018),
            new Point3D(_width, 0, 0.018),
            new Point3D(_width, _height, 0.018),
            new Point3D(0, _height, 0.018),
        });
        return lines;
    }

    private LinesVisual3D Axes()
    {
        var lines = NewLines(ThemeColor("Color.TextLow", Color.FromRgb(0x5B, 0x73, 0x65)), 1);
        double originX = -_sceneMinX;
        double originY = -_sceneMinY;

        if (originY >= 0 && originY <= _height)
        {
            lines.Points.Add(new Point3D(0, originY, 0.022));
            lines.Points.Add(new Point3D(_width, originY, 0.022));
        }
        if (originX >= 0 && originX <= _width)
        {
            lines.Points.Add(new Point3D(originX, 0, 0.022));
            lines.Points.Add(new Point3D(originX, _height, 0.022));
        }

        return lines;
    }

    private void UpdatePathLayers()
    {
        ClearLayer("cuts");
        ClearLayer("rapids");

        if (_segments.Count == 0) return;

        var process = ProcessColor();
        bool progressMode = _viewModel?.Machine.VisualLine >= 0;
        int currentLine = _viewModel?.Machine.VisualLine ?? -1;

        Color doneColor = Color.FromArgb(132, 0xD9, 0xA9, 0x3E);
        Color pendingColor = progressMode
            ? ThemeColor("Color.TextLow", Color.FromRgb(0x5B, 0x73, 0x65))
            : process;
        Color rapidColor = ThemeColor("Color.LineHi", Color.FromRgb(0x35, 0x5A, 0x44));
        rapidColor.A = 180;

        var completed = new List<Point3D>();
        var pending = new List<Point3D>();
        var active = new List<Point3D>();
        var feedLinks = new List<Point3D>();
        var rapids = new List<Point3D>();
        var drillPoints = new List<Point3D>();
        var depthBands = Enumerable.Range(0, 5).Select(_ => new List<Point3D>()).ToArray();

        var cutSegments = _segments.Where(segment => segment.IsCut && segment.Kind != MotionSegmentKind.Rapid).ToArray();
        double minCutDepth = cutSegments.Length == 0
            ? 0
            : cutSegments.Min(segment => Math.Max(Math.Abs(segment.Start.Z), Math.Abs(segment.End.Z)));
        double maxCutDepth = cutSegments.Length == 0
            ? 0
            : cutSegments.Max(segment => Math.Max(Math.Abs(segment.Start.Z), Math.Abs(segment.End.Z)));
        double depthRange = Math.Max(1e-6, maxCutDepth - minCutDepth);

        foreach (var segment in _segments)
        {
            if (segment.Kind == MotionSegmentKind.Rapid)
            {
                AddDashed(rapids, segment.Start, segment.End);
                continue;
            }

            if (!segment.IsCut)
            {
                AddPair(feedLinks, DisplayPoint(segment.Start), DisplayPoint(segment.End));
                continue;
            }

            if (Math.Abs(segment.Start.X - segment.End.X) < 1e-7
                && Math.Abs(segment.Start.Y - segment.End.Y) < 1e-7)
            {
                drillPoints.Add(DisplayPoint(new Point3D(segment.Start.X, segment.Start.Y, 0.04)));
                continue;
            }

            if (!progressMode)
            {
                double depth = Math.Max(Math.Abs(segment.Start.Z), Math.Abs(segment.End.Z));
                double ratio = (depth - minCutDepth) / depthRange;
                int band = Math.Clamp((int)Math.Round(ratio * (depthBands.Length - 1)), 0, depthBands.Length - 1);
                AddPair(depthBands[band], DisplayPoint(segment.Start), DisplayPoint(segment.End));
            }
            else
            {
                var destination = segment.SourceLine > currentLine
                    ? pending
                    : segment.SourceLine < currentLine ? completed : active;
                AddPair(destination, DisplayPoint(segment.Start), DisplayPoint(segment.End));
            }
        }

        if (progressMode)
        {
            AddVisual("cuts", CreateLines(completed, doneColor, 1.5));
            AddVisual("cuts", CreateLines(pending, pendingColor, 1.6));
            AddVisual("cuts", CreateLines(active, process, 2.7));
        }
        else
        {
            for (int band = 0; band < depthBands.Length; band++)
            {
                Color depthColor = ShadeProcessColor(process, 0.52 + 0.12 * band);
                AddVisual("cuts", CreateLines(depthBands[band], depthColor, 1.9));
            }
        }

        AddVisual("cuts", CreateLines(feedLinks, rapidColor, 1.0));

        if (drillPoints.Count > 0)
        {
            var points = new PointsVisual3D
            {
                Color = progressMode ? pendingColor : process,
                Size = 5,
            };
            foreach (var point in drillPoints) points.Points.Add(point);
            AddVisual("cuts", points);
        }

        AddVisual("rapids", CreateLines(rapids, rapidColor, 1.0));
    }

    private Point3D DisplayPoint(Point3D point)
    {
        double z = _topView ? 0.035 : point.Z * _zExaggeration + 0.035;
        return new Point3D(point.X - _sceneMinX, point.Y - _sceneMinY, z);
    }

    private void AddDashed(ICollection<Point3D> points, Point3D start, Point3D end)
    {
        Point3D a = DisplayPoint(start);
        Point3D b = DisplayPoint(end);
        Vector3D delta = b - a;
        double length = delta.Length;
        if (!double.IsFinite(length) || length < 1e-6) return;

        double dash = Math.Clamp(_gridStep * 0.22, 0.45, 2.4);
        double gap = dash * 0.85;
        Vector3D direction = delta / length;

        for (double at = 0; at < length; at += dash + gap)
        {
            double stop = Math.Min(length, at + dash);
            AddPair(points, a + direction * at, a + direction * stop);
        }
    }

    private LinesVisual3D ToolMarker()
    {
        var marker = NewLines(ThemeColor("Color.Gold", Color.FromRgb(0xD9, 0xA9, 0x3E)), 1.6);
        return marker;
    }

    private void UpdateToolMarker()
    {
        if (_toolMarker is null) return;
        _toolMarker.Points.Clear();

        Point3D? position = null;
        if (_viewModel?.Machine.Connected == true)
        {
            var machine = _viewModel.Machine;
            position = new Point3D(machine.PosX, machine.PosY, machine.PosZ);
        }
        else if (_viewModel?.Machine.PreviewActive == true)
        {
            int line = _viewModel.Machine.VisualLine;
            var last = _segments.LastOrDefault(segment => segment.SourceLine <= line);
            if (last is not null) position = last.End;
        }

        if (position is not Point3D tool || !_layerVisibility.GetValueOrDefault("tool", true)) return;

        Point3D center = DisplayPoint(tool);
        double radius = Math.Clamp(Math.Max(_width, _height) * 0.012, 0.8, 2.5);

        if (!_topView)
        {
            double tipHeight = Math.Clamp(Math.Max(_width, _height) * 0.08, 4, 14);
            _toolMarker.Points.Add(new Point3D(center.X, center.Y, center.Z + tipHeight));
            _toolMarker.Points.Add(center);
        }

        for (int i = 0; i <= 40; i++)
        {
            double angle = i * Math.PI * 2 / 40;
            double z = _topView ? 0.06 : 0.045;
            _toolMarker.Points.Add(new Point3D(center.X + radius * Math.Cos(angle), center.Y + radius * Math.Sin(angle), z));
        }

        // Crosshair makes the current XY position readable in Top view without a giant cone.
        if (_topView)
        {
            double cross = radius * 1.8;
            _toolMarker.Points.Add(new Point3D(center.X - cross, center.Y, 0.06));
            _toolMarker.Points.Add(new Point3D(center.X + cross, center.Y, 0.06));
            _toolMarker.Points.Add(new Point3D(center.X, center.Y - cross, 0.06));
            _toolMarker.Points.Add(new Point3D(center.X, center.Y + cross, 0.06));
        }
    }

    private Color ProcessColor()
    {
        if (_viewModel?.Queue.Count > 0 && _viewModel.Queue[0].Accent is SolidColorBrush brush)
        {
            return brush.Color;
        }
        return ThemeColor("Color.Isolation", Color.FromRgb(0x5E, 0xE6, 0xE0));
    }

    private static Color ShadeProcessColor(Color color, double factor) => Color.FromRgb(
        (byte)Math.Clamp(color.R * factor, 0, 255),
        (byte)Math.Clamp(color.G * factor, 0, 255),
        (byte)Math.Clamp(color.B * factor, 0, 255));

    private Color ThemeColor(string key, Color fallback) =>
        TryFindResource(key) is SolidColorBrush brush ? brush.Color : fallback;

    private static LinesVisual3D NewLines(Color color, double thickness) => new()
    {
        Color = color,
        Thickness = thickness,
    };

    private static LinesVisual3D CreateLines(IReadOnlyCollection<Point3D> points, Color color, double thickness)
    {
        var lines = NewLines(color, thickness);
        foreach (var point in points) lines.Points.Add(point);
        return lines;
    }

    private static void AddPair(ICollection<Point3D> points, Point3D a, Point3D b)
    {
        points.Add(a);
        points.Add(b);
    }

    private static void AddLoop(LinesVisual3D lines, IReadOnlyList<Point3D> points)
    {
        for (int i = 0; i < points.Count; i++)
        {
            lines.Points.Add(points[i]);
            lines.Points.Add(points[(i + 1) % points.Count]);
        }
    }

    private void OnTop(object sender, RoutedEventArgs e)
        => SetTop();

    private void SetTop()
    {
        _topView = true;
        double span = Math.Max(_width, _height);
        Viewport.Camera = new OrthographicCamera(
            new Point3D(_width / 2, _height / 2, span * 1.8),
            new Vector3D(0, 0, -span * 1.8), new Vector3D(0, 1, 0), span * 1.1);
        UpdatePathLayers();
        UpdateToolMarker();
        RequestFit();
    }

    private void OnIso(object sender, RoutedEventArgs e) => SetIso();

    private void OnFront(object sender, RoutedEventArgs e)
    {
        _topView = false;
        Viewport.Camera = new PerspectiveCamera(
            new Point3D(_width / 2, -Math.Max(_width, _height) * 1.6, _height / 2),
            new Vector3D(0, Math.Max(_width, _height) * 1.6, -_height / 2),
            new Vector3D(0, 0, 1), 45);
        UpdatePathLayers();
        UpdateToolMarker();
        RequestFit();
    }

    private void OnFit(object sender, RoutedEventArgs e) => RequestFit();

    private void SetIso()
    {
        _topView = false;
        double span = Math.Max(_width, _height);
        Viewport.Camera = new PerspectiveCamera(
            new Point3D(_width / 2 - span * 0.9, _height / 2 - span * 1.2, span * 1.3),
            new Vector3D(span * 0.9, span * 1.2, -span * 1.3),
            new Vector3D(0, 0, 1), 45);
        UpdatePathLayers();
        UpdateToolMarker();
        RequestFit();
    }

    private void OnLayerToggle(object sender, RoutedEventArgs e)
    {
        if (sender is not CheckBox { Tag: string layer } checkbox) return;
        SetLayerVisibility(layer, checkbox.IsChecked == true);
    }

    private void OnZExaggeration(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: string value }
            || !double.TryParse(value, out double exaggeration)) return;

        _zExaggeration = exaggeration;
        UpdatePathLayers();
        UpdateToolMarker();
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

    private double NiceGridStep(double span)
    {
        double rough = Math.Max(0.1, span / 12);
        double magnitude = Math.Pow(10, Math.Floor(Math.Log10(rough)));
        double normalized = rough / magnitude;
        double factor = normalized <= 1 ? 1 : normalized <= 2 ? 2 : normalized <= 5 ? 5 : 10;
        return factor * magnitude;
    }
}
