using System;
using System.Globalization;
using Avalonia.Data.Converters;
using Avalonia.Media;
using Jatotrainer.Core.Models;

namespace Jatotrainer.App.Controls;

/// <summary>Sort chevron for a column header: binds the current sort option, ConverterParameter is the column
/// ("Title", "Mapper", "Keys", "BPM"). Returns an up/down chevron for the active column, otherwise null (draws nothing).
/// Drawn, not a ▲/▼ character, because Poppins has no such glyph and the fallback font sits at the wrong size/height.</summary>
public sealed class SortArrowConverter : IValueConverter
{
    private static readonly Geometry Up = Geometry.Parse("M0.8,5 L4,1.8 L7.2,5");
    private static readonly Geometry Down = Geometry.Parse("M0.8,1.8 L4,5 L7.2,1.8");

    public object? Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        ChartLibrarySorter.Arrow(value as string, parameter as string ?? "") switch
        {
            "▲" => Up,
            "▼" => Down,
            _ => null
        };

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}
