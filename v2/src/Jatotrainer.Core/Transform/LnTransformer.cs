using System.Globalization;
using Jatotrainer.Core.Models;

namespace Jatotrainer.Core.Transform;

public static class LnTransformer
{
    public const int MinHoldMs = 15;
    public const int MinNoteGapMs = 5;
    public const double DefaultBeatMs = 500.0;

    public static string ModeLabel(LnMode mode) => mode switch
    {
        LnMode.Off => "Off",
        LnMode.LnToNotes => "LN → Notes",
        LnMode.NotesToLn => "Notes → LN",
        _ => throw new ArgumentOutOfRangeException(nameof(mode))
    };

    public static string DensityLabel(LnDensity density) => density switch
    {
        LnDensity.Head => "Head only",
        LnDensity.HeadTail => "Head + Tail",
        LnDensity.Beat1_1 => "1/1 beat",
        LnDensity.Beat1_2 => "1/2 beat",
        LnDensity.Beat1_3 => "1/3 beat",
        LnDensity.Beat1_4 => "1/4 beat",
        LnDensity.Beat1_6 => "1/6 beat",
        LnDensity.Beat1_8 => "1/8 beat",
        _ => throw new ArgumentOutOfRangeException(nameof(density))
    };

    public static string GapLabel(LnGap gap) => gap switch
    {
        LnGap.Beat1_1 => "1/1 beat",
        LnGap.Beat1_2 => "1/2 beat",
        LnGap.Beat1_3 => "1/3 beat",
        LnGap.Beat1_4 => "1/4 beat",
        LnGap.Beat1_6 => "1/6 beat",
        LnGap.Beat1_8 => "1/8 beat",
        _ => throw new ArgumentOutOfRangeException(nameof(gap))
    };

    private static int SnapDenominator(LnDensity density) => density switch
    {
        LnDensity.Beat1_1 => 1,
        LnDensity.Beat1_2 => 2,
        LnDensity.Beat1_3 => 3,
        LnDensity.Beat1_4 => 4,
        LnDensity.Beat1_6 => 6,
        LnDensity.Beat1_8 => 8,
        _ => throw new ArgumentOutOfRangeException(nameof(density))
    };

    private static int SnapDenominator(LnGap gap) => gap switch
    {
        LnGap.Beat1_1 => 1,
        LnGap.Beat1_2 => 2,
        LnGap.Beat1_3 => 3,
        LnGap.Beat1_4 => 4,
        LnGap.Beat1_6 => 6,
        LnGap.Beat1_8 => 8,
        _ => throw new ArgumentOutOfRangeException(nameof(gap))
    };

    public static string ModeTag(LnMode mode, LnDensity density = LnDensity.Head, LnGap gap = LnGap.Beat1_4)
    {
        return mode switch
        {
            LnMode.Off => "",
            LnMode.LnToNotes => density switch
            {
                LnDensity.Head => "NoLN",
                LnDensity.HeadTail => "NoLN H+T",
                LnDensity.Beat1_1 => "NoLN 1/1",
                LnDensity.Beat1_2 => "NoLN 1/2",
                LnDensity.Beat1_3 => "NoLN 1/3",
                LnDensity.Beat1_4 => "NoLN 1/4",
                LnDensity.Beat1_6 => "NoLN 1/6",
                LnDensity.Beat1_8 => "NoLN 1/8",
                _ => "NoLN"
            },
            LnMode.NotesToLn => gap switch
            {
                LnGap.Beat1_1 => "FullLN 1/1",
                LnGap.Beat1_2 => "FullLN 1/2",
                LnGap.Beat1_3 => "FullLN 1/3",
                LnGap.Beat1_4 => "FullLN 1/4",
                LnGap.Beat1_6 => "FullLN 1/6",
                LnGap.Beat1_8 => "FullLN 1/8",
                _ => "FullLN 1/4"
            },
            _ => ""
        };
    }

    public static List<(double TimeMs, double BeatLengthMs)> ParseRedTimingPoints(IEnumerable<string> timingLines)
    {
        var points = new List<(double TimeMs, double BeatLengthMs)>();
        foreach (var line in timingLines)
        {
            if (string.IsNullOrWhiteSpace(line))
                continue;
            var parts = line.Split(',');
            if (parts.Length < 2)
                continue;
            if (!double.TryParse(parts[0], NumberStyles.Float, CultureInfo.InvariantCulture, out var tpTime) ||
                !double.TryParse(parts[1], NumberStyles.Float, CultureInfo.InvariantCulture, out var beatLength))
            {
                continue;
            }
            var uninherited = parts.Length > 6 ? parts[6].Trim() != "0" : beatLength > 0;
            if (uninherited && double.IsFinite(tpTime) && double.IsFinite(beatLength) && beatLength > 0)
                points.Add((tpTime, beatLength));
        }
        points.Sort((a, b) => a.TimeMs.CompareTo(b.TimeMs));
        return points;
    }

    public static double BeatLengthAt(IReadOnlyList<(double TimeMs, double BeatLengthMs)> redPoints, double timeMs)
    {
        if (redPoints.Count == 0)
            return DefaultBeatMs;

        var lo = 0;
        var hi = redPoints.Count;
        while (lo < hi)
        {
            var mid = lo + (hi - lo) / 2;
            if (redPoints[mid].TimeMs <= timeMs)
                lo = mid + 1;
            else
                hi = mid;
        }
        var idx = lo - 1;
        return idx < 0 ? redPoints[0].BeatLengthMs : redPoints[idx].BeatLengthMs;
    }

    public static List<(int StartMs, int EndMs)> ParseBreaks(IEnumerable<string> eventLines)
    {
        var breaks = new List<(int StartMs, int EndMs)>();
        foreach (var line in eventLines)
        {
            var stripped = line.Trim();
            if (string.IsNullOrEmpty(stripped) || stripped.StartsWith("//", StringComparison.Ordinal))
                continue;
            var parts = stripped.Split(',');
            var kind = parts[0].Trim(' ', '_');
            if (kind is "2" or "Break" && parts.Length >= 3 &&
                double.TryParse(parts[1], NumberStyles.Float, CultureInfo.InvariantCulture, out var start) &&
                double.TryParse(parts[2], NumberStyles.Float, CultureInfo.InvariantCulture, out var end))
            {
                breaks.Add(((int)Math.Round(start), (int)Math.Round(end)));
            }
        }
        breaks.Sort((a, b) => a.StartMs.CompareTo(b.StartMs));
        return breaks;
    }

    private sealed class ParsedHitObject
    {
        public int X;
        public int Y;
        public int Time;
        public int Typ;
        public int HitSound;
        public bool IsHold;
        public int? EndTime;
        public string HitSample = "0:0:0:0:";
        public int Col;
        public string Raw = "";
    }

    private static int ColumnFor(int x, int keys)
        => Math.Max(0, Math.Min(keys - 1, (int)Math.Floor(x * (double)keys / 512.0)));

    private static ParsedHitObject? ParseHitObject(string line, int keys)
    {
        if (string.IsNullOrWhiteSpace(line))
            return null;
        var parts = line.Split(',');
        if (parts.Length < 5)
            return null;
        if (!double.TryParse(parts[0], NumberStyles.Float, CultureInfo.InvariantCulture, out var xRaw) ||
            !double.TryParse(parts[1], NumberStyles.Float, CultureInfo.InvariantCulture, out var yRaw) ||
            !double.TryParse(parts[2], NumberStyles.Float, CultureInfo.InvariantCulture, out var tRaw) ||
            !int.TryParse(parts[3], NumberStyles.Integer, CultureInfo.InvariantCulture, out var typ) ||
            !int.TryParse(parts[4], NumberStyles.Integer, CultureInfo.InvariantCulture, out var hitsound))
        {
            return null;
        }

        var x = (int)Math.Round(xRaw);
        var y = (int)Math.Round(yRaw);
        var time = (int)Math.Round(tRaw);
        var isHold = (typ & 128) != 0;
        int? endTime = null;
        var hitSample = "0:0:0:0:";

        if (isHold)
        {
            if (parts.Length > 5 && !string.IsNullOrWhiteSpace(parts[5]))
            {
                var colon = parts[5].IndexOf(':');
                var endPart = colon >= 0 ? parts[5][..colon] : parts[5];
                if (!double.TryParse(endPart, NumberStyles.Float, CultureInfo.InvariantCulture, out var endRaw))
                    return null;
                endTime = (int)Math.Round(endRaw);
                if (colon >= 0 && colon + 1 < parts[5].Length)
                    hitSample = parts[5][(colon + 1)..];
            }
            else
            {
                endTime = time;
            }
        }
        else if (parts.Length > 5 && !string.IsNullOrWhiteSpace(parts[5]))
        {
            hitSample = string.Join(",", parts.Skip(5));
        }

        return new ParsedHitObject
        {
            X = x,
            Y = y,
            Time = time,
            Typ = typ,
            HitSound = hitsound,
            IsHold = isHold,
            EndTime = endTime,
            HitSample = hitSample,
            Col = ColumnFor(x, keys),
            Raw = line
        };
    }

    private static string FormatTap(int x, int y, int time, int typ, int hitsound, string hitSample)
        => $"{x},{y},{time},{typ},{hitsound},{hitSample}";

    private static string FormatHold(int x, int y, int time, int typ, int hitsound, int endTime, string hitSample)
        => $"{x},{y},{time},{typ},{hitsound},{endTime}:{hitSample}";

    private static bool HasClose(List<int> sortedTimes, int target, int minGap = MinNoteGapMs)
    {
        var idx = sortedTimes.BinarySearch(target);
        if (idx >= 0)
            return true;
        idx = ~idx;
        if (idx > 0 && target - sortedTimes[idx - 1] < minGap)
            return true;
        if (idx < sortedTimes.Count && sortedTimes[idx] - target < minGap)
            return true;
        return false;
    }

    private static void InsertSorted(List<int> sortedTimes, int value)
    {
        var idx = sortedTimes.BinarySearch(value);
        if (idx < 0)
            idx = ~idx;
        sortedTimes.Insert(idx, value);
    }

    private static List<string> LnToNotes(
        List<(int OrderIdx, ParsedHitObject Obj)> parsed,
        List<string> passthrough,
        List<(double TimeMs, double BeatLengthMs)> redPoints,
        LnDensity density)
    {
        var occupied = new Dictionary<int, List<int>>();
        foreach (var (_, obj) in parsed)
        {
            if (!occupied.TryGetValue(obj.Col, out var list))
            {
                list = [];
                occupied[obj.Col] = list;
            }
            list.Add(obj.Time);
        }
        foreach (var list in occupied.Values)
            list.Sort();

        var emitted = new List<(int Time, int Col, int Seq, string Line)>();
        var seq = 0;

        foreach (var (_, obj) in parsed)
        {
            if (!obj.IsHold)
            {
                emitted.Add((obj.Time, obj.Col, seq++, obj.Raw));
                continue;
            }

            var headTyp = (obj.Typ & ~128) | 1;
            emitted.Add((obj.Time, obj.Col, seq++, FormatTap(obj.X, obj.Y, obj.Time, headTyp, obj.HitSound, obj.HitSample)));

            if (density == LnDensity.Head || obj.EndTime is not { } end || end <= obj.Time)
                continue;

            var candidates = new List<int>();
            if (density == LnDensity.HeadTail)
            {
                candidates.Add(end);
            }
            else
            {
                var denom = SnapDenominator(density);
                var t = obj.Time + Math.Max(1.0, BeatLengthAt(redPoints, obj.Time) / denom);
                var prevT = obj.Time;
                while ((int)Math.Round(t) <= end + 2)
                {
                    var nt = Math.Min(end, (int)Math.Round(t));
                    if (nt > prevT)
                    {
                        candidates.Add(nt);
                        prevT = nt;
                    }
                    t += Math.Max(1.0, BeatLengthAt(redPoints, t) / denom);
                }
            }

            var colTimes = occupied[obj.Col];
            foreach (var nt in candidates)
            {
                if (HasClose(colTimes, nt))
                    continue;
                InsertSorted(colTimes, nt);
                emitted.Add((nt, obj.Col, seq++, FormatTap(obj.X, obj.Y, nt, 1, 0, "0:0:0:0:")));
            }
        }

        emitted.Sort((a, b) =>
        {
            var c = a.Time.CompareTo(b.Time);
            if (c != 0) return c;
            c = a.Col.CompareTo(b.Col);
            if (c != 0) return c;
            return a.Seq.CompareTo(b.Seq);
        });

        var result = new List<string>(emitted.Count + passthrough.Count);
        foreach (var item in emitted)
            result.Add(item.Line);
        result.AddRange(passthrough);
        return result;
    }

    private static List<string> NotesToLn(
        List<(int OrderIdx, ParsedHitObject Obj)> parsed,
        List<string> passthrough,
        List<(double TimeMs, double BeatLengthMs)> redPoints,
        List<(int StartMs, int EndMs)> breaks,
        LnGap gap)
    {
        var denom = SnapDenominator(gap);
        var byCol = new Dictionary<int, List<(int OrderIdx, ParsedHitObject Obj)>>();
        foreach (var item in parsed)
        {
            if (!byCol.TryGetValue(item.Obj.Col, out var list))
            {
                list = [];
                byCol[item.Obj.Col] = list;
            }
            list.Add(item);
        }

        var emitted = new List<(int Time, int Col, int OrderIdx, string Line)>();
        foreach (var (col, items) in byCol)
        {
            items.Sort((a, b) =>
            {
                var c = a.Obj.Time.CompareTo(b.Obj.Time);
                return c != 0 ? c : a.OrderIdx.CompareTo(b.OrderIdx);
            });

            var prevEnd = double.NegativeInfinity;
            for (var i = 0; i < items.Count; i++)
            {
                var (orderIdx, obj) = items[i];
                if (obj.IsHold)
                {
                    emitted.Add((obj.Time, col, orderIdx, obj.Raw));
                    if (obj.EndTime is { } holdEnd)
                        prevEnd = Math.Max(prevEnd, holdEnd);
                    continue;
                }

                var start = obj.Time;
                if (start <= prevEnd)
                {
                    emitted.Add((start, col, orderIdx, obj.Raw));
                    continue;
                }

                var beatMs = BeatLengthAt(redPoints, start);
                var gapMs = beatMs / denom;
                var end = i + 1 < items.Count
                    ? (int)Math.Round(items[i + 1].Obj.Time - gapMs)
                    : (int)Math.Round(start + beatMs);

                foreach (var (bStart, _) in breaks)
                {
                    if (start < bStart && bStart < end)
                        end = bStart;
                }

                if (end - start >= MinHoldMs)
                {
                    var lnTyp = (obj.Typ & ~3) | 128;
                    emitted.Add((start, col, orderIdx, FormatHold(obj.X, obj.Y, start, lnTyp, obj.HitSound, end, obj.HitSample)));
                    prevEnd = end;
                }
                else
                {
                    emitted.Add((start, col, orderIdx, obj.Raw));
                }
            }
        }

        emitted.Sort((a, b) =>
        {
            var c = a.Time.CompareTo(b.Time);
            if (c != 0) return c;
            c = a.Col.CompareTo(b.Col);
            if (c != 0) return c;
            return a.OrderIdx.CompareTo(b.OrderIdx);
        });

        var result = new List<string>(emitted.Count + passthrough.Count);
        foreach (var item in emitted)
            result.Add(item.Line);
        result.AddRange(passthrough);
        return result;
    }

    public static List<string> TransformHitObjects(
        IReadOnlyList<string> hitLines,
        IReadOnlyList<string> timingLines,
        double keys = 4,
        LnMode mode = LnMode.Off,
        LnDensity density = LnDensity.Head,
        LnGap gap = LnGap.Beat1_4,
        IReadOnlyList<string>? eventLines = null)
    {
        if (mode == LnMode.Off)
            return [.. hitLines];

        var keyCount = Math.Max(1, (int)Math.Round(keys));
        var redPoints = ParseRedTimingPoints(timingLines);
        var breaks = ParseBreaks(eventLines ?? []);

        var parsed = new List<(int OrderIdx, ParsedHitObject Obj)>();
        var passthrough = new List<string>();
        for (var i = 0; i < hitLines.Count; i++)
        {
            var obj = ParseHitObject(hitLines[i], keyCount);
            if (obj is null)
            {
                if (!string.IsNullOrWhiteSpace(hitLines[i]))
                    passthrough.Add(hitLines[i]);
            }
            else
            {
                parsed.Add((i, obj));
            }
        }

        return mode == LnMode.LnToNotes
            ? LnToNotes(parsed, passthrough, redPoints, density)
            : NotesToLn(parsed, passthrough, redPoints, breaks, gap);
    }
}
