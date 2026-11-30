using Avalonia;
using Avalonia.Controls;

namespace Jatotrainer.App.Controls;

public sealed class AspectRatioDecorator : Decorator
{
    public static readonly StyledProperty<double> RatioProperty =
        AvaloniaProperty.Register<AspectRatioDecorator, double>(nameof(Ratio), 16.0 / 9.0);

    public double Ratio
    {
        get => GetValue(RatioProperty);
        set => SetValue(RatioProperty, value);
    }

    static AspectRatioDecorator()
    {
        AffectsMeasure<AspectRatioDecorator>(RatioProperty);
        AffectsArrange<AspectRatioDecorator>(RatioProperty);
    }

    private Size ComputeTargetSize(Size constraint)
    {
        var ratio = Ratio > 0.01 ? Ratio : 16.0 / 9.0;
        var hasW = !double.IsInfinity(constraint.Width) && !double.IsNaN(constraint.Width);
        var hasH = !double.IsInfinity(constraint.Height) && !double.IsNaN(constraint.Height);

        var maxW = hasW ? Math.Min(constraint.Width, MaxWidth) : MaxWidth;
        var maxH = hasH ? Math.Min(constraint.Height, MaxHeight) : MaxHeight;

        if (!double.IsInfinity(maxW) && double.IsInfinity(maxH))
        {
            var w = Math.Max(0.0, maxW);
            var h = w / ratio;
            return new Size(w, h);
        }

        if (double.IsInfinity(maxW) && !double.IsInfinity(maxH))
        {
            var h = Math.Max(0.0, maxH);
            return new Size(h * ratio, h);
        }

        if (!double.IsInfinity(maxW) && !double.IsInfinity(maxH))
        {
            var w = Math.Max(0.0, maxW);
            var h = Math.Max(0.0, maxH);
            if (w / Math.Max(0.001, h) > ratio)
                return new Size(h * ratio, h);
            return new Size(w, w / ratio);
        }

        return new Size(320, 320 / ratio);
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        var target = ComputeTargetSize(availableSize);
        Child?.Measure(target);
        return target;
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        var target = ComputeTargetSize(finalSize);
        if (Child is not null)
        {
            var x = (finalSize.Width - target.Width) * 0.5;
            var y = (finalSize.Height - target.Height) * 0.5;
            Child.Arrange(new Rect(x, y, target.Width, target.Height));
        }
        return finalSize;
    }
}
