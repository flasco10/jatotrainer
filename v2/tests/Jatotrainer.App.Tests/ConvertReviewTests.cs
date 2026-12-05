using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Headless;
using Jatotrainer.App.ViewModels;
using Jatotrainer.App.Views;
using Jatotrainer.Core.Config;
using Jatotrainer.Core.Models;
using Xunit;

namespace Jatotrainer.App.Tests;

public sealed class ConvertReviewTests
{
    // Never executes Continue: that would encode audio and could hand an .osz to a running osu!.
    [AvaloniaFact]
    public async Task CreateRatesListsEachRateWithLnAndItemsCanBeRemovedUndoneAndCancelled()
    {
        var folder = Path.Combine(Path.GetTempPath(), "jato-review-" + Guid.NewGuid());
        Directory.CreateDirectory(folder);
        var configPath = Path.Combine(folder, "settings.json");
        var vm = new MainViewModel(configPath);
        var window = new MainWindow(vm);
        window.Show();
        try
        {
            Assert.True(vm.ReviewBeforeConvert);
            vm.FormatText = "{diff} ({rate}x)";
            vm.RatesText = "1.1, 1.2";
            vm.SelectedLnModeOption = vm.LnModeOptions.First(o => o != vm.LnModeOptions[0]);
            vm.SelectedMap = new BeatmapInfo { Path = Path.Combine(folder, "missing.osu"), Keys = 4, Version = "Hard", Bpm = 200, Od = "8" };

            await vm.CreateRatesCommand.ExecuteAsync(null);
            Assert.True(vm.IsReviewOpen);
            Assert.False(vm.IsBusy);
            Assert.Equal(new double?[] { 1.1, 1.2 }, vm.ReviewItems.Select(i => i.Rate));
            // LN is said once, as a strong chip, not on every row.
            Assert.Contains(vm.ReviewChips, c => c.Strong && c.Text.StartsWith("LN: "));
            Assert.Equal("220", vm.ReviewItems[0].BpmText);
            Assert.Equal("1.1x", vm.ReviewItems[0].RateText);
            Assert.Equal("Create 2 rates", vm.ConfirmReviewLabel);
            Assert.Contains("2 new difficulties", vm.ReviewSummary);
            Assert.True(window.FindControl<Border>("ReviewPanel")!.IsEffectivelyVisible);
            Assert.False(vm.CreateRatesCommand.CanExecute(null));
            if (Environment.GetEnvironmentVariable("JATO_REVIEW_SCREENSHOT") is { Length: > 0 } shot)
            {
                await Task.Delay(120);
                using var frame = window.CaptureRenderedFrame();
                frame?.Save(shot);
            }

            var first = vm.ReviewItems[0];
            vm.RemoveReviewItemCommand.Execute(first);
            Assert.Single(vm.ReviewItems);
            Assert.Equal("Create 1 rate", vm.ConfirmReviewLabel);
            Assert.True(vm.CanUndoReviewRemove);
            vm.UndoReviewRemoveCommand.Execute(null);
            Assert.Equal(first, vm.ReviewItems[0]);
            Assert.False(vm.CanUndoReviewRemove);

            vm.RemoveReviewItemCommand.Execute(vm.ReviewItems[0]);
            vm.RemoveReviewItemCommand.Execute(vm.ReviewItems[0]);
            Assert.Empty(vm.ReviewItems);
            Assert.False(vm.ConfirmReviewCommand.CanExecute(null));

            vm.CancelReviewCommand.Execute(null);
            Assert.False(vm.IsReviewOpen);
            Assert.True(vm.CreateRatesCommand.CanExecute(null));

            // A setting change makes an open list stale, so it closes.
            await vm.CreateRatesCommand.ExecuteAsync(null);
            Assert.True(vm.IsReviewOpen);
            vm.RatesText = "1.3";
            Assert.False(vm.IsReviewOpen);

            vm.ReviewBeforeConvert = false;
            Assert.False(ConfigStore.Load(configPath).ReviewBeforeConvert);
        }
        finally { window.Close(); vm.Dispose(); Directory.Delete(folder, true); }
    }

    [AvaloniaFact]
    public async Task SectionMirrorNeedsValidTimesAllowsOneXAndShowsInTheReview()
    {
        var folder = Path.Combine(Path.GetTempPath(), "jato-review-" + Guid.NewGuid());
        Directory.CreateDirectory(folder);
        var vm = new MainViewModel(Path.Combine(folder, "settings.json"));
        var window = new MainWindow(vm);
        window.Show();
        try
        {
            vm.FixedOdEnabled = false;  // a fixed OD/HP alone also allows 1x
            vm.FormatText = "{diff} ({rate}x)";
            vm.RatesText = "1, 1.2";
            vm.SelectedMap = new BeatmapInfo { Path = Path.Combine(folder, "missing.osu"), Keys = 4, Version = "Hard", Bpm = 200, Od = "8" };
            Assert.Single(Jatotrainer.Core.Transform.RateBuilder.SplitRates(vm.RatesText, vm.AllowOriginalRate).Rates);  // 1x ignored while mirror is off
            vm.FixedHpEnabled = true;
            Assert.Equal(2, Jatotrainer.Core.Transform.RateBuilder.SplitRates(vm.RatesText, vm.AllowOriginalRate).Rates.Count);
            vm.FixedHpEnabled = false;

            Assert.True(vm.Lanes.ApplyPreset(Jatotrainer.Core.Transform.LanePreset.Mirror));
            vm.SelectedLaneScope = "Section";
            Assert.False(vm.CreateRatesCommand.CanExecute(null));
            vm.MirrorStartText = "1:30";
            vm.MirrorEndText = "1:00";
            Assert.False(vm.CreateRatesCommand.CanExecute(null));
            vm.MirrorEndText = "2:00";
            Assert.True(vm.CreateRatesCommand.CanExecute(null));
            Assert.Contains("[Mirror 1:30-2:00]", vm.PreviewText);

            await vm.CreateRatesCommand.ExecuteAsync(null);
            Assert.Equal(new double?[] { 1.0, 1.2 }, vm.ReviewItems.Select(i => i.Rate));
            Assert.All(vm.ReviewItems, i => Assert.Contains("Mirror 1:30-2:00", i.Title));  // the real diff name keeps its tag
            Assert.Contains(vm.ReviewChips, c => c.Strong && c.Text.Contains("Mirror 1:30-2:00"));
            Assert.DoesNotContain(vm.ReviewChips, c => c.Text.StartsWith("LN"));

            vm.CancelReviewCommand.Execute(null);
            vm.AddMirrorSectionCommand.Execute(null);  // keep 1:30-2:00, then type a second part
            Assert.Equal("", vm.MirrorStartText);
            Assert.True(vm.CreateRatesCommand.CanExecute(null));
            vm.MirrorStartText = "3:00";
            Assert.False(vm.CreateRatesCommand.CanExecute(null));  // half-typed second section
            vm.MirrorEndText = "3:30";
            Assert.Equal("Mirror 1:30-2:00, 3:00-3:30", vm.CurrentMirror?.Tag);
            vm.MirrorSectionName = "Second song";
            Assert.Equal("Mirror 1:30-2:00, Second song", vm.CurrentMirror?.Tag);
            vm.RemoveMirrorSectionCommand.Execute(vm.MirrorSections[0]);
            Assert.Equal("Mirror Second song", vm.CurrentMirror?.Tag);
            vm.AddMirrorSectionCommand.Execute(null);
            Assert.Equal("", vm.MirrorSectionName);
            Assert.Equal("Second song (3:00-3:30)", vm.MirrorSections.Single().ChipText);
            if (Environment.GetEnvironmentVariable("JATO_MIRROR_SCREENSHOT") is { Length: > 0 } shot)
            {
                await Task.Delay(120);
                using var frame = window.CaptureRenderedFrame();
                frame?.Save(shot);
            }
        }
        finally { window.Close(); vm.Dispose(); Directory.Delete(folder, true); }
    }
}
