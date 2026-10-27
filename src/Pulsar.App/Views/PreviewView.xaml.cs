using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using Pulsar.App.ViewModels;
using Pulsar.Core.Cam;
using Pulsar.Core.Geometry;

namespace Pulsar.App.Views;

/// <summary>
/// Draws the board and every toolpath on a fixed-scale canvas inside a Viewbox, so the preview
/// always fits the panel. The 3D viewport is a follow-up: WPF 3D renders a lone quad here but
/// not the composed scene.
/// </summary>
public partial class PreviewView : UserControl
{
    private const double PixelsPerMm = 6;

    private PreviewViewModel? _viewModel;

    public PreviewView()
    {
        InitializeComponent();

        DataContextChanged += (_, _) => Attach();
        Loaded += (_, _) =>
        {
            Attach();
            Rebuild();
        };
        Unloaded += (_, _) => Detach();
    }

    private void Attach()
    {
        Detach();
        _viewModel = DataContext as PreviewViewModel;
        if (_viewModel is not null) _viewModel.PropertyChanged += OnViewModelChanged;
    }

    private void Detach()
    {
        if (_viewModel is not null) _viewModel.PropertyChanged -= OnViewModelChanged;
        _viewModel = null;
    }

    private void OnViewModelChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(PreviewViewModel.Job)) Rebuild();
    }

    private void Rebuild()
    {
        Surface.Children.Clear();

        if (_viewModel?.Job is not { } job) return;

        double width = job.BoardBounds.Width;
        double height = job.BoardBounds.Height;
        if (width <= 0 || height <= 0) return;

        Surface.Width = width * PixelsPerMm;
        Surface.Height = height * PixelsPerMm;

        Point ToScreen(PointMm p) => new(p.X * PixelsPerMm, (height - p.Y) * PixelsPerMm);

        var board = new Rectangle
        {
            Width = Surface.Width,
            Height = Surface.Height,
            Fill = new SolidColorBrush(Color.FromRgb(0x10, 0x4A, 0x2C)),
            Stroke = new SolidColorBrush(Color.FromRgb(0x2C, 0x7A, 0x4E)),
            StrokeThickness = 1,
        };

        Canvas.SetLeft(board, 0);
        Canvas.SetTop(board, 0);
        Surface.Children.Add(board);

        foreach (var operation in job.Operations)
        {
            var color = operation.Kind switch
            {
                ToolpathKind.Isolation => Color.FromRgb(0x3D, 0xDC, 0x97),
                ToolpathKind.Drill => Color.FromRgb(0xFF, 0xB0, 0x20),
                _ => Color.FromRgb(0x4C, 0x9A, 0xFF),
            };

            var brush = new SolidColorBrush(color);

            foreach (var path in operation.Paths)
            {
                if (path.Kind == ToolpathKind.Drill && path.Points.Count == 1)
                {
                    var at = ToScreen(path.Points[0]);
                    double size = Math.Max(3, operation.Tool.DiameterMm * PixelsPerMm);
                    var dot = new Ellipse { Width = size, Height = size, Fill = brush };

                    Canvas.SetLeft(dot, at.X - size / 2);
                    Canvas.SetTop(dot, at.Y - size / 2);
                    Surface.Children.Add(dot);
                    continue;
                }

                if (path.Points.Count < 2) continue;

                var polyline = new Polyline
                {
                    Stroke = brush,
                    StrokeThickness = 0.9,
                    StrokeLineJoin = PenLineJoin.Round,
                };

                foreach (var point in path.Points) polyline.Points.Add(ToScreen(point));

                Surface.Children.Add(polyline);
            }
        }
    }
}

