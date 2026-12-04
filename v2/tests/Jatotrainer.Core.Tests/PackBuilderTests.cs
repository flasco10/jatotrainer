using Jatotrainer.Core.Builders;
using Jatotrainer.Core.Models;
using Jatotrainer.Core.Osu;
using Jatotrainer.Core.Imaging;
using SkiaSharp;
using Xunit;

namespace Jatotrainer.Core.Tests;

public sealed class PackBuilderTests : IDisposable
{
    private readonly string _tempDir;
    private readonly string _songsDir;

    public PackBuilderTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"jato-pack-tests-{Guid.NewGuid():N}");
        _songsDir = Path.Combine(_tempDir, "Songs");
        Directory.CreateDirectory(_songsDir);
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

    private (string MapPath, string Folder) CreateSampleMap(
        string folderName,
        string title,
        string artist,
        string hitSampleSuffix = "0:0:0:0:",
        string extraEventLine = "")
    {
        var dir = Path.Combine(_tempDir, "SrcMaps", folderName);
        Directory.CreateDirectory(dir);
        File.WriteAllBytes(Path.Combine(dir, "audio.mp3"), [0x49, 0x44, 0x33, 1, 2, 3]);

        using (var img = new SKBitmap(16, 16))
        {
            img.Erase(new SKColor(120, 180, 240));
            ImageFiles.SavePng(img, Path.Combine(dir, "bg.png"));
        }

        var osuPath = Path.Combine(dir, $"{folderName}.osu");
        var evExtra = string.IsNullOrEmpty(extraEventLine) ? "" : extraEventLine + "\n";
        File.WriteAllText(osuPath, $"""
            osu file format v14

            [General]
            AudioFilename: audio.mp3
            Mode: 3

            [Metadata]
            Title:{title}
            Artist:{artist}
            Creator:Mapper
            Version:Hard

            [Difficulty]
            CircleSize:4
            OverallDifficulty:7
            HPDrainRate:6

            [Events]
            0,0,"bg.png",0,0
            {evExtra}[TimingPoints]
            0,500,4,1,0,100,1,0

            [HitObjects]
            64,192,1000,1,0,{hitSampleSuffix}
            """);

        return (osuPath, dir);
    }

    [Fact]
    public void Helpers_ValidateRatesSettingsAndTargetBitrate()
    {
        var rates = PackBuilder.ParsePackRates("1, 1.15x; 1.15 1.3");
        Assert.Equal([1.0, 1.15, 1.3], rates);
        Assert.Throws<ArgumentException>(() => PackBuilder.ParsePackRates("0.05"));

        var (name, creator, od, hp, folder) = PackBuilder.ValidateSettings("Dan Pack", "Jato", "8.5", "5");
        Assert.Equal("Dan Pack", name);
        Assert.Equal("Jato", creator);
        Assert.Equal(8.5, od);
        Assert.Equal(5.0, hp);
        Assert.Equal("Various Artists - Dan Pack", folder);
        Assert.Throws<ArgumentException>(() => PackBuilder.ValidateSettings("Dan Pack", "Jato", "11", "5"));

        Assert.Equal(192, PackBuilder.TargetBitrate("192 kbps", 320));
        Assert.Equal(160, PackBuilder.TargetBitrate("Original", 170));
        Assert.Throws<ArgumentException>(() => PackBuilder.TargetBitrate("96 kbps", 320));
    }

    [Fact]
    public async Task BuildPackAsync_CreatesPack_DeduplicatesCompressedBackgrounds_AndFormatsMetadata()
    {
        var (map1, _) = CreateSampleMap("map1", "Alpha", "Composer A");
        var (map2, _) = CreateSampleMap("map2", "Beta", "Composer B");

        var result = await PackBuilder.BuildPackAsync(new PackBuildRequest
        {
            SongsDir = _songsDir,
            PackName = "Test Pack",
            Creator = "Organizer",
            OdText = "8.5",
            HpText = "6",
            VariousArtists = true,
            IncludeArtistInDiffname = true,
            Backgrounds8Bit = true,
            AudioQuality = "Original",
            Charts =
            [
                new PackChartEntry { OsuPath = map1, Title = "Alpha", Artist = "Composer A", Creator = "Mapper", Rates = [1.0] },
                new PackChartEntry { OsuPath = map2, Title = "Beta", Artist = "Composer B", Creator = "Mapper", Rates = [1.0] }
            ]
        });

        Assert.Equal(2, result.ChartsCreated);
        Assert.True(Directory.Exists(result.DestinationFolder));

        Assert.Empty(Directory.GetFiles(result.DestinationFolder, "*.png"));
        var jpgs = Directory.GetFiles(result.DestinationFolder, "*.jpg");
        Assert.Single(jpgs); // Identical images deduplicated by SHA-256, compressed to JPEG

        using (var codec = SKCodec.Create(jpgs[0]))
        {
            Assert.Equal(SKEncodedImageFormat.Jpeg, codec.EncodedFormat);
            Assert.Equal(16, codec.Info.Width);
        }

        var osuFiles = Directory.GetFiles(result.DestinationFolder, "*.osu").OrderBy(f => f).ToList();
        Assert.Equal(2, osuFiles.Count);

        var parsed = OsuFile.Parse(osuFiles[0]);
        Assert.Equal("Various Artists", OsuFile.GetKv(parsed.GetSection("Metadata"), "Artist"));
        Assert.Equal("Organizer", OsuFile.GetKv(parsed.GetSection("Metadata"), "Creator"));
        Assert.Equal("8.5", OsuFile.GetKv(parsed.GetSection("Difficulty"), "OverallDifficulty"));
        Assert.Contains($"0,0,\"{Path.GetFileName(jpgs[0])}\",0,0", parsed.GetSection("Events"));

        // Destination already exists -> refuses to overwrite
        await Assert.ThrowsAsync<ArgumentException>(() => PackBuilder.BuildPackAsync(new PackBuildRequest
        {
            SongsDir = _songsDir,
            PackName = "Test Pack",
            Creator = "Organizer",
            Charts = [new PackChartEntry { OsuPath = map1, Rates = [1.0] }]
        }));
    }

    [Fact]
    public async Task BuildPackAsync_MirrorFlipsColumnsAndTagsTheDiffname()
    {
        var (map, _) = CreateSampleMap("mirror", "Gamma", "Composer C");
        var result = await PackBuilder.BuildPackAsync(new PackBuildRequest
        {
            SongsDir = _songsDir,
            PackName = "Mirror Pack",
            Creator = "Organizer",
            AudioQuality = "Original",
            Charts = [new PackChartEntry { OsuPath = map, Rates = [1.0], Diffname = "Gamma", Mirror = true }]
        });

        var parsed = OsuFile.Parse(Directory.GetFiles(result.DestinationFolder, "*.osu").Single());
        Assert.Equal("Gamma [Mirror]", OsuFile.GetKv(parsed.GetSection("Metadata"), "Version"));
        Assert.StartsWith("448,192,1000,", parsed.GetSection("HitObjects").Single());
        Assert.StartsWith("64,192,1000,", OsuFile.Parse(map).GetSection("HitObjects").Single());  // source untouched
    }

    [Fact]
    public async Task BuildPackAsync_RejectsOsbVideoAndCustomHitsounds()
    {
        var (mapOsb, dirOsb) = CreateSampleMap("osbmap", "OsbSong", "Art");
        File.WriteAllText(Path.Combine(dirOsb, "story.osb"), "[Events]");
        await Assert.ThrowsAsync<ArgumentException>(() => PackBuilder.BuildPackAsync(new PackBuildRequest
        {
            SongsDir = _songsDir,
            PackName = "Fail1",
            Creator = "Org",
            Charts = [new PackChartEntry { OsuPath = mapOsb, Rates = [1.0] }]
        }));

        var (mapVid, _) = CreateSampleMap("vidmap", "VidSong", "Art", extraEventLine: "Video,0,\"vid.avi\"");
        await Assert.ThrowsAsync<ArgumentException>(() => PackBuilder.BuildPackAsync(new PackBuildRequest
        {
            SongsDir = _songsDir,
            PackName = "Fail2",
            Creator = "Org",
            Charts = [new PackChartEntry { OsuPath = mapVid, Rates = [1.0] }]
        }));

        var (mapHs, _) = CreateSampleMap("hsmap", "HsSong", "Art", hitSampleSuffix: "0:0:0:0:custom.wav");
        await Assert.ThrowsAsync<ArgumentException>(() => PackBuilder.BuildPackAsync(new PackBuildRequest
        {
            SongsDir = _songsDir,
            PackName = "Fail3",
            Creator = "Org",
            Charts = [new PackChartEntry { OsuPath = mapHs, Rates = [1.0] }]
        }));
    }

    [Fact]
    public void ChartLibrarySorter_SortsByMapperBpmKeysAndTitle()
    {
        var items = new[]
        {
            new BeatmapInfo { Artist = "Zebra", Title = "Alpha", Creator = "Charlie", Version = "Hard", Keys = 7, Bpm = 140 },
            new BeatmapInfo { Artist = "Alpha", Title = "Beta", Creator = "Alice", Version = "Insane", Keys = 4, Bpm = 200 },
            new BeatmapInfo { Artist = "Beta", Title = "Gamma", Creator = "Bob", Version = "Normal", Keys = 5, Bpm = 175 }
        };

        var byMapper = ChartLibrarySorter.Apply(items, "Sort: Mapper").Select(m => m.Creator).ToArray();
        Assert.Equal(["Alice", "Bob", "Charlie"], byMapper);

        var byBpmAsc = ChartLibrarySorter.Apply(items, "Sort: BPM ↑").Select(m => m.Bpm).ToArray();
        Assert.Equal([140, 175, 200], byBpmAsc);

        var byBpmDesc = ChartLibrarySorter.Apply(items, "Sort: BPM ↓").Select(m => m.Bpm).ToArray();
        Assert.Equal([200, 175, 140], byBpmDesc);

        var byKeys = ChartLibrarySorter.Apply(items, "Sort: Keys").Select(m => m.Keys).ToArray();
        Assert.Equal([4, 5, 7], byKeys);

        var byTitle = ChartLibrarySorter.Apply(items, "Sort: Title").Select(m => m.Artist).ToArray();
        Assert.Equal(["Alpha", "Beta", "Zebra"], byTitle);

        var byTitleDesc = ChartLibrarySorter.Apply(items, "Sort: Title ↓").Select(m => m.Artist).ToArray();
        Assert.Equal(["Zebra", "Beta", "Alpha"], byTitleDesc);
        var byKeysDesc = ChartLibrarySorter.Apply(items, "Sort: Keys ↓").Select(m => m.Keys).ToArray();
        Assert.Equal([7, 5, 4], byKeysDesc);
    }

    [Fact]
    public void DetailLineSkipsUnknownParts()
    {
        Assert.Equal("Hard · Alice", new BeatmapInfo { Version = "Hard", Creator = "Alice" }.DetailLine);
        Assert.Equal("Hard", new BeatmapInfo { Version = "Hard", Creator = "?" }.DetailLine);
        Assert.Equal("", new BeatmapInfo { Version = "?", Creator = " " }.DetailLine);
    }

    [Fact]
    public void ChartLibrarySorter_HeaderClickTogglesDirection()
    {
        Assert.Equal("Sort: Mapper", ChartLibrarySorter.Toggle("Sort: Title", "Mapper"));
        Assert.Equal("Sort: Mapper ↓", ChartLibrarySorter.Toggle("Sort: Mapper", "Mapper"));
        Assert.Equal("Sort: Mapper", ChartLibrarySorter.Toggle("Sort: Mapper ↓", "Mapper"));
        Assert.Equal("Sort: BPM ↑", ChartLibrarySorter.Toggle("Sort: Title", "BPM"));
        Assert.Equal("Sort: BPM ↓", ChartLibrarySorter.Toggle("Sort: BPM ↑", "BPM"));

        Assert.Equal("▲", ChartLibrarySorter.Arrow("Sort: BPM ↑", "BPM"));
        Assert.Equal("▼", ChartLibrarySorter.Arrow("Sort: Title ↓", "Title"));
        Assert.Equal("", ChartLibrarySorter.Arrow("Sort: Title", "BPM"));
    }
}
