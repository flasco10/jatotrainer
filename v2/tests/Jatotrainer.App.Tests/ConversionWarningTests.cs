using Jatotrainer.App.ViewModels;
using Jatotrainer.Core.Builders;
using Jatotrainer.Core.Config;
using Xunit;

namespace Jatotrainer.App.Tests;

public sealed class ConversionWarningTests
{
    [Fact]
    public void UpgradeAppliesDefaultsOnceAndLaterUserChoicesSurviveRestart()
    {
        var settings = new ConverterPreferences
        {
            SmToOsu = new() { Approximate = false, IncludeExternalAssets = false, OutputPath = "keep-output" },
            OsuToSm = new() { Approximate = false, IncludeExternalAssets = false }
        };
        var saved = 0;
        var vm = new StepManiaViewModel();
        vm.LoadPreferences(settings, () => saved++);
        Assert.True(vm.Approximate);
        Assert.True(vm.IncludeExternalAssets);
        Assert.True(settings.OsuToSm.Approximate);
        Assert.True(settings.OsuToSm.IncludeExternalAssets);
        Assert.Equal("keep-output", vm.OutputPath);
        Assert.Equal(1, saved);
        vm.Approximate = false;
        vm.IncludeExternalAssets = false;
        var restarted = new StepManiaViewModel();
        restarted.LoadPreferences(settings, () => { });
        Assert.False(restarted.Approximate);
        Assert.False(restarted.IncludeExternalAssets);
    }

    [Theory]
    [InlineData("Chart: StepMania tick grid would shift judgments by up to 3.1 ms; turn off Strict sync to export with this measured deviation.", true, false, false)]
    [InlineData("Chart: Mines have no mania equivalent; enable gameplay approximations to omit them.", false, true, false)]
    [InlineData("Chart: Missing or disallowed required audio attachment: ../music.ogg", false, false, true)]
    [InlineData("Strict sync is my chart title: Empty chart.", false, false, false)]
    [InlineData("Chart: StepMania tick quantization collides notes in one lane; cannot preserve the chart.", false, false, false)]
    public void RecommendationsMatchOnlyTheFailingCondition(string error, bool sync, bool approximation, bool external)
    {
        var direction = sync ? ConversionDirection.OsuToSm : ConversionDirection.SmToOsu;
        var recovery = ConversionFailureAdvice.For(new[] { error }, direction, true, false, false, true);
        Assert.Equal(sync, recovery.DisableStrictSync);
        Assert.Equal(approximation, recovery.EnableApproximation);
        Assert.Equal(external, recovery.EnableExternalAssets);
        if (sync) Assert.Contains("Disable Strict sync", recovery.Advice);
        if (error.Contains("collides")) Assert.Contains("will not fix note collisions", recovery.Advice);
    }

    [Fact]
    public async Task FailedStrictSyncShowsWarningAndSuggestedOptionAllowsRetry()
    {
        var folder = Path.Combine(Path.GetTempPath(), "jato-warning-" + Guid.NewGuid());
        Directory.CreateDirectory(folder);
        var chart = Path.Combine(folder, "chart.osu");
        File.WriteAllText(chart, """
            osu file format v14
            [General]
            AudioFilename: music.wav
            Mode: 3
            [Metadata]
            Title: Timing test
            Artist: Test
            Creator: Mapper
            Version: Hard
            [Difficulty]
            CircleSize: 4
            OverallDifficulty: 8
            [TimingPoints]
            0,6000,4,2,0,100,1,0
            [HitObjects]
            64,192,1007,1,0,0:0:0:0:
            192,192,2011,1,0,0:0:0:0:
            """);
        File.WriteAllBytes(Path.Combine(folder, "music.wav"), new byte[] { 82, 73, 70, 70 });
        var vm = new StepManiaViewModel();
        try
        {
            vm.LoadPreferences(new ConverterPreferences { Direction = ConversionDirection.OsuToSm, FollowOsu = false }, () => { });
            vm.ExportAudioFormat = "Original"; // This fixture has a placeholder WAV.
            vm.SourcePath = chart;
            vm.OutputPath = folder;
            await vm.ScanSourceCommand.ExecuteAsync(null);
            await vm.ConvertSelectedCommand.ExecuteAsync(null);
            Assert.True(vm.ShowConversionWarning);
            Assert.True(vm.HasSuggestedOptions);
            Assert.Contains("Disable Strict sync", vm.FailureAdvice);
            Assert.Contains("tick grid would shift judgments", vm.FailureDetails);
            Assert.False(vm.ShowResultCard);
            vm.ApplySuggestedOptionsCommand.Execute(null);
            Assert.False(vm.StrictSync);
            Assert.False(vm.ShowConversionWarning);
            await vm.ConvertSelectedCommand.ExecuteAsync(null);
            Assert.False(vm.ShowConversionWarning);
            Assert.True(vm.ShowResultCard);
        }
        finally { vm.Dispose(); Directory.Delete(folder, true); }
    }

    [Fact]
    public async Task ValidationFailureShowsWarningAndDismissKeepsOptionsUnchanged()
    {
        var settings = new ConverterPreferences();
        settings.SmToOsu.Catalog.Add(new(new ConversionCatalogEntry { Path = "sample.sm" }, true));
        var vm = new StepManiaViewModel();
        vm.LoadPreferences(settings, () => { });
        vm.OdText = "wrong";
        await vm.ConvertSelectedCommand.ExecuteAsync(null);
        Assert.True(vm.ShowConversionWarning);
        Assert.Contains("OD and HP", vm.FailureAdvice);
        Assert.False(vm.HasSuggestedOptions);
        vm.DismissConversionWarningCommand.Execute(null);
        Assert.False(vm.ShowConversionWarning);
        Assert.True(vm.StrictSync);
        Assert.True(vm.Approximate);
    }
}
