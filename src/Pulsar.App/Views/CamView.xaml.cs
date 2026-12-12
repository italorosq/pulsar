using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using Pulsar.App.ViewModels;
using Pulsar.Core.Geometry;
using Pulsar.Core.Gerber;
using Pulsar.Core.Import;

namespace Pulsar.App.Views;

public partial class CamView : UserControl
{
    private CamViewModel? _viewModel;

    public CamView()
    {
        InitializeComponent();
        DataContextChanged += (_, _) => Attach();
        Loaded += (_, _) => { Attach(); Draw(); };
        Unloaded += (_, _) => Detach();
        Preview.SizeChanged += (_, _) => Draw();
        Drop += OnDrop;
    }

    private void Attach()
    {
        Detach();
        _viewModel = DataContext as CamViewModel;
        if (_viewModel is not null) _viewModel.PreviewChanged += Draw;
    }

    private void Detach()
    {
        if (_viewModel is not null) _viewModel.PreviewChanged -= Draw;
        _viewModel = null;
    }

    private void OnDrop(object sender, DragEventArgs e)
    {
        if (e.Data.GetData(DataFormats.FileDrop) is string[] files && files.Length > 0)
        {
            _viewModel?.Import(files);
        }
    }

    /// <summary>Every layer with a role, in its colour, scaled to the board outline.</summary>
    private void Draw()
    {
        Preview.Children.Clear();
        var board = _viewModel?.Board;
        PreviewEmpty.Visibility = board is null ? Visibility.Visible : Visibility.Collapsed;
        if (board is null || Preview.ActualWidth < 10 || Preview.ActualHeight < 10) return;

        var bounds = board.BoardBounds;
        if (bounds.Width <= 0 || bounds.Height <= 0) return;

        double scale = Math.Min((Preview.ActualWidth - 12) / bounds.Width, (Preview.ActualHeight - 12) / bounds.Height);
        double ox = (Preview.ActualWidth - bounds.Width * scale) / 2;
        double oy = (Preview.ActualHeight - bounds.Height * scale) / 2;
        Point Map(double x, double y) => new(ox + (x - bounds.MinX) * scale, oy + (bounds.MaxY - y) * scale);

        foreach (var layer in board.Layers.Where(l => l.Role != LayerRole.Ignore))
        {
            if (layer.Gerber is not null && layer.Role is LayerRole.Isolation or LayerRole.IsolationBottom)
            {
                var color = layer.Role == LayerRole.Isolation ? Color.FromArgb(0xB0, 0xC8, 0x78, 0x3E) : Color.FromArgb(0x90, 0x5B, 0x8D, 0xEF);
                AddPolygons(GerberGeometryBuilder.Build(layer.Gerber), new SolidColorBrush(color), null, Map);
            }
            else if (layer.Gerber is not null && layer.Role == LayerRole.Cutout)
            {
                var stroke = new SolidColorBrush(Color.FromRgb(0xD6, 0xC3, 0x5A));
                foreach (var obj in layer.Gerber.Objects.OfType<GerberStroke>())
                {
                    var line = new Polyline { Stroke = stroke, StrokeThickness = 1.2 };
                    foreach (var p in obj.Points) line.Points.Add(Map(p.X, p.Y));
                    Preview.Children.Add(line);
                }
            }
            else if (layer.Drill is not null && layer.Role == LayerRole.Drilling)
            {
                foreach (var hit in layer.Drill.Hits)
                {
                    double d = Math.Max(2, (layer.Drill.Tool(hit.ToolNumber)?.DiameterMm ?? 0.8) * scale);
                    var at = Map(hit.At.X, hit.At.Y);
                    var dot = new Ellipse { Width = d, Height = d, Fill = Brushes.WhiteSmoke };
                    Canvas.SetLeft(dot, at.X - d / 2);
                    Canvas.SetTop(dot, at.Y - d / 2);
                    Preview.Children.Add(dot);
                }
            }
        }
    }

    private void AddPolygons(PolygonSet set, Brush fill, Brush? stroke, Func<double, double, Point> map)
    {
        var geometry = new StreamGeometry { FillRule = FillRule.Nonzero };
        using (var ctx = geometry.Open())
        {
            foreach (var polygon in set.ToPolygons())
            {
                if (polygon.Count < 3) continue;
                ctx.BeginFigure(map(polygon[0].X, polygon[0].Y), true, true);
                ctx.PolyLineTo(polygon.Skip(1).Select(p => map(p.X, p.Y)).ToList(), false, false);
            }
        }

        geometry.Freeze();
        Preview.Children.Add(new Path { Data = geometry, Fill = fill, Stroke = stroke });
    }
}
