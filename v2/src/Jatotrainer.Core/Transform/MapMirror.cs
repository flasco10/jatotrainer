using System.Globalization;
using Jatotrainer.Core.Osu;

namespace Jatotrainer.Core.Transform;

/// <summary>A stretch of the original map's timeline (the same times the section cutter uses). Name, when set,
/// replaces the times in the difficulty name (e.g. a dan's song title).</summary>
public readonly record struct MirrorSection(int StartMs, int EndMs, string? Name = null)
{
    public string Times => $"{SectionCutter.FormatTime(StartMs)}-{SectionCutter.FormatTime(EndMs)}";
    public string Label => string.IsNullOrWhiteSpace(Name) ? Times : Name.Trim();
    /// <summary>What the chip shows: the name with its times, so two sections with one name stay apart.</summary>
    public string ChipText => string.IsNullOrWhiteSpace(Name) ? Times : $"{Name.Trim()} ({Times})";
    public override string ToString() => Label;
}

/// <summary>
/// A lane change to apply: Order null (or a reverse order) = mirror, any other order = that lane order (see
/// <see cref="LaneOrder"/>). No sections = the whole map; otherwise only notes starting in one of the sections.
/// </summary>
public sealed record MirrorRange(IReadOnlyList<MirrorSection>? Sections = null, LaneOrder? Order = null)
{
    public MirrorRange(int startMs, int endMs, LaneOrder? order = null) : this([new MirrorSection(startMs, endMs)], order) { }

    public bool IsMirror => Order is null || Order.IsMirror;
    public string Tag => MapMirror.TagFor(Sections, Order);
    public override string ToString() => $"{Tag}|{Order?.Pattern}";
}

/// <summary>Moves osu!mania columns to new lanes: a mirror (left to right) or any <see cref="LaneOrder"/>.</summary>
public static class MapMirror
{
    public const string Tag = "Mirror";
    public const string LanesTag = "Lanes";

    /// <summary>Gap left before a note when a hold that runs into it has to be shortened (section edges only).</summary>
    public const int HoldGapMs = 30;

    /// <summary>"Mirror", "Lanes 2143", plus " 1:30-2:00" for a section (" 1:30-2:00, 3:10-3:40" for several).</summary>
    public static string TagFor(int? startMs, int? endMs, LaneOrder? order = null)
        => TagFor(Sections(startMs, endMs), order);

    public static string TagFor(IReadOnlyList<MirrorSection>? sections, LaneOrder? order = null)
    {
        var name = order is null || order.IsMirror ? Tag : $"{LanesTag} {order.Pattern}";
        return sections is { Count: > 0 } ? $"{name} {string.Join(", ", sections.OrderBy(s => s.StartMs))}" : name;
    }

    private static MirrorSection[]? Sections(int? startMs, int? endMs)
        => startMs is { } s && endMs is { } e ? [new MirrorSection(s, e)] : null;

    public static int Column(double x, int keys) => Math.Clamp((int)Math.Floor(x * keys / 512.0), 0, keys - 1);

    /// <summary>The x osu! writes for a column: the column's centre.</summary>
    public static int ColumnX(int column, int keys) => (2 * column + 1) * 256 / keys;

    public static int Keys(OsuDocument doc)
    {
        var keysText = OsuFile.GetKv(doc.GetSection("Difficulty"), "CircleSize") ?? "4";
        return double.TryParse(keysText, NumberStyles.Float, CultureInfo.InvariantCulture, out var k) ? (int)Math.Round(k) : 4;
    }

    /// <summary>Mirrors (or reorders, with an order) the document's [HitObjects] in place. Keys come from CircleSize.</summary>
    public static void Apply(OsuDocument doc, int? startMs = null, int? endMs = null, LaneOrder? order = null)
    {
        var keys = Keys(doc);
        var objects = doc.GetSection("HitObjects");
        var mirrored = MirrorObjects(objects, keys, startMs, endMs, order);
        objects.Clear();
        objects.AddRange(mirrored);
    }

    public static List<string> MirrorObjects(
        IEnumerable<string> lines, int keys, int? startMs = null, int? endMs = null, LaneOrder? order = null)
        => MirrorObjects(lines, keys, Sections(startMs, endMs), order);

    /// <summary>A note inside any of the sections moves once, even where sections overlap.</summary>
    public static List<string> MirrorObjects(
        IEnumerable<string> lines, int keys, IReadOnlyList<MirrorSection>? sections, LaneOrder? order = null)
    {
        if (keys < 1 || keys > LaneOrder.MaxKeys)
            throw new ArgumentException($"Can't mirror a {keys}K map.");
        if (order is not null && order.Keys != keys)
            throw new ArgumentException($"The lane order {order.Pattern} is for {order.Keys}K, but this map is {keys}K.");
        var section = sections is { Count: > 0 };
        if (section && sections!.Any(s => s.EndMs <= s.StartMs))
            throw new ArgumentException("The mirror section's end must be after its start.");

        var result = new List<string>();
        foreach (var line in lines)
        {
            var p = line.Split(',');
            if (p.Length < 5 ||
                !double.TryParse(p[0], NumberStyles.Float, CultureInfo.InvariantCulture, out var x) ||
                !double.TryParse(p[2], NumberStyles.Float, CultureInfo.InvariantCulture, out var t) ||
                section && !sections!.Any(s => t >= s.StartMs && t <= s.EndMs))
            {
                result.Add(line);
                continue;
            }
            var column = Column(x, keys);
            var lane = order?.LaneFor(column) ?? keys - 1 - column;
            p[0] = ColumnX(lane, keys).ToString(CultureInfo.InvariantCulture);
            result.Add(string.Join(",", p));
        }
        // Mirroring everything can't make two objects meet; at a section's edges an unmirrored hold can run into a
        // mirrored note (or the other way round), which osu! would show overlapping.
        return section ? TrimOverlappingHolds(result, keys) : result;
    }

    private static List<string> TrimOverlappingHolds(List<string> lines, int keys)
    {
        var objects = new List<(int Index, int Col, double Time, string[] Parts)>();
        for (var i = 0; i < lines.Count; i++)
        {
            var p = lines[i].Split(',');
            if (p.Length >= 6 &&
                double.TryParse(p[0], NumberStyles.Float, CultureInfo.InvariantCulture, out var x) &&
                double.TryParse(p[2], NumberStyles.Float, CultureInfo.InvariantCulture, out var t))
                objects.Add((i, Column(x, keys), t, p));
        }

        foreach (var column in objects.GroupBy(o => o.Col))
        {
            var ordered = column.OrderBy(o => o.Time).ToList();
            for (var i = 0; i + 1 < ordered.Count; i++)
            {
                var (index, _, start, parts) = ordered[i];
                if (!IsHold(parts, out var end) || end < ordered[i + 1].Time)
                    continue;
                var newEnd = (int)Math.Floor(ordered[i + 1].Time - HoldGapMs);
                lines[index] = newEnd > start + HoldGapMs ? WithHoldEnd(parts, newEnd) : AsTap(parts);
            }
        }
        return lines;
    }

    private static bool IsHold(string[] p, out double end)
    {
        end = 0;
        if (!int.TryParse(p[3], NumberStyles.Integer, CultureInfo.InvariantCulture, out var type) || (type & 128) == 0)
            return false;
        var colon = p[5].IndexOf(':');
        return double.TryParse(colon >= 0 ? p[5][..colon] : p[5], NumberStyles.Float, CultureInfo.InvariantCulture, out end);
    }

    private static string WithHoldEnd(string[] p, int end)
    {
        var q = (string[])p.Clone();
        var colon = q[5].IndexOf(':');
        q[5] = end.ToString(CultureInfo.InvariantCulture) + (colon >= 0 ? q[5][colon..] : "");
        return string.Join(",", q);
    }

    private static string AsTap(string[] p)
    {
        var q = (string[])p.Clone();
        var type = int.Parse(q[3], CultureInfo.InvariantCulture);
        q[3] = ((type & ~128) | 1).ToString(CultureInfo.InvariantCulture);
        var colon = q[5].IndexOf(':');
        q[5] = colon >= 0 ? q[5][(colon + 1)..] : "0:0:0:0:";
        return string.Join(",", q);
    }
}
