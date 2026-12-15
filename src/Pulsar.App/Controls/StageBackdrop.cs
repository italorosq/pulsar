using System.Windows;
using System.Windows.Media;
using Pulsar.App.Themes;

namespace Pulsar.App.Controls;

/// <summary>
/// Atrás da prévia 3D: o fundo do tema, uma névoa baixa de sódio e um chão em perspectiva.
/// Só desenho, atrás da placa; nunca atrás de um número. Sem animação.
/// </summary>
public sealed class StageBackdrop : FrameworkElement
{
    public StageBackdrop()
    {
        IsHitTestVisible = false;
        WeakEventManager<ThemePalette, EventArgs>.AddHandler(ThemePalette.Current, nameof(ThemePalette.Changed),
            (_, _) => InvalidateVisual());
    }

    protected override void OnRender(DrawingContext dc)
    {
        double w = ActualWidth, h = ActualHeight;
        if (w <= 0 || h <= 0) return;

        var p = ThemePalette.Current;
        dc.DrawRectangle(Frozen(new SolidColorBrush(p["Bg0"])), null, new Rect(0, 0, w, h));

        var haze = new RadialGradientBrush(WithAlpha(p["Haze"], 0.30), WithAlpha(p["Haze"], 0));
        dc.DrawEllipse(Frozen(haze), null, new Point(w / 2, h), w * 0.6, 240);

        var pen = new Pen(Frozen(new SolidColorBrush(WithAlpha(p["LineHi"], 0.35))), 1);
        pen.Freeze();
        double horizon = h - 150;

        for (int i = -10; i <= 10; i++)
            dc.DrawLine(pen, new Point(w / 2 + i * 26, horizon), new Point(w / 2 + i * 120, h));

        foreach (double dy in (ReadOnlySpan<double>)[0, 12, 30, 58, 98, 148])
            dc.DrawLine(pen, new Point(0, horizon + dy), new Point(w, horizon + dy));
    }

    private static Color WithAlpha(Color c, double a) => Color.FromArgb((byte)(255 * a), c.R, c.G, c.B);

    private static T Frozen<T>(T brush) where T : Freezable
    {
        brush.Freeze();
        return brush;
    }
}
