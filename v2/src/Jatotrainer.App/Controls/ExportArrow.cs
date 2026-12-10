using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Threading;

namespace Jatotrainer.App.Controls;

public sealed class ExportArrow : Control
{
    private const double Length = 76;
    private const double ArriveSeconds = 0.29;
    private const double LeaveSeconds = 0.41;
    private const double DurationSeconds = 1.05;
    private static readonly Pen Stroke = new(Brushes.White, 1.5, lineCap: PenLineCap.Round);
    private readonly Stopwatch _clock = new();
    private readonly DispatcherTimer _timer;

    public ExportArrow()
    {
        _timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(16) };
        _timer.Tick += (_, _) =>
        {
            if (_clock.Elapsed.TotalSeconds >= DurationSeconds)
                Stop();
            else
                InvalidateVisual();
        };
        DetachedFromVisualTree += (_, _) => Stop();
    }

    public void Play()
    {
        _clock.Restart();
        _timer.Start();
        InvalidateVisual();
    }

    private void Stop()
    {
        _clock.Stop();
        _timer.Stop();
        InvalidateVisual();
    }

    public override void Render(DrawingContext context)
    {
        base.Render(context);
        if (!_clock.IsRunning) return;

        var elapsed = _clock.Elapsed.TotalSeconds;
        const double restingX = 8;
        var tail = restingX;
        if (elapsed < ArriveSeconds)
        {
            var remaining = 1 - elapsed / ArriveSeconds;
            tail -= (Length + restingX) * remaining * remaining;
        }
        else if (elapsed > LeaveSeconds)
        {
            var progress = (elapsed - LeaveSeconds) / (DurationSeconds - LeaveSeconds);
            tail += (Bounds.Width - restingX + 2) * progress * progress;
        }

        var y = Bounds.Height / 2;
        var tip = new Point(tail + Length, y);
        context.DrawLine(Stroke, new Point(tail, y), tip);
        context.DrawLine(Stroke, tip, new Point(tip.X - 7, y - 5));
        context.DrawLine(Stroke, tip, new Point(tip.X - 7, y + 5));
    }
}
