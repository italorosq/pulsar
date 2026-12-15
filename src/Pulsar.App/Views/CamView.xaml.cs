using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using Pulsar.App.ViewModels;
using Pulsar.Core.Geometry;
using Pulsar.Core.Gerber;
using Pulsar.Core.Import;

namespace Pulsar.App.Views;

/// <summary>Which part of the import → layers → CAM flow the page shows.</summary>
public enum CamSection
{
    Import,
    Layers,
    Cam,
}

public partial class CamView : UserControl
{
    private CamViewModel? _viewModel;

    public CamView() : this(CamSection.Import)
    {
    }

    public CamView(CamSection section)
    {
        InitializeComponent();

        // Importar mostra o resumo e os botões; Camadas, a lista com a prévia; CAM, os perfis e a saída.
        ImportSection.Visibility = section == CamSection.Import ? Visibility.Visible : Visibility.Collapsed;
        LayersSection.Visibility = section == CamSection.Layers ? Visibility.Visible : Visibility.Collapsed;
        ProfilesSection.Visibility = section == CamSection.Cam ? Visibility.Visible : Visibility.Collapsed;
        DataContextChanged += (_, _) => Attach();
        Loaded += (_, _) => { Attach(); Draw(); };
        Unloaded += (_, _) => Detach();
        WeakEventManager<Themes.ThemePalette, EventArgs>.AddHandler(Themes.ThemePalette.Current, nameof(Themes.ThemePalette.Changed), OnThemeChanged);
        Preview.SizeChanged += (_, _) => Draw();
        Drop += OnDrop;
    }

    private void OnThemeChanged(object? sender, EventArgs e) => Draw();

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
                var baseColor = (Color)FindResource(layer.Role == LayerRole.Isolation ? "Color.Isolation" : "Color.Map.Low");
                var color = Color.FromArgb(0xB4, baseColor.R, baseColor.G, baseColor.B);
                AddPolygons(GerberGeometryBuilder.Build(layer.Gerber), new SolidColorBrush(color), null, Map);
            }
            else if (layer.Gerber is not null && layer.Role == LayerRole.Cutout)
            {
                var stroke = (Brush)FindResource("Brush.Contour");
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
                    var dot = new Ellipse { Width = d, Height = d, Fill = (Brush)FindResource("Brush.Drill") };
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
