using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Jatotrainer.App.ViewModels;
using Jatotrainer.App.Views;
using Xunit;

namespace Jatotrainer.App.Tests;

public sealed class RatesLayoutTests
{
    [AvaloniaFact]
    public void SettingsUseTwoColumnsWhenWideAndStackWhenNarrow()
    {
        var folder = Path.Combine(Path.GetTempPath(), "jato-layout-" + Guid.NewGuid());
        Directory.CreateDirectory(folder);
        var vm = new MainViewModel(Path.Combine(folder, "settings.json"));
        var window = new MainWindow(vm) { Width = 1560, Height = 1000 };
        window.Show();
        try
        {
            var difficulty = window.FindControl<Border>("DifficultySection")!;
            var main = window.FindControl<StackPanel>("RatesSettingsMain")!;
            var grid = window.FindControl<Grid>("RatesSettingsGrid")!;

            vm.SidebarExpanded = false;  // the whole width goes to the settings
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
            Assert.True(grid.Bounds.Width >= MainWindow.RatesTwoColumnMinWidth, $"grid only {grid.Bounds.Width} wide");
            Assert.Equal(1, Grid.GetColumn(difficulty));
            Assert.Equal(0, Grid.GetRow(difficulty));
            Assert.Equal(1, Grid.GetColumnSpan(main));
            Save(window, "JATO_LAYOUT_WIDE_SCREENSHOT");

            vm.SidebarExpanded = true;
            window.Width = 1040;
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
            Assert.True(grid.Bounds.Width < MainWindow.RatesTwoColumnMinWidth);
            Assert.Equal(0, Grid.GetColumn(difficulty));
            Assert.Equal(1, Grid.GetRow(difficulty));
            Assert.Equal(2, Grid.GetColumnSpan(main));
            // At the minimum width the header must still fit the settings button.
            var settings = window.FindControl<Button>("SettingsButton")!;
            var right = settings.TranslatePoint(new Avalonia.Point(settings.Bounds.Width, 0), window)!.Value.X;
            Assert.True(right <= window.Bounds.Width - 16, $"settings button ends at {right} in a {window.Bounds.Width} px window");
            Save(window, "JATO_LAYOUT_NARROW_SCREENSHOT");
        }
        finally { window.Close(); vm.Dispose(); Directory.Delete(folder, true); }
    }

    [AvaloniaFact]
    public void StatusAndGlobalPrefsLiveOutsideTheScrollingSettings()
    {
        var folder = Path.Combine(Path.GetTempPath(), "jato-layout-" + Guid.NewGuid());
        Directory.CreateDirectory(folder);
        var vm = new MainViewModel(Path.Combine(folder, "settings.json"));
        var window = new MainWindow(vm);
        window.Show();
        try
        {
            vm.StatusText = "status line for the test";
            Dispatcher.UIThread.RunJobs();
            var strip = window.FindControl<Border>("RatesStatusStrip")!;
            Assert.Contains(strip.GetVisualDescendants().OfType<TextBlock>(), t => t.Text == "status line for the test");
            Assert.Null(strip.FindAncestorOfType<ScrollViewer>());

            // Send to osu! / Trim / Review are in the header flyout, not the Rates settings.
            var grid = window.FindControl<Grid>("RatesSettingsGrid")!;
            Assert.DoesNotContain(grid.GetVisualDescendants().OfType<CheckBox>(),
                c => c.Content is string s && (s.StartsWith("Send to osu!") || s.StartsWith("Review before") || s.StartsWith("Cut audio")));
            Assert.NotNull(window.FindControl<Button>("SettingsButton")!.Flyout);
        }
        finally { window.Close(); vm.Dispose(); Directory.Delete(folder, true); }
    }

    private static void Save(Window window, string env)
    {
        if (Environment.GetEnvironmentVariable(env) is not { Length: > 0 } path)
            return;
        using var frame = window.CaptureRenderedFrame();
        frame?.Save(path);
    }
}
