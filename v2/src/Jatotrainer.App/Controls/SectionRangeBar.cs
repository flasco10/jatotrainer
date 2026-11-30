using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;

namespace Jatotrainer.App.Controls;

/// <summary>A thin bar marking the cut/loop section under the preview's position slider (Start/End are 0..1 of its length).</summary>
public sealed class SectionRangeBar : Control
{
    public static readonly StyledProperty<double> StartProperty = AvaloniaProperty.Register<SectionRangeBar, double>(nameof(Start));
    public static readonly StyledProperty<double> EndProperty = AvaloniaProperty.Register<SectionRangeBar, double>(nameof(End));

    private static readonly IBrush Fill = new SolidColorBrush(Color.Parse("#f5b942"));

    public double Start
    {
        get => GetValue(StartProperty);
        set => SetValue(StartProperty, value);
    }

    public double End
    {
        get => GetValue(EndProperty);
        set => SetValue(EndProperty, value);
    }

    static SectionRangeBar() => AffectsRender<SectionRangeBar>(StartProperty, EndProperty);

    public override void Render(DrawingContext context)
    {
        var w = Bounds.Width;
        var x0 = Math.Clamp(Start, 0, 1) * w;
        var x1 = Math.Clamp(End, 0, 1) * w;
        if (x1 - x0 < 1)
            return;
        var h = Bounds.Height;
        context.DrawRectangle(Fill, null, new RoundedRect(new Rect(x0, 0, x1 - x0, h), h / 2));
    }
}
