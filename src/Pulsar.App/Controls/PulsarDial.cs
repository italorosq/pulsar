using System.Globalization;
using System.Windows;
using System.Windows.Media;
using Pulsar.App.Themes;

namespace Pulsar.App.Controls;

/// <summary>
/// O progresso do job como um pulsar: um anel de traços radiais que acendem, o feixe apontando onde
/// o trabalho está e a porcentagem no centro. Redesenha só quando o valor muda 0,1%.
/// </summary>
public sealed class PulsarDial : FrameworkElement
{
    private const int Ticks = 150;

    public static readonly DependencyProperty ProgressProperty = DependencyProperty.Register(
        nameof(Progress), typeof(double), typeof(PulsarDial),
        new FrameworkPropertyMetadata(0.0, FrameworkPropertyMetadataOptions.AffectsRender, null,
            (_, value) => Math.Round(Math.Clamp((double)value, 0, 1), 3)));

    public static readonly DependencyProperty CaptionProperty = DependencyProperty.Register(
        nameof(Caption), typeof(string), typeof(PulsarDial),
        new FrameworkPropertyMetadata(string.Empty, FrameworkPropertyMetadataOptions.AffectsRender));

    // O relevo do anel é fixo: os picos do sinal, iguais em todo redesenho.
    private static readonly double[] Spikes = BuildSpikes();

    public PulsarDial()
    {
        WeakEventManager<ThemePalette, EventArgs>.AddHandler(ThemePalette.Current, nameof(ThemePalette.Changed), OnThemeChanged);
    }

    public double Progress
    {
        get => (double)GetValue(ProgressProperty);
        set => SetValue(ProgressProperty, value);
    }

    /// <summary>Linha pequena sob a porcentagem, como o tempo que resta.</summary>
    public string Caption
    {
        get => (string)GetValue(CaptionProperty);
        set => SetValue(CaptionProperty, value);
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        double side = Math.Min(240, availableSize.Width);
        return new Size(side, side);
    }

    protected override void OnRender(DrawingContext dc)
    {
        double size = Math.Min(ActualWidth, ActualHeight);
        if (size < 60) return;

        var p = ThemePalette.Current;
        var center = new Point(ActualWidth / 2, ActualHeight / 2);
        double inner = size * 0.33, unit = size / 280, progress = Progress;

        var lit = new Pen(new SolidColorBrush(p["Accent"]), 2.6 * unit);
        var dark = new Pen(new SolidColorBrush(p["LineHi"]) { Opacity = 0.55 }, 2.6 * unit);

        for (int i = 0; i < Ticks; i++)
        {
            double u = i / (double)Ticks;
            double a = u * Math.PI * 2 - Math.PI / 2;
            var direction = new Vector(Math.Cos(a), Math.Sin(a));
            dc.DrawLine(u < progress ? lit : dark,
                center + direction * inner, center + direction * (inner + Spikes[i] * unit));
        }

        // o feixe, nas cores da marca
        double beam = progress * Math.PI * 2 - Math.PI / 2;
        var along = new Vector(Math.Cos(beam), Math.Sin(beam));
        var side = new Vector(-along.Y, along.X) * (8 * unit);
        var tip = center + along * (size * 0.495);
        Triangle(dc, Color.FromRgb(0xF7, 0xB2, 0x2B), center, center + along * (size * 0.495) + side, tip);
        Triangle(dc, Color.FromRgb(0x3B, 0x6F, 0xD4), center, tip, tip - side);

        dc.DrawEllipse(new SolidColorBrush(p["Bg0"]),
            new Pen(new SolidColorBrush(p["Cyan"]) { Opacity = 0.6 }, 1), center, inner - 9 * unit, inner - 9 * unit);

        var mono = TryFindResource("Font.Mono") as FontFamily ?? new FontFamily("Consolas");
        Write(dc, $"{Math.Floor(progress * 100):0}%", mono, 48 * unit, p["Strong"], center.X, center.Y - 8 * unit);
        if (!string.IsNullOrEmpty(Caption))
            Write(dc, Caption, mono, 13 * unit, p["Cyan"], center.X, center.Y + 30 * unit);
    }

    private void Write(DrawingContext dc, string text, FontFamily font, double size, Color color, double x, double y)
    {
        var formatted = new FormattedText(text, CultureInfo.CurrentCulture, FlowDirection.LeftToRight,
            new Typeface(font, FontStyles.Normal, FontWeights.Normal, FontStretches.Normal), size,
            new SolidColorBrush(color), VisualTreeHelper.GetDpi(this).PixelsPerDip);

        dc.DrawText(formatted, new Point(x - formatted.Width / 2, y - formatted.Height / 2));
    }

    private static void Triangle(DrawingContext dc, Color color, Point a, Point b, Point c)
    {
        var geometry = new StreamGeometry();
        using (var ctx = geometry.Open())
        {
            ctx.BeginFigure(a, true, true);
            ctx.PolyLineTo([b, c], false, false);
        }

        geometry.Freeze();
        dc.DrawGeometry(new SolidColorBrush(color), null, geometry);
    }

    private void OnThemeChanged(object? sender, EventArgs e) => InvalidateVisual();

    private static double[] BuildSpikes()
    {
        var random = new Random(99);
        static double Gauss(double u, double c, double s) => Math.Exp(-((u - c) * (u - c)) / (2 * s * s));

        return Enumerable.Range(0, Ticks).Select(i =>
        {
            double u = i / (double)Ticks;
            double peaks = Gauss(u, 0.12, 0.02) + Gauss(u, 0.37, 0.015) * 0.7
                           + Gauss(u, 0.66, 0.025) + Gauss(u, 0.88, 0.012) * 0.6;
            return 6 + peaks * 24 + random.NextDouble() * 7;
        }).ToArray();
    }
}
