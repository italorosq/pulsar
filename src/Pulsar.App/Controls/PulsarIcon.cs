using System.Windows;
using System.Windows.Media;

namespace Pulsar.App.Controls;

/// <summary>
/// One icon from the brand sheet, drawn on the 24x24 grid: a Primary layer in the text brush and an
/// Accent layer in gold. Icons that only have an Accent layer (executar, ok) draw just that layer.
/// </summary>
public sealed class PulsarIcon : FrameworkElement
{
    public static readonly DependencyProperty IconProperty = DependencyProperty.Register(
        nameof(Icon), typeof(string), typeof(PulsarIcon),
        new FrameworkPropertyMetadata(string.Empty,
            FrameworkPropertyMetadataOptions.AffectsRender | FrameworkPropertyMetadataOptions.AffectsMeasure,
            OnIconChanged));

    public static readonly DependencyProperty SizeProperty = DependencyProperty.Register(
        nameof(Size), typeof(double), typeof(PulsarIcon),
        new FrameworkPropertyMetadata(18.0,
            FrameworkPropertyMetadataOptions.AffectsRender | FrameworkPropertyMetadataOptions.AffectsMeasure,
            OnSizeChanged));

    public static readonly DependencyProperty StrokeThicknessProperty = DependencyProperty.Register(
        nameof(StrokeThickness), typeof(double), typeof(PulsarIcon),
        new FrameworkPropertyMetadata(1.75, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty PrimaryBrushProperty = DependencyProperty.Register(
        nameof(PrimaryBrush), typeof(Brush), typeof(PulsarIcon),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty AccentBrushProperty = DependencyProperty.Register(
        nameof(AccentBrush), typeof(Brush), typeof(PulsarIcon),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

    private Geometry? _primary;
    private Geometry? _accent;

    public PulsarIcon()
    {
        SetResourceReference(PrimaryBrushProperty, "Icon.Primary");
        SetResourceReference(AccentBrushProperty, "Icon.Accent");
    }

    public string Icon
    {
        get => (string)GetValue(IconProperty);
        set => SetValue(IconProperty, value);
    }

    public double Size
    {
        get => (double)GetValue(SizeProperty);
        set => SetValue(SizeProperty, value);
    }

    public double StrokeThickness
    {
        get => (double)GetValue(StrokeThicknessProperty);
        set => SetValue(StrokeThicknessProperty, value);
    }

    public Brush? PrimaryBrush
    {
        get => (Brush?)GetValue(PrimaryBrushProperty);
        set => SetValue(PrimaryBrushProperty, value);
    }

    public Brush? AccentBrush
    {
        get => (Brush?)GetValue(AccentBrushProperty);
        set => SetValue(AccentBrushProperty, value);
    }

    protected override Size MeasureOverride(Size availableSize) => new(Size, Size);

    protected override void OnRender(DrawingContext dc)
    {
        if (_primary is null && _accent is null) return;

        double scale = Size / 24.0;
        dc.PushTransform(new ScaleTransform(scale, scale));

        Draw(dc, _primary, PrimaryBrush);
        Draw(dc, _accent, AccentBrush);

        dc.Pop();
    }

    private void Draw(DrawingContext dc, Geometry? geometry, Brush? brush)
    {
        if (geometry is null || brush is null) return;

        var pen = new Pen(brush, StrokeThickness)
        {
            StartLineCap = PenLineCap.Round,
            EndLineCap = PenLineCap.Round,
            LineJoin = PenLineJoin.Round,
        };

        // O pincel do tema é ligado à paleta: não congela.
        if (pen.CanFreeze) pen.Freeze();
        dc.DrawGeometry(null, pen, geometry);
    }

    private static void OnIconChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        var icon = (PulsarIcon)d;
        icon.Resolve();
        icon.InvalidateVisual();
    }

    private static void OnSizeChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        var icon = (PulsarIcon)d;
        icon.InvalidateMeasure();
        icon.InvalidateVisual();
    }

    private void Resolve()
    {
        _primary = Find($"Icon.{Icon}.Primary");
        _accent = Find($"Icon.{Icon}.Accent");
    }

    private static Geometry? Find(string key) => Application.Current?.TryFindResource(key) as Geometry;

    protected override void OnInitialized(EventArgs e)
    {
        base.OnInitialized(e);
        Resolve();
    }
}
