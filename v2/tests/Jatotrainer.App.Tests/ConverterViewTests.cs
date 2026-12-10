using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Media;
using Avalonia.VisualTree;
using Avalonia.Headless.XUnit;
using Jatotrainer.App.ViewModels;
using Jatotrainer.App.Views;
using Jatotrainer.Core.Builders;
using Jatotrainer.Core.Config;
using Jatotrainer.Core.Models;
using Xunit;

[assembly: AvaloniaTestApplication(typeof(Jatotrainer.App.Tests.TestAppBuilder))]

namespace Jatotrainer.App.Tests;

public static class TestAppBuilder
{
    public static AppBuilder BuildAvaloniaApp() => AppBuilder.Configure<App>()
        .UseSkia().UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false });
}

public sealed class ConverterViewTests
{
    [AvaloniaFact]
    public async Task RecentOszImportsHaveGreenBackgroundsInConvertAndPackMaker()
    {
        var normal = new BeatmapInfo { Path = "existing.osu", Title = "Existing" };
        var imported = new BeatmapInfo { Path = "imported.osu", Title = "Imported", IsRecentImport = true };
        Task<(List<BeatmapInfo>, List<string>)?> Import() => Task.FromResult<(List<BeatmapInfo>, List<string>)?>(([imported], []));
        var draft = Path.Combine(Path.GetTempPath(), $"jatotrainer-highlight-{Guid.NewGuid():N}.json");
        var converter = new StepManiaViewModel { ImportOszHandler = Import, Direction = ConversionDirection.OsuToSm };
        var pack = new PackViewModel(draft) { ImportOszHandler = Import };

        converter.UpdateContext(null, null, [normal]);
        pack.UpdateContext(null, null, [normal], null);
        pack.AddMap(normal);
        await converter.ImportSourceCommand.ExecuteAsync(null);
        await pack.ImportOszCommand.ExecuteAsync(null);

        var window = new Window { Width = 1360, Height = 800 };
        window.Show();
        try
        {
            void AssertGreenRows(Control view, int count)
            {
                window.Content = view;
                window.UpdateLayout();
                var highlights = view.GetVisualDescendants().OfType<Border>()
                    .Where(border => border.Classes.Contains("recentimport")).ToList();
                Assert.Equal(count, highlights.Count);
                Assert.All(highlights, border =>
                {
                    var color = Assert.IsAssignableFrom<ISolidColorBrush>(border.Background).Color;
                    Assert.True(color.G > color.R && color.G > color.B);
                });
            }

            AssertGreenRows(new StepManiaView { DataContext = converter }, 1);
            AssertGreenRows(new PackView { DataContext = pack }, 2);
        }
        finally { window.Close(); converter.Dispose(); File.Delete(draft); }
    }

    [AvaloniaFact]
    public async Task FailurePopupIsVisibleAndMeterControlIsGone()
    {
        var preferences = new ConverterPreferences();
        preferences.SmToOsu.Catalog.Add(new(new ConversionCatalogEntry { Path = "sample.sm" }, true));
        var vm = new StepManiaViewModel();
        vm.LoadPreferences(preferences, () => { });
        vm.OdText = "invalid";
        await vm.ConvertSelectedCommand.ExecuteAsync(null);
        var view = new StepManiaView { DataContext = vm };
        var window = new Window { Width = 1360, Height = 800, Content = view };
        window.Show();
        try
        {
            Assert.True(view.FindControl<Border>("ConversionWarning")!.IsEffectivelyVisible);
            Assert.DoesNotContain(view.GetVisualDescendants().OfType<TextBlock>(), t => t.Text == "SM Meter");
            Assert.Contains(view.GetVisualDescendants().OfType<TextBlock>(), t => t.Text == "!! WARNING !!");
            if (Environment.GetEnvironmentVariable("JATO_WARNING_SCREENSHOT") is { Length: > 0 } screenshot)
            {
                await Task.Delay(180);
                using var frame = window.CaptureRenderedFrame();
                frame?.Save(screenshot);
            }
            vm.DismissConversionWarningCommand.Execute(null);
            Assert.False(view.FindControl<Border>("ConversionWarning")!.IsVisible);
        }
        finally { window.Close(); vm.Dispose(); }
    }

    [AvaloniaFact]
    public async Task BpmPromptListsDifficultiesAndReturnsEachButtonChoice()
    {
        var owner = new Window();
        owner.Show();
        try
        {
            foreach (var normalize in new[] { false, true })
            {
                var dialog = new BpmNormalizationWindow([
                    new ConversionCatalogEntry { Path = "sample.ssc", Artist = "Artist", Title = "Song", Version = "Hard" }
                ]);
                var result = dialog.ShowDialog<bool>(owner);
                Assert.False(result.IsCompleted);
                var chartList = dialog.FindControl<ItemsControl>("DetectedCharts")!;
                Assert.Equal("Artist - Song [Hard] · 4K\nsample.ssc · Difficulty 1", Assert.Single(chartList.ItemsSource!.Cast<string>()));
                var button = dialog.FindControl<Button>(normalize ? "FirstBpmButton" : "KeepTimingButton")!;
                button.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
                Assert.Equal(normalize, await result);
            }
        }
        finally { owner.Close(); }
    }

    [AvaloniaFact]
    public async Task CardTakesListSpaceAndCollapsesAfterDirectionChanges()
    {
        var vm = new StepManiaViewModel();
        vm.LoadPreferences(new ConverterPreferences(), () => { });
        var view = new StepManiaView { DataContext = vm };
        var window = new Window { Width = 1360, Height = 800, Content = view };
        window.Show();
        try
        {
            var slot = view.FindControl<Border>("FollowCardSlot")!;
            var card = view.FindControl<Border>("FollowCard")!;
            Assert.Equal(0, slot.Height);
            vm.Direction = ConversionDirection.OsuToSm;
            await Task.Delay(250);
            Assert.Equal(150, slot.Height);
            Assert.Equal(1, card.Opacity);
            Assert.True(card.IsHitTestVisible);
            Assert.True(slot.Bounds.Height > 0);
            vm.Direction = ConversionDirection.SmToOsu;
            await Task.Delay(250);
            Assert.Equal(0, slot.Height);
            Assert.Equal(0, card.Opacity);
            Assert.False(card.IsHitTestVisible);
        }
        finally { window.Close(); vm.Dispose(); }
    }

    [AvaloniaFact]
    public async Task FollowedChartIsIndependentOfManualSourceAndDoesNotConvertTwice()
    {
        var folder = Path.Combine(Path.GetTempPath(), "jato-follow-" + Guid.NewGuid());
        Directory.CreateDirectory(folder);
        var path = Path.Combine(folder, "test.osu");
        File.WriteAllText(path, """
            osu file format v14
            [General]
            AudioFilename: audio.mp3
            Mode: 3
            [Metadata]
            Title: Follow test
            Artist: Test artist
            Creator: Mapper
            Version: Hard
            [Difficulty]
            CircleSize: 4
            OverallDifficulty: 8
            [TimingPoints]
            0,500,4,2,1,100,1,0
            [HitObjects]
            64,192,1000,1,0,0:0:0:0:
            """);
        var vm = new StepManiaViewModel();
        try
        {
            vm.LoadPreferences(new ConverterPreferences { Direction = ConversionDirection.OsuToSm }, () => { });
            vm.SourcePath = path;
            await vm.ScanSourceCommand.ExecuteAsync(null);
            var selection = new OsuSelection(path, null, null, null, 0, null, null, null, null, null);
            await vm.ObserveOsuSelectionAsync(selection);
            Assert.Contains("Follow test", vm.FollowedTitle);
            Assert.Contains("MSD ", vm.FollowedMsd);
            Assert.DoesNotContain("0.72.3", vm.FollowedMsd);
            Assert.DoesNotContain(",", vm.FollowedMsd);
            Assert.Equal(path, vm.SourcePath);
            Assert.Single(vm.VisibleItems);
            Assert.Equal(1, vm.SelectedCount);
            vm.VisibleItems[0].IsSelected = false;
            Assert.Equal(0, vm.SelectedCount);
            // The native memory reader supplies folder/file rather than an absolute chart path.
            vm.UpdateContext(Path.GetDirectoryName(folder), null);
            await vm.ObserveOsuSelectionAsync(selection with { Path = null, Folder = Path.GetFileName(folder), File = "test.osu" });
            Assert.Contains("Follow test", vm.FollowedTitle);
            Assert.Equal(0, vm.SelectedCount);
            Assert.True(vm.AddFollowedChartCommand.CanExecute(null));
            vm.AddFollowedChartCommand.Execute(null);
            vm.AddFollowedChartCommand.Execute(null);
            Assert.Single(vm.VisibleItems);
            Assert.Equal(1, vm.SelectedCount);
            vm.FollowOsu = false;
            Assert.False(vm.AddFollowedChartCommand.CanExecute(null));
            Assert.Equal(1, vm.SelectedCount);
            vm.FollowOsu = true;
            vm.SelectNoneCommand.Execute(null);
            Assert.Equal(0, vm.SelectedCount);
            await vm.ObserveOsuSelectionAsync(null);
            Assert.Contains("Select a mania", vm.FollowedTitle);
        }
        finally { vm.Dispose(); Directory.Delete(folder, true); }
    }
}
