using System.Text;
using Jatotrainer.Core.Audio;
using Jatotrainer.Core.Models;
using Jatotrainer.Core.Osu;
using Xunit;

namespace Jatotrainer.Core.Tests;

public sealed class RateGeneratorTests : IDisposable
{
    private readonly string _root;
    private readonly string _cachePath;
    private readonly BeatmapInfo _info;

    public RateGeneratorTests()
    {
        _root = Path.Combine(Path.GetTempPath(), "jato-v2-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_root);
        _cachePath = Path.Combine(_root, "audio-cache.json");
        var chartPath = Path.Combine(_root, "original.osu");
        File.WriteAllText(chartPath, RateBuilderTests.SampleMap, Encoding.UTF8);
        File.WriteAllBytes(Path.Combine(_root, "audio.wav"), "original audio"u8.ToArray());
        _info = new BeatmapInfo
        {
            Path = chartPath,
            Artist = "A",
            Title = "T",
            Creator = "C",
            Version = "Hard",
            Keys = 4,
            Bpm = 120,
            Od = "8"
        };
    }

    public void Dispose()
    {
        if (Directory.Exists(_root))
            Directory.Delete(_root, recursive: true);
    }

    [Fact]
    public async Task OriginalRateWithLnSkipsFfmpegAndUsesOriginalAudio()
    {
        var generator = new RateGenerator(new AudioCache(_cachePath), (_, _, _, _, _, _, _, _) =>
            throw new InvalidOperationException("Must not invoke encoder for 1x rate"));

        var req = new RateGenerationRequest(_info, [1.0], "{diff} ({rate}x)", Pitch: false, ScaleOd: false,
            LnMode: LnMode.LnToNotes, LnDensity: LnDensity.Beat1_4);

        var results = await generator.GenerateAsync(req, ffmpegPath: null);
        Assert.Single(results);
        Assert.True(results[0].Created);
        Assert.Equal("Hard (1x) [NoLN 1/4]", results[0].Version);
        Assert.Empty(Directory.GetFiles(_root, "*.mp3"));

        var doc = OsuFile.Parse(results[0].Path);
        Assert.Equal("audio.wav", OsuFile.GetKv(doc.GetSection("General"), "AudioFilename"));
        Assert.Equal(10, doc.GetSection("HitObjects").Count);
    }

    [Fact]
    public async Task ScaledRateReusesAudioCacheAcrossLnModesAndCleansUpOnFailure()
    {
        var calls = 0;
        var cache = new AudioCache(_cachePath);
        var generator = new RateGenerator(cache, async (_, _, dst, rate, pitch, bitrate, ct, _) =>
        {
            await File.WriteAllTextAsync(dst, $"{rate}:{pitch}:{bitrate}", ct);
            Interlocked.Increment(ref calls);
        });

        var first = await generator.GenerateAsync(
            new RateGenerationRequest(_info, [1.25], "{diff} ({rate}x)", false, false, LnMode: LnMode.NotesToLn, LnGap: LnGap.Beat1_4),
            ffmpegPath: "fake");
        var second = await generator.GenerateAsync(
            new RateGenerationRequest(_info, [1.25], "{diff} ({rate}x)", false, false, LnMode: LnMode.LnToNotes, LnDensity: LnDensity.Head),
            ffmpegPath: "fake");

        Assert.Equal(1, calls);
        Assert.Single(Directory.GetFiles(_root, "*.mp3"));
        Assert.Equal("Hard (1.25x) [FullLN 1/4]", first[0].Version);
        Assert.Equal("Hard (1.25x) [NoLN]", second[0].Version);

        var failingGen = new RateGenerator(cache, async (_, _, dst, rate, _, _, ct, _) =>
        {
            await File.WriteAllTextAsync(dst, "partial", ct);
            if (Math.Abs(rate - 1.1) < 1e-9)
                throw new InvalidOperationException("boom");
        });

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            failingGen.GenerateAsync(new RateGenerationRequest(_info, [1.1, 1.3], "{diff} ({rate}x)", false, false), "fake"));
        Assert.Empty(Directory.GetFiles(_root, ".mmr-*"));
    }

    [Fact]
    public async Task RateAudioIsCutThreeSecondsAfterTheLastNote()
    {
        var ends = new List<double?>();
        var generator = new RateGenerator(new AudioCache(_cachePath), async (_, _, dst, _, _, _, ct, end) =>
        {
            lock (ends) ends.Add(end);
            await File.WriteAllTextAsync(dst, $"audio {end}", ct);
        });

        // Sample map: last hold ends at 3000 ms (preview at 2000). At 1.25x that's 2400 ms, plus the 3 s tail.
        await generator.GenerateAsync(new RateGenerationRequest(_info, [1.25], "{diff} ({rate}x)", false, false), "fake");
        Assert.Equal(5.4, ends.Single()!.Value, 3);

        // Turned off: full-length audio, and it isn't mistaken for the trimmed file in the cache.
        await generator.GenerateAsync(
            new RateGenerationRequest(_info, [1.25], "{diff} ({rate}x)", false, false, TrimAudio: false), "fake");
        Assert.Equal(2, ends.Count);
        Assert.Null(ends[1]);
    }

    [Fact]
    public void ChartEndUsesHoldEndsAndALaterPreviewPoint()
    {
        Assert.Equal(3000, RateGenerator.ChartEndMs(OsuFile.ParseText(RateBuilderTests.SampleMap)));
        var latePreview = RateBuilderTests.SampleMap.Replace("PreviewTime: 2000", "PreviewTime: 9000");
        Assert.Equal(9000, RateGenerator.ChartEndMs(OsuFile.ParseText(latePreview)));
        var noNotes = RateBuilderTests.SampleMap[..RateBuilderTests.SampleMap.IndexOf("[HitObjects]")] + "[HitObjects]\n";
        Assert.Equal(0, RateGenerator.ChartEndMs(OsuFile.ParseText(noNotes)));
    }
}
