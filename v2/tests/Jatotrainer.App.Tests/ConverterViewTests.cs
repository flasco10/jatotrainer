using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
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
            Assert.Equal(path, vm.SourcePath);
            Assert.Single(vm.VisibleItems);
            Assert.Equal(1, vm.SelectedCount);
            vm.VisibleItems[0].IsSelected = false;
            Assert.Equal(1, vm.SelectedCount);
            // The native memory reader supplies folder/file rather than an absolute chart path.
            vm.UpdateContext(Path.GetDirectoryName(folder), null);
            await vm.ObserveOsuSelectionAsync(selection with { Path = null, Folder = Path.GetFileName(folder), File = "test.osu" });
            Assert.Contains("Follow test", vm.FollowedTitle);
            Assert.Equal(1, vm.SelectedCount);
            vm.IncludeFollowedChart = false;
            Assert.Equal(0, vm.SelectedCount);
            vm.IncludeFollowedChart = true;
            vm.FollowOsu = false;
            Assert.Equal(0, vm.SelectedCount);
            vm.FollowOsu = true;
            Assert.Equal(1, vm.SelectedCount);
            vm.SelectNoneCommand.Execute(null);
            Assert.Equal(0, vm.SelectedCount);
            await vm.ObserveOsuSelectionAsync(null);
            Assert.Contains("Select a mania", vm.FollowedTitle);
        }
        finally { vm.Dispose(); Directory.Delete(folder, true); }
    }
}
