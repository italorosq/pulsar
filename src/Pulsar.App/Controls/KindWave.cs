using System.Windows;
using System.Windows.Media;

namespace Pulsar.App.Controls;

/// <summary>
/// A assinatura de cada operação da fila, como um registro de pulso: isolamento em poucos picos
/// largos, furação em batidas curtas e regulares, contorno numa onda lenta. Decorativo: não lê o
/// arquivo, só o tipo.
/// </summary>
public sealed class KindWave : FrameworkElement
{
    public static readonly DependencyProperty KindProperty = DependencyProperty.Register(
        nameof(Kind), typeof(string), typeof(KindWave),
        new FrameworkPropertyMetadata(string.Empty, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty StrokeProperty = DependencyProperty.Register(
        nameof(Stroke), typeof(Brush), typeof(KindWave),
        new FrameworkPropertyMetadata(Brushes.Gray, FrameworkPropertyMetadataOptions.AffectsRender));

    public KindWave()
    {
        Height = 28;
        IsHitTestVisible = false;
    }

    public string Kind
    {
        get => (string)GetValue(KindProperty);
        set => SetValue(KindProperty, value);
    }

    public Brush Stroke
    {
        get => (Brush)GetValue(StrokeProperty);
        set => SetValue(StrokeProperty, value);
    }

    protected override void OnRender(DrawingContext dc)
    {
        double w = ActualWidth, h = ActualHeight;
        if (w <= 0 || h <= 0) return;

        string kind = (Kind ?? string.Empty).ToLowerInvariant();
        int shape = kind.Contains("fura") ? 2 : kind.Contains("contorno") ? 3 : 1;
        var random = new Random(shape * 71 + 3);
        double scale = h / 28;

        static double Gauss(double u, double c, double s) => Math.Exp(-((u - c) * (u - c)) / (2 * s * s));

        var geometry = new StreamGeometry();
        using (var ctx = geometry.Open())
        {
            for (int i = 0; i <= 120; i++)
            {
                double u = i / 120.0;
                double v = (random.NextDouble() - 0.5) * 2;
                if (shape == 1) v += (Gauss(u, 0.2, 0.018) + Gauss(u, 0.5, 0.018) + Gauss(u, 0.8, 0.018)) * 18;
                if (shape == 2) for (int k = 0; k < 9; k++) v += Gauss(u, 0.08 + k * 0.105, 0.007) * 18;
                if (shape == 3) v += Gauss(u, 0.5, 0.22) * 14 - (Gauss(u, 0.3, 0.02) + Gauss(u, 0.7, 0.02)) * 8;

                var point = new Point(u * w, (24 - v) * scale);
                if (i == 0) ctx.BeginFigure(point, false, false);
                else ctx.LineTo(point, true, true);
            }
        }

        geometry.Freeze();
        dc.DrawGeometry(null, new Pen(Stroke, 1.3) { LineJoin = PenLineJoin.Round }, geometry);
    }
}
