using System.IO.Compression;
using System.Text;
using Jatotrainer.Core.Builders;
using Jatotrainer.Core.Osu;
using Jatotrainer.Core.StepMania;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.PixelFormats;
using Xunit;

namespace Jatotrainer.Core.Tests;

public sealed class StepManiaConverterTests : IDisposable
{
    private readonly string _tempDir;
    private readonly string _sourceDir;
    private readonly string _outputDir;

    public StepManiaConverterTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"jato-sm-tests-{Guid.NewGuid():N}");
        _sourceDir = Path.Combine(_tempDir, "source");
        _outputDir = Path.Combine(_tempDir, "output");
        Directory.CreateDirectory(_sourceDir);
        Directory.CreateDirectory(_outputDir);

        File.WriteAllBytes(Path.Combine(_sourceDir, "music.wav"), [0x52, 0x49, 0x46, 0x46]);
        using var img = new Image<Rgba32>(8, 8, new Rgba32(50, 90, 200, 255));
        img.SaveAsPng(Path.Combine(_sourceDir, "bg.png"));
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

    private string WriteSsc(
        string? extraSongTags = null,
        string? chartNotes = null,
        string? extraChartTags = null,
        string? secondChartBlock = null)
    {
        var notes = chartNotes ?? """
            1000
            0200
            0000
            0000
            ,
            0300
            0000
            0000
            0010
            """;

        var sb = new StringBuilder();
        sb.Append("""
            #VERSION:0.83;
            #TITLE:空の涙;
            #TITLETRANSLIT:Sky Tears;
            #ARTIST:Artist;
            #SUBTITLE:Practice;
            #CREDIT:Mapper;
            #MUSIC:music.wav;
            #BACKGROUND:bg.png;
            #BPMS:0=120,4=240;
            #OFFSET:-0.25;
            #SAMPLESTART:1.5;
            #SAMPLELENGTH:12;
            """);
        if (!string.IsNullOrEmpty(extraSongTags))
            sb.Append('\n').Append(extraSongTags);

        sb.Append("\n#NOTEDATA:;\n#STEPSTYPE:dance-single;\n#DIFFICULTY:Hard;\n#METER:12;\n#CREDIT:Mapper;\n");
        if (!string.IsNullOrEmpty(extraChartTags))
            sb.Append(extraChartTags).Append('\n');
        sb.Append("#NOTES:\n").Append(notes).Append("\n;\n");

        if (!string.IsNullOrEmpty(secondChartBlock))
            sb.Append(secondChartBlock);

        var path = Path.Combine(_sourceDir, "chart.ssc");
        File.WriteAllText(path, sb.ToString());
        return path;
    }

    private string WriteSampleOsu(
        string filename = "chart.osu",
        string objects = "64,192,1000,1,0,0:0:0:0:\n192,192,2000,128,0,3000:0:0:0:0:\n",
        string timing = "0,500,4,2,0,100,1,0\n2000,250,3,2,0,100,1,0\n",
        string? sourceTag = null,
        string version = "Hard",
        int keys = 4)
    {
        var path = Path.Combine(_sourceDir, filename);
        var srcLine = sourceTag is not null ? $"Source:{sourceTag}\r\n" : "";
        var text = $"""
            osu file format v14

            [General]
            AudioFilename: music.wav
            PreviewTime: 2000
            Mode: 3

            [Metadata]
            Title:Sky Tears
            TitleUnicode:空の涙
            Artist:Artist
            ArtistUnicode:Artist
            Creator:Mapper
            Version:{version}
            {srcLine}
            [Difficulty]
            HPDrainRate:5
            CircleSize:{keys}
            OverallDifficulty:8

            [Events]
            0,0,"bg.png",0,0

            [TimingPoints]
            {timing}
            [HitObjects]
            {objects}
            """;
        File.WriteAllText(path, text.Replace("\r\n", "\n").Replace("\n", "\r\n"));
        return path;
    }

    [Fact]
    public async Task SmToOsu_ConvertsBpmHoldsUnicode_AndExportsFlatOsz()
    {
        var path = WriteSsc(extraChartTags: "#STEPARTIST:Step Artist;");
        var (items, errors) = StepManiaConverter.Catalog(path, ConversionDirection.SmToOsu);
        Assert.Empty(errors);
        Assert.Single(items);

        var model = StepManiaConverter.BuildSmToOsuModel(items[0], rate: 1.0);
        Assert.Equal(3, model.Objects.Count);
        Assert.Equal((250, 0, (int?)null), model.Objects[0]);
        Assert.Equal((750, 1, 2250), model.Objects[1]);
        Assert.Equal((3000, 2, (int?)null), model.Objects[2]);
        Assert.Equal(1500, model.PreviewTimeMs);

        var res = await StepManiaConverter.ConvertBatchAsync(new ConversionBatchRequest
        {
            Entries = [items[0]],
            OutputDir = _outputDir,
            Direction = ConversionDirection.SmToOsu,
            Rate = 1.0
        });
        Assert.Empty(res.Failures);
        Assert.Single(res.OutputPaths);

        var osz = res.OutputPaths[0];
        Assert.Equal(".osz", Path.GetExtension(osz));
        using var zip = ZipFile.OpenRead(osz);
        Assert.All(zip.Entries, e => Assert.DoesNotContain("/", e.FullName));
        var osuEntry = Assert.Single(zip.Entries, e => e.Name.EndsWith(".osu", StringComparison.OrdinalIgnoreCase));
        using var reader = new StreamReader(osuEntry.Open(), Encoding.UTF8);
        var doc = OsuFile.ParseText(await reader.ReadToEndAsync());
        Assert.Equal("空の涙", OsuFile.GetKv(doc.GetSection("Metadata"), "TitleUnicode"));
        Assert.Equal("Sky Tears", OsuFile.GetKv(doc.GetSection("Metadata"), "Title"));
        Assert.Equal("Step Artist", OsuFile.GetKv(doc.GetSection("Metadata"), "Creator"));
        Assert.Equal("Practice", OsuFile.GetKv(doc.GetSection("Metadata"), "Version"));
    }

    [Fact]
    public void TimingEngine_StopsDelaysWarpsAndFakes_MatchNativeEngine()
    {
        var notes = """
            1000
            0100
            0010
            0001
            ,
            1000
            0100
            0010
            0001
            """;
        var path = WriteSsc(
            extraSongTags: "#STOPS:2=1;\n#DELAYS:3=0.5;\n#WARPS:5=1;\n#FAKES:7=1;",
            chartNotes: notes);

        var (items, _) = StepManiaConverter.Catalog(path, ConversionDirection.SmToOsu);
        var model = StepManiaConverter.BuildSmToOsuModel(items[0]);

        Assert.Equal([250, 750, 1250, 3250, 3750, 4000], model.Objects.Select(o => o.StartMs).ToArray());
        Assert.Contains(model.Warnings, w => w.Contains("pause/warp", StringComparison.Ordinal));
        Assert.Contains(model.Warnings, w => w.Contains("omitted", StringComparison.Ordinal));
    }

    [Fact]
    public void SscSplitTiming_InheritsOffsetOnlyWhenChartHasTimingSegments()
    {
        var second = """
            #NOTEDATA:;
            #STEPSTYPE:dance-single;
            #BPMS:0=60;
            #OFFSET:-1;
            #NOTES:
            1000
            0200
            0000
            0000
            ,
            0300
            0000
            0000
            0000
            ;
            """;
        var path = WriteSsc(extraSongTags: "#STOPS:2=5;", secondChartBlock: second);
        var (items, _) = StepManiaConverter.Catalog(path, ConversionDirection.SmToOsu);
        Assert.Equal(2, items.Count);

        var m2 = StepManiaConverter.BuildSmToOsuModel(items[1]);
        Assert.Equal(1000, m2.Objects[0].StartMs);
        Assert.Equal((2000, 1, 5000), m2.Objects[1]);

        // Chart with STOPS (no BPMS) inherits song OFFSET (-0.25) and warns about 60 BPM default
        var stopOnly = WriteSsc(extraChartTags: "#STOPS:2=1;");
        var mStop = StepManiaConverter.BuildSmToOsuModel(StepManiaConverter.Catalog(stopOnly, ConversionDirection.SmToOsu).Items[0]);
        Assert.Equal(250, mStop.Objects[0].StartMs);
        Assert.Equal((1250, 1, 5250), mStop.Objects[1]);
        Assert.Contains(mStop.Warnings, w => w.Contains("60 BPM", StringComparison.Ordinal));
    }

    [Fact]
    public void LegacySmAndSscPrecedence_AreRespected()
    {
        var smPath = Path.Combine(_sourceDir, "chart.sm");
        File.WriteAllText(smPath, """
            #TITLE:Legacy;
            #ARTIST:Artist;
            #MUSIC:music.wav;
            #BPMS:0=120;
            #OFFSET:0;
            #NOTES:
                 dance-single:
                 Mapper:
                 Hard:
                 10:
                 0,0,0,0,0:
            1000
            0100
            0010
            0001
            ;
            """);

        var (smItems, errors) = StepManiaConverter.Catalog(smPath, ConversionDirection.SmToOsu);
        Assert.Empty(errors);
        Assert.Equal(4, smItems[0].Keys);
        Assert.Equal(4, StepManiaConverter.BuildSmToOsuModel(smItems[0]).Objects.Count);

        WriteSsc(); // Creates chart.ssc alongside chart.sm
        var (merged, _) = StepManiaConverter.Catalog(_sourceDir, ConversionDirection.SmToOsu);
        Assert.Single(merged);
        Assert.Equal("SSC", merged[0].Format);
    }

    [Fact]
    public async Task OsuToSm_AndRoundTrip_PreserveTimestampsAndLanes()
    {
        var osuPath = WriteSampleOsu(sourceTag: "My Pack");
        var (items, _) = StepManiaConverter.Catalog(osuPath, ConversionDirection.OsuToSm);
        var model = StepManiaConverter.BuildOsuToSmModel(items[0], rate: 1.25);

        Assert.Equal("8", model.Chart.GetTag("JATOTRAINEROD"));
        Assert.Contains("150", model.Song.GetTag("BPMS"));
        Assert.Contains("300", model.Song.GetTag("BPMS"));
        Assert.True(model.SyncErrorMs < 0.01);

        var exported = await StepManiaConverter.ConvertBatchAsync(new ConversionBatchRequest
        {
            Entries = [items[0]],
            OutputDir = _outputDir,
            Direction = ConversionDirection.OsuToSm
        });
        Assert.Empty(exported.Failures);
        var destFolder = exported.OutputPaths[0];
        Assert.Equal(Path.Combine(_outputDir, "My Pack"), Path.GetDirectoryName(destFolder));

        var sscItems = StepManiaConverter.Catalog(Path.Combine(destFolder, "charts.ssc"), ConversionDirection.SmToOsu).Items;
        var backDir = Path.Combine(_tempDir, "back");
        Directory.CreateDirectory(backDir);
        var back = await StepManiaConverter.ConvertBatchAsync(new ConversionBatchRequest
        {
            Entries = sscItems,
            OutputDir = backDir,
            Direction = ConversionDirection.SmToOsu
        });

        using var zip = ZipFile.OpenRead(back.OutputPaths[0]);
        using var sr = new StreamReader(zip.Entries.Single(e => e.Name.EndsWith(".osu")).Open(), Encoding.UTF8);
        var roundDoc = OsuFile.ParseText(await sr.ReadToEndAsync());
        var objs = roundDoc.GetSection("HitObjects");
        Assert.Contains(",1000,1,", objs[0]);
        Assert.Contains(",2000,128,0,3000:", objs[1]);
        Assert.Equal("2000", OsuFile.GetKv(roundDoc.GetSection("General"), "PreviewTime"));
    }

    [Fact]
    public void SpecialNotesStrictSyncKeysoundsOrphans_AndCollisions_AreEnforced()
    {
        var minesNotes = "M000\n4000\n3000\nL000";
        var minePath = WriteSsc(chartNotes: minesNotes);
        var mineItem = StepManiaConverter.Catalog(minePath, ConversionDirection.SmToOsu).Items[0];
        Assert.Throws<ArgumentException>(() => StepManiaConverter.BuildSmToOsuModel(mineItem));
        var approx = StepManiaConverter.BuildSmToOsuModel(mineItem, approximate: true);
        Assert.Equal(2, approx.Objects.Count);
        Assert.NotNull(approx.Objects[0].EndMs);

        var ksPath = WriteSsc(chartNotes: "2[0]000\n0000\n0000\n3000");
        Assert.Throws<ArgumentException>(() =>
            StepManiaConverter.BuildSmToOsuModel(StepManiaConverter.Catalog(ksPath, ConversionDirection.SmToOsu).Items[0]));

        var orphanPath = WriteSsc(chartNotes: "2000\n0000\n0000\n0000");
        Assert.Throws<InvalidOperationException>(() =>
            StepManiaConverter.BuildSmToOsuModel(StepManiaConverter.Catalog(orphanPath, ConversionDirection.SmToOsu).Items[0]));

        var offGridOsu = WriteSampleOsu("offgrid.osu", objects: "64,192,1007,1,0,0:0:0:0:\n");
        var offItem = StepManiaConverter.Catalog(offGridOsu, ConversionDirection.OsuToSm).Items[0];
        Assert.Throws<ArgumentException>(() => StepManiaConverter.BuildOsuToSmModel(offItem, strict: true));
        var nonStrict = StepManiaConverter.BuildOsuToSmModel(offItem, strict: false);
        Assert.True(nonStrict.SyncErrorMs > 2.0);
    }
}
