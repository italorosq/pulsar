using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using Pulsar.App.ViewModels;

namespace Pulsar.App.Views;

public partial class ProbeView : UserControl
{
    private const double CellSize = 44;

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

    private void DrawMap()
    {
        Map.Children.Clear();

        var grid = _viewModel?.Grid;
        MapHost.Visibility = grid is null ? Visibility.Collapsed : Visibility.Visible;
        if (grid is null) return;

        bool hasHeights = grid.HasValidHeights;
        double min = hasHeights ? grid.MinHeight : 0;
        double max = hasHeights ? grid.MaxHeight : 0;
        double span = Math.Max(1e-6, max - min);

        Map.Width = grid.SizeX * CellSize;
        Map.Height = grid.SizeY * CellSize;

        for (int y = 0; y < grid.SizeY; y++)
        {
            for (int x = 0; x < grid.SizeX; x++)
            {
                double? height = grid.Points[x, y];

                var cell = new Rectangle
                {
                    Width = CellSize - 2,
                    Height = CellSize - 2,
                    Fill = height.HasValue
                        ? new SolidColorBrush(HeightColor((height.Value - min) / span))
                        : ThemeBrush("Brush.Bg2", Colors.DimGray),
                    Stroke = ThemeBrush("Brush.Line", Colors.DimGray),
                    StrokeThickness = 1,
                };

                Canvas.SetLeft(cell, x * CellSize);
                Canvas.SetTop(cell, (grid.SizeY - 1 - y) * CellSize);
                Map.Children.Add(cell);

                if (!height.HasValue) continue;

                var label = new TextBlock
                {
                    Text = height.Value.ToString("0.000"),
                    FontFamily = (FontFamily)(TryFindResource("Font.Mono") ?? new FontFamily("Consolas")),
                    FontSize = 9,
                    Foreground = ThemeBrush("Brush.Text", Colors.White),
                };

                Canvas.SetLeft(label, x * CellSize + 6);
                Canvas.SetTop(label, (grid.SizeY - 1 - y) * CellSize + 15);
                Map.Children.Add(label);
            }
        }
    }

    private Brush ThemeBrush(string key, Color fallback) =>
        TryFindResource(key) as Brush ?? new SolidColorBrush(fallback);

    /// <summary>Blue for the lowest point, green in the middle, red for the highest.</summary>
    private static Color HeightColor(double ratio)
    {
        ratio = Math.Clamp(ratio, 0, 1);

        byte red = ratio < 0.5 ? (byte)(ratio * 2 * 210) : (byte)210;
        byte green = ratio < 0.5 ? (byte)150 : (byte)((1 - ratio) * 2 * 150);

        return Color.FromRgb(red, green, 60);
    }
}
