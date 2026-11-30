using System;
using System.Globalization;
using Avalonia.Data.Converters;
using Avalonia.Media;
using Avalonia.Media.Imaging;

namespace Jatotrainer.App.Controls;

/// <summary>Turns a bitmap into a fill-cropped, centred brush for a Border's Background. A background is painted inside
/// the border's rounded corners; an Image child is only clipped to the square bounds, so its corners poke out.</summary>
public sealed class ImageFillBrushConverter : IValueConverter
{
    private static readonly IBrush Fallback = new SolidColorBrush(Color.Parse("#171d30"));

    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        value is Bitmap bitmap
            ? new ImageBrush(bitmap) { Stretch = Stretch.UniformToFill, AlignmentX = AlignmentX.Center, AlignmentY = AlignmentY.Center }
            : Fallback;

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}
