using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Jatotrainer.App.ViewModels;
using Jatotrainer.App.Views;
using Jatotrainer.Core.Models;
using Jatotrainer.Core.Transform;
using Xunit;

namespace Jatotrainer.App.Tests;

// Drafts follow the temp config path, so nothing here touches the real pack / marathon drafts. No builds are run.
public sealed class QueueEditingTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "jato-queue-" + Guid.NewGuid());

    public QueueEditingTests() => Directory.CreateDirectory(_folder);

    public void Dispose()
    {
        try { Directory.Delete(_folder, true); } catch (IOException) { }
    }

    private BeatmapInfo Chart(string title, int keys = 4)
    {
        var path = Path.Combine(_folder, $"{title}.osu");
        File.WriteAllText(path, $"""
            osu file format v14
            [General]
            Mode:3
            AudioFilename:missing.mp3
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
            64,192,2000,1,0,0:0:0:0:
            """);
        return new BeatmapInfo { Path = path, Title = title, Artist = "Test", Version = "Hard", Creator = "Mapper", Keys = keys, Bpm = 120, Od = "8" };
    }

    private (MainViewModel Vm, MainWindow Window) Open(AppTab tab)
    {
        var vm = new MainViewModel(Path.Combine(_folder, "settings.json"));
        var window = new MainWindow(vm) { Width = 1560, Height = 1000 };
        window.Show();
        vm.SelectTabCommand.Execute(tab);
        Dispatcher.UIThread.RunJobs();
        return (vm, window);
    }

    private static void Settle(Window window)
    {
        Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();
    }

    private static Point Centre(Visual v, Visual root)
        => v.TranslatePoint(new Point(v.Bounds.Width / 2, v.Bounds.Height / 2), root)!.Value;

    private static List<Border> Grips(ItemsControl list)
        => list.GetVisualDescendants().OfType<Border>().Where(b => b.Classes.Contains("draghandle")).ToList();

    [AvaloniaFact]
    public void PackBulkBarSetsEveryCardAndDragOrCtrlUpReorders()
    {
        var (vm, window) = Open(AppTab.Pack);
        try
        {
            var pack = vm.Pack;
            foreach (var t in new[] { "A", "B", "C" })
                pack.AddMap(Chart(t));
            Settle(window);

            pack.BulkRatesText = "1, 1.1, nope";
            pack.ApplyRatesToAllCommand.Execute(null);
            Assert.Contains("Invalid rate", pack.StatusText);
            Assert.All(pack.Entries, e => Assert.Equal("1", e.RatesText));

            pack.BulkRatesText = "1, 1.1, 1.2";
            pack.ApplyRatesToAllCommand.Execute(null);
            Assert.All(pack.Entries, e => Assert.Equal("1, 1.1, 1.2", e.RatesText));
            Assert.Equal(9, pack.TotalDifficulties);

            Assert.Equal("Pitch off for all", pack.PitchAllLabel);  // new cards default to pitch on
            pack.TogglePitchAllCommand.Execute(null);
            Assert.All(pack.Entries, e => Assert.False(e.Pitch));
            Assert.Equal("Pitch on for all", pack.PitchAllLabel);
            pack.SelectedBulkLane = "Mirror";
            pack.ApplyLanesToAllCommand.Execute(null);
            Assert.All(pack.Entries, e => Assert.True(e.Lanes.Order!.IsMirror));

            // Drag C's grip onto A: C goes first.
            var list = window.GetVisualDescendants().OfType<ItemsControl>().First(i => i.Name == "PackQueue");
            var grips = Grips(list);
            Assert.Equal(3, grips.Count);
            var from = Centre(grips[2], window);
            var to = Centre(grips[0], window);
            window.MouseDown(from, MouseButton.Left);
            window.MouseMove(new Point(from.X, (from.Y + to.Y) / 2));
            window.MouseMove(to);
            window.MouseUp(to, MouseButton.Left);
            Settle(window);
            Assert.Equal(new[] { "C", "A", "B" }, pack.Entries.Select(e => e.Info.Title));
            Assert.Equal(new[] { 1, 2, 3 }, pack.Entries.Select(e => e.Index));

            // Ctrl+Up from inside a card's field moves that card.
            var field = list.ContainerFromIndex(2)!.GetVisualDescendants().OfType<TextBox>().First();
            field.Focus();
            window.KeyPressQwerty(PhysicalKey.ArrowUp, RawInputModifiers.Control);
            Settle(window);
            Assert.Equal(new[] { "C", "B", "A" }, pack.Entries.Select(e => e.Info.Title));

            if (Environment.GetEnvironmentVariable("JATO_PACK_SCREENSHOT") is { Length: > 0 } shot)
            {
                using var frame = window.CaptureRenderedFrame();
                frame?.Save(shot);
            }
        }
        finally { window.Close(); vm.Dispose(); }
    }

    [AvaloniaFact]
    public void MarathonBulkBarMismatchFixesAndDrag()
    {
        var (vm, window) = Open(AppTab.Marathon);
        try
        {
            var m = vm.Marathon;
            m.AddMap(Chart("A"));
            m.AddMap(Chart("B"));
            m.AddMap(Chart("Seven", keys: 7));
            Settle(window);

            Assert.True(m.HasKeyMismatch);
            Assert.True(window.GetVisualDescendants().OfType<Border>().First(b => b.Name == "KeyMismatchBar").IsEffectivelyVisible);
            Assert.Equal("Remove 1 non-4K song", m.RemoveMismatchedLabel);
            Assert.Equal("Show only 4K in library", m.MatchKeysLabel);
            m.MatchQueueKeyCountCommand.Execute(null);
            Assert.Equal("4K", m.SelectedKeyFilter);
            m.RemoveMismatchedCommand.Execute(null);
            Assert.False(m.HasKeyMismatch);
            Assert.Equal(new[] { "A", "B" }, m.Entries.Select(e => e.Info.Title));
            m.AddMap(Chart("C"));

            m.BulkRateText = "9";
            m.ApplyToAllCommand.Execute(null);
            Assert.Contains("0.1 to 5", m.StatusText);
            m.BulkRateText = "1.2x";
            m.BreakAllText = "3";
            m.ApplyToAllCommand.Execute(null);
            Assert.All(m.Entries, e => Assert.Equal("1.2", e.RateText));
            Assert.All(m.Entries, e => Assert.Equal("3", e.BreakAfterText));
            m.BulkRateText = "";
            m.BreakAllText = "-1";
            m.ApplyToAllCommand.Execute(null);
            Assert.All(m.Entries, e => Assert.Equal("3", e.BreakAfterText));  // invalid break changes nothing
            m.SelectedBulkLane = "Mirror";
            m.ApplyLanesToAllCommand.Execute(null);
            Assert.All(m.Entries, e => Assert.True(e.Lanes.Order!.IsMirror));

            Settle(window);
            var list = window.GetVisualDescendants().OfType<ItemsControl>().First(i => i.Name == "MarathonQueue");
            var grips = Grips(list);
            var from = Centre(grips[0], window);
            var to = Centre(grips[2], window);
            window.MouseDown(from, MouseButton.Left);
            window.MouseMove(to);
            window.MouseUp(to, MouseButton.Left);
            Settle(window);
            Assert.Equal(new[] { "B", "C", "A" }, m.Entries.Select(e => e.Info.Title));

            if (Environment.GetEnvironmentVariable("JATO_MARATHON_SCREENSHOT") is { Length: > 0 } shot)
            {
                using var frame = window.CaptureRenderedFrame();
                frame?.Save(shot);
            }
        }
        finally { window.Close(); vm.Dispose(); }
    }

    [AvaloniaFact]
    public void MarathonShowsOverwriteBeforeBuildingWhenTheDifficultyExists()
    {
        var songs = Path.Combine(_folder, "Songs");
        var set = Path.Combine(songs, RateBuilder.SafeName("Various Artists - Test Mix"));
        Directory.CreateDirectory(set);
        File.WriteAllText(Path.Combine(set, "Various Artists - Test Mix (Me) [Marathon].osu"),
            "osu file format v14\n[Metadata]\nTags:jatotrainer marathon\n");

        var (vm, window) = Open(AppTab.Marathon);
        try
        {
            var m = vm.Marathon;
            m.UpdateContext(songs, null, Array.Empty<BeatmapInfo>(), null);
            m.AddMap(Chart("A"));
            m.AddMap(Chart("B"));
            m.MarathonName = "Test Mix";
            m.Creator = "Me";
            m.Version = "Marathon";
            Settle(window);

            Assert.True(m.CanOverwrite);
            Assert.False(m.CanBuildNew);
            Assert.Equal("Overwrite [Marathon]", m.OverwriteButtonLabel);
            Assert.True(m.OverwriteMarathonCommand.CanExecute(null));
            var buttons = window.GetVisualDescendants().OfType<Button>().ToList();
            Assert.True(buttons.First(b => b.Name == "OverwriteMarathonButton").IsEffectivelyVisible);
            Assert.False(buttons.First(b => b.Name == "BuildMarathonButton").IsEffectivelyVisible);

            m.Version = "Marathon 2";  // a new difficulty name adds to the set instead
            Assert.False(m.CanOverwrite);
            Assert.True(m.CanBuildNew);

            m.Version = "Marathon";
            m.Creator = "Someone else";  // different .osu name: no clash
            Assert.False(m.CanOverwrite);
        }
        finally { window.Close(); vm.Dispose(); }
    }
}
