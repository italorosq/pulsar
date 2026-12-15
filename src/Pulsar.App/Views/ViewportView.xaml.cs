using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Media.Media3D;
using System.Windows.Shapes;
using System.Windows.Threading;
using Pulsar.Grbl.GCode;
using HelixToolkit.Wpf;
using Pulsar.App.ViewModels;

namespace Pulsar.App.Views;

/// <summary>
/// CAM viewport: top-down by default, with an optional exaggerated 3D view. Rapid, feed, arc and
/// cut geometry stay in separate layers so the board and the work do not merge into one mesh.
/// With a height map loaded it also draws the probed surface, coloured by Z, and a 2D matrix of
/// the same readings.
/// </summary>
public partial class ViewportView : UserControl
{
    private const double BoardThicknessMm = 1.6;

    /// <summary>Lowest point of the map surface, just above the board: no z-fighting with it.</summary>
    private const double MapBaseZ = 0.03;

    /// <summary>Clearance that keeps the toolpath out of the surface mesh.</summary>
    private const double MapTraceClearance = 0.06;

    /// <summary>Rapids hover over the surface instead of climbing to the exaggerated safe Z.</summary>
    private const double MapRapidClearance = 0.30;

    /// <summary>60x60 quads: the mesh follows the map instead of showing 7x9 facets.</summary>
    private const int MapSubdivisions = 60;

    // Ciano, ambar e magenta: a mesma escala do mapa do ProbeView.
    private static readonly Color PaletteLowFallback = Color.FromRgb(0x4F, 0x7A, 0x99);

    /// <summary>Violeta no meio: interpolar ciano→âmbar em RGB passa por verde, que suja a leitura.</summary>
    private static readonly Color PaletteMid = Color.FromRgb(0xD9, 0xD2, 0xC5);
    private static readonly Color PaletteHighFallback = Color.FromRgb(0xC8, 0x78, 0x3E);

    private readonly Dictionary<string, List<Visual3D>> _layers = new(StringComparer.Ordinal);
    private readonly Dictionary<string, bool> _layerVisibility = new(StringComparer.Ordinal)
    {
        ["board"] = true,
        ["grid"] = true,
        ["axes"] = true,
        ["map"] = true,
        ["probe"] = true,
        ["cuts"] = true,
        ["rapids"] = true,
        ["tool"] = true,
    };

    private readonly DispatcherTimer _progressTimer;
    private MainViewModel? _viewModel;
    private IReadOnlyList<MotionSegment> _segments = Array.Empty<MotionSegment>();
    private LinesVisual3D? _toolMarker;

    private BitmapSource? _heightPalette;
    private ImageBrush? _heightBrush;
    private ImageBrush? _glowBrush;
    private ImageBrush? _legendBrush;
    private SolidColorBrush? _chipActive;
    private Color _paletteLow = PaletteLowFallback;
    private Color _paletteHigh = PaletteHighFallback;

    private double _sceneMinX;
    private double _sceneMinY;
    private double _width = 100;
    private double _height = 80;
    private double _gridStep = 10;
    private double _zExaggeration = 10;
    private double _mapMinHeight;
    private bool _topView = true;
    private bool _fitPending = true;
    private bool _mapRequested;
    private bool _mapMode;
    private bool _buildingMap2D;
    private bool _staticPathLayersReady;

    // SP1 (auditoria 09): cabeça do progresso incremental. O "pendente" é desenhado uma vez
    // (BuildProgressLayers); cada tick só move a cabeça (append do delta, busca binária).
    private bool _progressLayersReady;
    private int _progressCompletedCount;
    private Point3DCollection? _progressPairs;
    private int[] _progressLines = Array.Empty<int>();
    private LinesVisual3D? _progressCompleted;
    private bool _sceneRebuildPending;
    private int _mapRevision;
    private object? _toolMarkerKey;
    private LinesVisual3D? _toolMarkerVisual;
    private LinesVisual3D? _progressActive;
    private int _progressActiveStart = -1;
    private int _progressActiveEnd = -1;
    private string _mapKey = string.Empty;

    /// <summary>
    /// Test hook: starts in the 2D map when PULSAR_MAP=1, since the window has no command line
    /// switch for the viewport mode.
    /// </summary>
    public bool StartInMapMode { get; set; } =
        Environment.GetEnvironmentVariable("PULSAR_MAP") is "1" or "true" or "TRUE";

    public ViewportView()
    {
        InitializeComponent();

        Themes.ThemePalette.Current.Changed += OnThemeChanged;

        _progressTimer = new DispatcherTimer(DispatcherPriority.Render)
        {
            Interval = TimeSpan.FromMilliseconds(180),
        };
        _progressTimer.Tick += (_, _) =>
        {
            _progressTimer.Stop();
            UpdatePathLayers();
            UpdateToolMarker();
        };

        DataContextChanged += (_, _) => Attach();
        Loaded += (_, _) =>
        {
            TryFit();
            if (_mapMode) BuildMap2D();
        };

        // O10: Encaixar/Mapa 2D reagendados para 150 ms depois do último evento de tamanho,
        // não por pixel de arrasto — ZoomExtents caminha a cena inteira e o Mapa 2D
        // recria dezenas de controles por célula.
        _resizeDebounce = new DispatcherTimer(DispatcherPriority.Render)
        {
            Interval = TimeSpan.FromMilliseconds(150),
        };
        _resizeDebounce.Tick += (_, _) =>
        {
            _resizeDebounce.Stop();
            TryFit();
            if (_mapMode) BuildMap2D();
        };

        SizeChanged += (_, _) =>
        {
            _resizeDebounce.Stop();
            _resizeDebounce.Start();
        };
        Unloaded += (_, _) => Detach();

        // A matrix precisa da area para escolher o tamanho da celula.
        Map2DArea.SizeChanged += (_, _) =>
        {
            _resizeDebounce.Stop();
            _resizeDebounce.Start();
        };
    }

    private ProbeGrid? DisplayGrid() => _viewModel?.Probe.Grid;

    // O10 (auditoria 09): resize não reenquadra a cena por pixel de arrasto.
    private readonly DispatcherTimer _resizeDebounce;

    // Gradiente do mapa (ver HeightGradient): construído uma vez, não a cada superfície.
    private LinearGradientBrush? _heightGradient;

    private void AddProbeGridVisual()
    {
        var grid = DisplayGrid();
        if (grid is null || grid.SizeX < 2 || grid.SizeY < 2) return;

        var lines = NewLines(ThemeColor("Color.Cyan", PaletteLowFallback), 1.2);
        for (int x = 0; x < grid.SizeX; x++)
        {
            for (int y = 0; y < grid.SizeY - 1; y++)
            {
                AddPair(lines.Points,
                    GridPoint(grid, x, y),
                    GridPoint(grid, x, y + 1));
            }
        }

        for (int y = 0; y < grid.SizeY; y++)
        {
            for (int x = 0; x < grid.SizeX - 1; x++)
            {
                AddPair(lines.Points,
                    GridPoint(grid, x, y),
                    GridPoint(grid, x + 1, y));
            }
        }

        AddVisual("probe", lines);

        var points = NewLines(ThemeColor("Color.Strong", Colors.White), 1.6);
        double radius = Math.Clamp(Math.Max(_width, _height) * 0.008, 0.45, 1.2);
        for (int x = 0; x < grid.SizeX; x++)
        {
            for (int y = 0; y < grid.SizeY; y++)
            {
                Point3D point = GridPoint(grid, x, y);
                points.Points.Add(new Point3D(point.X - radius, point.Y, point.Z + 0.04));
                points.Points.Add(new Point3D(point.X + radius, point.Y, point.Z + 0.04));
                points.Points.Add(new Point3D(point.X, point.Y - radius, point.Z + 0.04));
                points.Points.Add(new Point3D(point.X, point.Y + radius, point.Z + 0.04));
            }
        }

        AddVisual("probe", points);
    }

    private Point3D GridPoint(ProbeGrid grid, int x, int y)
    {
        var coordinate = grid.GetCoordinates(x, y);
        double z = grid.Points[x, y] is double height && CompleteGrid() is not null
            ? MapBaseZ + (height - _mapMinHeight) * _zExaggeration
            : 0.04;
        return new Point3D(coordinate.X - _sceneMinX, coordinate.Y - _sceneMinY, z);
    }

    private void Attach()
    {
        Detach();
        _viewModel = DataContext as MainViewModel;

        if (_viewModel is null)
        {
            _segments = Array.Empty<MotionSegment>();
            BuildScene();
            return;
        }

        _viewModel.File.PropertyChanged += OnFileChanged;
        _viewModel.Machine.PropertyChanged += OnMachineChanged;
        _viewModel.Probe.MapUpdated += OnMapUpdated;
        _segments = _viewModel.File.DisplaySegments;
        BuildScene();
    }

    private void Detach()
    {
        if (_viewModel is not null)
        {
            _viewModel.File.PropertyChanged -= OnFileChanged;
            _viewModel.Machine.PropertyChanged -= OnMachineChanged;
            _viewModel.Probe.MapUpdated -= OnMapUpdated;
        }

        _progressTimer.Stop();
        _viewModel = null;
    }

    private void OnFileChanged(object? sender, PropertyChangedEventArgs e)
    {
        // Segments também ergue DisplaySegments: ouvir os dois reconstruía a cena duas vezes por carga.
        if (e.PropertyName != nameof(FileViewModel.DisplaySegments)) return;

        // Queue/process metadata is updated in the same file-load event; rebuild after that event.
        // Um rebuild pendente por vez: carregar + aplicar mapa erguem várias mudanças seguidas.
        if (_sceneRebuildPending) return;
        _sceneRebuildPending = true;
        Dispatcher.BeginInvoke(() =>
        {
            _sceneRebuildPending = false;
            _segments = _viewModel?.File.DisplaySegments ?? Array.Empty<MotionSegment>();
            BuildScene();
            Dispatcher.BeginInvoke(RequestFit, DispatcherPriority.ContextIdle);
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
        if (!_progressTimer.IsEnabled) _progressTimer.Start();
    }

    /// <summary>
    /// The map changes point by point while probing, so only a different geometry (another map,
    /// another size) is worth rebuilding the whole scene; the rest is surface and paths.
    /// </summary>
    private void OnMapUpdated()
    {
        _mapRevision++;
        Dispatcher.BeginInvoke(() =>
        {
            string key = MapKey();
            if (key != _mapKey)
            {
                bool iso = !_topView;
                BuildScene();
                if (iso) SetIso();
                return;
            }

            InvalidatePathLayers();
            UpdateMapSurface();
            UpdatePathLayers();
            UpdateToolMarker();
            UpdateMapLegend();
            ApplyMode();
        }, DispatcherPriority.Background);
    }

    private void BuildScene()
    {
        ClearScene();
        InvalidatePathLayers();
        CalculateBounds();
        RefreshMapMetrics();

        AddVisual("board", Board());
        AddVisual("grid", Grid());
        AddVisual("board", Outline());
        AddAxisVisuals();
        AddProbeGridVisual();
        AddMapVisual();
        AddLocatedBoardVisual();

        _toolMarker = ToolMarker();
        AddVisual("tool", _toolMarker);
        _toolStar = ToolStar();
        AddVisual("tool", _toolStar);

        UpdatePathLayers();
        UpdateToolMarker();
        SetTop();

        _mapKey = MapKey();
        UpdateMapLegend();
        ApplyMode();
    }

    private void CalculateBounds()
    {
        if (_segments.Count == 0 && CompleteGrid() is null && _viewModel?.Probe.LocatedBoardWork is null)
        {
            _sceneMinX = -5;
            _sceneMinY = -5;
            _width = 110;
            _height = 90;
            _gridStep = 10;
            return;
        }

        double minX;
        double minY;
        double maxX;
        double maxY;

        if (_segments.Count == 0)
        {
            minX = -5;
            minY = -5;
            maxX = 105;
            maxY = 85;
        }
        else
        {
            minX = _segments.Min(s => Math.Min(s.Start.X, s.End.X));
            minY = _segments.Min(s => Math.Min(s.Start.Y, s.End.Y));
            maxX = _segments.Max(s => Math.Max(s.Start.X, s.End.X));
            maxY = _segments.Max(s => Math.Max(s.Start.Y, s.End.Y));

            // Sem forçar a origem: com ela a cena cresce até (0,0) e a placa vira um selo no meio do
            // nada. A grade acompanha a placa; a origem só entra se estiver perto.
            double padX = Math.Max(2, (maxX - minX) * 0.15);
            double padY = Math.Max(2, (maxY - minY) * 0.15);

            if (minX > -padX && minX < padX) minX = Math.Min(minX, 0);
            if (minY > -padY && minY < padY) minY = Math.Min(minY, 0);
            if (maxX > -padX && maxX < padX) maxX = Math.Max(maxX, 0);
            if (maxY > -padY && maxY < padY) maxY = Math.Max(maxY, 0);
        }

        // The probe grid is usually a couple of millimetres wider than the cut area. The board
        // grows to cover it, otherwise the coloured surface hangs over the empty background.
        if (CompleteGrid() is ProbeGrid map)
        {
            minX = Math.Min(minX, map.Min.X);
            minY = Math.Min(minY, map.Min.Y);
            maxX = Math.Max(maxX, map.Max.X);
            maxY = Math.Max(maxY, map.Max.Y);
        }

        // A located board grows the scene too: it is the stock the program has to fit on.
        if (_viewModel?.Probe.LocatedBoardWork is { } located)
        {
            if (_segments.Count == 0 && CompleteGrid() is null)
            {
                minX = located.Min(c => c.X); minY = located.Min(c => c.Y);
                maxX = located.Max(c => c.X); maxY = located.Max(c => c.Y);
            }
            else
            {
                minX = Math.Min(minX, located.Min(c => c.X)); minY = Math.Min(minY, located.Min(c => c.Y));
                maxX = Math.Max(maxX, located.Max(c => c.X)); maxY = Math.Max(maxY, located.Max(c => c.Y));
            }
        }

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
        _staticPathLayersReady = false;
        _progressLayersReady = false;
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

    /// <summary>
    /// SP1: um rebuild estático ou uma mudança de geometria invalida as duas caches de trilha
    /// (a estática e a cabeça do progresso) — sem isto o progresso seguiria com o desenho velho.
    /// </summary>
    private void InvalidatePathLayers()
    {
        _staticPathLayersReady = false;
        _progressLayersReady = false;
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
            Material = BoardMaterial(),
        };
    }

    private LinesVisual3D Grid()
    {
        var gridColor = ThemeColor("Color.Line", Color.FromRgb(0x30, 0x36, 0x3D));
        gridColor.A = 105;
        if (HasStock) gridColor = Color.FromRgb(0x94, 0x58, 0x2E); // sobre o cobre, quase some (a linha ignora alfa)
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

    /// <summary>The board found by the side probe (accent outline) and the plate's reference point.</summary>
    private void AddLocatedBoardVisual()
    {
        var accent = ThemeColor("Color.Accent", Color.FromRgb(0xC8, 0x78, 0x3E));

        if (_viewModel?.Probe.LocatedBoardWork is { Count: 4 } corners)
        {
            var outline = NewLines(accent, 2.0);
            AddLoop(outline, corners.Select(c => new Point3D(c.X - _sceneMinX, c.Y - _sceneMinY, 0.03)).ToList());
            AddVisual("board", outline);
        }

        if (_viewModel?.Probe.ReferenceWork is { } r)
        {
            double size = Math.Max(1.5, Math.Max(_width, _height) * 0.015);
            var cross = NewLines(accent, 2.2);
            double x = r.X - _sceneMinX, y = r.Y - _sceneMinY;
            AddPair(cross.Points, new Point3D(x - size, y, 0.04), new Point3D(x + size, y, 0.04));
            AddPair(cross.Points, new Point3D(x, y - size, 0.04), new Point3D(x, y + size, 0.04));
            AddVisual("probe", cross);
        }
    }

    private LinesVisual3D Outline()
    {
        var lines = NewLines(ThemeColor("Color.LineHi", Color.FromRgb(0x4A, 0x55, 0x66)), 1.3);
        AddLoop(lines, new[]
        {
            new Point3D(0, 0, 0.018),
            new Point3D(_width, 0, 0.018),
            new Point3D(_width, _height, 0.018),
            new Point3D(0, _height, 0.018),
        });
        return lines;
    }

    private void AddAxisVisuals()
    {
        double originX = -_sceneMinX;
        double originY = -_sceneMinY;
        var xAxis = NewLines(ThemeColor("Color.Danger", Color.FromRgb(0xE5, 0x48, 0x3E)), 1.35);
        var yAxis = NewLines(ThemeColor("Color.Ok", Color.FromRgb(0x4C, 0xB8, 0x6A)), 1.35);

        if (originY >= 0 && originY <= _height)
        {
            xAxis.Points.Add(new Point3D(0, originY, 0.022));
            xAxis.Points.Add(new Point3D(_width, originY, 0.022));
        }
        if (originX >= 0 && originX <= _width)
        {
            yAxis.Points.Add(new Point3D(originX, 0, 0.022));
            yAxis.Points.Add(new Point3D(originX, _height, 0.022));
        }

        if (xAxis.Points.Count > 0) AddVisual("axes", xAxis);
        if (yAxis.Points.Count > 0) AddVisual("axes", yAxis);

        if (originX >= 0 && originX <= _width && originY >= 0 && originY <= _height)
        {
            var origin = NewLines(ThemeColor("Color.Strong", Colors.White), 1.8);
            double size = Math.Clamp(Math.Max(_width, _height) * 0.012, 0.8, 2.2);
            origin.Points.Add(new Point3D(originX - size, originY, 0.024));
            origin.Points.Add(new Point3D(originX + size, originY, 0.024));
            origin.Points.Add(new Point3D(originX, originY - size, 0.024));
            origin.Points.Add(new Point3D(originX, originY + size, 0.024));
            AddVisual("axes", origin);
        }
    }

    // ------------------------------------------------------------------ superfície do mapa

    /// <summary>The grid only becomes a surface when every node is measured.</summary>
    private ProbeGrid? CompleteGrid()
    {
        if (_viewModel?.Probe is not ProbeViewModel probe || !probe.HasMap) return null;

        var grid = probe.Grid;
        if (grid is null || !grid.HasCompleteData || !grid.HasValidHeights) return null;
        return grid;
    }

    /// <summary>Geometry identity of the map: a new one means a new scene.</summary>
    /// <remarks>
    /// O6 (auditoria 09): o Progress NÃO entra na chave — cada ponto sondado mudava a
    /// identidade e re construía a cena inteira (placa, grade, eixos, malha, trilhas) por
    /// ponto. O caminho incremental já atualiza a superfície por medição.
    /// </remarks>
    private string MapKey() => (DisplayGrid() is ProbeGrid grid
        ? FormattableString.Invariant(
            $"{grid.Min.X:F3}|{grid.Min.Y:F3}|{grid.Max.X:F3}|{grid.Max.Y:F3}|{grid.SizeX}x{grid.SizeY}")
        : string.Empty) + "|" + (_viewModel?.Probe.LocatedBoardWork is { } board
            ? string.Join(";", board.Select(c => FormattableString.Invariant($"{c.X:F2},{c.Y:F2}")))
            : "") + "|" + (_viewModel?.Probe.ReferenceWork is { } r ? FormattableString.Invariant($"{r.X:F2},{r.Y:F2}") : "");

    /// <summary>MinHeight read once per update: DisplayPoint asks for it on every segment.</summary>
    private void RefreshMapMetrics() => _mapMinHeight = CompleteGrid()?.MinHeight ?? 0;

    private void AddMapVisual()
    {
        try
        {
            var surface = MapSurface();
            if (surface is not null) AddVisual("map", surface);
            DebugMap($"AddMapVisual grid={(CompleteGrid() is null ? "null" : "ok")} " +
                     $"surface={(surface is null ? "null" : "ok")} " +
                     $"children={Viewport.Children.Count} mapLayer={(_layers.TryGetValue("map", out var v) ? v.Count : -1)} " +
                     $"visible={_layerVisibility.GetValueOrDefault("map")} mode2d={_mapMode}");
        }
        catch (Exception ex)
        {
            DebugMap("ERRO " + ex);
        }
    }

    /// <summary>Dev hook: PULSAR_DEBUG_MAP=1 writes the scene decisions to a file.</summary>
    private static void DebugMap(string message)
    {
        if (Environment.GetEnvironmentVariable("PULSAR_DEBUG_MAP") != "1") return;
        System.IO.File.AppendAllText(
            System.IO.Path.Combine(System.IO.Path.GetTempPath(), "pulsar-map.log"),
            message + Environment.NewLine);
    }

    private void UpdateMapSurface()
    {
        ClearLayer("map");
        RefreshMapMetrics();
        AddMapVisual();
    }

    /// <summary>
    /// Height field over Grid.Min..Grid.Max, subdivided so the surface follows the interpolation
    /// instead of the 7x9 nodes, coloured by TextureCoordinates through the palette bitmap.
    /// </summary>
    private ModelVisual3D? MapSurface()
    {
        var grid = CompleteGrid();
        if (grid is null) return null;

        double spanX = grid.Max.X - grid.Min.X;
        double spanY = grid.Max.Y - grid.Min.Y;
        if (spanX <= 1e-6 || spanY <= 1e-6) return null;

        double minHeight = grid.MinHeight;
        double range = Math.Max(1e-9, grid.MaxHeight - minHeight);

        int n = MapSubdivisions;
        int side = n + 1;
        var heights = new double[side, side];

        for (int j = 0; j < side; j++)
        {
            double workY = grid.Min.Y + spanY * j / n;
            for (int i = 0; i < side; i++)
            {
                double workX = grid.Min.X + spanX * i / n;
                heights[i, j] = MapBaseZ + (grid.InterpolateZ(workX, workY) - minHeight) * _zExaggeration;
            }
        }

        double stepX = spanX / n;
        double stepY = spanY / n;
        double heightSpan = Math.Max(1e-9, range * _zExaggeration);

        var positions = new Point3DCollection(side * side);
        var normals = new Vector3DCollection(side * side);
        var texCoords = new PointCollection(side * side);

        for (int j = 0; j < side; j++)
        {
            double workY = grid.Min.Y + spanY * j / n;

            for (int i = 0; i < side; i++)
            {
                double workX = grid.Min.X + spanX * i / n;
                double z = heights[i, j];

                positions.Add(new Point3D(workX - _sceneMinX, workY - _sceneMinY, z));

                double left = heights[Math.Max(0, i - 1), j];
                double right = heights[Math.Min(n, i + 1), j];
                double below = heights[i, Math.Max(0, j - 1)];
                double above = heights[i, Math.Min(n, j + 1)];

                var normal = new Vector3D(
                    -(right - left) / (2 * stepX),
                    -(above - below) / (2 * stepY),
                    1);
                normal.Normalize();
                normals.Add(normal);

                // U carrega a altura normalizada: a cor vem do Z, nao da posicao na placa.
                texCoords.Add(new Point(Math.Clamp((z - MapBaseZ) / heightSpan, 0, 1), 0.5));
            }
        }

        var indices = new Int32Collection(n * n * 6);
        for (int j = 0; j < n; j++)
        {
            for (int i = 0; i < n; i++)
            {
                int a = j * side + i;
                int b = a + 1;
                int c = a + side + 1;
                int d = a + side;

                // WPF draws the front face of a triangle wound clockwise seen from +Z.
                indices.Add(a); indices.Add(b); indices.Add(c);
                indices.Add(a); indices.Add(c); indices.Add(d);
            }
        }

        var mesh = new MeshGeometry3D
        {
            Positions = positions,
            Normals = normals,
            TextureCoordinates = texCoords,
            TriangleIndices = indices,
        };

        // Emissive com a paleta real: a malha não tem normais, então um DiffuseMaterial renderiza
        // preto nos drivers que exigem normal para iluminar. Emissive mostra a cor sempre.
        // Gradiente vetorial em vez de ImageBrush: o U carrega a altura normalizada, então o brush
        // pinta por Z. O ImageBrush da paleta não renderiza como material 3D neste WPF.
        var palette = HeightGradient();
        var material = new MaterialGroup();
        material.Children.Add(new EmissiveMaterial(palette));

        // PULSAR_DEBUG_MAP=2 pinta a malha de vermelho sólido: separa problema de geometria de
        // problema de paleta/UV numa auditoria.
        if (Environment.GetEnvironmentVariable("PULSAR_DEBUG_MAP") == "2")
        {
            material = new MaterialGroup();
            material.Children.Add(new EmissiveMaterial(new SolidColorBrush(Colors.Red)));
        }

        var model = new GeometryModel3D(mesh, material)
        {
            BackMaterial = new EmissiveMaterial(palette),
        };

        return new ModelVisual3D { Content = model };
    }

    /// <summary>Altura da superficie em coordenadas de cena, quando ela esta desenhada.</summary>
    private bool TryMapZ(double workX, double workY, out double sceneZ)
    {
        sceneZ = 0;

        if (!_layerVisibility.GetValueOrDefault("map", true)) return false;

        var grid = CompleteGrid();
        if (grid is null) return false;

        sceneZ = MapBaseZ + (grid.InterpolateZ(workX, workY) - _mapMinHeight) * _zExaggeration;
        return true;
    }

    // ------------------------------------------------------------------ paleta do mapa

    private void EnsurePalette()
    {
        if (_heightPalette is not null) return;

        _paletteLow = ThemeColor("Color.Map.Low", PaletteLowFallback);
        _paletteHigh = ThemeColor("Color.Map.High", PaletteHighFallback);

        const int steps = 256;
        var pixels = new byte[steps * 4];

        for (int i = 0; i < steps; i++)
        {
            double t = i / (double)(steps - 1);
            Color color = t <= 0.5
                ? Blend(_paletteLow, PaletteMid, t * 2)
                : Blend(PaletteMid, _paletteHigh, (t - 0.5) * 2);

            // A mesma dessaturação do material da malha: a legenda tem de casar com a superfície.
            color = Blend(color, ThemeColor("Color.Bg0", Color.FromRgb(0x0D, 0x11, 0x17)), 0.22);

            int at = i * 4;
            pixels[at] = color.B;
            pixels[at + 1] = color.G;
            pixels[at + 2] = color.R;
            pixels[at + 3] = 0xFF;
        }

        var bitmap = BitmapSource.Create(steps, 1, 96, 96, PixelFormats.Bgra32, null, pixels, steps * 4);
        bitmap.Freeze();
        _heightPalette = bitmap;

        _heightBrush = new ImageBrush(bitmap) { Stretch = Stretch.Fill, Opacity = 0.88 };
        _heightBrush.Freeze();

        _glowBrush = new ImageBrush(bitmap) { Stretch = Stretch.Fill, Opacity = 0.55 };
        _glowBrush.Freeze();

        _legendBrush = new ImageBrush(bitmap) { Stretch = Stretch.Fill };
        _legendBrush.Freeze();

        Legend3DBar.Background = _legendBrush;
        Map2DBar.Background = _legendBrush;
    }

    private Brush HeightBrush() 
    {
        EnsurePalette();
        return _heightBrush!;
    }

    /// <summary>Ciano → violeta → magenta como gradiente vetorial, para material 3D.</summary>
    private LinearGradientBrush HeightGradient()
    {
        // O-construído uma vez (auditoria 09): o gradiente só depende do tema, não da
        // superfície — antes era reconstruído (e re-"freeze"-ado) a cada mapa.
        if (_heightGradient is not null) return _heightGradient;

        EnsurePalette();

        var brush = new LinearGradientBrush
        {
            StartPoint = new Point(0, 0),
            EndPoint = new Point(1, 0),
            MappingMode = BrushMappingMode.RelativeToBoundingBox,
        };

        brush.GradientStops.Add(new GradientStop(Blend(_paletteLow, ThemeColor("Color.Bg0", Color.FromRgb(0x0D, 0x11, 0x17)), 0.22), 0));
        brush.GradientStops.Add(new GradientStop(Blend(PaletteMid, ThemeColor("Color.Bg0", Color.FromRgb(0x0D, 0x11, 0x17)), 0.22), 0.5));
        brush.GradientStops.Add(new GradientStop(Blend(_paletteHigh, ThemeColor("Color.Bg0", Color.FromRgb(0x0D, 0x11, 0x17)), 0.22), 1));
        brush.Freeze();

        _heightGradient = brush;
        return brush;
    }

    private Brush GlowBrush()
    {
        EnsurePalette();
        return _glowBrush!;
    }

    /// <summary>Ciano no ponto mais baixo, ambar no meio, magenta no mais alto.</summary>
    private Color HeightColor(double ratio) =>
        ratio <= 0.5
            ? Blend(_paletteLow, PaletteMid, ratio * 2)
            : Blend(PaletteMid, _paletteHigh, (ratio - 0.5) * 2);

    private static Color Blend(Color from, Color to, double t)
    {
        t = Math.Clamp(t, 0, 1);
        return Color.FromRgb(
            (byte)Math.Round(from.R + (to.R - from.R) * t),
            (byte)Math.Round(from.G + (to.G - from.G) * t),
            (byte)Math.Round(from.B + (to.B - from.B) * t));
    }

    /// <summary>MinHeight..MaxHeight da mesma paleta, em mono, sob a barra de gradiente 3D.</summary>
    private void UpdateMapLegend()
    {
        EnsurePalette();

        var grid = CompleteGrid();
        if (grid is null)
        {
            Legend3DMin.Text = "—";
            Legend3DMax.Text = "—";
            return;
        }

        Legend3DMin.Text = $"{grid.MinHeight:0.###}";
        Legend3DMax.Text = $"{grid.MaxHeight:0.###} mm";
    }

    // ------------------------------------------------------------------ modos 3D / mapa 2D

    private void OnViewMode(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: string mode }) return;

        bool map = mode == "map2d";
        if (map && CompleteGrid() is null) return;

        _mapRequested = map;
        ApplyMode();
    }

    private void ApplyMode()
    {
        bool available = CompleteGrid() is not null;

        // Test hook: the first frame that has a map opens in the 2D matrix.
        if (StartInMapMode && available)
        {
            StartInMapMode = false;
            _mapRequested = true;
        }

        bool wasMap = _mapMode;
        _mapMode = _mapRequested && available;

        ChipMap2D.IsEnabled = available;
        CameraButtons.IsEnabled = !_mapMode;
        UpdateChip(Chip3D, !_mapMode);
        UpdateChip(ChipMap2D, _mapMode);

        Viewport.Visibility = _mapMode ? Visibility.Collapsed : Visibility.Visible;
        MapModeHost.Visibility = _mapMode ? Visibility.Visible : Visibility.Collapsed;

        if (_mapMode)
        {
            BuildMap2D();
            Dispatcher.BeginInvoke(BuildMap2D, DispatcherPriority.Loaded);
            return;
        }

        if (wasMap) RequestFit();
    }

    private void UpdateChip(Button chip, bool active)
    {
        chip.Foreground = ThemeBrush(active ? "Brush.Text" : "Brush.TextDim", Color.FromRgb(0xE6, 0xED, 0xF3));
        chip.Background = active ? ChipActiveBrush() : Brushes.Transparent;
        chip.FontWeight = active ? FontWeights.SemiBold : FontWeights.Normal;
    }

    private Brush ChipActiveBrush()
    {
        if (_chipActive is not null) return _chipActive;

        Color accent = ThemeColor("Color.Accent", PaletteHighFallback);
        _chipActive = new SolidColorBrush(Color.FromArgb(0x2E, accent.R, accent.G, accent.B));
        _chipActive.Freeze();
        return _chipActive;
    }

    /// <summary>Matriz de difusao: cada no vira uma celula colorida pela mesma escala do 3D.</summary>
    private void BuildMap2D()
    {
        if (!_mapMode || _buildingMap2D) return;

        _buildingMap2D = true;
        try
        {
            Map2DCanvas.Children.Clear();

            var grid = CompleteGrid();
            if (grid is null) return;

            EnsurePalette();

            double min = grid.MinHeight;
            double max = grid.MaxHeight;
            double span = Math.Max(1e-6, max - min);

            Map2DExtents.Text = FormattableString.Invariant(
                $"X {grid.Min.X:0.0} … {grid.Max.X:0.0} mm   ·   Y {grid.Min.Y:0.0} … {grid.Max.Y:0.0} mm   ·   {grid.SizeX}×{grid.SizeY} pontos");
            Map2DMin.Text = $"{min:0.###}";
            Map2DMax.Text = $"{max:0.###} mm";

            double availableWidth = Map2DArea.ActualWidth - 2;
            double availableHeight = Map2DArea.ActualHeight - 2;
            if (availableWidth < 24 || availableHeight < 24) return;

            // Celula calculada da area: a matriz ocupa o espaco todo em vez de 44 px fixos.
            double cell = Math.Floor(Math.Min(availableWidth / grid.SizeX, availableHeight / grid.SizeY));
            cell = Math.Clamp(cell, 2, 120);

            Map2DCanvas.Width = cell * grid.SizeX;
            Map2DCanvas.Height = cell * grid.SizeY;

            bool showValues = cell >= 28;
            double fontSize = Math.Clamp(cell * 0.17, 8, 12);
            string format = cell >= 46 ? "0.000" : "0.00";

            var font = TryFindResource("Font.Mono") as FontFamily ?? new FontFamily("Consolas");
            var stroke = ThemeBrush("Brush.Bg0", Color.FromRgb(0x0D, 0x11, 0x17));
            var valueBrush = ThemeBrush("Brush.OnAccent", Color.FromRgb(0x12, 0x06, 0x0D));
            var emptyBrush = ThemeBrush("Brush.Bg2", Color.FromRgb(0x16, 0x1B, 0x22));
            var emptyTextBrush = ThemeBrush("Brush.TextDim", Color.FromRgb(0x7D, 0x85, 0x90));

            for (int y = 0; y < grid.SizeY; y++)
            {
                for (int x = 0; x < grid.SizeX; x++)
                {
                    double? height = grid.Points[x, y];
                    var coordinate = grid.GetCoordinates(x, y);

                    double left = x * cell;
                    double top = (grid.SizeY - 1 - y) * cell;

                    string tip = height.HasValue
                        ? FormattableString.Invariant(
                            $"X {coordinate.X:0.###} mm\nY {coordinate.Y:0.###} mm\nZ {height.Value:0.###} mm")
                        : FormattableString.Invariant($"X {coordinate.X:0.###} mm\nY {coordinate.Y:0.###} mm\nZ —");

                    var rect = new Rectangle
                    {
                        Width = cell,
                        Height = cell,
                        SnapsToDevicePixels = true,
                        Stroke = stroke,
                        StrokeThickness = 1,
                        Fill = height.HasValue
                            ? new SolidColorBrush(HeightColor((height.Value - min) / span))
                            : emptyBrush,
                        ToolTip = tip,
                    };

                    Canvas.SetLeft(rect, left);
                    Canvas.SetTop(rect, top);
                    Map2DCanvas.Children.Add(rect);

                    if (!showValues) continue;

                    var label = new TextBlock
                    {
                        Text = height.HasValue ? height.Value.ToString(format) : "—",
                        Width = cell,
                        Height = cell,
                        FontFamily = font,
                        FontSize = fontSize,
                        TextAlignment = TextAlignment.Center,
                        Padding = new Thickness(0, (cell - fontSize * 1.5) / 2, 0, 0),
                        Foreground = height.HasValue ? valueBrush : emptyTextBrush,
                        IsHitTestVisible = false,
                    };

                    Canvas.SetLeft(label, left);
                    Canvas.SetTop(label, top);
                    Map2DCanvas.Children.Add(label);
                }
            }
        }
        finally
        {
            _buildingMap2D = false;
        }
    }

    // ------------------------------------------------------------------ trilhas

    private void UpdatePathLayers()
    {
        bool progressMode = _viewModel?.Machine.VisualLine >= 0;

        if (!progressMode)
        {
            if (_staticPathLayersReady) return;
            BuildStaticPathLayers();
            return;
        }

        // SP1 (auditoria 09): o tick de progresso era um rebuild TOTAL — limpava as camadas,
        // re-iterava todos os N segmentos e recriava 6-7 LinesVisual3D a cada 180 ms (LOH +
        // re-adição da cena). Agora o "pendente" é desenhado UMA vez e o tick só move a
        // cabeça: busca binária sobre as linhas + append do delta.
        int currentLine = _viewModel?.Machine.VisualLine ?? -1;

        if (!_progressLayersReady)
        {
            BuildProgressLayers();
        }

        UpdateProgressHead(currentLine);
    }

    private void BuildStaticPathLayers()
    {
        ClearLayer("cuts");
        ClearLayer("rapids");

        if (_segments.Count == 0) return;

        RefreshMapMetrics();

        var process = ProcessColor();
        if (HasStock) AddKerfVisual(Blend(Laminate, ThemeColor("Color.Cyan", PaletteLowFallback), 0.55));
        var rapidColor = ThemeColor("Color.LineHi", Color.FromRgb(0x70, 0x7C, 0x8E));
        rapidColor.A = 125;
        if (HasStock) rapidColor = Color.FromRgb(0x6E, 0x3E, 0x1E); // no cobre os deslocamentos recuam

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
                if (IsHole(segment)) drillPoints.Add(DisplayPoint(new Point3D(segment.Start.X, segment.Start.Y, 0.04)));
                continue;
            }

            double depth = Math.Max(Math.Abs(segment.Start.Z), Math.Abs(segment.End.Z));
            double ratio = (depth - minCutDepth) / depthRange;
            int band = Math.Clamp((int)Math.Round(ratio * (depthBands.Length - 1)), 0, depthBands.Length - 1);
            AddPair(depthBands[band], DisplayPoint(segment.Start), DisplayPoint(segment.End));
        }

        for (int band = 0; band < depthBands.Length; band++)
        {
            // Sobre o cobre, de topo, o sulco (uma forma só, em ciano escuro) já é o percurso: linhas
            // por cima viravam listras.
            if (HasStock && _topView) break;
            Color depthColor = ShadeProcessColor(process, 0.52 + 0.12 * band);
            AddVisual("cuts", CreateLines(depthBands[band], depthColor, 2.25));
        }

        AddVisual("cuts", CreateLines(feedLinks, rapidColor, 1.15));

        if (drillPoints.Count > 0)
        {
            var points = new PointsVisual3D
            {
                Color = process,
                Size = 5,
            };
            points.Points = new Point3DCollection(drillPoints);
            AddVisual("cuts", points);
        }

        AddVisual("rapids", CreateLines(rapids, rapidColor, 0.85));

        _staticPathLayersReady = true;
        _progressLayersReady = false;
    }

    /// <summary>
    /// Desenha uma vez o que não muda durante o job: o caminho pendente inteiro (o concluído
    /// é pintado por cima, mais largo), os avanços, os furos e os rapids. Também prepara o
    /// array de pares em coordenadas de cena e a linha de origem de cada segmento para a
    /// busca binária da cabeça.
    /// </summary>
    private void BuildProgressLayers()
    {
        ClearLayer("cuts");
        ClearLayer("rapids");

        _progressPairs = new Point3DCollection();
        _progressLines = Array.Empty<int>();
        _progressCompletedCount = 0;
        _progressCompleted = null;
        _progressActive = null;
        _progressActiveStart = -1;
        _progressActiveEnd = -1;
        _staticPathLayersReady = false;

        if (_segments.Count == 0)
        {
            _progressLayersReady = true;
            return;
        }

        RefreshMapMetrics();
        if (HasStock) AddKerfVisual(Laminate);

        var pendingColor = ThemeColor("Color.TextLow", Color.FromRgb(0x72, 0x7E, 0x8F));
        var rapidColor = ThemeColor("Color.LineHi", Color.FromRgb(0x70, 0x7C, 0x8E));
        rapidColor.A = 125;
        if (HasStock) rapidColor = Color.FromRgb(0x6E, 0x3E, 0x1E); // no cobre os deslocamentos recuam
        Color doneColor = ThemeColor("Color.Cyan", PaletteLowFallback);

        var pending = new List<Point3D>();
        var feedLinks = new List<Point3D>();
        var rapids = new List<Point3D>();
        var drillPoints = new List<Point3D>();
        var lines = new List<int>();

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
                if (IsHole(segment)) drillPoints.Add(DisplayPoint(new Point3D(segment.Start.X, segment.Start.Y, 0.04)));
                continue;
            }

            var a = DisplayPoint(segment.Start);
            var b = DisplayPoint(segment.End);
            lines.Add(segment.SourceLine);
            pending.Add(a);
            pending.Add(b);
            _progressPairs.Add(a);
            _progressPairs.Add(b);
        }

        _progressLines = lines.ToArray();

        if (!(HasStock && _topView)) AddVisual("cuts", CreateLines(pending, pendingColor, 1.6));

        if (drillPoints.Count > 0)
        {
            var points = new PointsVisual3D
            {
                Color = pendingColor,
                Size = 5,
            };
            points.Points = new Point3DCollection(drillPoints);
            AddVisual("cuts", points);
        }

        AddVisual("cuts", CreateLines(feedLinks, rapidColor, 1.15));
        AddVisual("rapids", CreateLines(rapids, rapidColor, 0.85));

        // Cabeça do progresso: o concluído cresce por append (mais largo que o pendente, para
        // cobri-lo); o ativo desenha no máximo os segmentos da linha atual.
        _progressCompleted = CreateLines(Array.Empty<Point3D>(), doneColor, 2.0);
        AddVisual("cuts", _progressCompleted);
        _progressActive = CreateLines(Array.Empty<Point3D>(), ProcessColor(), 2.7);
        AddVisual("cuts", _progressActive);

        _progressLayersReady = true;
    }

    private void UpdateProgressHead(int currentLine)
    {
        if (_progressPairs is null || _progressLines is null
            || _progressCompleted is null || _progressActive is null)
        {
            return;
        }

        // Busca binária: _segments vem em ordem de SourceLine (BuildSegments percorre o arquivo).
        int lo = 0, hi = _progressLines.Length;
        while (lo < hi)
        {
            int mid = (lo + hi) / 2;
            if (_progressLines[mid] < currentLine) lo = mid + 1; else hi = mid;
        }

        int completedCount = lo;
        int activeEnd = lo;
        while (activeEnd < _progressLines.Length && _progressLines[activeEnd] == currentLine)
        {
            activeEnd++;
        }

        // Perf: o LinesVisual3D refaz a malha a cada mudança da coleção, então um Add por ponto
        // custava O(delta × concluído) por tick. Agora cada camada troca a coleção uma vez, e só
        // quando muda de fato.
        if (completedCount != _progressCompletedCount)
        {
            var completed = new Point3DCollection(completedCount * 2);
            for (int i = 0; i < completedCount * 2; i++) completed.Add(_progressPairs[i]);
            completed.Freeze();
            _progressCompleted.Points = completed;
            _progressCompletedCount = completedCount;
        }

        if (completedCount != _progressActiveStart || activeEnd != _progressActiveEnd)
        {
            var active = new Point3DCollection(Math.Max(0, activeEnd - completedCount) * 2);
            for (int i = completedCount * 2; i < activeEnd * 2; i++) active.Add(_progressPairs[i]);
            active.Freeze();
            _progressActive.Points = active;
            _progressActiveStart = completedCount;
            _progressActiveEnd = activeEnd;
        }
    }

    private Point3D DisplayPoint(Point3D point) => DisplayPoint(point, rapid: false);

    /// <summary>
    /// Work coordinates to scene coordinates. With the map surface on screen the path rides on
    /// top of it; drawing at the raw (exaggerated) Z would bury the toolpath inside the mesh.
    /// </summary>
    private Point3D DisplayPoint(Point3D point, bool rapid)
    {
        double x = point.X - _sceneMinX;
        double y = point.Y - _sceneMinY;

        if (TryMapZ(point.X, point.Y, out double surfaceZ))
        {
            return new Point3D(x, y, surfaceZ + (rapid ? MapRapidClearance : MapTraceClearance));
        }

        double z = _topView ? 0.035 : point.Z * _zExaggeration + 0.035;
        return new Point3D(x, y, z);
    }

    private void AddDashed(ICollection<Point3D> points, Point3D start, Point3D end)
    {
        Point3D a = DisplayPoint(start, rapid: true);
        Point3D b = DisplayPoint(end, rapid: true);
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
        var marker = NewLines(ThemeColor("Color.Accent", Color.FromRgb(0xFF, 0x3D, 0x9A)), 1.6);
        return marker;
    }

    private void UpdateToolMarker()
    {
        if (_toolMarker is null) return;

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

        bool visible = position is Point3D && _layerVisibility.GetValueOrDefault("tool", true);
        // Perf: o tick de 180 ms redesenhava o marcador (~46 pontos, malha refeita) mesmo parado.
        // Tudo o que muda o desenho: inclui o que o TryMapZ lê (camada do mapa, grade, altura mínima)
        // e uma revisão que sobe a cada ponto novo do mapa durante a sondagem.
        var key = (visible ? position : null, _topView, _sceneMinX, _sceneMinY, _width, _height, _zExaggeration,
            _mapKey, _layerVisibility.GetValueOrDefault("map", true), CompleteGrid(), _mapMinHeight, _mapRevision);
        if (_toolMarkerKey is { } previous && previous.Equals(key) && ReferenceEquals(_toolMarkerVisual, _toolMarker)) return;
        _toolMarkerKey = key;
        _toolMarkerVisual = _toolMarker;

        var points = new Point3DCollection(52);
        if (_toolStar is not null) _toolStar.Transform = new ScaleTransform3D(0, 0, 0);
        if (!visible || position is not Point3D tool)
        {
            _toolMarker.Points = points;
            return;
        }

        Point3D center = DisplayPoint(tool);
        bool onMap = TryMapZ(tool.X, tool.Y, out _);
        double radius = Math.Clamp(Math.Max(_width, _height) * 0.012, 0.8, 2.5);

        if (!_topView)
        {
            double tipHeight = Math.Clamp(Math.Max(_width, _height) * 0.08, 4, 14);
            points.Add(new Point3D(center.X, center.Y, center.Z + tipHeight));
            points.Add(center);
        }

        // On the map the ring sits on the surface with the marker; without it, on the board.
        double ringZ = onMap ? center.Z + 0.03 : _topView ? 0.06 : 0.045;

        for (int i = 0; i <= 40; i++)
        {
            double angle = i * Math.PI * 2 / 40;
            points.Add(new Point3D(center.X + radius * Math.Cos(angle), center.Y + radius * Math.Sin(angle), ringZ));
        }

        // De topo, a estrela marca o XY atual (braços finos cruzam no ponto exato).
        if (_topView && _toolStar is not null)
        {
            _toolStar.Transform = new TranslateTransform3D(center.X, center.Y, ringZ + 0.02);
        }
        _toolMarker.Points = points;
    }

    private Color ProcessColor()
    {
        Color process = _viewModel?.Queue.Count > 0 && _viewModel.Queue[0].Accent is SolidColorBrush brush
            ? brush.Color
            : ThemeColor("Color.Isolation", Color.FromRgb(0x2D, 0xE2, 0xE6));

        // Keep the machining path visually dominant over travel and background.
        // Preserve the process accent while lifting its contrast for the dark 3D scene.
        process = Blend(process, Colors.White, 0.22);

        // Sobre a superfície do mapa a cor do processo se perde (ciano sobre ciano). Aclarar o
        // traçado mantém o caminho legível sem trocar a codificação de cor.
        bool mapOnTop = CompleteGrid() is not null && _layerVisibility.GetValueOrDefault("map", true);
        return mapOnTop ? Blend(process, Colors.White, 0.62) : process;
    }

    private static Color ShadeProcessColor(Color color, double factor) => Color.FromRgb(
        (byte)Math.Clamp(color.R * factor, 0, 255),
        (byte)Math.Clamp(color.G * factor, 0, 255),
        (byte)Math.Clamp(color.B * factor, 0, 255));

    private Color ThemeColor(string key, Color fallback) => TryFindResource(key) switch
    {
        Color color => color,
        SolidColorBrush brush => brush.Color,
        _ => fallback,
    };

    /// <summary>Troca de tema: descarta o que foi pintado com as cores antigas e remonta a cena.</summary>
    private void OnThemeChanged(object? sender, EventArgs e)
    {
        _heightPalette = null;
        _heightGradient = null;
        _chipActive = null;

        if (_viewModel is null) return;

        BuildScene();
        if (_mapMode) BuildMap2D();
    }

    private SolidColorBrush ThemeBrush(string key, Color fallback)
    {
        if (TryFindResource(key) is SolidColorBrush brush) return brush;

        var created = new SolidColorBrush(fallback);
        created.Freeze();
        return created;
    }

    private static LinesVisual3D NewLines(Color color, double thickness) => new()
    {
        Color = color,
        Thickness = thickness,
    };

    private static LinesVisual3D CreateLines(IReadOnlyCollection<Point3D> points, Color color, double thickness)
    {
        var lines = NewLines(color, thickness);
        // Uma coleção inteira de uma vez: cada Points.Add avisa o LinesVisual3D, que refaz a malha.
        lines.Points = new Point3DCollection(points);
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
        InvalidatePathLayers();
        UpdatePathLayers();
        UpdateToolMarker();
        RequestFit();
    }

    private void OnIso(object sender, RoutedEventArgs e) => SetIso();

    private void OnFront(object sender, RoutedEventArgs e) => SetFront();

    private void SetFront()
    {
        _topView = false;
        Viewport.Camera = new PerspectiveCamera(
            new Point3D(_width / 2, -Math.Max(_width, _height) * 1.6, _height / 2),
            new Vector3D(0, Math.Max(_width, _height) * 1.6, -_height / 2),
            new Vector3D(0, 0, 1), 45);
        InvalidatePathLayers();
        UpdatePathLayers();
        UpdateToolMarker();
        RequestFit();
    }

    private void OnFit(object sender, RoutedEventArgs e) => RequestFit();

    /// <summary>Troca a vista por nome — usado pelo modo de captura (--view top|iso|front).</summary>
    public void SetView(string view)
    {
        switch (view?.ToLowerInvariant())
        {
            case "iso":
                SetIso();
                break;
            case "front":
                SetFront();
                break;
            default:
                SetTop();
                break;
        }
    }

    private void SetIso()
    {
        _topView = false;
        double span = Math.Max(_width, _height);
        Viewport.Camera = new PerspectiveCamera(
            new Point3D(_width / 2 - span * 0.9, _height / 2 - span * 1.2, span * 1.3),
            new Vector3D(span * 0.9, span * 1.2, -span * 1.3),
            new Vector3D(0, 0, 1), 45);
        InvalidatePathLayers();
        UpdatePathLayers();
        UpdateToolMarker();
        RequestFit();
    }

    private void OnLayerToggle(object sender, RoutedEventArgs e)
    {
        if (sender is not CheckBox { Tag: string layer } checkbox) return;

        SetLayerVisibility(layer, checkbox.IsChecked == true);
        if (layer != "map" && layer != "probe") return;

        // The surface sets the height the toolpath rides on, so the paths follow the toggle.
        InvalidatePathLayers();
        if (layer == "probe")
        {
            ClearLayer("probe");
            AddProbeGridVisual();
            return;
        }
        UpdatePathLayers();
        UpdateToolMarker();
    }

    private void OnZExaggeration(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: string value }
            || !double.TryParse(value, out double exaggeration)) return;

        _zExaggeration = exaggeration;
        InvalidatePathLayers();
        UpdateMapSurface();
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
        if (_mapMode) return;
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
