using Avalonia.Controls;
using Avalonia.Interactivity;
using Jatotrainer.Core.Builders;

namespace Jatotrainer.App.Views;

public sealed partial class BpmNormalizationWindow : Window
{
    public BpmNormalizationWindow() => InitializeComponent();

    public BpmNormalizationWindow(IReadOnlyList<ConversionCatalogEntry> entries) : this()
    {
        DetectedCharts.ItemsSource = entries.Select(entry =>
            $"{entry.Artist} - {entry.Title} [{entry.Version}] · {entry.Keys}K\n" +
            $"{Path.GetFileName(entry.Path)} · Difficulty {entry.ChartIndex + 1}").ToList();
    }

    private void KeepTiming(object? sender, RoutedEventArgs e) => Close(false);

    private void KeepFirstBpm(object? sender, RoutedEventArgs e) => Close(true);
}
