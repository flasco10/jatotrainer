using System.Globalization;
using System.Text;
using Jatotrainer.Core.Audio;
using Jatotrainer.Core.Difficulty;
using Jatotrainer.Core.Models;
using Jatotrainer.Core.Osu;
using Jatotrainer.Core.Transform;
using Xunit;

namespace Jatotrainer.Core.Tests;

public sealed class RateMsdTests
{
    [Theory]
    [InlineData("{diff} [{msd} MSD]", true)]
    [InlineData("{msd} {diff}", true)]
    [InlineData("{diff} {{msd}}", false)]
    [InlineData("{diff} {{{msd}}}", true)]
    [InlineData("{diff} {rate}", false)]
    public void MsdControlsUseRealPlaceholderRatherThanEscapedText(string format, bool expected)
        => Assert.Equal(expected, RateBuilder.UsesMsd(format));

    [Theory]
    [InlineData("{diff} ({rate}x) [{msd} MSD]", "{diff} ({rate}x)")]
    [InlineData("x{rate} [{bpm}] {msd}", "x{rate} [{bpm}]")]
    [InlineData("{diff} ({msd} MSD)", "{diff}")]
    [InlineData("{diff} MSD {msd}", "{diff}")]
    [InlineData("{diff} {{msd}} [{msd} MSD]", "{diff} {{msd}}")]
    [InlineData("{msd}", "{diff} ({rate}x)")]
    public void RemoveButtonRemovesMsdTokenAndItsLabelWithoutChangingOtherPlaceholders(string input, string expected)
        => Assert.Equal(expected, RateBuilder.RemoveMsd(input));

    [Theory]
    [InlineData("0.72.3")]
    [InlineData("0.73.0")]
    [InlineData("0.75.0")]
    public void RateNameUsesFinalTransformedNotesAndSelectedCalculator(string version)
    {
        var source = OsuFile.ParseText(RateBuilderTests.SampleMap);
        var objects = source.GetSection("HitObjects");
        objects.Clear();
        objects.AddRange(Enumerable.Range(0, 1200).Select(i =>
        {
            var x = i % 4 * 128 + 64;
            var time = 1000 + i * 125;
            return i % 11 == 0 ? $"{x},192,{time},128,0,{time + 200}:0:0:0:0:" : $"{x},192,{time},1,0,0:0:0:0:";
        }));
        var built = RateBuilder.BuildRate(source, 1.5, "{diff} ({rate}x) [{msd} MSD]", false,
            lnMode: LnMode.LnToNotes, lnDensity: LnDensity.Beat1_4, msdVersion: version);
        var exported = OsuFile.ParseText(built.Text);
        var rating = OsuMsd.Calculate(exported, version).ToString("F2", CultureInfo.InvariantCulture);
        Assert.Contains("[" + rating + " MSD]", built.NewVersion);
        Assert.NotEqual(OsuMsd.Calculate(source, version).ToString("F2", CultureInfo.InvariantCulture), rating);
        Assert.DoesNotContain("…", built.Text);
        Assert.Equal("Hard", OsuFile.GetKv(source.GetSection("Metadata"), "Version"));
    }

    [Fact]
    public void BaseRenamePreservesOtherFieldsAndReplacesCustomLabelOnRepeat()
    {
        var original = RateBuilderTests.SampleMap.Replace("\r\n", "\n").Replace("\n", "\r\n");
        var renamed = OsuMsd.RenameBase(original, "MSD {msd} - {diff}", "0.72.3");
        var repeated = OsuMsd.RenameBase(renamed.Text, "MSD {msd} - {diff}", "0.72.3");
        Assert.Equal(renamed, repeated);
        var changed = OsuMsd.RenameBase(renamed.Text, "{diff} [{msd} MSD]", "0.75.0");
        Assert.StartsWith("Hard [", changed.Version);
        Assert.DoesNotContain("MSD MSD", changed.Version);
        var before = OsuFile.ParseText(original);
        var after = OsuFile.ParseText(changed.Text);
        foreach (var section in before.Sections.Where(s => s.Name != "Metadata"))
            Assert.Equal(section.Lines, after.GetSection(section.Name));
        Assert.Equal("42", OsuFile.GetKv(after.GetSection("Metadata"), "BeatmapID"));
        Assert.Equal("test", OsuFile.GetKv(after.GetSection("Metadata"), "Tags"));
        Assert.Equal("Hard", OsuMsd.OriginalName(after));
    }

    [Fact]
    public async Task BaseOnlyUpdatesExistingFileWithoutAudioEncoderOrExtraDifficulty()
    {
        var folder = Path.Combine(Path.GetTempPath(), "jato-base-msd-" + Guid.NewGuid());
        Directory.CreateDirectory(folder);
        var path = Path.Combine(folder, "base.osu");
        try
        {
            File.WriteAllText(path, RateBuilderTests.SampleMap, new UTF8Encoding(true));
            var generator = new RateGenerator(new AudioCache(Path.Combine(folder, "cache.json")),
                (_, _, _, _, _, _, _, _) => throw new Exception("Base naming must not encode audio."));
            var map = new BeatmapInfo { Path = path, Keys = 4 };
            var request = new RateGenerationRequest(map, Array.Empty<double>(), "{diff} [{msd} MSD]", true, false,
                OdOverride: 1, HpOverride: 1, IncludeBaseMsd: true);
            var result = Assert.Single(await generator.GenerateAsync(request, null));
            Assert.False(result.Created);
            Assert.True(result.Updated);
            Assert.Equal(path, result.Path);
            Assert.Single(Directory.GetFiles(folder, "*.osu"));
            Assert.Empty(Directory.GetFiles(folder, "*.mp3"));
            var bytes = File.ReadAllBytes(path);
            Assert.True(bytes.AsSpan().StartsWith(new byte[] { 239, 187, 191 }));
            var doc = OsuFile.Parse(path);
            Assert.Equal("8", OsuFile.GetKv(doc.GetSection("Difficulty"), "OverallDifficulty"));
            Assert.Equal("42", OsuFile.GetKv(doc.GetSection("Metadata"), "BeatmapID"));
            Assert.Equal(OsuFile.ParseText(RateBuilderTests.SampleMap).GetSection("HitObjects"), doc.GetSection("HitObjects"));
            var again = Assert.Single(await generator.GenerateAsync(request, null));
            Assert.False(again.Updated);
            Assert.Equal(bytes, File.ReadAllBytes(path));
        }
        finally { Directory.Delete(folder, true); }
    }

    [Fact]
    public async Task RatesAndBaseCanBeUpdatedTogetherWithoutDuplicateChartsOnRetry()
    {
        var folder = Path.Combine(Path.GetTempPath(), "jato-msd-rates-" + Guid.NewGuid());
        Directory.CreateDirectory(folder);
        var path = Path.Combine(folder, "base.osu");
        try
        {
            File.WriteAllText(path, RateBuilderTests.SampleMap);
            File.WriteAllText(Path.Combine(folder, "audio.wav"), "source audio");
            var encoded = 0;
            var generator = new RateGenerator(new AudioCache(Path.Combine(folder, "cache.json")),
                (_, _, destination, _, _, _, _, _) => { encoded++; File.WriteAllText(destination, "encoded"); return Task.CompletedTask; });
            var map = new BeatmapInfo { Path = path, Keys = 4, Version = "Hard" };
            var request = new RateGenerationRequest(map, new[] { 1.2, 1.4 }, "{diff} ({rate}x) [{msd} MSD]", false, false,
                IncludeBaseMsd: true);
            var first = await generator.GenerateAsync(request, "fake-ffmpeg");
            Assert.Equal(2, first.Count(r => r.Created));
            Assert.Single(first, r => r.Updated);
            Assert.Equal(2, encoded);
            var again = await generator.GenerateAsync(request, "fake-ffmpeg");
            Assert.DoesNotContain(again, r => r.Created || r.Updated);
            Assert.Equal(3, Directory.GetFiles(folder, "*.osu").Length);
            Assert.Equal(2, encoded);
            Assert.Equal("42", OsuFile.GetKv(OsuFile.Parse(path).GetSection("Metadata"), "BeatmapID"));
        }
        finally { Directory.Delete(folder, true); }
    }

    [Fact]
    public void UnsupportedKeyCountsNeverReceivePlaceholderOrFakeRating()
    {
        var source = OsuFile.ParseText(RateBuilderTests.SampleMap.Replace("CircleSize:4", "CircleSize:7"));
        Assert.Throws<NotSupportedException>(() => RateBuilder.BuildRate(source, 1.2, "{diff} {msd}", false));
        Assert.DoesNotContain("…", RateBuilder.BuildRate(source, 1.2, "{diff} {rate}", false).Text);
    }
}
