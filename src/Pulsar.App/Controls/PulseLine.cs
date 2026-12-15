using System.Windows;
using System.Windows.Media;
using System.Windows.Threading;

namespace Pulsar.App.Controls;

public enum PulseState
{
    Disconnected,
    Idle,
    Running,
    Hold,
    Alarm,
}

/// <summary>
/// The signature of the app: a 1 px line under the header that reads the machine state.
/// Straight line when disconnected, green when idle, a cyan wave while running (frequency
/// follows the feed), amber on hold and red on alarm. The job progress fills the same line
/// from the left. The state colors come from the single Color.State* map (Tokens.xaml).
/// </summary>
public sealed class PulseLine : FrameworkElement
{
    public static readonly DependencyProperty StateProperty = DependencyProperty.Register(
        nameof(State), typeof(PulseState), typeof(PulseLine),
        new FrameworkPropertyMetadata(PulseState.Disconnected,
            FrameworkPropertyMetadataOptions.AffectsRender, OnStateChanged));

    public static readonly DependencyProperty ProgressProperty = DependencyProperty.Register(
        nameof(Progress), typeof(double), typeof(PulseLine),
        new FrameworkPropertyMetadata(0.0, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty SpeedProperty = DependencyProperty.Register(
        nameof(Speed), typeof(double), typeof(PulseLine),
        new FrameworkPropertyMetadata(0.0, FrameworkPropertyMetadataOptions.AffectsRender));

    private readonly DispatcherTimer _timer;
    private double _phase;

    // O8 (auditoria 09): a 30 fps a linha realocava 2 Pen e resolvia 3 recursos por frame.
    private readonly Dictionary<PulseState, Brush> _stateBrushes = new();
    private readonly Dictionary<PulseState, Pen> _statePens = new();
    private Pen? _progressPen;

    public PulseLine()
    {
        Height = 8;
        SnapsToDevicePixels = true;

        _timer = new DispatcherTimer(DispatcherPriority.Render)
        {
            // 20 fps basta para uma onda de status; 25 fps redesenhavam o topo o job inteiro.
            Interval = TimeSpan.FromMilliseconds(50),
        };

        _timer.Tick += (_, _) =>
        {
            _phase += 0.9 + 3.2 * Math.Clamp(Speed, 0, 1);
            InvalidateVisual();
        };

        Loaded += (_, _) => UpdateTimer();
        Unloaded += (_, _) => _timer.Stop();
        IsVisibleChanged += (_, _) => UpdateTimer();
    }

    public PulseState State
    {
        get => (PulseState)GetValue(StateProperty);
        set => SetValue(StateProperty, value);
    }

    public double Progress
    {
        get => (double)GetValue(ProgressProperty);
        set => SetValue(ProgressProperty, value);
    }

    /// <summary>0 to 1; the wave runs faster as the feed rises.</summary>
    public double Speed
    {
        get => (double)GetValue(SpeedProperty);
        set => SetValue(SpeedProperty, value);
    }

    protected override void OnRender(DrawingContext dc)
    {
        double width = ActualWidth;
        double mid = ActualHeight / 2;

        if (width <= 0) return;

        var statePen = StatePen(State);

        if (State == PulseState.Running)
        {
            DrawWave(dc, width, mid, statePen);
        }
        else
        {
            dc.DrawLine(statePen, new Point(0, mid), new Point(width, mid));
        }

        double progress = Math.Clamp(Progress, 0, 1);
        if (progress <= 0) return;

        if (_progressPen is null)
        {
            var progressBrush = TryFindResource("Brush.AccentGradient") as Brush ?? BrushFor(State);
            _progressPen = new Pen(progressBrush, 2);
            _progressPen.Freeze();
        }

        dc.DrawLine(_progressPen,
            new Point(0, mid),
            new Point(Math.Max(0.5, width * progress), mid));
    }

    private void DrawWave(DrawingContext dc, double width, double mid, Pen pen)
    {
        const double amplitude = 2.4;
        const double wavelength = 26;

        // Perf: a onda é um triângulo, então só os vértices importam. Antes era um LineTo por
        // pixel (~1500 por quadro, 25 quadros/s durante todo o job); agora ~2 por comprimento de onda.
        double phase = _phase % 1.0;
        double Y(double x)
        {
            double t = (x / wavelength + phase) % 1.0;
            double triangle = t < 0.5 ? t * 2 : 2 - t * 2;
            return mid + amplitude - triangle * amplitude * 2;
        }

        var geometry = new StreamGeometry();

        using (var ctx = geometry.Open())
        {
            ctx.BeginFigure(new Point(0, Y(0)), false, false);

            // Vértices onde x/λ + fase é múltiplo de meio.
            for (int k = (int)Math.Floor(phase * 2) + 1; ; k++)
            {
                double x = (k * 0.5 - phase) * wavelength;
                if (x >= width) break;
                ctx.LineTo(new Point(x, Y(x)), true, false);
            }

            ctx.LineTo(new Point(width, Y(width)), true, false);
        }

        geometry.Freeze();
        dc.DrawGeometry(null, pen, geometry);
    }

    private Brush BrushFor(PulseState state)
    {
        // Um mapa só de estado -> cor (auditoria 11, P1-1): antes, Idle e Running pintavam
        // ambos com o magenta de interface; agora cada estado tem o seu token. Em cache (O8):
        // FindResource por frame eram 3 resoluções de dicionário a 30 fps.
        if (_stateBrushes.TryGetValue(state, out var cached)) return cached;

        string key = state switch
        {
            PulseState.Idle => "Brush.State.Idle",
            PulseState.Running => "Brush.State.Running",
            PulseState.Hold => "Brush.State.Hold",
            PulseState.Alarm => "Brush.State.Alarm",
            _ => "Brush.State.Disconnected",
        };

        var brush = TryFindResource(key) as Brush ?? Brushes.Gray;
        _stateBrushes[state] = brush;
        return brush;
    }

    private Pen StatePen(PulseState state)
    {
        if (_statePens.TryGetValue(state, out var cached)) return cached;

        var pen = new Pen(BrushFor(state), 1);
        pen.Freeze();
        _statePens[state] = pen;
        return pen;
    }

    private void UpdateTimer()
    {
        if (State == PulseState.Running && IsVisible && IsLoaded)
        {
            _timer.Start();
        }
        else
        {
            _timer.Stop();
            _phase = 0;
        }
    }

    private static void OnStateChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        var line = (PulseLine)d;
        line.UpdateTimer();
        line.InvalidateVisual();
    }
}
