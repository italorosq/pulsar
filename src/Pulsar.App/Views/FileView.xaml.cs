using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using Pulsar.App.ViewModels;

namespace Pulsar.App.Views;

public partial class FileView : UserControl
{
    private const double PixelsPerMm = 6;

    private FileViewModel? _viewModel;

    public FileView()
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
        _viewModel = DataContext as FileViewModel;
        if (_viewModel is not null) _viewModel.PropertyChanged += OnViewModelChanged;
    }

    private void Detach()
    {
        if (_viewModel is not null) _viewModel.PropertyChanged -= OnViewModelChanged;
        _viewModel = null;
    }

    private void OnViewModelChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(FileViewModel.Segments)) Rebuild();
    }

    private void Rebuild()
    {
        Surface.Children.Clear();

        if (_viewModel is not { HasFile: true, Segments.Count: > 0 } vm) return;

        double maxX = vm.Segments.Max(s => Math.Max(s.A.X, s.B.X));
        double minX = vm.Segments.Min(s => Math.Min(s.A.X, s.B.X));
        double maxY = vm.Segments.Max(s => Math.Max(s.A.Y, s.B.Y));
        double minY = vm.Segments.Min(s => Math.Min(s.A.Y, s.B.Y));

        double width = Math.Max(1, maxX - minX);
        double height = Math.Max(1, maxY - minY);

        Surface.Width = width * PixelsPerMm + 20;
        Surface.Height = height * PixelsPerMm + 20;

        Point ToScreen(double x, double y) =>
            new((x - minX) * PixelsPerMm + 10, (maxY - y) * PixelsPerMm + 10);

        var cut = new SolidColorBrush(Color.FromRgb(0x3D, 0xDC, 0x97));
        var travel = new SolidColorBrush(Color.FromRgb(0x6B, 0x7A, 0x90));

        foreach (var segment in vm.Segments)
        {
            Surface.Children.Add(new Line
            {
                X1 = ToScreen(segment.A.X, segment.A.Y).X,
                Y1 = ToScreen(segment.A.X, segment.A.Y).Y,
                X2 = ToScreen(segment.B.X, segment.B.Y).X,
                Y2 = ToScreen(segment.B.X, segment.B.Y).Y,
                Stroke = segment.Cut ? cut : travel,
                StrokeThickness = segment.Cut ? 0.9 : 0.5,
            });
        }
    }
}
