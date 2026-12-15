using System.Windows;
using System.Windows.Media;
using Pulsar.App.Themes;

namespace Pulsar.App.Controls;

/// <summary>
/// O fundo da tela inicial: a estrela de pulso sobre uma megacidade chuvosa, com ondas que descem e
/// viram trilhas de cobre. Desenhado uma vez (só de novo ao mudar o tamanho ou o tema), sem
/// animação: a tela fica aberta ao lado de uma máquina ligada.
/// </summary>
public sealed class NightScene : FrameworkElement
{
    private const double W = 1440;
    private const double H = 900;
    private const double StarX = 1040;
    private const double StarY = 250;

    public NightScene()
    {
        ClipToBounds = true;
        IsHitTestVisible = false;
        WeakEventManager<ThemePalette, EventArgs>.AddHandler(ThemePalette.Current, nameof(ThemePalette.Changed), OnThemeChanged);
    }

    private void OnThemeChanged(object? sender, EventArgs e) => InvalidateVisual();

    protected override void OnRender(DrawingContext dc)
    {
        double width = ActualWidth, height = ActualHeight;
        if (width <= 0 || height <= 0) return;

        var p = ThemePalette.Current;
        var random = new Random(3);

        // Cobre a área toda, presa à direita (onde está a estrela).
        double scale = Math.Max(width / W, height / H);
        dc.PushTransform(new TranslateTransform(width - W * scale, (height - H * scale) * 0.6));
        dc.PushTransform(new ScaleTransform(scale, scale));

        var sky = new LinearGradientBrush { StartPoint = new Point(0, 0), EndPoint = new Point(0, 1) };
        sky.GradientStops.Add(new GradientStop(p["Sky0"], 0));
        sky.GradientStops.Add(new GradientStop(p["Sky1"], 0.5));
        sky.GradientStops.Add(new GradientStop(p["Sky2"], 0.78));
        sky.GradientStops.Add(new GradientStop(p["Sky3"], 1));
        dc.DrawRectangle(sky, null, new Rect(0, 0, W, H));

        dc.DrawEllipse(Glow(p["Haze"], 0.75), null, new Point(StarX, 700), 640, 300);

        double[] rings = [70, 112, 164, 228, 306];
        for (int i = 0; i < rings.Length; i++)
        {
            var pen = new Pen(Solid(i % 2 == 0 ? p["Accent"] : p["Cyan"], 0.36 - i * 0.06), 1);
            if (i % 2 == 1) pen.DashStyle = new DashStyle([2, 9], 0);
            dc.DrawEllipse(null, pen, new Point(StarX, StarY), rings[i], rings[i]);
        }

        // feixe
        var shaft = new LinearGradientBrush { StartPoint = new Point(0, 0), EndPoint = new Point(0, 1) };
        shaft.GradientStops.Add(new GradientStop(WithAlpha(p["Cyan"], 0), 0));
        shaft.GradientStops.Add(new GradientStop(WithAlpha(p["Strong"], 0.5), 0.3));
        shaft.GradientStops.Add(new GradientStop(WithAlpha(p["Accent"], 0.06), 1));
        dc.DrawGeometry(shaft, null, Polygon((StarX - 2, 0), (StarX + 2, 0), (StarX + 14, H), (StarX - 14, H)));

        City(dc, p, random, 790, "City1", "Line", 90, 240, 9, 0.55);
        City(dc, p, random, 790, "City2", "Line", 40, 150, 7, 0.9);
        dc.DrawRectangle(Solid(p["City2"]), null, new Rect(0, 789, W, H - 789));

        // a estrela, nas cores da marca (não mudam com o tema)
        var glow = new RadialGradientBrush();
        glow.GradientStops.Add(new GradientStop(WithAlpha(p["Strong"], 0.8), 0));
        glow.GradientStops.Add(new GradientStop(WithAlpha(p["Accent"], 0.4), 0.25));
        glow.GradientStops.Add(new GradientStop(WithAlpha(p["Accent"], 0), 1));
        dc.DrawEllipse(glow, null, new Point(StarX, StarY), 130, 130);
        Star(dc, StarX, StarY, 205, 210, 108, 17);

        Waves(dc, p, random);
        Rain(dc, p, random);

        dc.Pop();
        dc.Pop();
    }

    private static void City(DrawingContext dc, ThemePalette p, Random random, double baseY,
        string fill, string stroke, double minHeight, double maxHeight, int windows, double lit)
    {
        var body = Solid(p[fill]);
        var edge = new Pen(Solid(p[stroke], 0.6), 1);

        for (double x = -20; x < W + 20;)
        {
            double w = 34 + random.NextDouble() * 70;
            double h = minHeight + random.NextDouble() * (maxHeight - minHeight);
            double y = baseY - h;

            dc.DrawGeometry(body, edge, Polygon(
                (x, baseY), (x, y + 12), (x + w * 0.2, y + 12), (x + w * 0.2, y), (x + w * 0.75, y),
                (x + w * 0.75, y + 12), (x + w, y + 12), (x + w, baseY)));

            if (random.NextDouble() > 0.7)
                dc.DrawLine(edge, new Point(x + w * 0.45, y), new Point(x + w * 0.45, y - 18 - random.NextDouble() * 30));

            for (int k = 0; k < windows; k++)
            {
                var color = random.NextDouble() > 0.35 ? p["Accent"] : p["Cyan"];
                dc.DrawRectangle(Solid(color, lit * (0.4 + random.NextDouble() * 0.6)), null,
                    new Rect(x + 6 + random.NextDouble() * (w - 14),
                        y + 20 + random.NextDouble() * Math.Max(4, h - 30),
                        random.NextDouble() > 0.8 ? 7 : 3, 2));
            }

            if (random.NextDouble() > 0.82 && h > 90)
            {
                var sign = random.NextDouble() > 0.5 ? p["Neon"] : p["Cyan"];
                dc.DrawRectangle(Solid(sign, 0.75), null, new Rect(x + w - 9, y + 26, 4, 30 + random.NextDouble() * 40));
            }

            x += w + random.NextDouble() * 12;
        }
    }

    /// <summary>Ondas de pulso que descem e viram trilhas de cobre: o chão da cidade.</summary>
    private static void Waves(DrawingContext dc, ThemePalette p, Random random)
    {
        const double x0 = 720, x1 = 1360, top = 600, gap = 13;
        const int rows = 20, steps = 150;
        var ground = Solid(p["City2"]);

        for (int r = 0; r < rows; r++)
        {
            double k = r / (double)(rows - 1);
            double m = Math.Clamp((k - 0.35) / 0.5, 0, 1);
            double y = top + r * gap;
            double c1 = 0.47 + (random.NextDouble() - 0.5) * 0.1;
            double c2 = 0.57 + (random.NextDouble() - 0.5) * 0.12;
            double j = r - rows * 0.6;

            var points = new Point[steps + 1];
            for (int i = 0; i <= steps; i++)
            {
                double u = i / (double)steps;
                double signal = (Gauss(u, c1, 0.03) * (0.6 + random.NextDouble() * 0.6)
                                 + Gauss(u, c2, 0.02) * (0.3 + random.NextDouble() * 0.5)) * 74
                                + (random.NextDouble() - 0.5) * 3;
                double track = (Ramp(u, 0.22 + j * 0.01, 0.3 + j * 0.01) - Ramp(u, 0.68 - j * 0.01, 0.76 - j * 0.01)) * 30;
                points[i] = new Point(x0 + u * (x1 - x0), y - (signal * (1 - m) + track * m));
            }

            var line = new StreamGeometry();
            var area = new StreamGeometry();
            using (var ctx = line.Open())
            {
                ctx.BeginFigure(points[0], false, false);
                ctx.PolyLineTo(points[1..], true, true);
            }

            using (var ctx = area.Open())
            {
                ctx.BeginFigure(points[0], true, true);
                ctx.PolyLineTo(points[1..], true, false);
                ctx.PolyLineTo([new Point(x1, y + 1), new Point(x0, y + 1)], true, false);
            }

            var color = m >= 0.99 ? p["Accent"] : m > 0.3 ? p["AccentHi"] : p["Wave"];
            var pen = new Pen(Solid(color, 0.45 + k * 0.55), 1 + m * 2.6) { LineJoin = PenLineJoin.Round };
            dc.DrawGeometry(ground, null, area);
            dc.DrawGeometry(null, pen, line);

            if (m < 0.99) continue;

            foreach (double px in new[] { x0, x1 })
            {
                dc.DrawEllipse(Solid(p["Accent"]), null, new Point(px, y), 5, 5);
                dc.DrawEllipse(Solid(p["Bg0"]), null, new Point(px, y), 2, 2);
            }
        }
    }

    private static void Rain(DrawingContext dc, ThemePalette p, Random random)
    {
        for (int i = 0; i < 240; i++)
        {
            double x = random.NextDouble() * (W + 120), y = random.NextDouble() * H, l = 12 + random.NextDouble() * 36;
            dc.DrawLine(new Pen(Solid(p["Rain"], 0.05 + random.NextDouble() * 0.12), 1),
                new Point(x, y), new Point(x - l * 0.2, y + l));
        }
    }

    private static void Star(DrawingContext dc, double cx, double cy, double up, double down, double side, double waist)
    {
        var gold = new SolidColorBrush(Color.FromRgb(0xF7, 0xB2, 0x2B));
        var blue = new SolidColorBrush(Color.FromRgb(0x3B, 0x6F, 0xD4));

        dc.DrawGeometry(gold, null, Polygon((cx, cy - up), (cx + waist, cy - waist * 0.35), (cx + side, cy),
            (cx + waist, cy + waist * 0.55), (cx, cy + down)));
        dc.DrawGeometry(blue, null, Polygon((cx, cy - up), (cx - waist, cy - waist * 0.35), (cx - side, cy),
            (cx - waist, cy + waist * 0.55), (cx, cy + down)));
    }

    private static StreamGeometry Polygon(params (double X, double Y)[] points)
    {
        var geometry = new StreamGeometry();
        using (var ctx = geometry.Open())
        {
            ctx.BeginFigure(new Point(points[0].X, points[0].Y), true, true);
            foreach (var (x, y) in points.AsSpan(1)) ctx.LineTo(new Point(x, y), true, false);
        }

        geometry.Freeze();
        return geometry;
    }

    private static double Gauss(double u, double center, double sigma) =>
        Math.Exp(-((u - center) * (u - center)) / (2 * sigma * sigma));

    private static double Ramp(double u, double from, double to) => Math.Clamp((u - from) / (to - from), 0, 1);

    private static Color WithAlpha(Color color, double alpha) =>
        Color.FromArgb((byte)(255 * Math.Clamp(alpha, 0, 1)), color.R, color.G, color.B);

    private static SolidColorBrush Solid(Color color, double alpha = 1)
    {
        var brush = new SolidColorBrush(WithAlpha(color, alpha));
        brush.Freeze();
        return brush;
    }

    private static RadialGradientBrush Glow(Color color, double alpha)
    {
        var brush = new RadialGradientBrush(WithAlpha(color, alpha), WithAlpha(color, 0));
        brush.Freeze();
        return brush;
    }
}
