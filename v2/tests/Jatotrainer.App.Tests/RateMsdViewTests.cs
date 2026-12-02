using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Headless;
using Jatotrainer.App.ViewModels;
using Jatotrainer.App.Views;
using Jatotrainer.Core.Config;
using Jatotrainer.Core.Models;
using Xunit;

namespace Jatotrainer.App.Tests;

public sealed class RateMsdViewTests
{
    private const string Chart = """
        osu file format v14
        [General]
        Mode:3
        AudioFilename:missing.mp3
        [Metadata]
        Title:MSD test
        Artist:Test
        Version:Hard
        Creator:Mapper
        [Difficulty]
        CircleSize:4
        OverallDifficulty:8
        [TimingPoints]
        0,500,4,2,0,100,1,0
        [HitObjects]
        64,192,1000,1,0,0:0:0:0:
        192,192,2000,1,0,0:0:0:0:
        320,192,3000,1,0,0:0:0:0:
        """;

    [AvaloniaFact]
    public async Task PlaceholderEnablesControlsAndFollowCardShowsCurrentMsd()
    {
        var folder = Path.Combine(Path.GetTempPath(), "jato-msd-view-" + Guid.NewGuid());
        Directory.CreateDirectory(folder);
        var configPath = Path.Combine(folder, "settings.json");
        var chartPath = Path.Combine(folder, "chart.osu");
        File.WriteAllText(chartPath, Chart);
        var originalCulture = CultureInfo.CurrentCulture;
        CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("pt-BR");
        var vm = new MainViewModel(configPath);
        var window = new MainWindow(vm);
        window.Show();
        try
        {
            var controls = window.FindControl<Border>("RateMsdControls")!;
            vm.FormatText = "{diff} ({rate}x)";
            Assert.False(vm.IsMsdEnabled);
            Assert.False(controls.IsVisible);
            var add = window.FindControl<Button>("AddMsdButton")!;
            Assert.True(Grid.GetColumn(add) < Grid.GetColumn(window.FindControl<Button>("PresetButton")!));
            add.Command!.Execute(null);
            Assert.Equal("{diff} ({rate}x) [{msd} MSD]", vm.FormatText);
            Assert.True(controls.IsVisible);
            var added = vm.FormatText;
            vm.AddMsdCommand.Execute(null);
            Assert.Equal(added, vm.FormatText);
            vm.RemoveMsdCommand.Execute(null);
            Assert.Equal("{diff} ({rate}x)", vm.FormatText);
            Assert.False(controls.IsVisible);
            vm.FormatText = "{diff} {{msd}}";
            Assert.False(controls.IsVisible);
            vm.ApplyPresetCommand.Execute("{diff} ({rate}x) [{msd} MSD]");
            Assert.True(controls.IsVisible);
            vm.RemoveMsdCommand.Execute(null);
            Assert.False(controls.IsVisible);
            vm.FormatText = "{diff} ({rate}x) [{msd} MSD]";
            Assert.True(vm.IsMsdEnabled);
            Assert.True(controls.IsVisible);
            Assert.Equal("0.72.3", vm.RateMsdVersion);
            vm.RateMsdVersion = "0.75.0";
            Assert.True(vm.ShowRateChordjackWarning);
            vm.IncludeBaseMsd = true;
            vm.RatesText = "";
            vm.SelectedMap = new BeatmapInfo { Path = chartPath, Keys = 4, Version = "Hard", Bpm = 120, Od = "8" };
            Assert.True(vm.CreateRatesCommand.CanExecute(null));
            for (var i = 0; i < 100 && (vm.CardMsdText.Contains("calculating") || !vm.PreviewText.Contains("Base:")); i++)
                await Task.Delay(20);
            Assert.StartsWith("MSD ", vm.CardMsdText);
            Assert.DoesNotContain("0.75.0", vm.CardMsdText);
            Assert.Contains(".", vm.CardMsdText);
            Assert.DoesNotContain(",", vm.CardMsdText);
            Assert.Contains("Base: Hard [", vm.PreviewText);
            Assert.Contains(vm.CardBadges, b => b.IsMsdBadge && b.Text == vm.CardMsdText);
            if (Environment.GetEnvironmentVariable("JATO_RATE_MSD_SCREENSHOT") is { Length: > 0 } screenshot)
            {
                await Task.Delay(120);
                using var frame = window.CaptureRenderedFrame();
                frame?.Save(screenshot);
            }
            Assert.DoesNotContain("…", vm.PreviewText);
            vm.BaseMsdFormat = "[{msd} MSD] {diff}";
            Assert.Equal("0.75.0", ConfigStore.Load(configPath).RateMsdVersion);
            Assert.True(ConfigStore.Load(configPath).IncludeBaseMsd);
            vm.FormatText = "{diff}";
            Assert.False(controls.IsVisible);
            Assert.False(vm.CreateRatesCommand.CanExecute(null));
        }
        finally { window.Close(); vm.Dispose(); CultureInfo.CurrentCulture = originalCulture; Directory.Delete(folder, true); }
    }
}
