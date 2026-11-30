using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;

namespace Jatotrainer.App.Controls;

public sealed class NpsTimelineControl : Control
{
    public static readonly StyledProperty<double[]?> BucketsProperty =
        AvaloniaProperty.Register<NpsTimelineControl, double[]?>(nameof(Buckets));

    public static readonly StyledProperty<double> MaxBucketNpsProperty =
        AvaloniaProperty.Register<NpsTimelineControl, double>(nameof(MaxBucketNps), 1.0);

    public static readonly StyledProperty<double> CurrentTimeMsProperty =
        AvaloniaProperty.Register<NpsTimelineControl, double>(nameof(CurrentTimeMs));

    public static readonly StyledProperty<double> DurationMsProperty =
        AvaloniaProperty.Register<NpsTimelineControl, double>(nameof(DurationMs), 1000.0);

    private bool _dragging;

    public double[]? Buckets
    {
        get => GetValue(BucketsProperty);
        set => SetValue(BucketsProperty, value);
    }

    public double MaxBucketNps
    {
        get => GetValue(MaxBucketNpsProperty);
        set => SetValue(MaxBucketNpsProperty, value);
    }

    public double CurrentTimeMs
    {
        get => GetValue(CurrentTimeMsProperty);
        set => SetValue(CurrentTimeMsProperty, value);
    }

    public double DurationMs
    {
        get => GetValue(DurationMsProperty);
        set => SetValue(DurationMsProperty, value);
    }

    public event Action<double>? SeekRequested;

    static NpsTimelineControl()
    {
        AffectsRender<NpsTimelineControl>(
            BucketsProperty,
            MaxBucketNpsProperty,
            CurrentTimeMsProperty,
            DurationMsProperty);
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
            return;

        _dragging = true;
        e.Pointer.Capture(this);
        EmitSeek(e.GetPosition(this).Y);
        e.Handled = true;
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        if (_dragging)
        {
            EmitSeek(e.GetPosition(this).Y);
            e.Handled = true;
        }
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        if (_dragging)
        {
            _dragging = false;
            e.Pointer.Capture(null);
            e.Handled = true;
        }
    }

    private void EmitSeek(double y)
    {
        if (Bounds.Height <= 1)
            return;
        var ratio = Math.Clamp(y / Bounds.Height, 0.0, 1.0);
        SeekRequested?.Invoke(ratio * Math.Max(1.0, DurationMs));
    }

    public override void Render(DrawingContext context)
    {
        var bounds = Bounds;
        if (bounds.Width <= 2 || bounds.Height <= 2)
            return;

        var rect = new Rect(0, 0, bounds.Width, bounds.Height);
        context.DrawRectangle(BgBrush, BorderPen, rect, 8, 8);

        using (context.PushClip(new RoundedRect(rect.Deflate(2), 6)))
        {
            var buckets = Buckets;
            var maxNps = Math.Max(1.0, MaxBucketNps);
            if (buckets is { Length: > 0 })
            {
                const double step = 3.0;
                var innerW = Math.Max(4.0, bounds.Width - 8.0);
                var rowCount = (int)Math.Ceiling(bounds.Height / step);

                for (var row = 0; row < rowCount; row++)
                {
                    var startFrac = (double)row / rowCount;
                    var endFrac = (double)(row + 1) / rowCount;
                    var i0 = Math.Clamp((int)Math.Floor(startFrac * buckets.Length), 0, buckets.Length - 1);
                    var i1 = Math.Clamp((int)Math.Floor(endFrac * buckets.Length), i0, buckets.Length - 1);

                    var peak = 0.0;
                    for (var i = i0; i <= i1; i++)
                    {
                        if (buckets[i] > peak)
                            peak = buckets[i];
                    }

                    var norm = Math.Clamp(peak / maxNps, 0.0, 1.0);
                    if (norm <= 0.01)
                        continue;

                    var barW = Math.Max(3.0, norm * innerW);
                    var y = row * step;
                    var brush = new SolidColorBrush(HeatColor(norm));
                    context.FillRectangle(brush, new Rect(4.0, y, barW, Math.Max(1.8, step - 0.8)));
                }
            }

            var playRatio = Math.Clamp(CurrentTimeMs / Math.Max(1.0, DurationMs), 0.0, 1.0);
            var playY = playRatio * bounds.Height;
            context.FillRectangle(PlayheadGlowBrush, new Rect(0, playY - 3, bounds.Width, 6));
            context.DrawLine(PlayheadPen, new Point(0, playY), new Point(bounds.Width, playY));
        }
    }

    private static Color HeatColor(double t)
    {
        if (t < 0.35)
        {
            var u = t / 0.35;
            return LerpColor(Color.FromRgb(30, 58, 138), Color.FromRgb(14, 165, 233), u);
        }
        if (t < 0.72)
        {
            var u = (t - 0.35) / 0.37;
            return LerpColor(Color.FromRgb(14, 165, 233), Color.FromRgb(245, 158, 11), u);
        }
        var w = (t - 0.72) / 0.28;
        return LerpColor(Color.FromRgb(245, 158, 11), Color.FromRgb(244, 63, 94), w);
    }

    private static Color LerpColor(Color a, Color b, double t)
    {
        t = Math.Clamp(t, 0.0, 1.0);
        return Color.FromRgb(
            (byte)Math.Round(a.R + (b.R - a.R) * t),
            (byte)Math.Round(a.G + (b.G - a.G) * t),
            (byte)Math.Round(a.B + (b.B - a.B) * t));
    }

    private static readonly IBrush BgBrush = new SolidColorBrush(Color.FromRgb(15, 23, 42));
    private static readonly Pen BorderPen = new(new SolidColorBrush(Color.FromRgb(30, 41, 59)), 1.0);
    private static readonly IBrush PlayheadGlowBrush = new SolidColorBrush(Color.FromArgb(75, 245, 158, 11));
    private static readonly Pen PlayheadPen = new(new SolidColorBrush(Color.FromRgb(248, 250, 252)), 2.0);
}
