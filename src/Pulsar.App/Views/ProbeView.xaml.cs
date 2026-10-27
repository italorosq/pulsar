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
    }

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
    }

    private Brush ThemeBrush(string key, Color fallback) =>
        TryFindResource(key) as Brush ?? new SolidColorBrush(fallback);

    private Color ThemeBrushColor(string key, Color fallback) =>
        TryFindResource(key) is SolidColorBrush brush ? brush.Color : fallback;

    private static double Luminance(Color color) =>
        (0.2126 * color.R + 0.7152 * color.G + 0.0722 * color.B) / 255.0;

    /// <summary>Ciano no ponto mais baixo, âmbar no meio, magenta no mais alto (retrowave).</summary>
    private static Color HeightColor(double ratio)
    {
        ratio = Math.Clamp(ratio, 0, 1);

        var low = Color.FromRgb(0x2D, 0xE2, 0xE6);
        var mid = Color.FromRgb(0x9B, 0x8C, 0xFF);
        var high = Color.FromRgb(0xFF, 0x3D, 0x9A);

        var (from, to, t) = ratio < 0.5
            ? (low, mid, ratio * 2)
            : (mid, high, (ratio - 0.5) * 2);

        return Color.FromRgb(
            (byte)(from.R + (to.R - from.R) * t),
            (byte)(from.G + (to.G - from.G) * t),
            (byte)(from.B + (to.B - from.B) * t));
    }
}
