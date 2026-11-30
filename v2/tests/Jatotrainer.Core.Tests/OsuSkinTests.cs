using Jatotrainer.Core.Preview;
using Xunit;

namespace Jatotrainer.Core.Tests;

public sealed class OsuSkinTests : IDisposable
{
    private readonly string _tempDir;

    public OsuSkinTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"jato-skin-tests-{Guid.NewGuid():N}");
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
    public void DiscoverSkins_AndReadActiveSkin_FindsSortedSkinsAndBuiltIns()
    {
        var skinsDir = Path.Combine(_tempDir, "Skins");
        Directory.CreateDirectory(Path.Combine(skinsDir, "ZetaSkin"));
        Directory.CreateDirectory(Path.Combine(skinsDir, "AlphaSkin"));

        var oldCfg = Path.Combine(_tempDir, "osu!.old.cfg");
        var newCfg = Path.Combine(_tempDir, "osu!.user.cfg");
        File.WriteAllText(oldCfg, "Skin = ZetaSkin\n");
        File.SetLastWriteTimeUtc(oldCfg, DateTime.UtcNow.AddDays(-1));
        File.WriteAllText(newCfg, "VolumeUniversal = 80\nSkin = AlphaSkin\n");
        File.SetLastWriteTimeUtc(newCfg, DateTime.UtcNow);

        var active = OsuSkinLoader.ReadActiveSkinName(_tempDir);
        Assert.Equal("AlphaSkin", active);

        var discovered = OsuSkinLoader.DiscoverSkins(_tempDir);
        Assert.Equal(4, discovered.Count);
        Assert.Equal("AlphaSkin", discovered[0].Name);
        Assert.Equal("ZetaSkin", discovered[1].Name);
        Assert.Equal(BuiltInSkinStyle.Bars, discovered[2].BuiltInStyle);
        Assert.Equal(BuiltInSkinStyle.Circles, discovered[3].BuiltInStyle);
    }

    [Fact]
    public void LoadManiaSkin_ParsesMatchingKeysSection_Prefers2x_ClampsAndBlocksTraversal()
    {
        var secretOutside = Path.Combine(_tempDir, "secret.png");
        File.WriteAllBytes(secretOutside, [1, 2, 3]);

        var skinDir = Path.Combine(_tempDir, "Skins", "Custom");
        var notesDir = Path.Combine(skinDir, "Notes");
        Directory.CreateDirectory(notesDir);

        File.WriteAllBytes(Path.Combine(notesDir, "col0.png"), [1]);
        File.WriteAllBytes(Path.Combine(notesDir, "col0@2x.png"), [1, 2]);
        File.WriteAllBytes(Path.Combine(skinDir, "mania-note2-0.png"), [1]);
        File.WriteAllBytes(Path.Combine(skinDir, "mania-note1.png"), [1]);
        File.WriteAllBytes(Path.Combine(skinDir, "mania-key1.png"), [1]);

        File.WriteAllText(Path.Combine(skinDir, "skin.ini"), """
            [General]
            Name: Custom

            [Mania]
            Keys: 7
            ColumnWidth: 50,50,50,50,50,50,50
            HitPosition: 350

            [Mania]
            Keys: 4
            ColumnWidth: 5, 42, 42, 240 // comment
            HitPosition: 999
            UpsideDown: 1
            KeysUnderNotes: 1
            WidthForNoteHeightScale: 48
            NoteBodyStyle: 2
            ColumnLineWidth: 0,0,0,0,0
            KeyFlipWhenUpsideDown: 0
            KeyFlipWhenUpsideDown1: 1
            NoteImage0: Notes/col0
            NoteImage3: ../secret.png
            """);

        var entry = new SkinEntry("Custom", skinDir, BuiltInSkinStyle.None);
        var cfg = OsuSkinLoader.LoadManiaSkin(entry, 4);

        Assert.Equal(BuiltInSkinStyle.None, cfg.BuiltInStyle);
        Assert.Equal(4, cfg.Keys);
        Assert.Equal(480.0, cfg.HitPosition, 3);
        Assert.True(cfg.UpsideDown);
        Assert.True(cfg.KeysUnderNotes);
        Assert.Equal(48.0, cfg.WidthForNoteHeightScale);
        Assert.Equal(NoteBodyStyle.CascadeBottom, cfg.NoteBodyStyle);
        Assert.Equal(0.0, cfg.ColumnLineWidth, 3);
        Assert.False(cfg.Columns[0].KeyFlipWhenUpsideDown);
        Assert.True(cfg.Columns[1].KeyFlipWhenUpsideDown);

        Assert.Equal(10.0, cfg.Columns[0].Width, 3);
        Assert.Equal(42.0, cfg.Columns[1].Width, 3);
        Assert.Equal(200.0, cfg.Columns[3].Width, 3);

        Assert.Equal(Path.Combine(notesDir, "col0@2x.png"), cfg.Columns[0].NoteImagePath);
        Assert.True(OsuSkinLoader.Is2xImage(cfg.Columns[0].NoteImagePath));
        Assert.Equal(Path.Combine(skinDir, "mania-note2-0.png"), cfg.Columns[1].NoteImagePath);
        Assert.False(OsuSkinLoader.Is2xImage(cfg.Columns[1].NoteImagePath));
        // Path traversal blocked -> falls back to mania-note1.png for outermost slot 3
        Assert.Equal(Path.Combine(skinDir, "mania-note1.png"), cfg.Columns[3].NoteImagePath);
        Assert.Equal(Path.Combine(skinDir, "mania-key1.png"), cfg.Columns[0].KeyImagePath);
    }

    [Fact]
    public void LoadManiaSkin_BuiltInCircles_PreservesStyleAndKeys()
    {
        var cfg = OsuSkinLoader.LoadManiaSkin(OsuSkinLoader.BuiltInCircles, 7);
        Assert.Equal(BuiltInSkinStyle.Circles, cfg.BuiltInStyle);
        Assert.Equal(7, cfg.Keys);
        Assert.Equal(7, cfg.Columns.Count);
        Assert.True(cfg.Columns.All(c => c.Width == 38));
    }

    [Fact]
    public void LoadManiaSkin_ParsesPerColumnNoteBodyStyle_PartFlips_AndMinimumColumnWidth()
    {
        var skinDir = Path.Combine(_tempDir, "Skins", "PerCol");
        Directory.CreateDirectory(skinDir);
        File.WriteAllBytes(Path.Combine(skinDir, "mania-note1.png"), [1]);

        File.WriteAllText(Path.Combine(skinDir, "skin.ini"), """
            [Mania]
            Keys: 4
            ColumnWidth: 65,55,70,60
            NoteBodyStyle: 1
            NoteBodyStyle0: 0
            NoteBodyStyle2: 2
            NoteFlipWhenUpsideDown: 1
            NoteFlipWhenUpsideDownT: 0
            NoteFlipWhenUpsideDown1: 0
            NoteFlipWhenUpsideDown1H: 1
            NoteFlipWhenUpsideDown0L: 0
            """);

        var cfg = OsuSkinLoader.LoadManiaSkin(new SkinEntry("PerCol", skinDir, BuiltInSkinStyle.None), 4);

        Assert.Equal(55.0, cfg.MinimumColumnWidth, 3);
        Assert.Equal(NoteBodyStyle.Stretch, cfg.Columns[0].NoteBodyStyle);
        Assert.Equal(NoteBodyStyle.CascadeTop, cfg.Columns[1].NoteBodyStyle);
        Assert.Equal(NoteBodyStyle.CascadeBottom, cfg.Columns[2].NoteBodyStyle);
        Assert.Equal(NoteBodyStyle.CascadeTop, cfg.Columns[3].NoteBodyStyle);

        Assert.True(cfg.Columns[0].NoteHeadFlipWhenUpsideDown);
        Assert.False(cfg.Columns[0].NoteBodyFlipWhenUpsideDown);
        Assert.False(cfg.Columns[0].NoteTailFlipWhenUpsideDown);

        Assert.False(cfg.Columns[1].NoteFlipWhenUpsideDown);
        Assert.True(cfg.Columns[1].NoteHeadFlipWhenUpsideDown);
        Assert.False(cfg.Columns[1].NoteBodyFlipWhenUpsideDown);
        Assert.False(cfg.Columns[1].NoteTailFlipWhenUpsideDown);
    }
}
