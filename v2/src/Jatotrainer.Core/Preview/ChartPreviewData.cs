using System.Globalization;
using Jatotrainer.Core.Models;
using Jatotrainer.Core.Osu;
using Jatotrainer.Core.Transform;

namespace Jatotrainer.Core.Preview;

public readonly record struct PreviewNote(int Column, double StartMs, double EndMs, bool IsHold);

public readonly record struct PreviewMeasureLine(double TimeMs, bool IsDownbeat);

public sealed class ChartPreviewData
{
    public const double DefaultHitPosition = 402.0;
    public const double MaxTimeRangeMs = 11485.0;

    public static double ComputeApproachTimeMs(int noteSpeed, double hitPosition = DefaultHitPosition)
    {
        var speed = Math.Clamp(noteSpeed, 1, 40);
        var hp = Math.Clamp(hitPosition, 160.0, 480.0);
        return (MaxTimeRangeMs / speed) * (hp / DefaultHitPosition);
    }

    public static double ComputeUnitsPerMs(int noteSpeed)
    {
        var speed = Math.Clamp(noteSpeed, 1, 40);
        return DefaultHitPosition * speed / MaxTimeRangeMs;
    }

    public int Keys { get; init; } = 4;
    public double Rate { get; init; } = 1.0;
    public double TotalDurationMs { get; init; }
    public double MainBpm { get; init; }
    public double MinBpm { get; init; }
    public double MaxBpm { get; init; }
    public int RiceCount { get; init; }
    public int HoldCount { get; init; }
    public int TotalNotes => RiceCount + HoldCount;
    public double LnPercent => TotalNotes > 0 ? HoldCount * 100.0 / TotalNotes : 0.0;
    public double AvgNps { get; init; }
    public double PeakNps { get; init; }
    public double MaxHoldDurationMs { get; init; }
    public string? BackgroundPath { get; init; }
    public string? AudioPath { get; init; }
    public IReadOnlyList<PreviewNote> Notes { get; init; } = Array.Empty<PreviewNote>();
    public IReadOnlyList<PreviewMeasureLine> MeasureLines { get; init; } = Array.Empty<PreviewMeasureLine>();
    public double[] NpsBuckets { get; init; } = Array.Empty<double>();
    public double MaxBucketNps { get; init; } = 1.0;

    public List<PreviewNote> GetVisibleNotes(double minMs, double maxMs)
    {
        var result = new List<PreviewNote>();
        FillVisibleNotes(minMs, maxMs, result);
        return result;
    }

    public void FillVisibleNotes(double minMs, double maxMs, List<PreviewNote> destination)
    {
        destination.Clear();
        if (Notes.Count == 0 || maxMs < minMs)
            return;

        var searchFrom = minMs - MaxHoldDurationMs - 1.0;
        var idx = LowerBoundNotes(searchFrom);

        for (var i = idx; i < Notes.Count; i++)
        {
            var note = Notes[i];
            if (note.StartMs > maxMs)
                break;
            if (note.EndMs >= minMs)
                destination.Add(note);
        }
    }

    public List<PreviewMeasureLine> GetVisibleMeasureLines(double minMs, double maxMs)
    {
        var result = new List<PreviewMeasureLine>();
        FillVisibleMeasureLines(minMs, maxMs, result);
        return result;
    }

    public void FillVisibleMeasureLines(double minMs, double maxMs, List<PreviewMeasureLine> destination)
    {
        destination.Clear();
        if (MeasureLines.Count == 0 || maxMs < minMs)
            return;

        var lo = 0;
        var hi = MeasureLines.Count;
        while (lo < hi)
        {
            var mid = lo + (hi - lo) / 2;
            if (MeasureLines[mid].TimeMs < minMs)
                lo = mid + 1;
            else
                hi = mid;
        }

        for (var i = lo; i < MeasureLines.Count; i++)
        {
            var line = MeasureLines[i];
            if (line.TimeMs > maxMs)
                break;
            destination.Add(line);
        }
    }

    private int LowerBoundNotes(double targetStartMs)
    {
        var lo = 0;
        var hi = Notes.Count;
        while (lo < hi)
        {
            var mid = lo + (hi - lo) / 2;
            if (Notes[mid].StartMs < targetStartMs)
                lo = mid + 1;
            else
                hi = mid;
        }
        return lo;
    }
}

public static class ChartPreviewBuilder
{
    private const int MaxMeasureLines = 10_000;
    private const int MaxNpsBuckets = 7_200;

    public static ChartPreviewData Build(
        string osuPath,
        double rate = 1.0,
        LnMode lnMode = LnMode.Off,
        LnDensity lnDensity = LnDensity.Head,
        LnGap lnGap = LnGap.Beat1_4,
        MirrorRange? lanes = null)
    {
        var doc = OsuFile.Parse(osuPath);
        var csRaw = OsuFile.GetKv(doc.GetSection("Difficulty"), "CircleSize");
        var keys = double.TryParse(csRaw, NumberStyles.Float, CultureInfo.InvariantCulture, out var cs)
            ? Math.Clamp((int)Math.Round(cs), 1, 18)
            : 4;

        IReadOnlyList<string> timingLines = doc.GetSection("TimingPoints");
        IReadOnlyList<string> hitLines = doc.GetSection("HitObjects");

        if (lanes is not null)  // before LN and rate, like the rate builder: section times are on the original map
            hitLines = MapMirror.MirrorObjects(hitLines, keys, lanes.StartMs, lanes.EndMs, lanes.Order);

        if (lnMode != LnMode.Off)
            hitLines = LnTransformer.TransformHitObjects(hitLines, timingLines, keys, lnMode, lnDensity, lnGap, doc.GetSection("Events"));

        if (Math.Abs(rate - 1.0) >= 1e-9)
        {
            timingLines = RateBuilder.ScaleTiming(timingLines, rate);
            hitLines = RateBuilder.ScaleObjects(hitLines, rate);
        }

        var notes = new List<PreviewNote>(hitLines.Count);
        var riceCount = 0;
        var holdCount = 0;
        var maxHold = 0.0;

        foreach (var raw in hitLines)
        {
            var line = raw.Trim();
            if (line.Length == 0 || line.StartsWith("//", StringComparison.Ordinal))
                continue;

            var parts = line.Split(',');
            if (parts.Length < 4)
                continue;

            if (!double.TryParse(parts[0].Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var x) ||
                !double.TryParse(parts[2].Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var startMs) ||
                !int.TryParse(parts[3].Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var type))
            {
                continue;
            }

            var col = Math.Clamp((int)Math.Floor(x * keys / 512.0), 0, keys - 1);
            var isHold = (type & 128) != 0;
            var endMs = startMs;

            if (isHold && parts.Length >= 6)
            {
                var tailPart = parts[5].Split(':')[0].Trim();
                if (double.TryParse(tailPart, NumberStyles.Float, CultureInfo.InvariantCulture, out var parsedEnd) &&
                    parsedEnd > startMs)
                {
                    endMs = parsedEnd;
                }
            }

            if (isHold)
            {
                holdCount++;
                var dur = endMs - startMs;
                if (dur > maxHold)
                    maxHold = dur;
            }
            else
            {
                riceCount++;
            }

            notes.Add(new PreviewNote(col, startMs, endMs, isHold));
        }

        notes.Sort((a, b) =>
        {
            var c = a.StartMs.CompareTo(b.StartMs);
            return c != 0 ? c : a.Column.CompareTo(b.Column);
        });

        var maxEndMs = 0.0;
        foreach (var n in notes)
        {
            if (n.EndMs > maxEndMs)
                maxEndMs = n.EndMs;
        }
        var totalDurationMs = Math.Max(maxEndMs + 1000.0, 1000.0);

        var redPoints = ParseRedPoints(timingLines);
        var (mainBpm, minBpm, maxBpm) = ComputeBpmStats(redPoints, notes, maxEndMs);
        var measureLines = BuildMeasureLines(redPoints, totalDurationMs);
        var (buckets, maxBucketNps, avgNps, peakNps) = ComputeNps(notes, totalDurationMs);

        var mapDir = Path.GetDirectoryName(Path.GetFullPath(osuPath)) ?? "";
        var audioName = OsuFile.GetKv(doc.GetSection("General"), "AudioFilename");
        string? audioPath = null;
        if (!string.IsNullOrWhiteSpace(audioName) && !string.IsNullOrEmpty(mapDir))
        {
            try
            {
                var candidate = Path.GetFullPath(Path.Combine(mapDir, audioName.Trim()));
                if (OsuFile.IsWithinDirectory(mapDir, candidate) && File.Exists(candidate))
                    audioPath = candidate;
            }
            catch
            {
            }
        }

        return new ChartPreviewData
        {
            Keys = keys,
            Rate = rate,
            TotalDurationMs = totalDurationMs,
            MainBpm = mainBpm,
            MinBpm = minBpm,
            MaxBpm = maxBpm,
            RiceCount = riceCount,
            HoldCount = holdCount,
            AvgNps = avgNps,
            PeakNps = peakNps,
            MaxHoldDurationMs = maxHold,
            BackgroundPath = OsuFile.FindBackgroundPath(osuPath),
            AudioPath = audioPath,
            Notes = notes,
            MeasureLines = measureLines,
            NpsBuckets = buckets,
            MaxBucketNps = maxBucketNps
        };
    }

    private sealed record RedPoint(double OffsetMs, double BeatLengthMs, int Meter);

    private static List<RedPoint> ParseRedPoints(IReadOnlyList<string> timingLines)
    {
        var points = new List<RedPoint>();
        foreach (var raw in timingLines)
        {
            var line = raw.Trim();
            if (line.Length == 0 || line.StartsWith("//", StringComparison.Ordinal))
                continue;

            var parts = line.Split(',');
            if (parts.Length < 2)
                continue;

            if (!double.TryParse(parts[0].Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var offset) ||
                !double.TryParse(parts[1].Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var beatLength))
            {
                continue;
            }

            var uninherited = parts.Length >= 7 &&
                              int.TryParse(parts[6].Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var inh)
                ? inh
                : (beatLength > 0 ? 1 : 0);

            if (uninherited != 1 || beatLength <= 0)
                continue;

            var meter = parts.Length >= 3 &&
                        int.TryParse(parts[2].Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var m) &&
                        m > 0
                ? Math.Clamp(m, 1, 16)
                : 4;

            points.Add(new RedPoint(offset, beatLength, meter));
        }

        points.Sort((a, b) => a.OffsetMs.CompareTo(b.OffsetMs));
        return points;
    }

    private static (double Main, double Min, double Max) ComputeBpmStats(
        List<RedPoint> redPoints,
        List<PreviewNote> notes,
        double maxEndMs)
    {
        if (redPoints.Count == 0)
            return (0, 0, 0);

        var lastTime = Math.Max(maxEndMs, redPoints[^1].OffsetMs + 1.0);
        var durations = new Dictionary<double, double>();
        var minBpm = double.MaxValue;
        var maxBpm = 0.0;

        for (var i = 0; i < redPoints.Count; i++)
        {
            var pt = redPoints[i];
            var bpm = Math.Round(60000.0 / pt.BeatLengthMs, 2);
            if (bpm <= 0)
                continue;
            if (bpm < minBpm) minBpm = bpm;
            if (bpm > maxBpm) maxBpm = bpm;

            var nextTime = i + 1 < redPoints.Count ? redPoints[i + 1].OffsetMs : lastTime;
            var dur = Math.Max(0.0, nextTime - pt.OffsetMs);
            durations[bpm] = durations.GetValueOrDefault(bpm) + dur;
        }

        if (durations.Count == 0)
            return (0, 0, 0);

        var mainBpm = durations.OrderByDescending(kv => kv.Value).First().Key;
        return (mainBpm, minBpm, maxBpm);
    }

    private static List<PreviewMeasureLine> BuildMeasureLines(List<RedPoint> redPoints, double totalDurationMs)
    {
        var lines = new List<PreviewMeasureLine>();
        if (redPoints.Count == 0)
            return lines;

        for (var i = 0; i < redPoints.Count && lines.Count < MaxMeasureLines; i++)
        {
            var pt = redPoints[i];
            var step = Math.Max(pt.BeatLengthMs, 10.0);
            var end = i + 1 < redPoints.Count
                ? Math.Min(redPoints[i + 1].OffsetMs - 1.0, totalDurationMs)
                : totalDurationMs;

            var beatIdx = 0;
            for (var t = pt.OffsetMs; t <= end && lines.Count < MaxMeasureLines; t += step)
            {
                if (t >= 0 && beatIdx % pt.Meter == 0)
                    lines.Add(new PreviewMeasureLine(t, true));
                beatIdx++;
            }
        }

        return lines;
    }

    private static (double[] Buckets, double MaxBucketNps, double AvgNps, double PeakNps) ComputeNps(
        List<PreviewNote> notes,
        double totalDurationMs)
    {
        var rawBuckets = (int)Math.Ceiling(totalDurationMs / 1000.0);
        var bucketCount = Math.Clamp(rawBuckets, 1, MaxNpsBuckets);
        var bucketWidthMs = totalDurationMs / bucketCount;
        var buckets = new double[bucketCount];

        foreach (var note in notes)
        {
            var idx = (int)Math.Floor(Math.Max(0.0, note.StartMs) / bucketWidthMs);
            if (idx >= bucketCount)
                idx = bucketCount - 1;
            buckets[idx] += 1000.0 / bucketWidthMs;
        }

        var peak = buckets.Length > 0 ? buckets.Max() : 0.0;
        var maxBucket = Math.Max(1.0, peak);

        var avgNps = 0.0;
        if (notes.Count > 1)
        {
            var spanSec = Math.Max(1.0, (notes[^1].StartMs - notes[0].StartMs) / 1000.0);
            avgNps = notes.Count / spanSec;
        }
        else if (notes.Count == 1)
        {
            avgNps = 1.0 / Math.Max(1.0, totalDurationMs / 1000.0);
        }

        return (buckets, maxBucket, avgNps, peak);
    }
}
