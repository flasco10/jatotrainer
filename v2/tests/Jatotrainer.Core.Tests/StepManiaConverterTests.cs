using System.IO.Compression;
using System.Text;
using Jatotrainer.Core.Builders;
using Jatotrainer.Core.Osu;
using Jatotrainer.Core.StepMania;
using Jatotrainer.Core.Imaging;
using SkiaSharp;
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
        using var img = new SKBitmap(8, 8);
        img.Erase(new SKColor(50, 90, 200));
        ImageFiles.SavePng(img, Path.Combine(_sourceDir, "bg.png"));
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

    [Theory]
    [InlineData("0.72.3", "[{msd} MSD] {diff}")]
    [InlineData("0.73.0", "{diff} [{msd} MSD]")]
    [InlineData("0.75.0", "Level {msd} - {diff}")]
    public async Task MsdIsCalculatedAndWrittenIntoExportedDifficultyAndFilename(string version, string template)
    {
        var path = WriteSsc();
        var (entries, errors) = StepManiaConverter.Catalog(path, ConversionDirection.SmToOsu);
        Assert.Empty(errors);
        var model = StepManiaConverter.BuildSmToOsuModel(entries[0]);
        var expected = Jatotrainer.Core.Difficulty.MsdCalculator.FormatName(model.Version,
            Jatotrainer.Core.Difficulty.MsdCalculator.Calculate(model.Objects, version), template);
        var result = await StepManiaConverter.ConvertBatchAsync(new ConversionBatchRequest
        {
            Entries = entries, OutputDir = _outputDir, IncludeMsd = true,
            MsdVersion = version, MsdNameTemplate = template
        });
        Assert.Empty(result.Failures);
        using var zip = ZipFile.OpenRead(Assert.Single(result.OutputPaths));
        var osu = Assert.Single(zip.Entries, e => e.Name.EndsWith(".osu"));
        using var reader = new StreamReader(osu.Open());
        Assert.Contains("Version:" + expected, await reader.ReadToEndAsync());
        Assert.Contains(expected, osu.Name);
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

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ExternalBackground_RespectsChoice_AndPackagesMatchingEvent(bool include)
    {
        var shared = Path.Combine(_tempDir, "shared.png");
        File.Copy(Path.Combine(_sourceDir, "bg.png"), shared);
        var path = WriteSsc();
        File.WriteAllText(path, File.ReadAllText(path).Replace("#BACKGROUND:bg.png;", "#BACKGROUND:../shared.png;"));
        var items = StepManiaConverter.Catalog(path, ConversionDirection.SmToOsu).Items;
        var result = await StepManiaConverter.ConvertBatchAsync(new ConversionBatchRequest
        {
            Entries = items, OutputDir = _outputDir, IncludeExternalAssets = include
        });
        Assert.Empty(result.Failures);
        using var zip = ZipFile.OpenRead(Assert.Single(result.OutputPaths));
        Assert.Equal(include, zip.GetEntry("shared.png") is not null);
        using var reader = new StreamReader(Assert.Single(zip.Entries, e => e.Name.EndsWith(".osu")).Open());
        var text = await reader.ReadToEndAsync();
        Assert.Equal(include, text.Contains("0,0,\"shared.png\",0,0"));
        if (!include) Assert.NotEmpty(result.Warnings);
    }

    [Fact]
    public void MissingTaggedBackground_SearchesPackByFilename()
    {
        File.Copy(Path.Combine(_sourceDir, "bg.png"), Path.Combine(_tempDir, "shared.png"));
        var path = WriteSsc();
        File.WriteAllText(path, File.ReadAllText(path).Replace("#BACKGROUND:bg.png;", "#BACKGROUND:missing/shared.png;"));
        var entry = StepManiaConverter.Catalog(path, ConversionDirection.SmToOsu).Items[0];
        var model = StepManiaConverter.BuildSmToOsuModel(entry, includeExternalAssets: true);
        Assert.Equal(Path.Combine(_tempDir, "shared.png"), model.BackgroundPath);
    }

    [Fact]
    public void EmptyBackground_AutodetectsLocalImage()
    {
        var path = WriteSsc();
        File.WriteAllText(path, File.ReadAllText(path).Replace("#BACKGROUND:bg.png;", "#BACKGROUND:;"));
        var entry = StepManiaConverter.Catalog(path, ConversionDirection.SmToOsu).Items[0];
        Assert.Equal(Path.Combine(_sourceDir, "bg.png"), StepManiaConverter.BuildSmToOsuModel(entry).BackgroundPath);
    }

    [Fact]
    public void OutsidePackBackground_IsSkipped_AndOutsideAudioFails()
    {
        var outside = Path.Combine(Path.GetDirectoryName(_tempDir)!, $"outside-{Guid.NewGuid():N}.png");
        File.Copy(Path.Combine(_sourceDir, "bg.png"), outside);
        try
        {
            var path = WriteSsc();
            var text = File.ReadAllText(path).Replace("#BACKGROUND:bg.png;", $"#BACKGROUND:{outside};");
            File.WriteAllText(path, text);
            var entry = StepManiaConverter.Catalog(path, ConversionDirection.SmToOsu).Items[0];
            var model = StepManiaConverter.BuildSmToOsuModel(entry, includeExternalAssets: true);
            Assert.Null(model.BackgroundPath);
            Assert.NotEmpty(model.Warnings);
            File.WriteAllText(path, text.Replace("#MUSIC:music.wav;", $"#MUSIC:{outside};"));
            Assert.Throws<FileNotFoundException>(() => StepManiaConverter.BuildSmToOsuModel(entry, includeExternalAssets: true));
        }
        finally { File.Delete(outside); }
    }

    [Fact]
    public async Task CorruptBackground_DoesNotRejectChart()
    {
        var path = WriteSsc();
        File.WriteAllText(Path.Combine(_sourceDir, "bg.png"), "invalid image");
        var result = await StepManiaConverter.ConvertBatchAsync(new ConversionBatchRequest
        {
            Entries = StepManiaConverter.Catalog(path, ConversionDirection.SmToOsu).Items,
            OutputDir = _outputDir
        });
        Assert.Empty(result.Failures);
        Assert.Single(result.OutputPaths);
        Assert.Contains(result.Warnings, w => w.Contains("Background omitted"));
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
    public async Task PackArchiveReferencesEachSongsMediaAndCollectionUsesExactChartHashes()
    {
        var original = WriteSsc();
        var pack = Path.Combine(_tempDir, "Songs", "Practice Pack");
        var inputs = new List<ConversionCatalogEntry>();
        for (var i = 1; i <= 2; i++)
        {
            var song = Path.Combine(pack, $"Song {i}");
            Directory.CreateDirectory(song);
            var simfile = Path.Combine(song, "chart.ssc");
            File.WriteAllText(simfile, File.ReadAllText(original).Replace("空の涙", $"Song {i}").Replace("Sky Tears", $"Song {i}"));
            File.WriteAllText(Path.Combine(song, "music.wav"), $"Audio {i}");
            File.Copy(Path.Combine(_sourceDir, "bg.png"), Path.Combine(song, "bg.png"));
        }
        inputs.AddRange(StepManiaConverter.Catalog(pack, ConversionDirection.SmToOsu).Items);
        // A duplicate selection must not add a second copy of the same chart.
        inputs.Add(inputs[0]);
        var request = new ConversionBatchRequest { Entries = inputs, OutputDir = _outputDir };
        var first = await StepManiaConverter.ConvertBatchAsync(request);
        Assert.Empty(first.Failures);
        Assert.Equal(2, first.ConvertedCharts);
        var archive = Assert.Single(first.OutputPaths);
        Assert.Equal(archive, Assert.Single(first.NewPackages));
        var collection = Assert.Single(first.CollectionPaths);
        var expectedHashes = new List<string>();
        using (var zip = ZipFile.OpenRead(archive))
        {
            var charts = zip.Entries.Where(entry => entry.Name.EndsWith(".osu")).ToList();
            Assert.Equal(2, charts.Count);
            var backgrounds = new HashSet<string>();
            foreach (var chart in charts)
            {
                using var stream = chart.Open();
                using var bytes = new MemoryStream();
                stream.CopyTo(bytes);
                expectedHashes.Add(Convert.ToHexString(System.Security.Cryptography.MD5.HashData(bytes.ToArray())).ToLowerInvariant());
                var doc = OsuFile.ParseText(Encoding.UTF8.GetString(bytes.ToArray()));
                Assert.Equal("Practice Pack", OsuFile.GetKv(doc.GetSection("Metadata"), "Source"));
                var title = OsuFile.GetKv(doc.GetSection("Metadata"), "Title")!;
                var audioName = OsuFile.GetKv(doc.GetSection("General"), "AudioFilename")!;
                using var audio = new StreamReader(zip.GetEntry(audioName)!.Open());
                Assert.Equal($"Audio {title[^1]}", audio.ReadToEnd());
                var background = Assert.Single(doc.GetSection("Events"), line => line.StartsWith("0,0,")).Split('"')[1];
                Assert.NotNull(zip.GetEntry(background));
                backgrounds.Add(background);
            }
            Assert.Equal(2, backgrounds.Count);
        }

        using (var reader = new BinaryReader(File.OpenRead(collection)))
        {
            Assert.True(reader.ReadInt32() > 0);
            Assert.Equal(1, reader.ReadInt32());
            Assert.Equal(0x0b, reader.ReadByte());
            Assert.Contains("Practice Pack", reader.ReadString());
            Assert.Equal(2, reader.ReadInt32());
            var actualHashes = Enumerable.Range(0, 2).Select(_ =>
            {
                Assert.Equal(0x0b, reader.ReadByte());
                return reader.ReadString();
            }).ToArray();
            Assert.Equal(expectedHashes.OrderBy(h => h), actualHashes.OrderBy(h => h));
        }

        inputs.Reverse();
        var repeated = await StepManiaConverter.ConvertBatchAsync(request);
        Assert.Equal(archive, Assert.Single(repeated.OutputPaths));
        Assert.Equal(collection, Assert.Single(repeated.CollectionPaths));
        Assert.Empty(repeated.NewPackages);
        Assert.Single(Directory.GetFiles(_outputDir, "*.osz"));
        var changed = await StepManiaConverter.ConvertBatchAsync(new ConversionBatchRequest
        {
            Entries = inputs, OutputDir = _outputDir, Od = 9
        });
        Assert.NotEqual(archive, Assert.Single(changed.OutputPaths));
        Assert.NotEqual(collection, Assert.Single(changed.CollectionPaths));
        Assert.Equal(2, Directory.GetFiles(_outputDir, "*.osz").Length);

        var separateOutput = Directory.CreateDirectory(Path.Combine(_tempDir, "individual")).FullName;
        var separate = await StepManiaConverter.ConvertBatchAsync(new ConversionBatchRequest
        {
            Entries = inputs, OutputDir = separateOutput, SeparatePackSongs = true
        });
        Assert.Empty(separate.Failures);
        Assert.Empty(separate.CollectionPaths);
        Assert.Empty(Directory.GetFiles(separateOutput, "*.db"));
        Assert.Equal(2, separate.OutputPaths.Count);
        foreach (var path in separate.OutputPaths)
        {
            Assert.Contains("Song", Path.GetFileName(path));
            using var zip = ZipFile.OpenRead(path);
            Assert.Single(zip.Entries, entry => entry.Name.EndsWith(".osu"));
        }

        var unreadable = Path.Combine(_tempDir, "invalid.osz");
        File.WriteAllText(unreadable, "This file is not a ZIP.");
        var cache = Path.Combine(_tempDir, "imports");
        var (imported, errors) = OszImporter.Import([separate.OutputPaths[0], unreadable, separate.OutputPaths[1]], cache);
        Assert.Single(errors);
        Assert.Equal(2, imported.Count);
        Assert.All(imported, map =>
        {
            Assert.StartsWith(cache, map.Path);
            Assert.True(map.IsRecentImport);
            var entry = Assert.Single(StepManiaConverter.Catalog(map.Path, ConversionDirection.OsuToSm).Items);
            var model = StepManiaConverter.BuildOsuToSmModel(entry, strict: false, approximate: true);
            Assert.True(File.Exists(model.AudioPath));
        });
        Assert.Equal(imported.Select(map => map.Path),
            OszImporter.Import(separate.OutputPaths.Concat(separate.OutputPaths), cache).Maps.Select(map => map.Path));
    }

    [Fact]
    public void MiniHoldFilterKeepsHeadsAndRetainsHoldsAtThresholdInBothDirections()
    {
        var ssc = WriteSsc(chartNotes: "2000\n3000\n0020\n0000\n,\n0030\n0100\n0000\n0000");
        var sm = Assert.Single(StepManiaConverter.Catalog(ssc, ConversionDirection.SmToOsu).Items);
        var defaultSm = StepManiaConverter.BuildSmToOsuModel(sm);
        Assert.Equal((250, 0, 750), defaultSm.Objects[0]);
        Assert.Equal(750, StepManiaConverter.BuildSmToOsuModel(sm, minimumHoldMs: 500).Objects[0].EndMs);
        var cleanedSm = StepManiaConverter.BuildSmToOsuModel(sm, minimumHoldMs: 501);
        Assert.Equal((250, 0, (int?)null), cleanedSm.Objects[0]);
        Assert.NotNull(cleanedSm.Objects[1].EndMs);

        var osu = WriteSampleOsu(objects: "64,192,1000,128,0,1020:0:0:0:0:\n192,192,1500,128,0,2000:0:0:0:0:");
        var mania = Assert.Single(StepManiaConverter.Catalog(osu, ConversionDirection.OsuToSm).Items);
        var defaultOsu = StepManiaConverter.BuildOsuToSmModel(mania);
        Assert.Equal(2, SmNoteData.Parse(defaultOsu.Chart.NotesRaw, true).Events.Count(note => note.TailBeat is not null));
        var cleanedOsu = StepManiaConverter.BuildOsuToSmModel(mania, minimumHoldMs: 50);
        var (_, notes) = SmNoteData.Parse(cleanedOsu.Chart.NotesRaw, true);
        Assert.Null(Assert.Single(notes, n => n.Column == 0).TailBeat);
        Assert.NotNull(Assert.Single(notes, n => n.Column == 1).TailBeat);
    }

    [Fact]
    public async Task NormalizeBpmExportsOneRedLineWithoutMovingTapsOrHolds()
    {
        var source = WriteSsc(extraSongTags:
            "#BPMS:0=120,4=2400,6=12;\n#SCROLLS:0=1,2=0.5,4=2;\n#STOPS:3=0.2;\n#DELAYS:2=0.1;");
        var selection = StepManiaConverter.Catalog(source, ConversionDirection.SmToOsu).Items;

        async Task<OsuDocument> Export(bool normalize)
        {
            var result = await StepManiaConverter.ConvertBatchAsync(new ConversionBatchRequest
            {
                Entries = selection, OutputDir = _outputDir, NormalizeBpm = normalize
            });
            Assert.Empty(result.Failures);
            using var zip = ZipFile.OpenRead(Assert.Single(result.OutputPaths));
            using var chart = new StreamReader(Assert.Single(zip.Entries, entry => entry.Name.EndsWith(".osu")).Open());
            return OsuFile.ParseText(await chart.ReadToEndAsync());
        }

        var originalTiming = await Export(normalize: false);
        var flatTiming = await Export(normalize: true);
        var originalPoints = originalTiming.GetSection("TimingPoints");
        Assert.Contains(originalPoints, point => point.EndsWith(",0,0"));
        Assert.Contains(originalPoints, point => point.Contains(",25.000000000,"));
        Assert.Contains(originalPoints, point => point.Contains(",5000.000000000,"));
        Assert.Equal("250.000000,500.000000000,4,1,0,100,1,0",
            Assert.Single(flatTiming.GetSection("TimingPoints")));
        Assert.Equal(originalTiming.GetSection("HitObjects"), flatTiming.GetSection("HitObjects"));
        Assert.Equal(originalTiming.GetSection("General"), flatTiming.GetSection("General"));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task BatchAsksOnceBeforeExportAndAppliesAnswerOnlyToDetectedCharts(bool normalize)
    {
        var source = WriteSsc(extraSongTags: "#SUBTITLE:;", secondChartBlock: """
            #NOTEDATA:;
            #STEPSTYPE:dance-single;
            #DESCRIPTION:Compensated;
            #DIFFICULTY:Challenge;
            #METER:14;
            #BPMS:0=120,4=240;
            #SCROLLS:0=1,4=0.5;
            #NOTES:
            1000
            0100
            0010
            0001
            ,
            1000
            0100
            0010
            0001
            ;
            #NOTEDATA:;
            #STEPSTYPE:dance-single;
            #DESCRIPTION:Constant BPM;
            #DIFFICULTY:Easy;
            #METER:4;
            #BPMS:0=120;
            #SCROLLS:0=1,4=0.5;
            #NOTES:
            1000
            0100
            0010
            0001
            ,
            1000
            0100
            0010
            0001
            ;
            """);
        var selection = StepManiaConverter.Catalog(source, ConversionDirection.SmToOsu).Items;
        Assert.Equal(3, selection.Count);
        var original = selection.ToDictionary(entry => entry.Version, entry => StepManiaConverter.BuildSmToOsuModel(entry));
        var asked = new TaskCompletionSource<IReadOnlyList<ConversionCatalogEntry>>(TaskCreationOptions.RunContinuationsAsynchronously);
        var answer = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var conversion = StepManiaConverter.ConvertBatchAsync(new ConversionBatchRequest
        {
            Entries = selection, OutputDir = _outputDir
        }, confirmBpmNormalization: charts =>
        {
            asked.SetResult(charts);
            return answer.Task;
        });

        var detected = Assert.Single(await asked.Task.WaitAsync(TimeSpan.FromSeconds(5)));
        Assert.Equal(0, detected.ChartIndex);
        Assert.Empty(Directory.EnumerateFiles(_outputDir));
        Assert.False(conversion.IsCompleted);
        answer.SetResult(normalize);

        var result = await conversion;
        Assert.Empty(result.Failures);
        Assert.Equal(3, result.ConvertedCharts);
        using var zip = ZipFile.OpenRead(Assert.Single(result.OutputPaths));
        foreach (var entry in zip.Entries.Where(entry => entry.Name.EndsWith(".osu")))
        {
            using var reader = new StreamReader(entry.Open());
            var chart = OsuFile.ParseText(await reader.ReadToEndAsync());
            var version = OsuFile.GetKv(chart.GetSection("Metadata"), "Version");
            var model = original[version!];
            if (normalize && model.Entry.ChartIndex == detected.ChartIndex)
                Assert.Equal("250.000000,500.000000000,4,1,0,100,1,0", Assert.Single(chart.GetSection("TimingPoints")));
            else
                Assert.Equal(model.TimingLines, chart.GetSection("TimingPoints"));
        }

        var noPrompt = await StepManiaConverter.ConvertBatchAsync(new ConversionBatchRequest
        {
            Entries = selection.Where(entry => entry.ChartIndex != detected.ChartIndex).ToList(),
            OutputDir = _outputDir
        }, confirmBpmNormalization: _ => throw new InvalidOperationException("These charts do not need a prompt."));
        Assert.Empty(noPrompt.Failures);
        Assert.Equal(2, noPrompt.ConvertedCharts);
    }

    [Fact]
    public void NormalizeBpmSkipsSvLimitsAndSpeedRampApproximations()
    {
        var source = WriteSsc(extraSongTags: "#SCROLLS:0=1,2=50;\n#SPEEDS:0=1=0=0,2=2=1=0;");
        var chart = Assert.Single(StepManiaConverter.Catalog(source, ConversionDirection.SmToOsu).Items);
        Assert.Throws<ArgumentException>(() => StepManiaConverter.BuildSmToOsuModel(chart, approximate: false));
        var normalized = StepManiaConverter.BuildSmToOsuModel(chart, approximate: false, normalizeBpm: true);
        Assert.Single(normalized.TimingLines);
        Assert.Contains(normalized.Warnings, warning => warning.Contains("120 BPM with no SV"));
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
