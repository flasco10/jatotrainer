using Jatotrainer.Core.Osu;
using Jatotrainer.Core.Transform;
using Xunit;

namespace Jatotrainer.Core.Tests;

public sealed class SectionCutterTests
{
    private static OsuDocument Map() => OsuFile.ParseText(string.Join("\n",
        "osu file format v14",
        "[General]", "AudioFilename: audio.mp3", "PreviewTime: 500", "Mode: 3",
        "[Editor]", "Bookmarks: 1000,30000,90000",
        "[Metadata]", "Title:Song", "Artist:Art", "Creator:Me", "Version:Hard", "Tags:fun", "BeatmapID:12345",
        "[Difficulty]", "CircleSize:4",
        "[Events]", "0,0,\"bg.jpg\",0,0", "2,20000,25000", "2,70000,75000",
        "[TimingPoints]", "0,500,4,1,0,100,1,0",
        "[HitObjects]",
        "64,192,1000,1,0,0:0:0:0:",
        "192,192,30000,128,0,31000:0:0:0:0:",   // LN starting inside the section
        "320,192,59999,1,0,0:0:0:0:",
        "448,192,61000,1,0,0:0:0:0:",
        "64,192,90000,1,0,0:0:0:0:"));

    [Fact]
    public void KeepsOnlyNotesStartingInsideTheSection()
    {
        var (text, version, count) = SectionCutter.BuildSection(Map(), 20000, 60000);
        var doc = OsuFile.ParseText(text);

        Assert.Equal(2, count);
        Assert.Equal(new[] { "192,192,30000,128,0,31000:0:0:0:0:", "320,192,59999,1,0,0:0:0:0:" }, doc.GetSection("HitObjects"));
        Assert.Equal("Hard (0:20-1:00)", version);
        Assert.Equal(version, OsuFile.GetKv(doc.GetSection("Metadata"), "Version"));
        Assert.Equal("0", OsuFile.GetKv(doc.GetSection("Metadata"), "BeatmapID"));
        Assert.Equal("fun jatotrainer-section", OsuFile.GetKv(doc.GetSection("Metadata"), "Tags"));
        Assert.Equal("20000", OsuFile.GetKv(doc.GetSection("General"), "PreviewTime"));
        Assert.Equal("30000", OsuFile.GetKv(doc.GetSection("Editor"), "Bookmarks"));
        // The background stays; only the break inside the section survives.
        Assert.Equal(new[] { "0,0,\"bg.jpg\",0,0", "2,20000,25000" }, doc.GetSection("Events"));
        Assert.Equal("audio.mp3", OsuFile.GetKv(doc.GetSection("General"), "AudioFilename"));
    }

    [Fact]
    public void RefusesAnEmptyOrBackwardsSection()
    {
        Assert.Throws<ArgumentException>(() => SectionCutter.BuildSection(Map(), 40000, 50000));
        Assert.Throws<ArgumentException>(() => SectionCutter.BuildSection(Map(), 60000, 20000));
    }

    [Theory]
    [InlineData("1:05", 65000)]
    [InlineData("1:05.25", 65250)]
    [InlineData("65.5", 65500)]
    [InlineData("0:07,5", 7500)]
    [InlineData("", null)]
    [InlineData("1:75", null)]
    [InlineData("-3", null)]
    [InlineData("abc", null)]
    public void ParsesTimes(string text, int? expected) => Assert.Equal(expected, SectionCutter.ParseTime(text));
}
