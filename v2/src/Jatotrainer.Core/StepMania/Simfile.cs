using System.Globalization;
using System.Text;

namespace Jatotrainer.Core.StepMania;

public enum SmNoteType
{
    Tap,
    HoldHead,
    RollHead,
    Tail,
    Mine,
    Lift,
    Fake,
    Keysound,
    Attack
}

public enum SmEventTag
{
    DelayStart,
    DelayEnd,
    Bpm,
    Note,
    StopStart,
    StopEnd,
    WarpEnd
}

public sealed record SmNoteEvent(
    int Column,
    double StartBeat,
    double? TailBeat,
    SmNoteType Kind,
    bool HasKeysound);

public sealed class SmChart
{
    public Dictionary<string, string> Tags { get; } = new(StringComparer.OrdinalIgnoreCase);
    public string NotesRaw { get; set; } = "";

    public string GetTag(string key) => Tags.TryGetValue(key, out var val) ? val : "";
}

public sealed class SmSong
{
    public bool IsSsc { get; set; }
    public Dictionary<string, string> Tags { get; } = new(StringComparer.OrdinalIgnoreCase);
    public List<SmChart> Charts { get; } = new();

    public string GetTag(string key) => Tags.TryGetValue(key, out var val) ? val : "";

    private static readonly string[] SongTagOrder =
    [
        "VERSION", "TITLE", "SUBTITLE", "ARTIST", "TITLETRANSLIT", "SUBTITLETRANSLIT", "ARTISTTRANSLIT",
        "GENRE", "CREDIT", "BANNER", "BACKGROUND", "LYRICSPATH", "CDTITLE", "MUSIC", "OFFSET",
        "SAMPLESTART", "SAMPLELENGTH", "SELECTABLE", "DISPLAYBPM", "BPMS", "STOPS", "DELAYS",
        "WARPS", "TIMESIGNATURES", "TICKCOUNTS", "COMBOS", "SPEEDS", "SCROLLS", "FAKES", "LABELS",
        "BGCHANGES", "FGCHANGES"
    ];

    private static readonly string[] ChartTagOrder =
    [
        "CHARTNAME", "STEPSTYPE", "DESCRIPTION", "CHARTSTYLE", "DIFFICULTY", "METER",
        "RADARVALUES", "CREDIT", "MUSIC", "BPMS", "STOPS", "DELAYS", "WARPS", "OFFSET",
        "TIMESIGNATURES", "SCROLLS", "SPEEDS", "FAKES", "JATOTRAINEROD", "JATOTRAINERHP"
    ];

    private static string EscapeMsd(string value)
        => (value ?? "").Replace("\\", "\\\\", StringComparison.Ordinal)
                        .Replace(":", "\\:", StringComparison.Ordinal)
                        .Replace(";", "\\;", StringComparison.Ordinal)
                        .Replace("#", "\\#", StringComparison.Ordinal);

    public string SerializeSsc()
    {
        var sb = new StringBuilder();
        var written = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        if (!Tags.ContainsKey("VERSION"))
            sb.Append("#VERSION:0.83;\r\n");

        foreach (var key in SongTagOrder)
        {
            if (Tags.TryGetValue(key, out var val) && val is not null)
            {
                sb.Append('#').Append(key).Append(':').Append(EscapeMsd(val)).Append(";\r\n");
                written.Add(key);
            }
        }
        foreach (var kv in Tags)
        {
            if (!written.Contains(kv.Key))
                sb.Append('#').Append(kv.Key).Append(':').Append(EscapeMsd(kv.Value)).Append(";\r\n");
        }

        foreach (var chart in Charts)
        {
            sb.Append("\r\n#NOTEDATA:;\r\n");
            var chartWritten = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var key in ChartTagOrder)
            {
                if (chart.Tags.TryGetValue(key, out var val))
                {
                    sb.Append('#').Append(key).Append(':').Append(EscapeMsd(val)).Append(";\r\n");
                    chartWritten.Add(key);
                }
            }
            foreach (var kv in chart.Tags)
            {
                if (!chartWritten.Contains(kv.Key) &&
                    !kv.Key.Equals("NOTES", StringComparison.OrdinalIgnoreCase) &&
                    !kv.Key.Equals("NOTES2", StringComparison.OrdinalIgnoreCase))
                {
                    sb.Append('#').Append(kv.Key).Append(':').Append(EscapeMsd(kv.Value)).Append(";\r\n");
                }
            }
            sb.Append("#NOTES:\r\n").Append(chart.NotesRaw).Append("\r\n;\r\n");
        }

        return sb.ToString();
    }
}

public static class SmParser
{
    public static SmSong ParseFile(string path)
    {
        var isSsc = Path.GetExtension(path).Equals(".ssc", StringComparison.OrdinalIgnoreCase);
        var text = File.ReadAllText(path, Encoding.UTF8);
        return ParseText(text, isSsc);
    }

    public static SmSong ParseText(string text, bool isSsc)
    {
        var song = new SmSong { IsSsc = isSsc };
        SmChart? currentChart = null;

        foreach (var (tag, parts) in ReadMsdTags(text))
        {
            if (string.IsNullOrEmpty(tag))
                continue;

            var value = parts.Count > 0 ? string.Join(":", parts) : "";

            if (isSsc)
            {
                if (tag.Equals("NOTEDATA", StringComparison.OrdinalIgnoreCase))
                {
                    currentChart = new SmChart();
                    song.Charts.Add(currentChart);
                    continue;
                }

                if (currentChart is null)
                {
                    song.Tags[tag] = value;
                }
                else
                {
                    if (tag.Equals("NOTES", StringComparison.OrdinalIgnoreCase) ||
                        tag.Equals("NOTES2", StringComparison.OrdinalIgnoreCase))
                    {
                        currentChart.NotesRaw = value;
                    }
                    else
                    {
                        currentChart.Tags[tag] = value;
                    }
                }
            }
            else
            {
                if (tag.Equals("NOTES", StringComparison.OrdinalIgnoreCase) && parts.Count >= 6)
                {
                    var chart = new SmChart
                    {
                        NotesRaw = string.Join(":", parts.Skip(5))
                    };
                    chart.Tags["STEPSTYPE"] = parts[0].Trim();
                    chart.Tags["DESCRIPTION"] = parts[1].Trim();
                    chart.Tags["DIFFICULTY"] = parts[2].Trim();
                    chart.Tags["METER"] = parts[3].Trim();
                    chart.Tags["RADARVALUES"] = parts[4].Trim();
                    song.Charts.Add(chart);
                }
                else
                {
                    song.Tags[tag] = value;
                }
            }
        }

        return song;
    }

    private static IEnumerable<(string Tag, List<string> Parts)> ReadMsdTags(string text)
    {
        var i = 0;
        var n = text.Length;

        while (i < n)
        {
            if (i + 1 < n && text[i] == '/' && text[i + 1] == '/')
            {
                while (i < n && text[i] != '\n')
                    i++;
                continue;
            }

            if (text[i] != '#')
            {
                i++;
                continue;
            }

            i++; // skip '#'
            var tagSb = new StringBuilder();
            var sawColon = false;
            var endedEarly = false;

            while (i < n)
            {
                var ch = text[i];
                if (ch == '\\' && i + 1 < n)
                {
                    tagSb.Append(text[i + 1]);
                    i += 2;
                    continue;
                }
                if (ch == ':')
                {
                    sawColon = true;
                    i++;
                    break;
                }
                if (ch == ';')
                {
                    endedEarly = true;
                    i++;
                    break;
                }
                if (ch == '/' && i + 1 < n && text[i + 1] == '/')
                {
                    while (i < n && text[i] != '\n')
                        i++;
                    continue;
                }
                tagSb.Append(ch);
                i++;
            }

            var tagName = tagSb.ToString().Trim();
            if (endedEarly || !sawColon)
            {
                yield return (tagName, []);
                continue;
            }

            var parts = new List<string>();
            var partSb = new StringBuilder();
            while (i < n)
            {
                var ch = text[i];
                if (ch == '\\' && i + 1 < n)
                {
                    partSb.Append(text[i + 1]);
                    i += 2;
                    continue;
                }
                if (ch == '/' && i + 1 < n && text[i + 1] == '/')
                {
                    while (i < n && text[i] != '\n')
                        i++;
                    continue;
                }
                if (ch == ':')
                {
                    parts.Add(partSb.ToString());
                    partSb.Clear();
                    i++;
                    continue;
                }
                if (ch == ';')
                {
                    parts.Add(partSb.ToString());
                    i++;
                    break;
                }
                partSb.Append(ch);
                i++;
            }

            if (parts.Count == 0 && partSb.Length > 0)
                parts.Add(partSb.ToString());

            yield return (tagName, parts);
        }
    }
}

public static class SmNoteData
{
    public const int TicksPerBeat = 48;
    public const int TicksPerMeasure = 192;

    private static readonly int[] Subdivisions = [4, 8, 12, 16, 24, 32, 48, 64, 192];

    public static double RoundToTick(double beat)
        => Math.Round(beat * TicksPerBeat) / TicksPerBeat;

    public static long BeatToTick(double beat)
        => (long)Math.Round(beat * TicksPerBeat);

    public static (int Columns, List<SmNoteEvent> Events) Parse(string notesRaw, bool joinHolds = true)
    {
        var measures = (notesRaw ?? "").Split(',');
        var columns = 0;
        var parsedRows = new List<(double Beat, List<(char Code, bool HasKeysound)> Cols)>();

        for (var mIdx = 0; mIdx < measures.Length; mIdx++)
        {
            var rawLines = measures[mIdx].Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries);
            var cleanRows = new List<List<(char Code, bool HasKeysound)>>();

            foreach (var raw in rawLines)
            {
                var line = raw;
                var commentIdx = line.IndexOf("//", StringComparison.Ordinal);
                if (commentIdx >= 0)
                    line = line[..commentIdx];
                line = line.Trim();
                if (line.Length == 0)
                    continue;

                var tokens = ParseNoteRow(line);
                if (tokens.Count == 0)
                    continue;

                if (columns == 0)
                    columns = tokens.Count;
                if (tokens.Count == columns)
                    cleanRows.Add(tokens);
            }

            if (cleanRows.Count == 0)
                continue;

            for (var rIdx = 0; rIdx < cleanRows.Count; rIdx++)
            {
                var beat = RoundToTick(mIdx * 4.0 + (4.0 * rIdx) / cleanRows.Count);
                parsedRows.Add((beat, cleanRows[rIdx]));
            }
        }

        if (columns == 0)
            columns = 4;

        var events = new List<SmNoteEvent>();
        var activeHolds = new Dictionary<int, int>(); // col -> index in events

        foreach (var (beat, cols) in parsedRows)
        {
            for (var col = 0; col < cols.Count; col++)
            {
                var (code, hasKs) = cols[col];
                if (code == '0' && !hasKs)
                    continue;

                var kind = code switch
                {
                    '1' => SmNoteType.Tap,
                    '2' => SmNoteType.HoldHead,
                    '3' => SmNoteType.Tail,
                    '4' => SmNoteType.RollHead,
                    'M' or 'm' => SmNoteType.Mine,
                    'L' or 'l' => SmNoteType.Lift,
                    'F' or 'f' => SmNoteType.Fake,
                    'K' or 'k' => SmNoteType.Keysound,
                    'A' or 'a' => SmNoteType.Attack,
                    _ => SmNoteType.Tap
                };

                if (joinHolds && kind == SmNoteType.Tail)
                {
                    if (activeHolds.TryGetValue(col, out var headIdx))
                    {
                        var head = events[headIdx];
                        events[headIdx] = head with { TailBeat = beat, HasKeysound = head.HasKeysound || hasKs };
                        activeHolds.Remove(col);
                    }
                    continue;
                }

                if (joinHolds && kind is SmNoteType.HoldHead or SmNoteType.RollHead)
                {
                    activeHolds[col] = events.Count;
                    events.Add(new SmNoteEvent(col, beat, null, kind, hasKs));
                    continue;
                }

                if (code != '0' || hasKs)
                    events.Add(new SmNoteEvent(col, beat, null, kind, hasKs));
            }
        }

        if (joinHolds && activeHolds.Count > 0)
            throw new InvalidOperationException("Orphaned hold head without matching tail.");

        return (columns, events);
    }

    private static List<(char Code, bool HasKeysound)> ParseNoteRow(string row)
    {
        var result = new List<(char, bool)>();
        var i = 0;
        while (i < row.Length)
        {
            var c = row[i];
            if (char.IsWhiteSpace(c))
            {
                i++;
                continue;
            }
            i++;
            var hasKs = false;
            if (i < row.Length && row[i] == '[')
            {
                var close = row.IndexOf(']', i);
                if (close > i)
                {
                    hasKs = true;
                    i = close + 1;
                }
            }
            else if (i < row.Length && row[i] == '{')
            {
                var close = row.IndexOf('}', i);
                if (close > i)
                    i = close + 1;
            }
            result.Add((c, hasKs));
        }
        return result;
    }

    public static string Serialize(IReadOnlyList<(long Tick, int Column, char Code)> notes, int columns)
    {
        if (notes.Count == 0)
            return string.Join("\r\n", Enumerable.Repeat(new string('0', columns), 4));

        var maxTick = notes.Max(n => n.Tick);
        var measureCount = Math.Max(1, (int)(maxTick / TicksPerMeasure) + 1);
        var byMeasure = new Dictionary<int, List<(int LocalTick, int Col, char Code)>>();

        foreach (var (tick, col, code) in notes)
        {
            var m = (int)(tick / TicksPerMeasure);
            var local = (int)(tick % TicksPerMeasure);
            if (!byMeasure.TryGetValue(m, out var list))
            {
                list = [];
                byMeasure[m] = list;
            }
            list.Add((local, col, code));
        }

        var measureStrings = new List<string>(measureCount);
        for (var m = 0; m < measureCount; m++)
        {
            if (!byMeasure.TryGetValue(m, out var list) || list.Count == 0)
            {
                measureStrings.Add(string.Join("\r\n", Enumerable.Repeat(new string('0', columns), 4)));
                continue;
            }

            var sub = Subdivisions.First(s => list.All(n => (n.LocalTick * s) % TicksPerMeasure == 0));
            var grid = new char[sub][];
            for (var r = 0; r < sub; r++)
            {
                grid[r] = new char[columns];
                Array.Fill(grid[r], '0');
            }

            foreach (var (local, col, code) in list)
            {
                var row = (local * sub) / TicksPerMeasure;
                if (row >= 0 && row < sub && col >= 0 && col < columns)
                    grid[row][col] = code;
            }

            var sb = new StringBuilder();
            for (var r = 0; r < sub; r++)
            {
                if (r > 0) sb.Append("\r\n");
                sb.Append(grid[r]);
            }
            measureStrings.Add(sb.ToString());
        }

        return string.Join("\r\n,\r\n", measureStrings);
    }
}

public sealed class SmTimingEngine
{
    private static readonly string[] ChartTimingTags =
    [
        "BPMS", "STOPS", "DELAYS", "WARPS", "TIMESIGNATURES", "SCROLLS", "SPEEDS", "FAKES", "LABELS", "TICKCOUNTS", "COMBOS"
    ];

    public double OffsetSeconds { get; }
    public IReadOnlyList<(double Beat, double Bpm)> Bpms { get; }
    public IReadOnlyList<(double Beat, double Seconds)> Stops { get; }
    public IReadOnlyList<(double Beat, double Seconds)> Delays { get; }
    public IReadOnlyList<(double Beat, double Length)> Warps { get; }
    public IReadOnlyList<(double Beat, double Length)> Fakes { get; }

    private SmTimingEngine(
        double offsetSeconds,
        List<(double Beat, double Bpm)> bpms,
        List<(double Beat, double Seconds)> stops,
        List<(double Beat, double Seconds)> delays,
        List<(double Beat, double Length)> warps,
        List<(double Beat, double Length)> fakes)
    {
        OffsetSeconds = offsetSeconds;
        Bpms = bpms;
        Stops = stops;
        Delays = delays;
        Warps = warps;
        Fakes = fakes;
    }

    public static SmTimingEngine FromSongAndChart(
        SmSong song,
        SmChart chart,
        out Dictionary<string, string> effectiveSource,
        out List<string> warnings)
    {
        warnings = new List<string>();
        var version = double.TryParse(song.GetTag("VERSION"), NumberStyles.Float, CultureInfo.InvariantCulture, out var ver) ? ver : 0.0;
        var ownTiming = song.IsSsc && version >= 0.7 &&
                        ChartTimingTags.Any(t => !string.IsNullOrEmpty(chart.GetTag(t)));

        effectiveSource = new Dictionary<string, string>(ownTiming ? chart.Tags : song.Tags, StringComparer.OrdinalIgnoreCase);
        if (ownTiming && !chart.Tags.ContainsKey("OFFSET") && song.Tags.TryGetValue("OFFSET", out var songOffset))
            effectiveSource["OFFSET"] = songOffset;

        if (!effectiveSource.TryGetValue("BPMS", out var bpmsRaw) || string.IsNullOrWhiteSpace(bpmsRaw))
        {
            effectiveSource["BPMS"] = "0=60";
            warnings.Add("Missing BPM segment uses StepMania's native 60 BPM default");
        }
        else
        {
            var entries = bpmsRaw.Split(',');
            var first = entries[0].Trim().Split('=');
            if (first.Length == 2 &&
                double.TryParse(first[0].Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var firstBeat) &&
                Math.Abs(firstBeat) > 1e-9)
            {
                entries[0] = "0=" + first[1].Trim();
                effectiveSource["BPMS"] = string.Join(",", entries);
            }
        }

        var offset = ParseDouble(effectiveSource.GetValueOrDefault("OFFSET"), 0.0);
        var bpms = ParseBeatValues(effectiveSource.GetValueOrDefault("BPMS"))
            .OrderBy(p => p.Beat)
            .ToList();
        if (bpms.Count == 0 || bpms.Any(b => b.Value <= 0))
            throw new ArgumentException("Nonpositive/legacy negative BPMs are not supported; normalize them to SSC warps first.");

        var stops = ParseBeatValues(effectiveSource.GetValueOrDefault("STOPS"));
        var delays = ParseBeatValues(effectiveSource.GetValueOrDefault("DELAYS"));
        var warps = ParseBeatValues(effectiveSource.GetValueOrDefault("WARPS"));
        var fakes = ParseBeatValues(effectiveSource.GetValueOrDefault("FAKES"));

        return new SmTimingEngine(offset, bpms, stops, delays, warps, fakes);
    }

    public static SmTimingEngine FromSong(SmSong song)
    {
        var chart = song.Charts.FirstOrDefault() ?? new SmChart();
        return FromSongAndChart(song, chart, out _, out _);
    }

    public static List<(double Beat, double Value)> ParseBeatValues(string? raw)
    {
        var result = new List<(double Beat, double Value)>();
        if (string.IsNullOrWhiteSpace(raw))
            return result;

        foreach (var entry in raw.Split(','))
        {
            var trimmed = entry.Trim();
            if (trimmed.Length == 0)
                continue;
            var eq = trimmed.IndexOf('=');
            if (eq <= 0)
                continue;

            var b = ParseDouble(trimmed[..eq], 0.0);
            var v = ParseDouble(trimmed[(eq + 1)..], 0.0);
            result.Add((SmNoteData.RoundToTick(b), v));
        }
        return result;
    }

    private static double ParseDouble(string? raw, double fallback)
        => double.TryParse((raw ?? "").Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var val) && double.IsFinite(val)
            ? val
            : fallback;

    public bool IsHittable(double beat)
    {
        var rounded = SmNoteData.RoundToTick(beat);
        foreach (var (wb, wlen) in Warps)
        {
            if (wlen > 0 && rounded >= wb - 1e-9 && rounded < wb + wlen - 1e-9)
                return false;
        }
        foreach (var (fb, flen) in Fakes)
        {
            if (flen > 0 && rounded >= fb - 1e-9 && rounded < fb + flen - 1e-9)
                return false;
        }
        return true;
    }

    public double BpmAt(double beat)
    {
        var rounded = SmNoteData.RoundToTick(beat);
        var current = Bpms[0].ValueOrDefault();
        foreach (var (b, bpm) in Bpms)
        {
            if (b <= rounded + 1e-9)
                current = bpm;
            else
                break;
        }
        return current;
    }

    public double TimeAt(double targetBeat, SmEventTag tag = SmEventTag.Note)
    {
        targetBeat = SmNoteData.RoundToTick(targetBeat);
        var bpmMap = new Dictionary<double, double>();
        foreach (var (b, bpm) in Bpms)
            bpmMap[b] = bpm;

        var stopMap = new Dictionary<double, double>();
        foreach (var (b, sec) in Stops)
            stopMap[b] = stopMap.GetValueOrDefault(b) + sec;

        var delayMap = new Dictionary<double, double>();
        foreach (var (b, sec) in Delays)
            delayMap[b] = delayMap.GetValueOrDefault(b) + sec;

        var warpMap = new Dictionary<double, double>();
        foreach (var (b, len) in Warps)
        {
            if (len > 0)
                warpMap[b] = Math.Max(warpMap.GetValueOrDefault(b), len);
        }

        var eventBeats = new SortedSet<double>();
        eventBeats.Add(0.0);
        foreach (var b in bpmMap.Keys) eventBeats.Add(b);
        foreach (var b in stopMap.Keys) eventBeats.Add(b);
        foreach (var b in delayMap.Keys) eventBeats.Add(b);
        foreach (var b in warpMap.Keys)
        {
            eventBeats.Add(b);
            eventBeats.Add(SmNoteData.RoundToTick(b + warpMap[b]));
        }
        eventBeats.Add(targetBeat);

        var time = -OffsetSeconds;
        var currBeat = 0.0;
        var currBpm = Bpms[0].Bpm;
        var warpEndBeat = double.NegativeInfinity;

        foreach (var b in eventBeats)
        {
            if (b > currBeat + 1e-9)
            {
                if (warpEndBeat > currBeat + 1e-9)
                {
                    var skippedTo = Math.Min(b, warpEndBeat);
                    currBeat = skippedTo;
                    if (currBeat >= warpEndBeat - 1e-9)
                        warpEndBeat = double.NegativeInfinity;
                }
                if (b > currBeat + 1e-9)
                {
                    time += (b - currBeat) * 60.0 / currBpm;
                    currBeat = b;
                }
            }
            else if (b < currBeat - 1e-9)
            {
                // Target beat is negative (before beat 0)
                continue;
            }

            var isTarget = Math.Abs(b - targetBeat) <= 1e-9;
            var insideActiveWarp = warpEndBeat > b + 1e-9;

            if (isTarget && tag == SmEventTag.DelayStart)
                return time;

            if (!insideActiveWarp && delayMap.TryGetValue(b, out var delaySec))
                time += delaySec;

            if (isTarget && tag == SmEventTag.DelayEnd)
                return time;

            if (bpmMap.TryGetValue(b, out var nextBpm))
                currBpm = nextBpm;

            if (isTarget && (tag == SmEventTag.Bpm || tag == SmEventTag.Note || tag == SmEventTag.StopStart))
                return time;

            if (!insideActiveWarp && stopMap.TryGetValue(b, out var stopSec))
                time += stopSec;

            if (isTarget && tag == SmEventTag.StopEnd)
                return time;

            if (warpMap.TryGetValue(b, out var wlen))
                warpEndBeat = Math.Max(warpEndBeat, SmNoteData.RoundToTick(b + wlen));

            if (isTarget && tag == SmEventTag.WarpEnd)
                return time;
        }

        if (targetBeat < 0.0)
            return -OffsetSeconds + targetBeat * 60.0 / Bpms[0].Bpm;

        return time;
    }
}

internal static class TupleExtensions
{
    public static double ValueOrDefault(this (double Beat, double Bpm) pair) => pair.Bpm;
}
