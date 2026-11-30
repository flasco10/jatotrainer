using Jatotrainer.Core.Models;
using Jatotrainer.Core.Osu;
using Jatotrainer.Core.Transform;
using Xunit;

namespace Jatotrainer.Core.Tests;

public sealed class RateBuilderTests
{
    public const string SampleMap = """
        osu file format v14

        [General]
        AudioFilename: audio.wav
        Mode: 3
        PreviewTime: 2000
        AudioLeadIn: 1000

        [Metadata]
        Artist:A
        Title:T
        Creator:C
        Version:Hard
        BeatmapID:42
        Tags:test

        [Difficulty]
        CircleSize:4
        OverallDifficulty:8

        [Editor]
        Bookmarks:1000,2000

        [Events]
        2,1000,2000
        Sprite,Foreground,Centre,"image,1.png",320,240
         F,0,1000,2000,0,1

        [TimingPoints]
        1000,500,4,2,0,100,1,0
        2000,-50,4,2,0,100,0,0

        [HitObjects]
        64,192,1000,1,0,0:0:0:0:
        192,192,2000,128,0,3000:0:0:0:0:
        """;

    [Fact]
    public void BuildRateScalesTimestampsAndAppliesOverrides()
    {
        var doc = OsuFile.ParseText(SampleMap);
        var (text, ver, _, _) = RateBuilder.BuildRate(
            doc, 2.0, "{diff} OD{od}", scaleOdFlag: true, odOverride: 7.5, hpOverride: 6.5);

        Assert.Equal("Hard OD7.5", ver);
        Assert.Contains("OverallDifficulty:7.5", text);
        Assert.Contains("HPDrainRate:6.5", text);
        Assert.Contains("PreviewTime: 1000", text);
        Assert.Contains("AudioLeadIn:500", text);
        Assert.Contains("Bookmarks:500,1000", text);
        Assert.Contains("500,250,4", text);
        Assert.Contains("64,192,500,1", text);
        Assert.Contains("192,192,1000,128,0,1500:", text);
    }

    [Fact]
    public void FormatVersionSupportsLnPlaceholderAndAutoTag()
    {
        Assert.Equal("Hard (1x) [NoLN 1/4]", RateBuilder.FormatVersion("{diff} ({rate}x)", "Hard", 1.0, 120, "8", "NoLN 1/4"));
        Assert.Equal("Hard NoLN 1/4 (1x)", RateBuilder.FormatVersion("{diff} {ln} ({rate}x)", "Hard", 1.0, 120, "8", "NoLN 1/4"));
    }

    [Fact]
    public void FitStemKeepsShortNamesBalancesBracketsAndHashesDeepFolders()
    {
        var shortFolder = Path.Combine(Path.GetTempPath(), "set");
        Assert.Equal("Artist - Title (C) [Hard]",
            RateBuilder.FitStem(shortFolder, "Artist - Title (C) [Hard]", " [mmr-x1.25].osu"));

        var truncated = RateBuilder.FitStem(shortFolder, $"Artist - Title (C) [{new string('D', 180)}]", " [mmr-x1.25].osu", maxStem: 80);
        Assert.True(truncated.Length <= 80);
        Assert.EndsWith("]", truncated);
        Assert.False(truncated.EndsWith(" ]"));

        var deep = Path.Combine(Path.GetTempPath(), new string('a', 95), new string('b', 95));
        var hashed = RateBuilder.FitStem(deep, "Artist - Title (C) [Diff]", " [mmr-x1.25].osu", fallbackPrefix: "chart");
        Assert.True(Path.Combine(deep, hashed + " [mmr-x1.25].osu").Length <= 255);
    }
}
