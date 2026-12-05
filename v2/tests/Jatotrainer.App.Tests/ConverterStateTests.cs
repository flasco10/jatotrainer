using Jatotrainer.App.ViewModels;
using Jatotrainer.Core.Builders;
using Jatotrainer.Core.Config;
using Xunit;

namespace Jatotrainer.App.Tests;

public sealed class ConverterStateTests
{
    private static ConverterPreferences Seed() => new()
    {
        SmToOsu = new ConverterProfile
        {
            SourcePath = "stepmania-source", OutputPath = "downloads", FilterText = "song", MinimumHoldText = "120",
            Catalog = new()
            {
                new(new ConversionCatalogEntry { Path = "song.sm", Title = "song" }, true),
                new(new ConversionCatalogEntry { Path = "other.sm", Title = "other" }, false)
            }
        },
        OsuToSm = new ConverterProfile { SourcePath = "osu-source", OutputPath = "sm-pack" }
    };

    [Fact]
    public void SwitchingDirectionsRestoresCatalogSelectionFilterAndOptions()
    {
        var vm = new StepManiaViewModel();
        vm.LoadPreferences(Seed(), () => { });
        var first = Assert.Single(vm.VisibleItems);
        first.IsSelected = false;
        vm.Direction = ConversionDirection.OsuToSm;
        Assert.Equal("osu-source", vm.SourcePath);
        Assert.Equal("sm-pack", vm.OutputPath);
        Assert.Empty(vm.VisibleItems);
        vm.OutputPath = "another-sm-pack";
        vm.MinimumHoldText = "90";
        vm.Direction = ConversionDirection.SmToOsu;
        Assert.Equal("stepmania-source", vm.SourcePath);
        Assert.Equal("downloads", vm.OutputPath);
        Assert.Equal("song", vm.FilterText);
        Assert.Equal("120", vm.MinimumHoldText);
        Assert.False(Assert.Single(vm.VisibleItems).IsSelected);
        vm.FilterText = "";
        Assert.Equal(2, vm.VisibleItems.Count);
        Assert.Equal(0, vm.SelectedCount);
        vm.Direction = ConversionDirection.OsuToSm;
        Assert.Equal("another-sm-pack", vm.OutputPath);
        Assert.Equal("90", vm.MinimumHoldText);
    }

    [Fact]
    public void SavedPreferencesSurviveRestartAndNewVersionDefaults()
    {
        var path = Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".json");
        try
        {
            var config = new AppConfig { SongsDir = "existing-songs", Converter = Seed() };
            var vm = new StepManiaViewModel();
            vm.LoadPreferences(config.Converter, () => ConfigStore.Save(config, path));
            vm.VisibleItems[0].IsSelected = false;
            vm.Direction = ConversionDirection.OsuToSm;
            vm.FollowOsu = false;
            vm.IncludeFollowedChart = false;
            vm.StrictSync = false;
            var loaded = ConfigStore.Load(path);
            Assert.Equal("existing-songs", loaded.SongsDir);
            var restarted = new StepManiaViewModel();
            restarted.LoadPreferences(loaded.Converter, () => { });
            Assert.True(restarted.IsOsuToSm);
            Assert.False(restarted.StrictSync);
            Assert.False(restarted.FollowOsu);
            Assert.False(restarted.IncludeFollowedChart);
            restarted.Direction = ConversionDirection.SmToOsu;
            Assert.Equal(0, restarted.SelectedCount);
            Assert.Single(restarted.VisibleItems);
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public void OlderConfigGetsIndependentConverterDefaultsWithoutLosingPreferences()
    {
        var path = Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".json");
        try
        {
            File.WriteAllText(path, "{\"SongsDir\":\"old-songs\",\"Rates\":\"1.25\"}");
            var config = ConfigStore.Load(path);
            Assert.Equal("old-songs", config.SongsDir);
            Assert.Equal("1.25", config.Rates);
            Assert.EndsWith("Downloads", config.Converter.SmToOsu.OutputPath);
            Assert.Empty(config.Converter.OsuToSm.OutputPath);
            Assert.NotSame(config.Converter.SmToOsu, config.Converter.OsuToSm);
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public void ContextUpdatesDoNotReplaceEitherOutputWithOsuSongs()
    {
        var vm = new StepManiaViewModel();
        vm.LoadPreferences(Seed(), () => { });
        vm.UpdateContext(Path.GetTempPath(), null);
        Assert.Equal("downloads", vm.OutputPath);
        vm.Direction = ConversionDirection.OsuToSm;
        Assert.Equal("sm-pack", vm.OutputPath);
    }

    [Fact]
    public void CannotSwitchDirectionsDuringScanOrConversion()
    {
        var vm = new StepManiaViewModel { IsBusy = true };
        Assert.False(vm.SetDirectionOsuToSmCommand.CanExecute(null));
        Assert.False(vm.SetDirectionSmToOsuCommand.CanExecute(null));
    }
    [Fact]
    public void MsdChoicesPersistAndChordjackWarningTracksSelectedVersion()
    {
        var preferences = new ConverterPreferences();
        var vm = new StepManiaViewModel();
        vm.LoadPreferences(preferences, () => { });
        Assert.True(vm.IncludeMsd);
        Assert.Equal("0.72.3", vm.MsdVersion);
        Assert.False(vm.ShowChordjackWarning);
        vm.MsdVersion = "0.75.0";
        Assert.True(vm.ShowChordjackWarning);
        vm.MsdPlacement = "Custom template";
        vm.MsdCustomTemplate = "Level {msd} - {diff}";
        Assert.Contains("Level 24.56 - Hard x1.2", vm.MsdNamePreview);
        vm.Direction = ConversionDirection.OsuToSm;
        vm.Direction = ConversionDirection.SmToOsu;
        Assert.Equal("0.75.0", vm.MsdVersion);
        Assert.Equal("Level {msd} - {diff}", vm.MsdNameTemplate);
        var fresh = new StepManiaViewModel();
        fresh.LoadPreferences(preferences, () => { });
        Assert.Equal("0.75.0", fresh.MsdVersion);
        Assert.True(fresh.ShowChordjackWarning);
        Assert.True(fresh.IsCustomMsdTemplate);
        fresh.MsdVersion = "0.73.0";
        Assert.False(fresh.ShowChordjackWarning);
    }

}
