using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Jatotrainer.App.ViewModels;
using Jatotrainer.App.Views;
using Jatotrainer.Core.Config;
using Jatotrainer.Core.Models;
using Jatotrainer.Core.Transform;
using Xunit;

namespace Jatotrainer.App.Tests;

// Everything writes to a temp folder: config, drafts and charts. Nothing is built.
public sealed class LanesTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "jato-lanes-" + Guid.NewGuid());

    public LanesTests() => Directory.CreateDirectory(_folder);

    public void Dispose()
    {
        try { Directory.Delete(_folder, true); } catch (IOException) { }
    }

    private BeatmapInfo Chart(string title, int keys = 4, bool scratch = false)
    {
        var path = Path.Combine(_folder, $"{title}.osu");
        File.WriteAllText(path, $"""
            osu file format v14
            [General]
            Mode:3
            AudioFilename:missing.mp3{(scratch ? "\nSpecialStyle: 1" : "")}
            [Metadata]
            Title:{title}
            Artist:Test
            Version:Hard
            Creator:Mapper
            [Difficulty]
            CircleSize:{keys}
            OverallDifficulty:8
            [TimingPoints]
            0,500,4,2,0,100,1,0
            [HitObjects]
            64,192,1000,1,0,0:0:0:0:
            """);
        return new BeatmapInfo { Path = path, Title = title, Artist = "Test", Version = "Hard", Creator = "Mapper", Keys = keys, Bpm = 120, Od = "8" };
    }

    private static List<string> Labels(LanesViewModel lanes) => lanes.Choices.Select(c => c.Label).ToList();

    [Fact]
    public void TypingPicksTheMatchingChoiceAndExplainsMistakes()
    {
        var lanes = new LanesViewModel(new LaneOrderStore(), 4);
        Assert.False(lanes.IsActive);

        lanes.Load("4321");
        Assert.Equal("Mirror", lanes.SelectedChoice.Label);
        Assert.True(lanes.Order!.IsMirror);

        lanes.PatternText = "2413";
        Assert.Equal(LaneChoiceKind.Custom, lanes.SelectedChoice.Kind);
        Assert.Equal("Lanes 2413", lanes.Summary);
        Assert.Equal(new[] { "2", "4", "1", "3" }, lanes.Cells.Select(c => c.Text));

        lanes.PatternText = "2143";
        Assert.Equal("Flip each hand", lanes.SelectedChoice.Label);

        lanes.PatternText = "2243";
        Assert.False(lanes.IsValid);
        Assert.Equal("4K needs each of 1–4 once: 2 is repeated, 1 is missing.", lanes.Error);

        lanes.PatternText = "1234";  // the normal order counts as off
        Assert.True(lanes.IsValid);
        Assert.False(lanes.IsActive);
        Assert.Null(lanes.Order);
        Assert.True(lanes.HasNote);

        // Click two lanes to swap them.
        lanes.PatternText = "4321";
        lanes.Cells[0].ClickCommand.Execute(null);
        Assert.True(lanes.Cells[0].IsPicked);
        lanes.Cells[1].ClickCommand.Execute(null);
        Assert.Equal("3421", lanes.PatternText);
        Assert.Equal(LaneChoiceKind.Custom, lanes.SelectedChoice.Kind);
    }

    [Fact]
    public void ChoicesFollowTheKeyCount()
    {
        var store = new LaneOrderStore();
        var lanes = new LanesViewModel(store, 1);
        Assert.False(lanes.IsAvailable);
        Assert.Equal(new[] { "Off" }, Labels(lanes));

        lanes.SetChart(2, null);
        Assert.Equal(new[] { "Off", "Mirror", "Custom…" }, Labels(lanes));  // every preset is 21 on 2K

        lanes.SetChart(4, null);
        Assert.True(lanes.ApplyPreset(LanePreset.SwapHands));
        Assert.Equal("3412", lanes.PatternText);
        lanes.SetChart(7, null);  // a built-in is worked out again for the new key count
        Assert.Equal("5674123", lanes.PatternText);
        Assert.True(lanes.IsValid);

        lanes.SetChart(4, null);
        lanes.PatternText = "2413";
        lanes.SetChart(7, null);  // a typed order is kept, but marked and blocking
        Assert.Equal("2413", lanes.PatternText);
        Assert.False(lanes.IsValid);
        Assert.Equal("This order is for 4K; this chart is 7K.", lanes.Error);

        // 8K special style: the scratch column stays unless unticked.
        lanes.SetChart(8, 0);
        Assert.True(lanes.HasSpecialColumn);
        lanes.ApplyPreset(LanePreset.Mirror);
        Assert.Equal("18765432", lanes.PatternText);
        Assert.True(lanes.Cells[0].IsKept);
        lanes.KeepScratch = false;
        Assert.Equal("87654321", lanes.PatternText);
    }

    [Fact]
    public void SavedOrdersAreSharedPerKeyCountAndCatchDuplicates()
    {
        var config = new AppConfig();
        var saves = 0;
        var store = new LaneOrderStore(config.LaneOrders, () => saves++);
        var a = new LanesViewModel(store, 4);
        var b = new LanesViewModel(store, 4);
        var seven = new LanesViewModel(store, 7);

        a.PatternText = "3412";
        a.SaveName = "Mine";
        a.SaveCommand.Execute(null);
        Assert.Equal("Same as Swap hands.", a.SaveMessage);

        a.PatternText = "2413";
        a.SaveCommand.Execute(null);
        Assert.Equal("Saved as Mine.", a.SaveMessage);
        Assert.Equal(1, saves);
        Assert.Equal("★ Mine", a.SelectedChoice.Label);
        Assert.Contains("★ Mine", Labels(b));  // the other pickers see it at once
        Assert.DoesNotContain("★ Mine", Labels(seven));  // only for its key count

        b.PatternText = "2413";
        Assert.Equal("★ Mine", b.SelectedChoice.Label);  // typing a saved order picks it
        b.SaveName = "Again";
        b.SelectedChoice = LanesViewModel.CustomChoice;
        b.SaveCommand.Execute(null);
        Assert.Equal("Already saved as Mine.", b.SaveMessage);

        a.RenameText = "Jumpy";
        a.RenameCommand.Execute(null);
        Assert.Equal("Jumpy", config.LaneOrders.Single().Name);
        Assert.Equal("★ Jumpy", a.SelectedChoice.Label);
        Assert.Contains("★ Jumpy", Labels(b));

        a.DeleteCommand.Execute(null);
        Assert.Empty(config.LaneOrders);
        Assert.Equal(LaneChoiceKind.Custom, a.SelectedChoice.Kind);
        Assert.Equal("2413", a.PatternText);  // the order itself stays
    }

    [AvaloniaFact]
    public async Task RatesTabTagsNamesPreviewsAndReviewsTheLaneOrder()
    {
        var vm = new MainViewModel(Path.Combine(_folder, "settings.json"));
        var window = new MainWindow(vm) { Width = 1560, Height = 1100 };
        window.Show();
        try
        {
            vm.FormatText = "{diff} ({rate}x)";
            vm.RatesText = "1.1, 1.2";
            vm.SelectedMap = Chart("Song");
            Dispatcher.UIThread.RunJobs();

            var section = window.GetVisualDescendants().OfType<Border>().First(b => b.Name == "LanesSection");
            var choiceBox = section.GetVisualDescendants().OfType<ComboBox>().First(c => c.Name == "LaneChoiceBox");
            Assert.Contains(choiceBox.Items.OfType<LaneChoice>(), c => c.Label == "Swap hands");

            vm.Lanes.ApplyPreset(LanePreset.SwapHands);
            Assert.True(vm.IsMirrorActive);
            Assert.Contains("[Lanes 3412]", vm.PreviewText);
            Assert.Contains(vm.CardBadges, b => b.Text == "Lanes 3412");
            Assert.True(vm.AllowOriginalRate);

            vm.Lanes.PatternText = "4321";
            Assert.Contains("[Mirror]", vm.PreviewText);

            vm.Lanes.PatternText = "4422";
            Assert.False(vm.CreateRatesCommand.CanExecute(null));  // a broken order blocks Create

            // Different random per rate: each rate has its own order and keeps it until Reroll.
            vm.Lanes.ApplyPreset(LanePreset.Random);
            vm.Lanes.RandomPerRate = true;
            vm.RatesText = "1.1, 1.2, 1.3, 1.4, 1.5, 1.6";
            Assert.True(vm.IsRandomPerRate);
            var first = vm.MirrorFor(1.2)!.Order!.Pattern;
            Assert.Equal(first, vm.MirrorFor(1.2)!.Order!.Pattern);
            Assert.Equal(vm.Lanes.Order, vm.MirrorFor(1.1)!.Order);  // the first rate uses the one shown

            await vm.CreateRatesCommand.ExecuteAsync(null);
            Assert.True(vm.IsReviewOpen);
            Assert.All(vm.ReviewItems, i => Assert.Contains("[Lanes ", i.Title.Replace("[Mirror]", "[Lanes mirror]")));
            Assert.Contains(vm.ReviewChips, c => c.Strong && c.Text == "Lanes: Random, different per rate");
            vm.CancelReviewCommand.Execute(null);

            vm.Lanes.RandomPerRate = false;
            vm.Lanes.ApplyPreset(LanePreset.FlipHands);
            Dispatcher.UIThread.RunJobs();
            if (Environment.GetEnvironmentVariable("JATO_LANES_SCREENSHOT") is { Length: > 0 } shot)
            {
                window.UpdateLayout();
                section.BringIntoView();
                await Task.Delay(120);
                Dispatcher.UIThread.RunJobs();
                using var frame = window.CaptureRenderedFrame();
                frame?.Save(shot);
            }

            // The lane setting starts off on every launch; only the saved list persists.
            vm.Lanes.SaveName = "Flip";
            vm.Lanes.PatternText = "2413";
            vm.Lanes.SaveCommand.Execute(null);
            vm.Dispose();
            var again = new MainViewModel(Path.Combine(_folder, "settings.json"));
            Assert.False(again.Lanes.IsActive);
            again.SelectedMap = Chart("Song");
            Assert.Contains(again.Lanes.Choices, c => c.Label == "★ Flip");
            again.Dispose();
        }
        finally { window.Close(); vm.Dispose(); }
    }

    [AvaloniaFact]
    public void QueueLanesForAllSkipsChartsTheOrderDoesNotFitAndDraftsKeepIt()
    {
        var vm = new MainViewModel(Path.Combine(_folder, "settings.json"));
        var window = new MainWindow(vm) { Width = 1560, Height = 1000 };
        window.Show();
        try
        {
            vm.SelectTabCommand.Execute(AppTab.Pack);
            var pack = vm.Pack;
            pack.AddMap(Chart("A"));
            pack.AddMap(Chart("B"));
            pack.AddMap(Chart("Seven", keys: 7));
            Dispatcher.UIThread.RunJobs();

            pack.SelectedBulkLane = "Swap hands";
            pack.ApplyLanesToAllCommand.Execute(null);
            Assert.Equal(new[] { "3412", "3412", "5674123" }, pack.Entries.Select(e => e.Lanes.PatternText));
            Assert.Equal("Swap hands set on all 3 charts.", pack.StatusText);

            pack.SelectedBulkLane = "Custom…";
            pack.BulkLanesText = "2413";
            pack.ApplyLanesToAllCommand.Execute(null);
            Assert.Equal("2413 set on 2 of 3 charts; 1 is 7K and was skipped.", pack.StatusText);
            Assert.Equal("5674123", pack.Entries[2].Lanes.PatternText);

            vm.LaneStore.Add("Mine", LaneOrder.FromSources([2, 0, 3, 1]));
            Assert.Contains("★ Mine (4K)", pack.BulkLaneOptions);
            Assert.Contains(pack.Entries[0].Lanes.Choices, c => c.Label == "★ Mine");

            var buttons = window.GetVisualDescendants().OfType<Button>().Where(b => b.Name == "CardLanesButton").ToList();
            Assert.Equal(3, buttons.Count);
            Assert.Equal("Lanes 2413", buttons[0].Content);
            var flyout = (Avalonia.Controls.Flyout)buttons[0].Flyout!;
            flyout.ShowAt(buttons[0]);
            Dispatcher.UIThread.RunJobs();
            var editor = ((Panel)flyout.Content!).Children.OfType<LanesEditor>().Single();
            Assert.Same(pack.Entries[0].Lanes, editor.DataContext);
            Assert.Equal("2413", editor.GetVisualDescendants().OfType<TextBox>().First(t => t.Name == "LanePatternBox").Text);
            if (Environment.GetEnvironmentVariable("JATO_CARD_LANES_SCREENSHOT") is { Length: > 0 } shot)
            {
                using var frame = window.CaptureRenderedFrame();
                frame?.Save(shot);
            }
            flyout.Hide();

            // The draft keeps each card's order; an older draft with only Mirror loads as the mirror.
            var draftPath = DraftStore.DraftPath(Path.Combine(_folder, "settings.json"), "pack");
            var draft = DraftStore.LoadDraft<PackDraft>(draftPath)!;
            Assert.Equal("2413", draft.Entries[0].Lanes);
            draft.Entries[1].Lanes = null;
            draft.Entries[1].Mirror = true;
            DraftStore.SaveDraft(draftPath, draft);
            var reopened = new PackViewModel(draftPath);
            reopened.ResumeDraftCommand.Execute(null);
            Assert.Equal(new[] { "2413", "4321", "5674123" }, reopened.Entries.Select(e => e.Lanes.PatternText));
            Assert.Equal("Mirror", reopened.Entries[1].Lanes.Summary);

            // A card whose order no longer fits blocks the build with a clear message.
            pack.Entries[0].Lanes.PatternText = "21";
            Assert.False(pack.Entries[0].Lanes.IsValid);
        }
        finally { window.Close(); vm.Dispose(); }
    }
}
