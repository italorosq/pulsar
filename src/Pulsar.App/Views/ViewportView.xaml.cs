using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Media3D;
using HelixToolkit.Wpf;

namespace Pulsar.App.Views;

/// <summary>
/// The 3D scene: the board as a slab with its top face on Z=0, the work grid, the board outline and
/// the tool marker. The stone of the scene is the work coordinate system, so the G-code reads as is.
/// </summary>
public partial class ViewportView : UserControl
{
    private const double BoardWidth = 100;
    private const double BoardHeight = 80;
    private const double BoardThickness = 1.6;

    public ViewportView()
    {
        InitializeComponent();
        BuildScene();
    }

    private void BuildScene()
    {
        var board = new BoxVisual3D
        {
            Center = new Point3D(BoardWidth / 2, BoardHeight / 2, -BoardThickness / 2),
            Length = BoardWidth,
            Width = BoardHeight,
            Height = BoardThickness,
            Material = Material(0x12, 0x32, 0x2A),
        };

        Viewport.Children.Add(board);
        Viewport.Children.Add(Grid());
        Viewport.Children.Add(Outline());
        Viewport.Children.Add(ToolMarker());

        SetIso();
    }

    private LinesVisual3D Grid()
    {
        var lines = new LinesVisual3D
        {
            Color = Color.FromRgb(0x24, 0x40, 0x2F),
            Thickness = 1,
        };

        for (double x = 0; x <= BoardWidth; x += 10)
        {
            lines.Points.Add(new Point3D(x, 0, 0.01));
            lines.Points.Add(new Point3D(x, BoardHeight, 0.01));
        }

        for (double y = 0; y <= BoardHeight; y += 10)
        {
            lines.Points.Add(new Point3D(0, y, 0.01));
            lines.Points.Add(new Point3D(BoardWidth, y, 0.01));
        }

        return lines;
    }

    private LinesVisual3D Outline()
    {
        var outline = new LinesVisual3D
        {
            Color = Color.FromRgb(0x5E, 0xE6, 0xE0),
            Thickness = 1.5,
        };

        outline.Points.Add(new Point3D(0, 0, 0.02));
        outline.Points.Add(new Point3D(BoardWidth, 0, 0.02));
        outline.Points.Add(new Point3D(BoardWidth, BoardHeight, 0.02));
        outline.Points.Add(new Point3D(0, BoardHeight, 0.02));
        outline.Points.Add(new Point3D(0, 0, 0.02));

        return outline;
    }

    private LinesVisual3D ToolMarker()
    {
        var marker = new LinesVisual3D
        {
            Color = Color.FromRgb(0xD9, 0xA9, 0x3E),
            Thickness = 1.5,
        };

        double x = BoardWidth / 2;
        double y = BoardHeight / 2;

        marker.Points.Add(new Point3D(x, y, 30));
        marker.Points.Add(new Point3D(x, y, 0));

        for (int i = 0; i <= 64; i++)
        {
            double angle = i * Math.PI * 2 / 64;
            marker.Points.Add(new Point3D(x + 3 * Math.Cos(angle), y + 3 * Math.Sin(angle), 0.05));
        }

        return marker;
    }

    private static Material Material(byte r, byte g, byte b) =>
        new DiffuseMaterial(new SolidColorBrush(Color.FromRgb(r, g, b)));

    private void OnTop(object sender, RoutedEventArgs e)
    {
        Viewport.Camera = new OrthographicCamera(
            new Point3D(BoardWidth / 2, BoardHeight / 2, 160),
            new Vector3D(0, 0, -1), new Vector3D(0, 1, 0), 1);
        Fit();
    }

    private void OnIso(object sender, RoutedEventArgs e) => SetIso();

    private void OnFront(object sender, RoutedEventArgs e)
    {
        Viewport.Camera = new PerspectiveCamera(
            new Point3D(BoardWidth / 2, -140, BoardHeight / 2),
            new Vector3D(0, 1, 0), new Vector3D(0, 0, 1), 45);
        Fit();
    }

    private void OnFit(object sender, RoutedEventArgs e) => Fit();

    private void SetIso()
    {
        Viewport.Camera = new PerspectiveCamera(
            new Point3D(-40, -90, 110),
            new Vector3D(BoardWidth / 2 + 40, BoardHeight / 2 + 90, -110),
            new Vector3D(0, 0, 1), 45);
        Fit();
    }

    private void Fit()
    {
        Viewport.ZoomExtents(0);
    }
}
