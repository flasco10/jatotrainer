using System.Buffers.Binary;
using System.Text;
using Jatotrainer.Core.Builders;
using Jatotrainer.Core.Imaging;
using SkiaSharp;
using Xunit;

namespace Jatotrainer.Core.Tests;

public sealed class MarathonBuilderTests : IDisposable
{
    private readonly string _tempDir;

    public MarathonBuilderTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"jato-marathon-tests-{Guid.NewGuid():N}");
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

    private static string WritePcmWav(string path, int frames, short fillSample, bool includeListChunk = false)
    {
        var dataSize = frames * 4;
        var extraChunk = includeListChunk ? 12 : 0; // "LIST" + size(4) + 4 payload bytes
        var riffSize = 36 + extraChunk + dataSize;

        using var fs = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None);
        Span<byte> hdr = stackalloc byte[44];
        Encoding.ASCII.GetBytes("RIFF", hdr[..4]);
        BinaryPrimitives.WriteUInt32LittleEndian(hdr[4..8], (uint)riffSize);
        Encoding.ASCII.GetBytes("WAVE", hdr[8..12]);
        Encoding.ASCII.GetBytes("fmt ", hdr[12..16]);
        BinaryPrimitives.WriteUInt32LittleEndian(hdr[16..20], 16);
        BinaryPrimitives.WriteUInt16LittleEndian(hdr[20..22], 1);
        BinaryPrimitives.WriteUInt16LittleEndian(hdr[22..24], 2);
        BinaryPrimitives.WriteUInt32LittleEndian(hdr[24..28], 44100);
        BinaryPrimitives.WriteUInt32LittleEndian(hdr[28..32], 44100 * 4);
        BinaryPrimitives.WriteUInt16LittleEndian(hdr[32..34], 4);
        BinaryPrimitives.WriteUInt16LittleEndian(hdr[34..36], 16);
        fs.Write(hdr[..36]);

        if (includeListChunk)
        {
            Span<byte> list = stackalloc byte[12];
            Encoding.ASCII.GetBytes("LIST", list[..4]);
            BinaryPrimitives.WriteUInt32LittleEndian(list[4..8], 4);
            Encoding.ASCII.GetBytes("INFO", list[8..12]);
            fs.Write(list);
        }

        Span<byte> dataHdr = stackalloc byte[8];
        Encoding.ASCII.GetBytes("data", dataHdr[..4]);
        BinaryPrimitives.WriteUInt32LittleEndian(dataHdr[4..8], (uint)dataSize);
        fs.Write(dataHdr);

        var frameBytes = new byte[4];
        BinaryPrimitives.WriteInt16LittleEndian(frameBytes.AsSpan(0, 2), fillSample);
        BinaryPrimitives.WriteInt16LittleEndian(frameBytes.AsSpan(2, 2), fillSample);
        for (var i = 0; i < frames; i++)
            fs.Write(frameBytes);

        return path;
    }

    [Fact]
    public void CollageMathAndRender_ProducesFullHdJpegUnderLimit()
    {
        var weights = MarathonBuilder.AutoWeights([60_000, 120_000, 360_000]);
        Assert.Equal([1, 1, 3], weights);

        var balanced = MarathonBuilder.CollageLayout([1, 1, 1, 1, 1], perRow: 3);
        Assert.Equal(5, balanced.Count);
        Assert.Equal(balanced[0].Y, balanced[1].Y);
        Assert.True(balanced[3].Y > balanced[0].Y);

        var explicitRows = MarathonBuilder.CollageLayout([1, 1, 2], rows: [1, 2, null]);
        Assert.Equal(explicitRows[1].Y, explicitRows[2].Y);
        Assert.True(explicitRows[1].Y > explicitRows[0].Y);

        var imgPath = Path.Combine(_tempDir, "tile.png");
        using (var img = new SKBitmap(640, 360))
        {
            img.Erase(new SKColor(200, 90, 40));
            ImageFiles.SavePng(img, imgPath);
        }

        var (cl, ct, cw, ch) = MarathonBuilder.ComputeCropBox(640, 360, 400, 400, new CropFocus(0.5, 0.5, 2.0));
        Assert.Equal(180.0, ch, 1);
        Assert.Equal(180.0, cw, 1);
        Assert.True(cl > 0 && ct > 0);

        var outJpg = Path.Combine(_tempDir, "collage.jpg");
        var rects = MarathonBuilder.CollageLayout([1, 1]);
        MarathonBuilder.RenderAndSaveCollage([imgPath, null], rects, null, outJpg);

        using var codec = SKCodec.Create(outJpg);
        Assert.Equal(SKEncodedImageFormat.Jpeg, codec.EncodedFormat);
        Assert.Equal(1920, codec.Info.Width);
        Assert.Equal(1080, codec.Info.Height);
        using var collage = SKBitmap.Decode(outJpg);
        var tile = collage.GetPixel(rects[0].X + rects[0].Width / 2, rects[0].Y + rects[0].Height / 2);
        Assert.InRange((int)tile.Red, 185, 215);   // the orange tile image landed in tile 1
        var empty = collage.GetPixel(rects[1].X + rects[1].Width / 2, rects[1].Y + rects[1].Height / 2);
        Assert.InRange((int)empty.Blue, 0x30, 0x4a); // tile 2 has no image: the dark placeholder
        Assert.True(new FileInfo(outJpg).Length <= MarathonBuilder.MaxBackgroundBytes);
    }

    [Fact]
    public void JoinWavs_HandlesMetadataChunksAndExactSilenceOffsets()
    {
        var w1 = WritePcmWav(Path.Combine(_tempDir, "p1.wav"), 100, 1234, includeListChunk: true);
        var w2 = WritePcmWav(Path.Combine(_tempDir, "p2.wav"), 50, -321);
        var outWav = Path.Combine(_tempDir, "joined.wav");

        var starts = MarathonBuilder.JoinWavs([(w1, 25), (w2, 0)], outWav);
        Assert.Equal([0L, 125L], starts);

        var bytes = File.ReadAllBytes(outWav);
        var dataSize = BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(40, 4));
        Assert.Equal(175u * 4u, dataSize);
        Assert.Equal((175 * 4) + 44, bytes.Length);
        Assert.Equal(1234, BinaryPrimitives.ReadInt16LittleEndian(bytes.AsSpan(44, 2)));
        Assert.Equal(0, BinaryPrimitives.ReadInt16LittleEndian(bytes.AsSpan(44 + 100 * 4, 2)));
        Assert.Equal(-321, BinaryPrimitives.ReadInt16LittleEndian(bytes.AsSpan(44 + 125 * 4, 2)));
    }

    [Fact]
    public void RescaleScroll_ScalesExistingSvsAndPinsRedTimingPoints()
    {
        var lines = new[]
        {
            "0,500,4,1,0,100,1,0",
            "1000,-50,4,1,0,100,0,0",
            "2000,400,4,1,0,100,1,0",
            "2000,-100,4,1,0,100,0,0"
        };

        var scaled = MarathonBuilder.RescaleScroll(lines, 1.5);
        // Red at 0 has no green -> pinned with 1.5x SV (-100 / 1.5); red at 2000 has existing green -> no duplicate pin (5 total lines)
        Assert.Equal(5, scaled.Count);
        Assert.Contains(scaled, l => l.StartsWith("0,-66.6666666", StringComparison.Ordinal));
        // Existing green at 1000 (2.0x) becomes 3.0x SV (-33.3333333...)
        Assert.Contains(scaled, l => l.StartsWith("1000,-33.3333333", StringComparison.Ordinal));
        // Existing green at 2000 (1.0x) scales to 1.5x SV (-66.6666666...)
        Assert.Single(scaled, l => l.StartsWith("2000,-66.6666666", StringComparison.Ordinal));
    }

    [Fact]
    public async Task BuildMarathonAsync_RejectsMismatchedKeyCounts()
    {
        var songsDir = Path.Combine(_tempDir, "Songs");
        Directory.CreateDirectory(songsDir);
        var ffmpegDummy = Path.Combine(_tempDir, "ffmpeg.exe");
        File.WriteAllBytes(ffmpegDummy, [1]);

        var map4k = Path.Combine(_tempDir, "m4k.osu");
        var map7k = Path.Combine(_tempDir, "m7k.osu");
        File.WriteAllBytes(Path.Combine(_tempDir, "a.mp3"), [1]);

        File.WriteAllText(map4k, "[General]\nAudioFilename: a.mp3\nMode: 3\n[Metadata]\nTitle:A\n[Difficulty]\nCircleSize:4\n[HitObjects]\n64,192,1000,1,0,0:0:0:0:");
        File.WriteAllText(map7k, "[General]\nAudioFilename: a.mp3\nMode: 3\n[Metadata]\nTitle:B\n[Difficulty]\nCircleSize:7\n[HitObjects]\n64,192,1000,1,0,0:0:0:0:");

        await Assert.ThrowsAsync<ArgumentException>(() => MarathonBuilder.BuildMarathonAsync(new MarathonBuildRequest
        {
            SongsDir = songsDir,
            Name = "Mix",
            Creator = "Jato",
            FfmpegPath = ffmpegDummy,
            Entries =
            [
                new MarathonChartEntry { OsuPath = map4k },
                new MarathonChartEntry { OsuPath = map7k }
            ]
        }));
    }

    private static string? RepoFfmpeg()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            var candidate = Path.Combine(dir.FullName, "build-tools", "audio", "ffmpeg.exe");
            if (File.Exists(candidate))
                return candidate;
        }
        return null;
    }

    [Fact]
    public async Task BuildMarathonAsync_AddsNewDifficultyToExistingSet()
    {
        // Needs a real FFmpeg (build_ffmpeg.sh output); without one there's nothing to join, so skip.
        var ffmpeg = RepoFfmpeg();
        if (ffmpeg is null)
            return;

        var songsDir = Path.Combine(_tempDir, "Songs");
        Directory.CreateDirectory(songsDir);
        var src = Path.Combine(_tempDir, "src");
        Directory.CreateDirectory(src);
        var tone = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(ffmpeg,
            ["-y", "-loglevel", "error", "-f", "lavfi", "-i", "sine=frequency=440:duration=3", "-c:a", "pcm_s16le", Path.Combine(src, "a.wav")])
            { UseShellExecute = false })!;
        await tone.WaitForExitAsync();
        Assert.Equal(0, tone.ExitCode);

        string Map(string title)
        {
            var path = Path.Combine(src, $"{title}.osu");
            File.WriteAllText(path, string.Join("\n",
                "osu file format v14", "[General]", "AudioFilename: a.wav", "Mode: 3",
                "[Metadata]", $"Title:{title}", "Artist:X", "[Difficulty]", "CircleSize:4",
                "[TimingPoints]", "0,500,4,1,0,100,1,0",
                "[HitObjects]", "64,192,500,1,0,0:0:0:0:", "192,192,2000,1,0,0:0:0:0:"));
            return path;
        }
        var entries = new List<MarathonChartEntry> { new() { OsuPath = Map("A") }, new() { OsuPath = Map("B") } };
        MarathonBuildRequest Request(string version, bool overwrite = false) => new()
        {
            SongsDir = songsDir, Name = "Mix", Creator = "Jato", Version = version, FfmpegPath = ffmpeg, Entries = entries, Overwrite = overwrite
        };

        var first = await MarathonBuilder.BuildMarathonAsync(Request("Easy"));
        var second = await MarathonBuilder.BuildMarathonAsync(Request("Hard"));

        Assert.Equal(first.DestinationFolder, second.DestinationFolder);
        var files = Directory.GetFiles(first.DestinationFolder).Select(Path.GetFileName).ToList();
        Assert.Equal(2, files.Count(f => f!.EndsWith(".osu")));
        Assert.Contains("audio.mp3", files);
        Assert.Contains("audio (Hard).mp3", files);
        Assert.Contains("background (Hard).jpg", files);
        var hard = File.ReadAllText(Directory.GetFiles(first.DestinationFolder, "*.osu").Single(f => f.EndsWith("[Hard].osu")));
        Assert.Contains("AudioFilename: audio (Hard).mp3", hard);
        Assert.Contains("\"background (Hard).jpg\"", hard);

        // Same difficulty name again: refused, and nothing in the set changes.
        await Assert.ThrowsAsync<DifficultyExistsException>(() => MarathonBuilder.BuildMarathonAsync(Request("Hard")));
        Assert.Equal(files.Count, Directory.GetFiles(first.DestinationFolder).Length);

        // With Overwrite: [Hard] gets fresh audio/collage names (osu! may hold the old ones open), the old ones are
        // deleted, nothing piles up, [Easy] untouched.
        var easyBefore = File.ReadAllBytes(Path.Combine(first.DestinationFolder, "audio.mp3"));
        await MarathonBuilder.BuildMarathonAsync(Request("Hard", overwrite: true));
        var after = Directory.GetFiles(first.DestinationFolder).Select(Path.GetFileName).ToList();
        Assert.Equal(files.Count, after.Count);
        Assert.DoesNotContain("audio (Hard).mp3", after);
        Assert.Contains("audio (Hard) 2.mp3", after);
        var hardNow = File.ReadAllText(Directory.GetFiles(first.DestinationFolder, "*.osu").Single(f => f.EndsWith("[Hard].osu")));
        Assert.Contains("AudioFilename: audio (Hard) 2.mp3", hardNow);
        Assert.Equal(easyBefore, File.ReadAllBytes(Path.Combine(first.DestinationFolder, "audio.mp3")));

        // A file osu! holds open (here: the current [Hard] audio, opened without delete sharing) doesn't break an overwrite;
        // it's left behind and removed by the next build.
        using (File.Open(Path.Combine(first.DestinationFolder, "audio (Hard) 2.mp3"), FileMode.Open, FileAccess.Read, FileShare.Read))
            await MarathonBuilder.BuildMarathonAsync(Request("Hard", overwrite: true));
        Assert.Contains("audio (Hard) 2.mp3", Directory.GetFiles(first.DestinationFolder).Select(Path.GetFileName));
        await MarathonBuilder.BuildMarathonAsync(Request("Hard", overwrite: true));
        Assert.Equal(files.Count, Directory.GetFiles(first.DestinationFolder).Length);
    }

    [Fact]
    public async Task BuildMarathonAsync_RefusesFolderNotMadeByJatotrainer()
    {
        var songsDir = Path.Combine(_tempDir, "Songs");
        var other = Path.Combine(songsDir, "Various Artists - Mix");
        Directory.CreateDirectory(other);
        File.WriteAllText(Path.Combine(other, "x.osu"), "[Metadata]\nTags:someone else\n");
        var ffmpegDummy = Path.Combine(_tempDir, "ffmpeg.exe");
        File.WriteAllBytes(ffmpegDummy, [1]);
        var map = Path.Combine(_tempDir, "m.osu");
        File.WriteAllText(map, "[General]\nAudioFilename: a.mp3\nMode: 3\n[Difficulty]\nCircleSize:4\n[HitObjects]\n64,192,1000,1,0,0:0:0:0:");

        var ex = await Assert.ThrowsAsync<ArgumentException>(() => MarathonBuilder.BuildMarathonAsync(new MarathonBuildRequest
        {
            SongsDir = songsDir, Name = "Mix", Creator = "Jato", FfmpegPath = ffmpegDummy,
            Entries = [new MarathonChartEntry { OsuPath = map }, new MarathonChartEntry { OsuPath = map }]
        }));
        Assert.Contains("wasn't made by jatotrainer", ex.Message);
    }
}
