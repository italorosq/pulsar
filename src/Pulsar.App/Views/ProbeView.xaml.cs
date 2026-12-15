using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using Pulsar.App.ViewModels;

namespace Pulsar.App.Views;

public partial class ProbeView : UserControl
{
    private ProbeViewModel? _viewModel;

    public ProbeView()
    {
        InitializeComponent();

        DataContextChanged += (_, _) => Attach();
        Loaded += (_, _) =>
        {
            Attach();
            DrawMap();
        };
        SizeChanged += (_, _) => DrawMap();
        Unloaded += (_, _) => Detach();
        WeakEventManager<Themes.ThemePalette, EventArgs>.AddHandler(Themes.ThemePalette.Current, nameof(Themes.ThemePalette.Changed), OnThemeChanged);
    }

    private void OnThemeChanged(object? sender, EventArgs e) => DrawMap();

    private void Attach()
    {
        Detach();
        _viewModel = DataContext as ProbeViewModel;
        if (_viewModel is not null) _viewModel.MapUpdated += DrawMap;
    }

    private void Detach()
    {
        if (_viewModel is not null) _viewModel.MapUpdated -= DrawMap;
        _viewModel = null;
    }

    /// <summary>
    /// Desenha a grade como matriz de difusão: cada ponto medido vira uma célula com a cor da altura
    /// e o valor em mm. Sem dados, nada é desenhado (o host some).
    /// </summary>
    private void DrawMap()
    {
        Map.Children.Clear();

        var grid = _viewModel?.Grid;
        if (grid is null)
        {
            MapHost.Visibility = Visibility.Collapsed;
            return;
        }

        MapHost.Visibility = Visibility.Visible;

        bool hasHeights = grid.HasValidHeights;
        double min = hasHeights ? grid.MinHeight : 0;
        double max = hasHeights ? grid.MaxHeight : 0;
        double span = Math.Max(1e-6, max - min);

        // Cabe na área disponível: uma grade grande não estoura o painel nem some num canto.
        double availableWidth = MapHost.ActualWidth > 8 ? MapHost.ActualWidth : 300;
        double availableHeight = MapHost.ActualHeight > 8 ? MapHost.ActualHeight : 300;
        double cell = Math.Clamp(
            Math.Min(availableWidth / grid.SizeX, availableHeight / grid.SizeY) - 2,
            14, 64);

        Map.Width = grid.SizeX * cell;
        Map.Height = grid.SizeY * cell;

        var mono = (FontFamily)(TryFindResource("Font.Mono") ?? new FontFamily("Consolas"));
        var lineBrush = ThemeBrush("Brush.Line", Color.FromRgb(0x30, 0x36, 0x3D));
        bool showValues = cell >= 34;

        for (int y = 0; y < grid.SizeY; y++)
        {
            for (int x = 0; x < grid.SizeX; x++)
            {
                double? height = grid.Points[x, y];
                var fill = height.HasValue
                    ? HeightColor((height.Value - min) / span)
                    : ThemeBrushColor("Brush.Bg2", Color.FromRgb(0x16, 0x1B, 0x22));

                var cellRect = new Rectangle
                {
                    Width = Math.Max(6, cell - 1.5),
                    Height = Math.Max(6, cell - 1.5),
                    Fill = new SolidColorBrush(fill),
                    Stroke = lineBrush,
                    StrokeThickness = 0.8,
                    RadiusX = 2,
                    RadiusY = 2,
                    ToolTip = height.HasValue
                        ? $"X {grid.GetCoordinates(x, y).X:0.##}  Y {grid.GetCoordinates(x, y).Y:0.##}  ·  Z {height.Value:0.###} mm"
                        : "ponto não medido",
                };

                System.Windows.Controls.Canvas.SetLeft(cellRect, x * cell + 0.75);
                System.Windows.Controls.Canvas.SetTop(cellRect, (grid.SizeY - 1 - y) * cell + 0.75);
                Map.Children.Add(cellRect);

                if (!height.HasValue || !showValues) continue;

                var label = new TextBlock
                {
                    Text = height.Value.ToString("0.00"),
                    FontFamily = mono,
                    FontSize = Math.Clamp(cell * 0.2, 8, 11),
                    Foreground = new SolidColorBrush(Luminance(fill) > 0.45
                        ? Color.FromRgb(0x12, 0x06, 0x0D)
                        : Color.FromRgb(0xE6, 0xED, 0xF3)),
                    IsHitTestVisible = false,
                };

                label.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
                System.Windows.Controls.Canvas.SetLeft(label, x * cell + (cell - label.DesiredSize.Width) / 2);
                System.Windows.Controls.Canvas.SetTop(label, (grid.SizeY - 1 - y) * cell + (cell - label.DesiredSize.Height) / 2);
                Map.Children.Add(label);
            }
        }

        if (hasHeights) DrawProfiles(_viewModel!, grid.SizeY * cell, grid.SizeX * cell, min, span);
    }

    /// <summary>
    /// Os mesmos pontos vistos de lado: uma onda por fileira em Y, empilhadas de trás para a frente,
    /// como o registro de um pulsar. Só as fileiras completas entram; é leitura, não substitui a matriz.
    /// </summary>
    private void DrawProfiles(ProbeViewModel viewModel, double top, double width, double min, double span)
    {
        var grid = viewModel.Grid!;
        const double gap = 13, amplitude = 26;
        if (grid.SizeX < 2 || grid.SizeY < 2) return;

        var background = ThemeBrush("Brush.Bg0", Color.FromRgb(0x0B, 0x0E, 0x18));
        double baseY = top + amplitude + 22;
        int drawn = 0;

        for (int y = grid.SizeY - 1; y >= 0; y--)
        {
            var points = new PointCollection();
            double sum = 0;
            for (int x = 0; x < grid.SizeX; x++)
            {
                double? height = grid.Points[x, y];
                if (height is null) break;
                double ratio = (height.Value - min) / span;
                sum += ratio;
                points.Add(new Point((x + 0.5) * width / grid.SizeX, baseY + drawn * gap - ratio * amplitude));
            }

            if (points.Count < grid.SizeX) continue;

            double floor = baseY + drawn * gap;
            var area = new PointCollection(points) { new(points[^1].X, floor + 2), new(points[0].X, floor + 2) };
            Map.Children.Add(new Polygon { Points = area, Fill = background, IsHitTestVisible = false });
            Map.Children.Add(new Polyline
            {
                Points = points,
                Stroke = new SolidColorBrush(HeightColor(sum / grid.SizeX)),
                StrokeThickness = 1.5,
                StrokeLineJoin = PenLineJoin.Round,
                IsHitTestVisible = false,
            });
            drawn++;
        }

        if (drawn == 0) return;

        var title = new TextBlock
        {
            Text = "Perfis por fileira",
            FontSize = 11,
            Foreground = ThemeBrush("Brush.TextDim", Colors.Gray),
        };
        System.Windows.Controls.Canvas.SetTop(title, top + 6);
        Map.Children.Add(title);
        Map.Height = baseY + (drawn - 1) * gap + 6;
    }

    private Brush ThemeBrush(string key, Color fallback) =>
        TryFindResource(key) as Brush ?? new SolidColorBrush(fallback);

    private Color ThemeBrushColor(string key, Color fallback) => TryFindResource(key) switch
    {
        SolidColorBrush brush => brush.Color,
        Color color => color,
        _ => fallback,
    };

    private static double Luminance(Color color) =>
        (0.2126 * color.R + 0.7152 * color.G + 0.0722 * color.B) / 255.0;

    /// <summary>Aço no ponto mais baixo, osso no meio, cobre no mais alto (tokens Color.Map.*).</summary>
    private static Color HeightColor(double ratio)
    {
        ratio = Math.Clamp(ratio, 0, 1);

        static Color Token(string key, Color fallback) =>
            Application.Current?.TryFindResource(key) is Color c ? c : fallback;

        var low = Token("Color.Map.Low", Color.FromRgb(0x4F, 0x7A, 0x99));
        var mid = Token("Color.Map.Mid", Color.FromRgb(0xD9, 0xD2, 0xC5));
        var high = Token("Color.Map.High", Color.FromRgb(0xC8, 0x78, 0x3E));

        var (from, to, t) = ratio < 0.5
            ? (low, mid, ratio * 2)
            : (mid, high, (ratio - 0.5) * 2);

        return Color.FromRgb(
            (byte)(from.R + (to.R - from.R) * t),
            (byte)(from.G + (to.G - from.G) * t),
            (byte)(from.B + (to.B - from.B) * t));
    }
}
