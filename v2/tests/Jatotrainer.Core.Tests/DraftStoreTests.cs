using Jatotrainer.Core.Config;
using Xunit;

namespace Jatotrainer.Core.Tests;

public sealed class DraftStoreTests : IDisposable
{
    private readonly string _tempDir;

    public DraftStoreTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"jato-draft-tests-{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempDir);
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_tempDir))
                Directory.Delete(_tempDir, true);
        }
        catch
        {
        }
    }

    [Fact]
    public void SaveLoadClear_RoundTripsAtomically_AndHandlesCorruptJson()
    {
        var cfgPath = Path.Combine(_tempDir, ".jatotrainer_v2.json");
        var packDraftPath = DraftStore.DraftPath(cfgPath, "pack");
        Assert.Equal(Path.Combine(_tempDir, ".jatotrainer_pack_draft.json"), packDraftPath);

        var draft = new PackDraft
        {
            Name = "Chordjack Pack",
            Creator = "Jato",
            Entries = [new PackDraftEntry { Path = "map1.osu", Rates = "1, 1.1" }]
        };

        DraftStore.SaveDraft(packDraftPath, draft);
        var loaded = DraftStore.LoadDraft<PackDraft>(packDraftPath);
        Assert.NotNull(loaded);
        Assert.Equal("Chordjack Pack", loaded!.Name);
        Assert.Single(loaded.Entries);
        Assert.Equal("1, 1.1", loaded.Entries[0].Rates);

        // Corrupt JSON falls back cleanly to null
        File.WriteAllText(packDraftPath, "{ broken json");
        Assert.Null(DraftStore.LoadDraft<PackDraft>(packDraftPath));

        DraftStore.ClearDraft(packDraftPath);
        Assert.False(File.Exists(packDraftPath));
    }

    [Fact]
    public void DraftSummary_FormatsPluralAndSingularCleanly()
    {
        Assert.Equal("My Pack (3 charts)", DraftStore.DraftSummary("My Pack", 3, "charts"));
        Assert.Equal("Untitled (1 song)", DraftStore.DraftSummary("  ", 1, "songs"));
    }

    [Fact]
    public void AppConfig_RoundTripsPreviewPreferences()
    {
        var cfgPath = Path.Combine(_tempDir, ".jatotrainer_v2.json");
        var cfg = new AppConfig
        {
            SongsDir = @"C:\osu!\Songs",
            HpOverrideEnabled = true,
            HpOverride = "6.5",
            PreviewNoteSpeed = 31,
            PreviewDimOpacity = 0.85,
            PreviewVolume = 0.45,
            PreviewSkinName = "boj!mania",
            WindowRect = [120, 80, 1500, 940],
            WindowMaximized = true
        };

        ConfigStore.Save(cfg, cfgPath);
        var loaded = ConfigStore.Load(cfgPath);

        Assert.True(loaded.HpOverrideEnabled);
        Assert.Equal("6.5", loaded.HpOverride);
        Assert.Equal(31, loaded.PreviewNoteSpeed);
        Assert.Equal(0.85, loaded.PreviewDimOpacity, 3);
        Assert.Equal(0.45, loaded.PreviewVolume, 3);
        Assert.Equal("boj!mania", loaded.PreviewSkinName);
        Assert.Equal(new[] { 120, 80, 1500, 940 }, loaded.WindowRect);
        Assert.True(loaded.WindowMaximized);
    }
}
