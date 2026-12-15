using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace Pulsar.App.Controls;

/// <summary>
/// Um <see cref="Border"/> de cantos cortados em diagonal, a forma do tema. Com
/// <see cref="CornerBrush"/>, marca o canto superior esquerdo e o inferior direito.
/// </summary>
public sealed class ChamferBorder : Decorator
{
    public static readonly DependencyProperty BackgroundProperty = Brush(nameof(Background));
    public static readonly DependencyProperty BorderBrushProperty = Brush(nameof(BorderBrush));
    public static readonly DependencyProperty CornerBrushProperty = Brush(nameof(CornerBrush));

    public static readonly DependencyProperty ChamferProperty = DependencyProperty.Register(
        nameof(Chamfer), typeof(double), typeof(ChamferBorder),
        new FrameworkPropertyMetadata(7.0, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty PaddingProperty = DependencyProperty.Register(
        nameof(Padding), typeof(Thickness), typeof(ChamferBorder),
        new FrameworkPropertyMetadata(default(Thickness), FrameworkPropertyMetadataOptions.AffectsMeasure));

    public static readonly DependencyProperty ClipChildProperty = DependencyProperty.Register(
        nameof(ClipChild), typeof(bool), typeof(ChamferBorder),
        new FrameworkPropertyMetadata(false, FrameworkPropertyMetadataOptions.AffectsArrange));

    /// <summary>Corta o conteúdo nos cantos (para o que pinta até a borda, como a prévia 3D).</summary>
    public bool ClipChild
    {
        get => (bool)GetValue(ClipChildProperty);
        set => SetValue(ClipChildProperty, value);
    }

    public Brush? Background
    {
        get => (Brush?)GetValue(BackgroundProperty);
        set => SetValue(BackgroundProperty, value);
    }

    public Brush? BorderBrush
    {
        get => (Brush?)GetValue(BorderBrushProperty);
        set => SetValue(BorderBrushProperty, value);
    }

    public Brush? CornerBrush
    {
        get => (Brush?)GetValue(CornerBrushProperty);
        set => SetValue(CornerBrushProperty, value);
    }

    public double Chamfer
    {
        get => (double)GetValue(ChamferProperty);
        set => SetValue(ChamferProperty, value);
    }

    public Thickness Padding
    {
        get => (Thickness)GetValue(PaddingProperty);
        set => SetValue(PaddingProperty, value);
    }

    protected override Size MeasureOverride(Size constraint)
    {
        var inset = Inset();
        if (Child is null) return inset;

        Child.Measure(new Size(
            Math.Max(0, constraint.Width - inset.Width),
            Math.Max(0, constraint.Height - inset.Height)));

        return new Size(Child.DesiredSize.Width + inset.Width, Child.DesiredSize.Height + inset.Height);
    }

    protected override Size ArrangeOverride(Size arrangeSize)
    {
        var p = Padding;
        var inset = Inset();
        var rect = new Rect(p.Left + 1, p.Top + 1,
            Math.Max(0, arrangeSize.Width - inset.Width),
            Math.Max(0, arrangeSize.Height - inset.Height));
        Child?.Arrange(rect);

        if (Child is not null)
        {
            double w = rect.Width, h = rect.Height;
            double c = Math.Max(0, Math.Min(Chamfer, Math.Min(arrangeSize.Width, arrangeSize.Height) / 3) - Math.Min(rect.X, rect.Y));
            if (!ClipChild || w <= 0 || h <= 0) Child.Clip = null;
            else
            {
                var clip = new StreamGeometry();
                using (var ctx = clip.Open())
                {
                    ctx.BeginFigure(new Point(c, 0), true, true);
                    ctx.PolyLineTo([new Point(w - c, 0), new Point(w, c), new Point(w, h - c), new Point(w - c, h),
                        new Point(c, h), new Point(0, h - c), new Point(0, c)], false, false);
                }

                clip.Freeze();
                Child.Clip = clip;
            }
        }

        return arrangeSize;
    }

    protected override void OnRender(DrawingContext dc)
    {
        double w = ActualWidth, h = ActualHeight;
        if (w <= 2 || h <= 2) return;

        double c = Math.Min(Chamfer, Math.Min(w, h) / 3);
        var pen = BorderBrush is null ? null : new Pen(BorderBrush, 1);

        var shape = new StreamGeometry();
        using (var ctx = shape.Open())
        {
            ctx.BeginFigure(new Point(c, 0.5), true, true);
            ctx.PolyLineTo(
                [
                    new Point(w - c, 0.5), new Point(w - 0.5, c), new Point(w - 0.5, h - c), new Point(w - c, h - 0.5),
                    new Point(c, h - 0.5), new Point(0.5, h - c), new Point(0.5, c),
                ], true, false);
        }

        shape.Freeze();
        dc.DrawGeometry(Background, pen, shape);

        if (CornerBrush is null) return;

        var corner = new Pen(CornerBrush, 2.5);
        const double arm = 22;
        dc.DrawLine(corner, new Point(1, c + arm), new Point(1, c));
        dc.DrawLine(corner, new Point(1, c), new Point(c, 1));
        dc.DrawLine(corner, new Point(c, 1), new Point(c + arm, 1));
        dc.DrawLine(corner, new Point(w - 1, h - c - arm), new Point(w - 1, h - c));
        dc.DrawLine(corner, new Point(w - 1, h - c), new Point(w - c, h - 1));
        dc.DrawLine(corner, new Point(w - c, h - 1), new Point(w - c - arm, h - 1));
    }

    private Size Inset() => new(Padding.Left + Padding.Right + 2, Padding.Top + Padding.Bottom + 2);

    private static DependencyProperty Brush(string name) => DependencyProperty.Register(
        name, typeof(Brush), typeof(ChamferBorder),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));
}
