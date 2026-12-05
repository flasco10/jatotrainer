using Jatotrainer.Core.Osu;
using Jatotrainer.Core.Transform;
using Xunit;

namespace Jatotrainer.Core.Tests;

public sealed class MapMirrorTests
{
    private static int Col(string line, int keys) => MapMirror.Column(double.Parse(line.Split(',')[0]), keys);

    [Theory]
    [InlineData(4)]
    [InlineData(7)]
    [InlineData(10)]
    public void ColumnXRoundTripsAndMirrorFlipsEveryColumn(int keys)
    {
        for (var c = 0; c < keys; c++)
        {
            Assert.Equal(c, MapMirror.Column(MapMirror.ColumnX(c, keys), keys));
            var line = $"{MapMirror.ColumnX(c, keys)},192,1000,1,0,0:0:0:0:";
            Assert.Equal(keys - 1 - c, Col(MapMirror.MirrorObjects([line], keys)[0], keys));
        }
        Assert.Equal(new[] { 64, 192, 320, 448 }, Enumerable.Range(0, 4).Select(c => MapMirror.ColumnX(c, 4)));
    }

    [Fact]
    public void SectionMirrorsOnlyNotesStartingInsideAndKeepsTheRestOfTheLine()
    {
        string[] lines =
        [
            "64,192,500,1,0,0:0:0:0:",
            "64,192,1000,128,2,1400:0:0:0:0:",
            "64,192,2000,1,0,0:0:0:0:",
        ];
        var result = MapMirror.MirrorObjects(lines, 4, 1000, 1500);
        Assert.Equal(lines[0], result[0]);
        Assert.Equal("448,192,1000,128,2,1400:0:0:0:0:", result[1]);
        Assert.Equal(lines[2], result[2]);
    }

    [Fact]
    public void SeveralSectionsMirrorEachPartOnceAndNameThemInOrder()
    {
        string[] lines =
        [
            "64,192,60000,1,0,0:0:0:0:",  // in neither section
            "64,192,97000,1,0,0:0:0:0:",  // in both (overlap): moves once
            "64,192,150000,1,0,0:0:0:0:", // between the sections
            "64,192,200000,1,0,0:0:0:0:", // in the later section
        ];
        MirrorSection[] sections = [new(180_000, 210_000), new(90_000, 120_000), new(95_000, 100_000)];
        var result = MapMirror.MirrorObjects(lines, 4, sections);
        Assert.Equal(new[] { 0, 3, 0, 3 }, result.Select(l => Col(l, 4)));
        Assert.Equal("Mirror 1:30-2:00, 1:35-1:40, 3:00-3:30", new MirrorRange(sections).Tag);
        Assert.Throws<ArgumentException>(() => MapMirror.MirrorObjects(lines, 4, [new MirrorSection(2000, 1000)]));

        MirrorSection[] named = [new(180_000, 210_000, " Song B "), new(90_000, 120_000, "Song A"), new(95_000, 100_000, "  ")];
        Assert.Equal("Mirror Song A, 1:35-1:40, Song B", new MirrorRange(named).Tag);  // blank name falls back to times
        Assert.Equal("Song B (3:00-3:30)", named[0].ChipText);
    }

    [Fact]
    public void HoldRunningIntoAMirroredNoteIsShortenedOrTurnedIntoATap()
    {
        string[] lines =
        [
            "64,192,0,128,0,3000:0:0:0:0:",     // column 0, before the section, runs past 1000
            "448,192,1000,1,0,0:0:0:0:",        // column 3 -> mirrored into column 0
            "448,192,1980,128,0,2500:0:0:0:0:", // column 3, inside the section, mirrored into column 0
            "64,192,1990,1,0,0:0:0:0:",         // column 0, after the section: the mirrored hold above runs into it
        ];
        var result = MapMirror.MirrorObjects(lines, 4, 1000, 1985);
        Assert.Equal("64,192,0,128,0,970:0:0:0:0:", result[0]);
        Assert.Equal("64,192,1000,1,0,0:0:0:0:", result[1]);
        Assert.Equal("64,192,1980,1,0,0:0:0:0:", result[2]);  // 1990 - 30 leaves no room: becomes a tap
        Assert.Equal(lines[3], result[3]);
    }

    [Fact]
    public void BuildRateAddsMirrorTagAndAllowsOneX()
    {
        var doc = OsuFile.ParseText("""
            osu file format v14
            [General]
            Mode:3
            AudioFilename:a.mp3
            [Metadata]
            Version:Hard
            [Difficulty]
            CircleSize:4
            OverallDifficulty:8
            [TimingPoints]
            0,500,4,2,0,100,1,0
            [HitObjects]
            64,192,1000,1,0,0:0:0:0:
            """);
        var (text, ver, _, _) = RateBuilder.BuildRate(doc, 1.0, "{diff} ({rate}x)", false, mirror: new MirrorRange());
        Assert.Equal("Hard (1x) [Mirror]", ver);
        Assert.Contains("448,192,1000,1,0,0:0:0:0:", text);

        var (_, sectionVer, _, _) = RateBuilder.BuildRate(doc, 1.2, "{diff} {mirror} ({rate}x)", false, mirror: new MirrorRange(60_000, 90_000));
        Assert.Equal("Hard Mirror 1:00-1:30 (1.2x)", sectionVer);
        Assert.Throws<ArgumentException>(() => RateBuilder.BuildRate(doc, 1.0, "{diff}", false));
    }
}
