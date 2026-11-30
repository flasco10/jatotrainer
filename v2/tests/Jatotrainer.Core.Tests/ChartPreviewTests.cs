using Jatotrainer.Core.Models;
using Jatotrainer.Core.Preview;
using Xunit;

namespace Jatotrainer.Core.Tests;

public sealed class ChartPreviewTests : IDisposable
{
    private readonly string _tempDir;

    public ChartPreviewTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"jato-preview-tests-{Guid.NewGuid():N}");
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

    private string WriteSampleOsu(string audioFilename = "audio.mp3")
    {
        var audioFile = Path.Combine(_tempDir, "audio.mp3");
        File.WriteAllBytes(audioFile, [1, 2, 3]);

        var osuPath = Path.Combine(_tempDir, "test.osu");
        File.WriteAllText(osuPath, $"""
            osu file format v14

            [General]
            AudioFilename: {audioFilename}
            Mode: 3

            [Metadata]
            Title: Preview Test
            Artist: Artist
            Creator: Mapper
            Version: 4K Diff

            [Difficulty]
            CircleSize: 4
            OverallDifficulty: 8

            [TimingPoints]
            0,500,4,1,0,100,1,0

            [HitObjects]
            64,192,1000,128,0,3000:0:0:0:0:
            192,192,1500,1,0,0:0:0:0:
            320,192,2000,1,0,0:0:0:0:
            448,192,2500,1,0,0:0:0:0:
            64,192,3500,1,0,0:0:0:0:
            """);
        return osuPath;
    }

    [Fact]
    public void Build_ComputesStatsNpsMeasures_AndVisibleHoldLookback()
    {
        var osuPath = WriteSampleOsu();
        var data = ChartPreviewBuilder.Build(osuPath);

        Assert.Equal(4, data.Keys);
        Assert.Equal(4, data.RiceCount);
        Assert.Equal(1, data.HoldCount);
        Assert.Equal(5, data.TotalNotes);
        Assert.Equal(20.0, data.LnPercent, 3);
        Assert.Equal(120.0, data.MainBpm, 1);
        Assert.True(data.MeasureLines.Count >= 2);
        Assert.True(data.PeakNps >= 1.0);
        Assert.NotNull(data.AudioPath);

        // Long hold starts at 1000ms and ends at 3000ms; query [2400, 2600] must still include it.
        var visible = data.GetVisibleNotes(2400, 2600);
        Assert.Contains(visible, n => n.IsHold && Math.Abs(n.StartMs - 1000) < 1e-6);
        Assert.Contains(visible, n => !n.IsHold && Math.Abs(n.StartMs - 2500) < 1e-6);
        Assert.DoesNotContain(visible, n => Math.Abs(n.StartMs - 3500) < 1e-6);
    }

    [Fact]
    public void Build_WithRateAndLnTransforms_UpdatesTimingsAndHoldCounts()
    {
        var osuPath = WriteSampleOsu();

        var fast = ChartPreviewBuilder.Build(osuPath, rate: 1.25);
        Assert.Equal(150.0, fast.MainBpm, 1);
        Assert.Equal(5, fast.TotalNotes);
        Assert.Contains(fast.Notes, n => n.IsHold && Math.Abs(n.StartMs - 800) < 1.5 && Math.Abs(n.EndMs - 2400) < 1.5);

        var allRice = ChartPreviewBuilder.Build(osuPath, rate: 1.0, lnMode: LnMode.LnToNotes);
        Assert.Equal(0, allRice.HoldCount);
        Assert.Equal(5, allRice.RiceCount);

        var moreLn = ChartPreviewBuilder.Build(osuPath, rate: 1.0, lnMode: LnMode.NotesToLn, lnGap: LnGap.Beat1_4);
        Assert.True(moreLn.HoldCount > 1);
    }

    [Fact]
    public void Build_BlocksAudioPathTraversalOutsideBeatmapDirectory()
    {
        var outside = Path.Combine(Path.GetTempPath(), $"outside-{Guid.NewGuid():N}.mp3");
        File.WriteAllBytes(outside, [1, 2]);
        try
        {
            var rel = Path.GetRelativePath(_tempDir, outside);
            var osuPath = WriteSampleOsu(rel);
            var data = ChartPreviewBuilder.Build(osuPath);
            Assert.Null(data.AudioPath);
        }
        finally
        {
            try { File.Delete(outside); } catch { }
        }
    }

    [Fact]
    public void ComputeApproachTimeMs_AndUnitsPerMs_MatchOsuManiaFormula()
    {
        var defaultApproach26 = ChartPreviewData.ComputeApproachTimeMs(26);
        Assert.Equal(11485.0 / 26.0, defaultApproach26, 3);

        var speed40 = ChartPreviewData.ComputeApproachTimeMs(40, 402.0);
        Assert.Equal(11485.0 / 40.0, speed40, 3);

        var customHp = ChartPreviewData.ComputeApproachTimeMs(20, 480.0);
        Assert.Equal((11485.0 / 20.0) * (480.0 / 402.0), customHp, 3);

        // Travel speed in units/ms = HitPosition / ApproachTime(HitPosition), independent of HitPosition
        var unitsPerMs = ChartPreviewData.ComputeUnitsPerMs(20);
        Assert.Equal(480.0 / customHp, unitsPerMs, 6);
    }

    [Fact]
    public void FillVisibleBuffers_ReusesListsWithoutLeakingPreviousQuery()
    {
        var osuPath = WriteSampleOsu();
        var data = ChartPreviewBuilder.Build(osuPath);
        var notes = new List<PreviewNote> { new(99, -1, -1, false) };
        var lines = new List<PreviewMeasureLine> { new(-1, false) };

        data.FillVisibleNotes(2400, 2600, notes);
        Assert.Contains(notes, n => n.IsHold);
        Assert.DoesNotContain(notes, n => n.Column == 99);

        data.FillVisibleNotes(99999, 100000, notes);
        Assert.Empty(notes);

        data.FillVisibleMeasureLines(0, 5000, lines);
        Assert.True(lines.Count >= 2);
        Assert.DoesNotContain(lines, l => l.TimeMs < 0);
    }
}
