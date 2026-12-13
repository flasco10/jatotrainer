using System.Globalization;
using Jatotrainer.Core.Difficulty;
using System.IO.Compression;
using System.Text;
using System.Security.Cryptography;
using Jatotrainer.Core.Audio;
using Jatotrainer.Core.Osu;
using Jatotrainer.Core.StepMania;
using Jatotrainer.Core.Transform;
using Jatotrainer.Core.Imaging;

namespace Jatotrainer.Core.Builders;

public enum ConversionDirection
{
    SmToOsu,
    OsuToSm
}

public sealed class ConversionCatalogEntry
{
    public required string Path { get; init; }
    public int ChartIndex { get; init; }
    public string Title { get; init; } = "";
    public string Artist { get; init; } = "Unknown";
    public string Creator { get; init; } = "Unknown";
    public string Pack { get; init; } = "";
    public string Version { get; init; } = "";
    public int Keys { get; init; } = 4;
    public string Format { get; init; } = "";
    public string Meter { get; init; } = "";
    public string? Od { get; init; }
    public int Bpm { get; init; }
}

public sealed class ConversionBatchRequest
{
    public required IReadOnlyList<ConversionCatalogEntry> Entries { get; init; }
    public required string OutputDir { get; init; }
    public ConversionDirection Direction { get; init; } = ConversionDirection.SmToOsu;
    public double Rate { get; init; } = 1.0;
    public bool Pitch { get; init; } = true;
    public double Od { get; init; } = 8.0;
    public double Hp { get; init; } = 5.0;
    public int Meter { get; init; } = 12;
    public bool CorrectTimingDrift { get; init; } = true;
    public bool ExportOgg { get; init; }
    public bool SyncMp3AsWav { get; init; } = true;
    public bool AutoSyncAudio { get; init; } = true;
    public bool StrictSync { get; init; } = true;
    public bool Approximate { get; init; }
    public bool IncludeExternalAssets { get; init; }
    public int MinimumHoldMs { get; init; }
    public bool NormalizeBpm { get; init; }
    public bool SeparatePackSongs { get; init; }
    public bool IncludeMsd { get; init; }
    public string MsdVersion { get; init; } = MsdCalculator.DefaultVersion;
    public string MsdNameTemplate { get; init; } = MsdCalculator.PrefixTemplate;
    public string? FfmpegPath { get; init; }
}

public sealed record ConversionBatchResult(
    List<string> OutputPaths,
    List<string> Warnings,
    List<string> Failures,
    int ConvertedCharts)
{
    public List<string> CollectionPaths { get; } = [];
    public List<string> NewPackages { get; } = [];
}

public sealed record SmToOsuModel(
    ConversionCatalogEntry Entry,
    SmSong Song,
    string AudioPath,
    string? BackgroundPath,
    double PadSeconds,
    int PreviewTimeMs,
    string Version,
    int Keys,
    double Od,
    double Hp,
    List<(int StartMs, int Column, int? EndMs)> Objects,
    List<string> TimingLines,
    List<string> Warnings,
    double SyncErrorMs)
{
    internal string? NormalizationTimingLine { get; init; }
}

public sealed record OsuToSmModel(
    ConversionCatalogEntry Entry,
    SmSong Song,
    SmChart Chart,
    int Keys,
    string Version,
    string AudioPath,
    string? BackgroundPath,
    List<string> Warnings,
    double SyncErrorMs)
{
    internal (double Anchor, double Beat, double Start, double End)? SyncGridMs { get; init; }
}

public static class StepManiaConverter
{
    public static IReadOnlyDictionary<int, string> SupportedStyles { get; } = new Dictionary<int, string>
    {
        [4] = "dance-single",
        [5] = "pump-single",
        [6] = "dance-solo",
        [7] = "kb7-single",
        [8] = "dance-double",
        [10] = "pump-double"
    };

    private static readonly HashSet<string> ImageExts = new(StringComparer.OrdinalIgnoreCase)
    {
        ".png", ".jpg", ".jpeg", ".bmp", ".webp"
    };

    private static readonly HashSet<string> AudioExts = new(StringComparer.OrdinalIgnoreCase)
    {
        ".ogg", ".mp3", ".wav", ".flac"
    };

    public static (List<ConversionCatalogEntry> Items, List<string> Errors) Catalog(
        string sourcePath,
        ConversionDirection direction)
    {
        if (string.IsNullOrWhiteSpace(sourcePath))
            throw new ArgumentException("Choose a chart file or pack folder.");

        var full = Path.GetFullPath(sourcePath);
        if (!File.Exists(full) && !Directory.Exists(full))
            throw new FileNotFoundException("Choose an existing chart or pack folder.", full);

        IEnumerable<string> rawFiles = File.Exists(full)
            ? [full]
            : Directory.EnumerateFiles(full, "*.*", SearchOption.AllDirectories).OrderBy(p => p, StringComparer.OrdinalIgnoreCase);

        var files = direction == ConversionDirection.SmToOsu
            ? rawFiles.Where(p => Path.GetExtension(p).ToLowerInvariant() is ".sm" or ".ssc").ToList()
            : rawFiles.Where(p => Path.GetExtension(p).Equals(".osu", StringComparison.OrdinalIgnoreCase)).ToList();

        var sscNoExt = new HashSet<string>(
            files.Where(p => Path.GetExtension(p).Equals(".ssc", StringComparison.OrdinalIgnoreCase))
                 .Select(p => Path.Combine(Path.GetDirectoryName(p) ?? "", Path.GetFileNameWithoutExtension(p))),
            StringComparer.OrdinalIgnoreCase);

        var items = new List<ConversionCatalogEntry>();
        var errors = new List<string>();

        foreach (var path in files)
        {
            var ext = Path.GetExtension(path).ToLowerInvariant();
            if (ext == ".sm" && sscNoExt.Contains(Path.Combine(Path.GetDirectoryName(path) ?? "", Path.GetFileNameWithoutExtension(path))))
                continue;

            try
            {
                if (direction == ConversionDirection.SmToOsu)
                {
                    var song = SmParser.ParseFile(path);
                    var pack = Path.GetFileName(GetPackDirectory(path));
                    for (var i = 0; i < song.Charts.Count; i++)
                    {
                        var chart = song.Charts[i];
                        var (cols, _) = SmNoteData.Parse(chart.NotesRaw, joinHolds: false);
                        var title = NullIfEmpty(song.GetTag("TITLE")) ?? Path.GetFileNameWithoutExtension(path);
                        var version = NullIfEmpty(song.GetTag("SUBTITLE")) ?? NullIfEmpty(chart.GetTag("DIFFICULTY")) ?? $"Chart {i + 1}";
                        var creator = NullIfEmpty(chart.GetTag("STEPARTIST"))
                                      ?? NullIfEmpty(chart.GetTag("CREDIT"))
                                      ?? NullIfEmpty(song.GetTag("STEPARTIST"))
                                      ?? NullIfEmpty(song.GetTag("CREDIT"))
                                      ?? NullIfEmpty(chart.GetTag("DESCRIPTION"))
                                      ?? "Unknown";

                        items.Add(new ConversionCatalogEntry
                        {
                            Path = Path.GetFullPath(path),
                            ChartIndex = i,
                            Title = title,
                            Artist = NullIfEmpty(song.GetTag("ARTIST")) ?? "Unknown",
                            Creator = creator,
                            Pack = pack,
                            Version = version,
                            Keys = cols,
                            Format = ext[1..].ToUpperInvariant(),
                            Meter = NullIfEmpty(chart.GetTag("METER")) ?? "1"
                        });
                    }
                }
                else
                {
                    var info = OsuFile.ReadHeaderInfo(path);
                    if (info is not null)
                    {
                        items.Add(new ConversionCatalogEntry
                        {
                            Path = info.Path,
                            ChartIndex = 0,
                            Title = info.Title,
                            Artist = info.Artist,
                            Creator = info.Creator,
                            Version = info.Version,
                            Keys = info.Keys,
                            Format = "osu!",
                            Meter = "",
                            Od = info.Od,
                            Bpm = info.Bpm
                        });
                    }
                }
            }
            catch (Exception ex)
            {
                errors.Add($"{Path.GetFileName(path)}: {ex.Message}");
            }
        }

        return (items, errors);
    }

    public static SmToOsuModel BuildSmToOsuModel(
        ConversionCatalogEntry entry,
        double rate = 1.0,
        double od = 8.0,
        double hp = 5.0,
        bool approximate = false,
        bool includeExternalAssets = false,
        int minimumHoldMs = 0,
        bool normalizeBpm = false)
    {
        var song = SmParser.ParseFile(entry.Path);
        if (entry.ChartIndex < 0 || entry.ChartIndex >= song.Charts.Count)
            throw new ArgumentOutOfRangeException(nameof(entry), "Chart index out of range.");

        var chart = song.Charts[entry.ChartIndex];
        var engine = SmTimingEngine.FromSongAndChart(song, chart, out var source, out var warnings);

        var stepType = chart.GetTag("STEPSTYPE");
        if (stepType.Contains("routine", StringComparison.OrdinalIgnoreCase) ||
            stepType.Contains("couple", StringComparison.OrdinalIgnoreCase))
        {
            throw new ArgumentException("Multiplayer routine/couple charts cannot map to one mania player.");
        }

        var (keys, events) = SmNoteData.Parse(chart.NotesRaw, joinHolds: true);
        if (keys is < 1 or > 18)
            throw new ArgumentException($"osu!mania cannot represent {keys} lanes.");

        var counts = new Dictionary<string, int>(StringComparer.Ordinal);
        void CountWarning(string key) => counts[key] = counts.GetValueOrDefault(key) + 1;

        var rawObjects = new List<(double StartSec, int Column, double? EndSec)>();
        foreach (var ev in events)
        {
            if (ev.HasKeysound)
                throw new ArgumentException("Keysounded notes require audio mixing; this chart is unsupported.");

            if (!engine.IsHittable(ev.StartBeat))
            {
                CountWarning("unjudged warp/fake notes omitted");
                continue;
            }

            if (ev.Kind is SmNoteType.Mine or SmNoteType.Fake)
            {
                if (ev.Kind == SmNoteType.Mine && !approximate)
                    throw new ArgumentException("Mines have no mania equivalent; enable gameplay approximations to omit them.");
                CountWarning("mines/fakes omitted");
                continue;
            }

            if (ev.Kind is SmNoteType.Keysound or SmNoteType.Attack)
                throw new ArgumentException("Auto keysounds need audio mixing and cannot be copied as taps.");

            if (ev.Kind is SmNoteType.RollHead or SmNoteType.Lift)
            {
                if (!approximate)
                    throw new ArgumentException("Roll/lift judgments have no mania equivalent; enable gameplay approximations.");
                CountWarning(ev.Kind == SmNoteType.RollHead ? "rolls converted to holds" : "lifts converted to taps");
            }

            var start = engine.TimeAt(ev.StartBeat) / rate;
            double? end = ev.TailBeat is { } tb ? engine.TimeAt(tb) / rate : null;
            if (end is { } tail && IsMiniHold((tail - start) * 1000.0, minimumHoldMs))
            {
                end = null;
                CountWarning("mini LNs converted to taps");
            }
            rawObjects.Add((start, ev.Column, end));
        }

        if (rawObjects.Count == 0)
            throw new ArgumentException("No playable notes in this difficulty.");

        var minStart = rawObjects.Min(o => o.StartSec);
        var pad = Math.Max(0.0, Math.Ceiling(-minStart * 1000.0) / 1000.0);

        var objects = rawObjects.Select(o => (
            StartMs: (int)Math.Round((o.StartSec + pad) * 1000.0),
            o.Column,
            EndMs: o.EndSec is { } es ? (int?)Math.Round((es + pad) * 1000.0) : null
        )).ToList();

        EnsureObjects(objects);

        if (engine.Stops.Count > 0 || engine.Delays.Count > 0 || engine.Warps.Count > 0)
            warnings.Add("Stops/delays/warps baked into note timestamps; mania has no identical native pause/warp scrolling");
        var timingLines = BuildOsuTimingLines(engine, source, rate, pad, approximate, normalizeBpm, warnings,
            out var firstBpmTimingLine);

        var folder = Path.GetDirectoryName(entry.Path) ?? "";
        var music = NullIfEmpty(chart.GetTag("MUSIC")) ?? NullIfEmpty(song.GetTag("MUSIC"));
        if (music is null && Directory.Exists(folder))
        {
            var candidates = Directory.EnumerateFiles(folder)
                .Where(p => AudioExts.Contains(Path.GetExtension(p)))
                .ToList();
            if (candidates.Count == 1)
                music = Path.GetFileName(candidates[0]);
        }

        var audio = SmAssetResolver.Resolve(folder, music, required: true, includeExternalAssets, warnings)
            ?? throw new FileNotFoundException("Chart has no music filename");

        string? background = null;
        var hasArtworkTag = false;
        foreach (var tag in new[] { "BACKGROUND", "JACKET", "BANNER" })
        {
            var name = NullIfEmpty(chart.GetTag(tag)) ?? NullIfEmpty(song.GetTag(tag));
            if (name is null) continue;
            hasArtworkTag = true;
            var asset = SmAssetResolver.Resolve(folder, name, required: false, includeExternalAssets, warnings);
            if (asset is not null && !ImageExts.Contains(Path.GetExtension(asset)))
            {
                warnings.Add($"Non-image {tag} attachment omitted: {name}");
                continue;
            }
            background ??= asset;
        }
        if (!hasArtworkTag)
            background = SmAssetResolver.Resolve(folder, null, required: false, includeExternalAssets, warnings, detectImage: true);
        if (hasArtworkTag && background is null)
            warnings.Add("Background asset missing or skipped; exported without a background");
        if (!string.IsNullOrWhiteSpace(song.GetTag("CDTITLE")))
            warnings.Add("CDTitle omitted; osu!mania export uses a single static background");
        if (!string.IsNullOrWhiteSpace(song.GetTag("BGCHANGES")))
            warnings.Add("Dynamic background events flattened to the static background");

        if (!string.IsNullOrWhiteSpace(song.GetTag("ATTACKS")) || !string.IsNullOrWhiteSpace(chart.GetTag("ATTACKS")))
        {
            if (!approximate)
                throw new ArgumentException("Gameplay attacks require approximations; they cannot be reproduced in mania.");
            warnings.Add("Gameplay attacks omitted");
        }

        var sampleStartRaw = NullIfEmpty(song.GetTag("SAMPLESTART")) ?? "-1";
        var sampleStart = ParseFinite(sampleStartRaw, "SAMPLESTART");
        var preview = sampleStart >= 0 ? (int)Math.Round((sampleStart / rate + pad) * 1000.0) : -1;

        var version = entry.Version;
        if (Math.Abs(rate - 1.0) >= 1e-9)
            version += $" x{RateBuilder.FormatRate(rate)}";

        var effOd = double.TryParse(chart.GetTag("JATOTRAINEROD"), NumberStyles.Float, CultureInfo.InvariantCulture, out var jOd) ? jOd : od;
        var effHp = double.TryParse(chart.GetTag("JATOTRAINERHP"), NumberStyles.Float, CultureInfo.InvariantCulture, out var jHp) ? jHp : hp;
        if (effOd is < 0 or > 10 || effHp is < 0 or > 10)
            throw new ArgumentException("OD/HP must be 0–10.");

        foreach (var kv in counts)
            warnings.Add($"{kv.Value} {kv.Key}");
        if (pad > 0)
            warnings.Add($"Audio padded by {pad:F3}s to preserve notes before music zero");

        return new SmToOsuModel(
            entry,
            song,
            audio,
            background,
            pad,
            preview,
            version,
            keys,
            effOd,
            effHp,
            objects,
            timingLines,
            warnings,
            0.5)
        {
            NormalizationTimingLine = firstBpmTimingLine
        };
    }

    private static List<string> BuildOsuTimingLines(
        SmTimingEngine engine, IReadOnlyDictionary<string, string> source,
        double rate, double pad, bool approximate, bool normalizeBpm, List<string> warnings,
        out string? firstBpmTimingLine)
    {
        firstBpmTimingLine = null;
        var signatures = ParseTimeSignatures(source.GetValueOrDefault("TIMESIGNATURES"));
        int MeterAt(double beat)
        {
            var m = 4;
            foreach (var (sb, num, _) in signatures)
            {
                if (sb <= beat + 1e-9)
                    m = (int)num;
            }
            return Math.Clamp(m, 1, 16);
        }

        var (firstBeat, firstBpm) = engine.Bpms[0];
        var firstTimeMs = (engine.TimeAt(firstBeat, SmEventTag.Bpm) / rate + pad) * 1000.0;
        var firstLine = FormatBpmTimingLine(firstTimeMs, 60000.0 / (firstBpm * rate), MeterAt(firstBeat));

        if (normalizeBpm)
        {
            warnings.Add(NormalizedBpmMessage(firstBpm * rate));
            return [firstLine];
        }

        var redPoints = new Dictionary<double, (double BeatLength, int Meter)>();
        foreach (var (beat, bpm) in engine.Bpms)
        {
            var tMs = (engine.TimeAt(beat, SmEventTag.Bpm) / rate + pad) * 1000.0;
            redPoints[tMs] = (60000.0 / (bpm * rate), MeterAt(beat));
        }

        foreach (var (beat, _) in engine.Stops)
        {
            var tMs = (engine.TimeAt(beat, SmEventTag.StopEnd) / rate + pad) * 1000.0;
            redPoints[tMs] = (60000.0 / (engine.BpmAt(beat) * rate), MeterAt(beat));
        }

        foreach (var (beat, _) in engine.Delays)
        {
            var tMs = (engine.TimeAt(beat, SmEventTag.DelayEnd) / rate + pad) * 1000.0;
            redPoints[tMs] = (60000.0 / (engine.BpmAt(beat) * rate), MeterAt(beat));
        }

        foreach (var (beat, len) in engine.Warps)
        {
            var endBeat = SmNoteData.RoundToTick(beat + len);
            var tMs = (engine.TimeAt(endBeat) / rate + pad) * 1000.0;
            redPoints[tMs] = (60000.0 / (engine.BpmAt(endBeat) * rate), MeterAt(endBeat));
        }

        if (signatures.Any(s => Math.Abs(s.Denom - 4.0) > 1e-6))
            warnings.Add("Time-signature denominator has no direct mania equivalent; barlines may differ");

        foreach (var (sigBeat, _, _) in signatures)
        {
            var b = SmNoteData.RoundToTick(sigBeat);
            var tMs = (engine.TimeAt(b) / rate + pad) * 1000.0;
            redPoints[tMs] = (60000.0 / (engine.BpmAt(b) * rate), MeterAt(b));
        }

        var timingSorted = new List<(double TimeMs, double BeatLength, bool IsBpm, string Line)>();
        foreach (var (t, (bl, m)) in redPoints)
            timingSorted.Add((t, bl, true, FormatBpmTimingLine(t, bl, m)));

        var scrolls = SmTimingEngine.ParseBeatValues(source.GetValueOrDefault("SCROLLS"));
        if (scrolls.Count == 0)
            scrolls.Add((0.0, 1.0));

        var speeds = new List<(double Beat, double Ratio)>();
        var speedsRaw = NullIfEmpty(source.GetValueOrDefault("SPEEDS")) ?? "0=1=0=0";
        foreach (var spEntry in speedsRaw.Split(','))
        {
            if (string.IsNullOrWhiteSpace(spEntry))
                continue;
            var spParts = spEntry.Trim().Split('=');
            if (spParts.Length < 3)
                continue;
            var b = ParseFinite(spParts[0], "speed beat");
            var ratio = ParseFinite(spParts[1], "speed ratio");
            var duration = ParseFinite(spParts[2], "speed duration");
            if (Math.Abs(duration) > 1e-9)
            {
                if (!approximate)
                    throw new ArgumentException("Animated speed ramps have no exact mania SV equivalent; enable approximations.");
                warnings.Add("Animated speed ramp approximated as an instantaneous SV change");
            }
            speeds.Add((SmNoteData.RoundToTick(b), ratio));
        }

        var svBeats = new SortedSet<double>(scrolls.Select(s => s.Beat).Concat(speeds.Select(s => s.Beat)));
        foreach (var beat in svBeats)
        {
            var scroll = scrolls.LastOrDefault(s => s.Beat <= beat + 1e-9).Value;
            if (scrolls.All(s => s.Beat > beat + 1e-9)) scroll = 1.0;

            var speed = speeds.Any(s => s.Beat <= beat + 1e-9)
                ? speeds.Last(s => s.Beat <= beat + 1e-9).Ratio
                : 1.0;

            var svRatio = scroll * speed;
            if (svRatio < 0.1 || svRatio > 10.0)
            {
                if (!approximate)
                    throw new ArgumentException("Zero/reverse/extreme scrolling cannot be preserved in stable mania; enable approximations.");
                warnings.Add("Zero/reverse/extreme scroll multiplier omitted");
                continue;
            }

            var tMs = (engine.TimeAt(beat) / rate + pad) * 1000.0;
            var beatLength = -100.0 / svRatio;
            timingSorted.Add((tMs, beatLength, false,
                string.Format(CultureInfo.InvariantCulture, "{0:F6},{1:F9},4,1,0,100,0,0", tMs, beatLength)));
        }

        timingSorted.Sort((a, b) => a.TimeMs.CompareTo(b.TimeMs));
        if (HasUncompensatedBpmChange(timingSorted))
            firstBpmTimingLine = firstLine;

        return timingSorted.Select(x => x.Line).ToList();
    }

    private static string FormatBpmTimingLine(double timeMs, double beatLength, int meter) =>
        string.Format(CultureInfo.InvariantCulture, "{0:F6},{1:F9},{2},1,0,100,1,0", timeMs, beatLength, meter);

    private static string NormalizedBpmMessage(double bpm) => FormattableString.Invariant(
        $"Normalized to {bpm:0.###} BPM with no SV. Editor snapping and barlines follow the first BPM.");

    private static bool HasUncompensatedBpmChange(
        List<(double TimeMs, double BeatLength, bool IsBpm, string Line)> timing)
    {
        static bool Differs(double a, double b) => Math.Abs(a - b) > Math.Max(a, b) * 1e-6;

        var bpm = 0.0;
        var multiplier = 1.0;
        for (var i = 0; i < timing.Count;)
        {
            var time = Math.Round(timing[i].TimeMs, 6);
            double? nextBpm = null;
            double? nextMultiplier = null;
            // A red line resets SV to 1×. A green line at the same timestamp overrides that reset.
            do
            {
                var point = timing[i++];
                if (point.IsBpm)
                    nextBpm = 60000.0 / point.BeatLength;
                else
                    nextMultiplier = -100.0 / point.BeatLength;
            }
            while (i < timing.Count && Math.Round(timing[i].TimeMs, 6) == time);

            if (nextBpm is { } changedBpm)
            {
                var changedMultiplier = nextMultiplier ?? 1.0;
                if (bpm > 0 && Differs(bpm, changedBpm) &&
                    Differs(bpm * multiplier, changedBpm * changedMultiplier))
                    return true;

                bpm = changedBpm;
                multiplier = changedMultiplier;
            }
            else if (nextMultiplier is { } sv)
            {
                multiplier = sv;
            }
        }

        return false;
    }

    // Score common subdivisions from distinct note rows in the new section.
    // Chord size should have no effect on which grid is chosen.
    private static double? LocalBoundary(double beat, double beatLength, double start,
        double end, List<double> times)
    {
        var first = UpperBound(times, start - 0.000001);
        var rows = new List<long>();
        for (int j = first; j < times.Count && times[j] < end && rows.Count < 64; j++)
        {
            var local = (times[j] - start) / beatLength;
            var tick = SmNoteData.BeatToTick(local);
            if (Math.Abs(local - tick / 48.0) * beatLength <= 0.0011) rows.Add(tick);
        }
        var original = SmNoteData.RoundToTick(beat);
        if (rows.Count < 4) return null;
        // Retain precisely timed eighth-beat and triplet subdivisions.
        var boundaryTick = SmNoteData.BeatToTick(original);
        if ((boundaryTick % 6 == 0 || boundaryTick % 8 == 0) && Math.Abs(original - beat) * beatLength <= 0.001001)
            return original;
        foreach (var step in new[] { 12, 6, 4, 3 })
        {
            if (rows.Count(t => t % step == 0) < rows.Count * 0.8) continue;
            var candidate = Math.Round(beat * 48 / step) * step / 48;
            if (Math.Abs(candidate - beat) * beatLength <= 0.060) return candidate;
        }
        return null;
    }

    private static bool MapLocalSections(List<(double TimeSec, double Bpm, int Meter)> points,
        List<(double StartSec, int Column, double? EndSec)> notes,
        SortedDictionary<double, (double Bpm, int Meter)> grid)
    {
        var times = new SortedSet<double>();
        foreach (var note in notes)
        {
            times.Add(note.StartSec);
            if (note.EndSec is double tail) times.Add(tail);
        }
        var rows = times.ToList();
        var mapped = new SortedDictionary<double, (double Bpm, int Meter)>();
        double beat = 0;
        double clock = points[0].TimeSec;
        bool changed = false;
        bool realignedPickup = false;
        double previousSpan = 0;
        mapped[0] = (points[0].Bpm, points[0].Meter);
        for (int i = 1; i < points.Count; i++)
        {
            var previous = points[i - 1];
            var current = points[i];
            var length = 60 / previous.Bpm;
            var exact = beat + (current.TimeSec - clock) / length;
            var nearest = SmNoteData.RoundToTick(exact);
            var boundary = nearest;
            bool supported = false;
            if (Math.Abs(previous.Bpm - current.Bpm) < 1e-7)
            {
                var end = i + 1 < points.Count ? points[i + 1].TimeSec : double.PositiveInfinity;
                var local = LocalBoundary(exact, length, current.TimeSec, end, rows);
                supported = local.HasValue;
                boundary = local ?? nearest;
                // Resolve ambiguous boundaries when consecutive phrases have
                // the same length and the new section supports that subdivision.
                var repeated = beat + previousSpan;
                if (previousSpan >= 4 && boundary != nearest && Math.Abs(repeated - exact) < 0.15 &&
                    Math.Abs(previous.Bpm - points[i - 2].Bpm) < 1e-7)
                    boundary = repeated;
            }

            // Fit the timing difference inside the last gap. Both endpoints
            // keep their timestamps and subsequent notes use the new local clock.
            var index = UpperBound(rows, current.TimeSec - 0.000001) - 1;
            var last = index < 0 ? beat : Math.Max(beat, SmNoteData.RoundToTick(beat + (rows[index] - clock) / length));
            var lastTime = clock + (last - beat) * length;
            var gap = current.TimeSec - lastTime;
            // A pickup can already be on the next clock before the red line.
            // Move the bridge into the earlier gap, keeping the pickup together.
            var followsPickup = realignedPickup;
            realignedPickup = false;
            if (supported && index >= 2 && rows[index - 2] > clock &&
                Math.Abs(exact - Math.Round(exact)) > 0.25 &&
                Math.Abs((current.TimeSec - rows[index]) / length - .25) * length < .003 &&
                Math.Abs((current.TimeSec - rows[index - 1]) / length - .5) * length < .003)
            {
                var target = Math.Round(exact);
                var prior = SmNoteData.RoundToTick(beat + (rows[index - 2] - clock) / length);
                var priorTime = clock + (prior - beat) * length;
                var duration = rows[index - 1] - priorTime;
                var span = target - .5 - prior;
                if (duration > .4 * length && span * length > .5 * duration && span * length < 2 * duration)
                {
                    mapped[prior] = (60 * span / duration, previous.Meter);
                    last = target - .5;
                    lastTime = rows[index - 1];
                    gap = current.TimeSec - lastTime;
                    boundary = target;
                    realignedPickup = true;
                    changed = true;
                    mapped[last] = (30 / gap, previous.Meter);
                    clock = current.TimeSec - (boundary - beat) * length;
                }
            }
            else if (followsPickup && supported && gap >= 1.5 * length &&
                     Math.Abs(exact - Math.Round(exact)) > .45)
                boundary = Math.Round(exact);
            if (boundary <= last || (boundary - last) * length < gap * 0.5 || (boundary - last) * length > gap * 2.2)
                boundary = nearest;
            if (boundary <= beat) return false;
            var predicted = clock + (boundary - beat) * length;
            if (boundary > last && gap > 0 && supported && Math.Abs(predicted - current.TimeSec) > 0.001001)
            {
                mapped[last] = (60 * (boundary - last) / gap, previous.Meter);
                clock = current.TimeSec;
                changed = true;
            }
            else clock = predicted;
            previousSpan = boundary - beat;
            beat = boundary;
            mapped[beat] = (current.Bpm, current.Meter);
        }
        if (!changed) return false;
        grid.Clear();
        foreach (var entry in mapped) grid.Add(entry.Key, entry.Value);
        return true;
    }

    private static bool TryAlignSections(
        List<(double TimeSec, double Bpm, int Meter)> points, double[] beats)
    {
        var repaired = false;
        double drift = 0;
        for (int i = 1; i < points.Count; i++)
        {
            var previous = points[i - 1];
            var current = points[i];
            var beatMs = 60000 / previous.Bpm;
            var elapsed = (current.TimeSec - previous.TimeSec) * 1000;
            var span = SmNoteData.RoundToTick(elapsed / beatMs);
            var whole = Math.Round(elapsed / beatMs);
            // Keep deliberate fractional boundaries, including genuine 96ths,
            // when the timestamp fits that tick at osu!'s millisecond precision.
            if (Math.Abs(elapsed - span * beatMs) > 1.001)
            {
                var error = Math.Abs(elapsed - whole * beatMs);
                if (Math.Abs(current.Bpm - previous.Bpm) > 1e-7 || current.Meter != previous.Meter ||
                    whole < 1 || error > Math.Min(10, beatMs / 24) ||
                    Math.Abs(beats[i - 1] + whole - Math.Round(beats[i - 1] + whole)) > 1e-7 ||
                    i + 1 >= points.Count) return false;

                // Require a following section that independently confirms the grid.
                var next = (points[i + 1].TimeSec - current.TimeSec) * 1000;
                if (next < 4 * beatMs - 1.001 || Math.Abs(next - Math.Round(next / beatMs) * beatMs) > 1.001)
                    return false;
                span = whole;
                repaired = true;
            }
            drift += span * beatMs - elapsed;
            if (span <= 0 || Math.Abs(drift) > 15) return false;
            beats[i] = beats[i - 1] + span;
        }
        return repaired;
    }

    public static OsuToSmModel BuildOsuToSmModel(
        ConversionCatalogEntry entry,
        double rate = 1.0,
        bool strict = true,
        int meter = 12,
        bool approximate = false,
        int minimumHoldMs = 0,
        bool correctTimingDrift = true)
        => BuildOsuModelAsync(entry, rate, strict, meter, approximate, minimumHoldMs,
            correctTimingDrift, null, default).GetAwaiter().GetResult();

    private static async Task<OsuToSmModel> BuildOsuModelAsync(ConversionCatalogEntry entry,
        double rate, bool strict, int meter, bool approximate, int minimumHoldMs,
        bool correctTimingDrift, BeatSync? sync, CancellationToken ct)
    {
        var doc = OsuFile.Parse(entry.Path);
        var general = doc.GetSection("General");
        var md = doc.GetSection("Metadata");
        var diff = doc.GetSection("Difficulty");

        var keys = (int)ParseFinite(OsuFile.GetKv(diff, "CircleSize") ?? "4", "CircleSize");
        if (!SupportedStyles.TryGetValue(keys, out var stepsType))
            throw new ArgumentException($"{keys}K has no supported standard StepMania style (4/5/6/7/8/10K supported).");

        var red = new SortedDictionary<double, (double Bpm, int Meter)>();
        var sv = new List<(double TimeSec, double Ratio)>();
        var warnings = new List<string>();

        foreach (var raw in doc.GetSection("TimingPoints"))
        {
            if (string.IsNullOrWhiteSpace(raw) || raw.TrimStart().StartsWith("//", StringComparison.Ordinal))
                continue;

            var fields = raw.Split(',');
            var t = ParseFinite(fields[0], "timing time") / 1000.0;
            var length = ParseFinite(fields[1], "timing length");
            var inherited = fields.Length > 6 ? fields[6].Trim() == "0" : length < 0;
            if (inherited)
            {
                if (length < 0)
                    sv.Add((t, -100.0 / length));
            }
            else
            {
                if (length <= 0)
                    throw new ArgumentException("Invalid osu! BPM timing point.");
                var sigMeter = fields.Length > 2 && int.TryParse(fields[2].Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var m) && m > 0 ? m : 4;
                red[t] = (60000.0 / length, sigMeter);
            }
        }

        if (red.Count == 0)
            throw new ArgumentException("Chart has no BPM timing points.");

        var points = red.Select(kv => (TimeSec: kv.Key, kv.Value.Bpm, kv.Value.Meter)).ToList();
        var rawNotes = new List<(double StartSec, int Column, double? EndSec)>();
        var miniHolds = 0;

        foreach (var rawLine in doc.GetSection("HitObjects"))
        {
            if (string.IsNullOrWhiteSpace(rawLine))
                continue;

            var p = rawLine.Split(',');
            var t = ParseFinite(p[2], "object time") / 1000.0;
            var kind = int.Parse(p[3].Trim(), CultureInfo.InvariantCulture);
            var col = Math.Clamp((int)Math.Floor(ParseFinite(p[0], "x") * keys / 512.0), 0, keys - 1);

            double? endSec = null;
            if ((kind & 128) != 0)
            {
                var headSplit = p[5].Split(':', 2);
                endSec = ParseFinite(headSplit[0], "hold end") / 1000.0;
            }
            else if ((kind & 1) == 0)
            {
                throw new ArgumentException("Only mania tap and hold objects are supported.");
            }

            var sampleStr = (kind & 128) != 0 ? (p[5].Split(':', 2).ElementAtOrDefault(1) ?? "") : p[^1];
            var sampleParts = sampleStr.Split(':', 5);
            if (sampleParts.Length == 5 && !string.IsNullOrWhiteSpace(sampleParts[4]))
            {
                if (!approximate)
                    throw new ArgumentException("Custom hitsound files cannot be preserved as StepMania notes without keysound mixing.");
                warnings.Add("Custom hitsound attachment omitted");
            }

            if (endSec is { } tail && IsMiniHold((tail - t) * 1000.0 / rate, minimumHoldMs))
            {
                endSec = null;
                miniHolds++;
            }
            rawNotes.Add((t, col, endSec));
        }

        if (miniHolds > 0)
            warnings.Add($"Mini LNs converted to taps: {miniHolds}");

        if (rawNotes.Count == 0)
            throw new ArgumentException("Empty chart.");

        var folder = Path.GetDirectoryName(entry.Path) ?? "";
        var audio = ResolveAsset(folder, OsuFile.GetKv(general, "AudioFilename"), required: true)
            ?? throw new FileNotFoundException("Missing audio attachment.");
        var anchor = points[0].TimeSec;
        var firstLen = 60.0 / points[0].Bpm;
        var minNoteTime = rawNotes.Min(n => n.StartSec);
        if (minNoteTime < anchor)
            anchor -= Math.Ceiling((anchor - minNoteTime) / (4.0 * firstLen)) * 4.0 * firstLen;

        // A pickup extends the first timing section by whole measures.
        // It does not introduce an additional red line.
        points[0] = (anchor, points[0].Bpm, points[0].Meter);
        var beats = new List<double>(points.Count) { 0.0 };
        for (var i = 1; i < points.Count; i++)
            beats.Add(beats[^1] + (points[i].TimeSec - points[i - 1].TimeSec) * points[i - 1].Bpm / 60.0);

        // Repeated red lines can restart the same beat clock a fraction of a
        // millisecond early. Snap against each local clock, then play one grid.
        var localStarts = points.Select(p => p.TimeSec).ToList();
        var localBeats = new double[points.Count];
        var steady = correctTimingDrift && points.Count > 1 &&
            points.All(p => Math.Abs(p.Bpm - points[0].Bpm) < 1e-7 && p.Meter == points[0].Meter);
        var repair = steady;
        for (var i = 1; repair && i < points.Count; i++)
        {
            var duration = localStarts[i] - localStarts[i - 1];
            var count = Math.Round(duration / firstLen);
            localBeats[i] = localBeats[i - 1] + count;
            repair = count >= 1 && Math.Abs(duration - count * firstLen) <= 0.001001 &&
                Math.Abs(localStarts[i] - anchor - localBeats[i] * firstLen) <= 0.015;
        }
        // Some maps restart the beat clock after an intro. Later points can
        // include fractional beats, so fit them to the new origin directly.
        double? verifiedAnchor = null;
        if (!repair && steady && sync != null && Math.Abs(rate - 1) < 1e-9)
        {
            var firstBeat = Math.Round(beats[1]);
            var laterAnchor = localStarts[1] - firstBeat * firstLen;
            var jump = Math.Abs(laterAnchor - anchor);
            var candidate = jump >= 0.012 && jump <= Math.Min(0.060, firstLen * 0.1);
            for (int i = 1; candidate && i < points.Count; i++)
            {
                var at = (localStarts[i] - laterAnchor) / firstLen;
                localBeats[i] = Math.Round(at * 4) / 4;
                candidate = localBeats[i] > localBeats[i - 1] &&
                    Math.Abs(at - localBeats[i]) * firstLen <= 0.001001;
            }
            if (candidate)
            {
                try
                {
                    var shift = await sync.CheckResetAsync(audio, laterAnchor * 1000, firstLen * 1000,
                        minNoteTime * 1000, localStarts[1] * 1000, rawNotes.Max(n => n.EndSec ?? n.StartSec) * 1000, ct);
                    if (shift.HasValue)
                    {
                        repair = true;
                        verifiedAnchor = laterAnchor + shift.Value / 1000.0;
                        warnings.Add($"Audio confirmed a continuous beat across the reset at beat {firstBeat}. " +
                            $"Opening adjusted by {(verifiedAnchor.Value - anchor) * 1000:F1} ms, later section by {shift.Value} ms.");
                    }
                }
                catch (Exception ex) when (ex is IOException or System.ComponentModel.Win32Exception or UnauthorizedAccessException)
                {
                    warnings.Add($"Timing reset kept. {ex.Message}");
                }
            }
        }

        // Repeated same-tempo resets can occur between beats. Fit each
        // against the original clock, never the preceding rounded position.
        if (!repair && steady && sync != null && points.Count >= 3 && Math.Abs(rate - 1) < 1e-9)
        {
            var candidate = true;
            for (int i = 1; i < points.Count; i++)
            {
                localBeats[i] = Math.Round(beats[i] * 4) / 4;
                if (localBeats[i] <= localBeats[i - 1] ||
                    Math.Abs(beats[i] - localBeats[i]) * firstLen > Math.Min(0.015, firstLen / 16))
                {
                    candidate = false;
                    break;
                }
            }
            if (candidate)
            {
                try
                {
                    var shift = await sync.CheckRepeatedGridAsync(audio, anchor * 1000, firstLen * 1000,
                        minNoteTime * 1000, rawNotes.Max(n => n.EndSec ?? n.StartSec) * 1000, localBeats, ct);
                    if (shift.HasValue)
                    {
                        repair = true;
                        verifiedAnchor = anchor + shift.Value / 1000.0;
                        warnings.Add($"Aligned {points.Count} same-BPM sections on one audio grid. Offset adjustment {shift.Value} ms.");
                    }
                }
                catch (Exception ex) when (ex is IOException or System.ComponentModel.Win32Exception or UnauthorizedAccessException)
                {
                    warnings.Add($"Timing resets kept. {ex.Message}");
                }
            }
        }

        // A small phase reset inside a multi-tempo song must not change the
        // tick origin of every subsequent BPM, meter and scroll event.
        var sectionRepair = correctTimingDrift && !steady && points.Count > 2 &&
            TryAlignSections(points, localBeats);
        var sectionTimes = new double[points.Count];
        if (sectionRepair)
        {
            sectionTimes[0] = anchor;
            for (int i = 1; i < points.Count; i++)
            {
                beats[i] = localBeats[i];
                sectionTimes[i] = sectionTimes[i - 1] + (beats[i] - beats[i - 1]) * 60 / points[i - 1].Bpm;
            }
            warnings.Add("Aligned a same-BPM reset using local timing. Tempo and meter changes preserved.");
            if (sync != null && Math.Abs(rate - 1) < 1e-9)
            {
                try
                {
                    var sections = points.Select((p, i) => (sectionTimes[i] * 1000, 60000 / p.Bpm,
                        (i + 1 < points.Count ? sectionTimes[i + 1] : rawNotes[^1].StartSec) * 1000)).ToList();
                    var shift = await sync.FindSectionShiftAsync(audio, sections, ct);
                    if (shift != 0)
                    {
                        verifiedAnchor = anchor + shift / 1000.0;
                        warnings.Add($"Audio sync adjusted the aligned grid by {shift:+0;-0} ms.");
                    }
                }
                catch (Exception ex) when (ex is IOException or System.ComponentModel.Win32Exception or UnauthorizedAccessException)
                {
                    warnings.Add($"Audio sync skipped. {ex.Message}");
                }
            }
        }

        double CorrectTime(double time)
        {
            if (!repair && !sectionRepair) return time;
            var i = Math.Max(0, UpperBound(localStarts, time) - 1);
            var origin = sectionRepair ? sectionTimes[i] : anchor + localBeats[i] * firstLen;
            return origin + (time - localStarts[i]);
        }
        if (repair)
        {
            var drift = (anchor + localBeats[^1] * firstLen - localStarts[^1]) * 1000;
            if (verifiedAnchor == null) warnings.Add($"Consolidated {points.Count} same-tempo timing points. Final grid adjustment {drift:+0.00;-0.00;0} ms.");
            points.RemoveRange(1, points.Count - 1);
        }

        var gridMap = new SortedDictionary<double, (double Bpm, int Meter)>();
        for (var i = 0; i < points.Count; i++)
            gridMap[SmNoteData.RoundToTick(beats[i])] = (points[i].Bpm, points[i].Meter);

        var localGrid = correctTimingDrift && !repair && !sectionRepair &&
            points.Zip(points.Skip(1)).Any(pair => Math.Abs(pair.First.Bpm - pair.Second.Bpm) < 1e-7) &&
            MapLocalSections(points, rawNotes, gridMap);
        if (localGrid)
            warnings.Add("Used local note grids and short tempo adjustments between rows to preserve reset timing.");

        var grid = gridMap.Select(kv => (TickBeat: kv.Key, kv.Value.Bpm, kv.Value.Meter)).ToList();
        var gridTimes = new List<double>(grid.Count) { anchor };
        for (var i = 1; i < grid.Count; i++)
            gridTimes.Add(gridTimes[^1] + (grid[i].TickBeat - grid[i - 1].TickBeat) * 60.0 / grid[i - 1].Bpm);

        double BeatAt(double tSec)
        {
            var idx = UpperBound(gridTimes, tSec) - 1;
            idx = Math.Max(0, idx);
            var (tickBeat, bpm, _) = grid[idx];
            return SmNoteData.RoundToTick(tickBeat + (tSec - gridTimes[idx]) * bpm / 60.0);
        }

        var song = new SmSong { IsSsc = true };
        song.Tags["VERSION"] = "0.83";
        song.Tags["TITLE"] = NullIfEmpty(OsuFile.GetKv(md, "TitleUnicode")) ?? NullIfEmpty(OsuFile.GetKv(md, "Title")) ?? entry.Title;
        song.Tags["TITLETRANSLIT"] = NullIfEmpty(OsuFile.GetKv(md, "Title")) ?? "";
        song.Tags["ARTIST"] = OsuFile.GetKv(md, "ArtistUnicode") ?? OsuFile.GetKv(md, "Artist") ?? entry.Artist;
        song.Tags["ARTISTTRANSLIT"] = OsuFile.GetKv(md, "Artist") ?? entry.Artist;
        song.Tags["ORIGIN"] = OsuFile.GetKv(md, "Source") ?? "";
        var subtitle = OsuFile.GetKv(md, "Version") ?? entry.Version;
        if (Math.Abs(rate - 1.0) >= 1e-9)
            subtitle += $" x{RateBuilder.FormatRate(rate)}";
        song.Tags["SUBTITLE"] = subtitle;
        song.Tags["CREDIT"] = OsuFile.GetKv(md, "Creator") ?? entry.Creator;
        song.Tags["OFFSET"] = (-anchor / rate).ToString("F9", CultureInfo.InvariantCulture);

        var prevMs = ParseFinite(OsuFile.GetKv(general, "PreviewTime") ?? "-1", "PreviewTime") / 1000.0;
        song.Tags["SAMPLESTART"] = Math.Max(0.0, prevMs / rate).ToString("F6", CultureInfo.InvariantCulture);
        song.Tags["SAMPLELENGTH"] = (12.0 / rate).ToString("F6", CultureInfo.InvariantCulture);
        song.Tags["BPMS"] = string.Join(",", grid.Select(g =>
            string.Format(CultureInfo.InvariantCulture, "{0:G}={1:F9}", g.TickBeat, g.Bpm * rate)));
        song.Tags["TIMESIGNATURES"] = string.Join(",", grid.Where((g, i) => !localGrid || i == 0 || g.Meter != grid[i - 1].Meter).Select(g =>
            string.Format(CultureInfo.InvariantCulture, "{0:G}={1}=4", g.TickBeat, g.Meter)));
        song.Tags["SCROLLS"] = sv.Count > 0
            ? string.Join(",", sv.Select(s => string.Format(CultureInfo.InvariantCulture, "{0:G}={1:F9}", BeatAt(CorrectTime(s.TimeSec)), s.Ratio)))
            : "0=1";

        var noteEvents = new List<(long Tick, int Col, char Code)>();
        var taken = new HashSet<(long Tick, int Col)>();
        var pairs = new List<(double Beat, double OrigTimeSec)>();

        foreach (var (tSec, col, endSec) in rawNotes)
        {
            var headBeat = BeatAt(CorrectTime(tSec));
            var headTick = SmNoteData.BeatToTick(headBeat);
            if (!taken.Add((headTick, col)))
                throw new ArgumentException("StepMania tick quantization collides notes in one lane; cannot preserve the chart.");

            noteEvents.Add((headTick, col, endSec is not null ? '2' : '1'));
            pairs.Add((headBeat, tSec));

            if (endSec is { } es)
            {
                var tailBeat = BeatAt(CorrectTime(es));
                var tailTick = SmNoteData.BeatToTick(tailBeat);
                if (!taken.Add((tailTick, col)))
                    throw new ArgumentException("StepMania tick quantization collides notes in one lane; cannot preserve the chart.");
                if (tailBeat <= headBeat + 1e-9)
                    throw new ArgumentException("Hold becomes zero length on StepMania tick grid.");
                noteEvents.Add((tailTick, col, '3'));
                pairs.Add((tailBeat, es));
            }
        }

        var smChart = new SmChart();
        smChart.Tags["STEPSTYPE"] = stepsType;
        smChart.Tags["CHARTNAME"] = subtitle;
        smChart.Tags["DESCRIPTION"] = subtitle;
        smChart.Tags["CREDIT"] = song.Tags["CREDIT"];
        smChart.Tags["DIFFICULTY"] = "Edit";
        smChart.Tags["METER"] = meter.ToString(CultureInfo.InvariantCulture);
        smChart.Tags["JATOTRAINEROD"] = OsuFile.GetKv(diff, "OverallDifficulty") ?? "8";
        smChart.Tags["JATOTRAINERHP"] = OsuFile.GetKv(diff, "HPDrainRate") ?? "5";
        smChart.NotesRaw = SmNoteData.Serialize(noteEvents, keys);
        song.Charts.Add(smChart);

        var checkEngine = SmTimingEngine.FromSong(song);
        var errorMs = pairs.Max(p =>
        {
            var rendered = checkEngine.TimeAt(p.Beat);
            if (!repair && !sectionRepair) return Math.Abs(rendered - p.OrigTimeSec / rate) * 1000;
            // Compare on the original local clock at osu!'s whole-ms resolution.
            // Deliberate drift and audio corrections are reported separately.
            var localMs = (rendered * rate - (CorrectTime(p.OrigTimeSec) - p.OrigTimeSec)) * 1000;
            return Math.Abs(Math.Round(localMs) - Math.Round(p.OrigTimeSec * 1000)) / rate;
        });
        if (strict && errorMs > 2.0 + 1e-6)
            throw new ArgumentException($"StepMania tick grid would shift judgments by up to {errorMs:F3} ms; turn off Strict sync to export with this measured deviation.");
        if (errorMs > 0.5)
            warnings.Add($"StepMania tick-grid sync deviation up to {errorMs:F3} ms");
        if (sv.Count > 0)
            warnings.Add("Mania SV exported as StepMania SCROLLS; appearance also depends on the player speed mod");
        if (doc.GetSection("Events").Any(l => l.StartsWith("1,", StringComparison.Ordinal) ||
                                              l.StartsWith("Video,", StringComparison.OrdinalIgnoreCase) ||
                                              l.StartsWith("Sprite,", StringComparison.OrdinalIgnoreCase) ||
                                              l.StartsWith("Animation,", StringComparison.OrdinalIgnoreCase)))
        {
            warnings.Add("Video/storyboard flattened to a static background");
        }

        var bg = OsuFile.FindBackgroundPath(entry.Path);

        // Strict sync checks the local snap error before the intentional offset.
        if (verifiedAnchor.HasValue)
            song.Tags["OFFSET"] = (-verifiedAnchor.Value / rate).ToString("F9", CultureInfo.InvariantCulture);

        // Only use genuine tempo changes as evidence, never synthetic bridges.
        // Apply after quantization so a clock correction cannot change note rows.
        if (sync != null && !verifiedAnchor.HasValue && Math.Abs(rate - 1) < 1e-9 &&
            points.Count >= 3 && points.Any(p => Math.Abs(p.Bpm - points[0].Bpm) > 1e-7))
        {
            try
            {
                var endMs = rawNotes.Max(n => n.EndSec ?? n.StartSec) * 1000;
                var sections = points.Select((p, i) => (p.TimeSec * 1000, 60000 / p.Bpm,
                    i + 1 < points.Count ? points[i + 1].TimeSec * 1000 : endMs)).ToList();
                var match = await sync.FindTransitionAsync(audio, sections, ct);
                if (match is { } correction)
                {
                    var point = points[correction.Index];
                    var index = gridTimes.FindIndex(t => Math.Abs(t - point.TimeSec) <= .001001);
                    if (index > 0 && Math.Abs(point.Bpm - points[correction.Index - 1].Bpm) > 1e-7)
                    {
                        var boundary = grid[index].TickBeat;
                        var previous = grid[index - 1];
                        var last = pairs.Where(p => p.Beat < boundary).Select(p => p.Beat)
                            .DefaultIfEmpty(previous.TickBeat).Max();
                        var from = Math.Max(last, previous.TickBeat);
                        var duration = (boundary - from) * 60000 / previous.Bpm;
                        bool crosses = rawNotes.Any(n => n.StartSec < point.TimeSec &&
                            n.EndSec is double tail && tail >= point.TimeSec);
                        if (!crosses && duration >= Math.Max(250, Math.Abs(correction.Shift) * 10) &&
                            pairs.Any(p => p.Beat == boundary))
                        {
                            var adjusted = 60000 * (boundary - from) / (duration + correction.Shift);
                            gridMap[from] = (adjusted, previous.Meter);
                            song.Tags["BPMS"] = string.Join(",", gridMap.Select(g =>
                                string.Format(CultureInfo.InvariantCulture, "{0:G}={1:F9}", g.Key, g.Value.Bpm)));
                            warnings.Add($"Audio sync shifted beat {boundary:G} onward by {correction.Shift:+0;-0} ms in an empty gap.");
                        }
                    }
                }
            }
            catch (Exception ex) when (ex is IOException or System.ComponentModel.Win32Exception or UnauthorizedAccessException)
            {
                warnings.Add($"Audio sync skipped. {ex.Message}");
            }
        }

        if (localGrid && steady && sync != null && Math.Abs(rate - 1) < 1e-9)
        {
            try
            {
                var fit = await sync.FitClockAsync(audio, localStarts.Select(x => x * 1000).ToList(),
                    firstLen * 1000, rawNotes.Max(n => n.EndSec ?? n.StartSec) * 1000, ct);
                if (fit is { } clockFit)
                {
                    song.Tags["OFFSET"] = (-anchor - clockFit.Offset / 1000).ToString("F9", CultureInfo.InvariantCulture);
                    song.Tags["BPMS"] = string.Join(",", grid.Select(g =>
                        string.Format(CultureInfo.InvariantCulture, "{0:G}={1:F9}", g.TickBeat, g.Bpm / (1 + clockFit.Slope))));
                    warnings.Add($"Audio grid adjusted by {clockFit.Offset:F1} ms and {clockFit.Slope * 1e6:F1} ppm.");
                }
            }
            catch (Exception ex) when (ex is IOException or System.ComponentModel.Win32Exception or UnauthorizedAccessException)
            {
                warnings.Add($"Audio sync skipped. {ex.Message}");
            }
        }

        return new OsuToSmModel(
            entry,
            song,
            smChart,
            keys,
            subtitle,
            audio,
            bg,
            warnings.Distinct().OrderBy(w => w).ToList(),
            errorMs)
        {
            SyncGridMs = !verifiedAnchor.HasValue && points.Count == 1 && Math.Abs(rate - 1) < 1e-9
                ? (anchor * 1000, firstLen * 1000, minNoteTime * 1000, rawNotes.Max(n => n.EndSec ?? n.StartSec) * 1000)
                : null
        };
    }

    public static async Task<ConversionBatchResult> ConvertBatchAsync(
        ConversionBatchRequest request,
        IProgress<(double Fraction, string Message)>? progress = null,
        CancellationToken ct = default,
        Func<IReadOnlyList<ConversionCatalogEntry>, Task<bool>>? confirmBpmNormalization = null)
    {
        if (request.MinimumHoldMs is < 0 or > 1000)
            throw new ArgumentException("Minimum LN length must be between 0 and 1000 ms.");
        if (!double.IsFinite(request.Rate) || request.Rate < 0.1 || request.Rate > 5.0)
            throw new ArgumentException("Rate must be between 0.1 and 5.");
        if (request.Direction == ConversionDirection.SmToOsu &&
            (!double.IsFinite(request.Od) || request.Od < 0 || request.Od > 10 ||
             !double.IsFinite(request.Hp) || request.Hp < 0 || request.Hp > 10))
            throw new ArgumentException("OD/HP must be 0–10.");
        if (request.Meter is < 1 or > 99)
            throw new ArgumentException("StepMania meter must be 1–99.");
        if (request.Entries.Count == 0)
            throw new ArgumentException("Choose at least one difficulty.");
        if (string.IsNullOrWhiteSpace(request.OutputDir))
            throw new ArgumentException("Choose an output folder.");

        var outputRoot = Path.GetFullPath(request.OutputDir);
        if (!Directory.Exists(outputRoot))
            throw new ArgumentException("Choose an existing output folder.");

        var smModels = new List<SmToOsuModel>();
        var beatSync = new BeatSync(request.FfmpegPath);
        var osuModels = new List<OsuToSmModel>();
        var failures = new List<string>();
        var warnings = new List<string>();
        var paths = new List<string>();
        var collections = new List<string>();
        var newPackages = new List<string>();
        var pathComparer = OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
        var entries = request.Entries
            .GroupBy(entry => Path.GetFullPath(entry.Path), pathComparer)
            .SelectMany(group => group.DistinctBy(entry => entry.ChartIndex))
            .OrderBy(entry => Path.GetFullPath(entry.Path), pathComparer)
            .ThenBy(entry => entry.ChartIndex)
            .ToList();

        for (var i = 0; i < entries.Count; i++)
        {
            ct.ThrowIfCancellationRequested();
            var info = entries[i];
            try
            {
                if (request.Direction == ConversionDirection.SmToOsu)
                {
                    var model = BuildSmToOsuModel(info, request.Rate, request.Od, request.Hp, request.Approximate, request.IncludeExternalAssets, request.MinimumHoldMs, request.NormalizeBpm);
                    if (request.IncludeMsd)
                    {
                        if (model.Keys != 4)
                            model.Warnings.Add($"MSD {request.MsdVersion} naming skipped: this is a {model.Keys}K chart; the bundled calculator adapter supports 4K.");
                        else
                        {
                            var rating = MsdCalculator.Calculate(model.Objects, request.MsdVersion);
                            model = model with { Version = MsdCalculator.FormatName(model.Version, rating, request.MsdNameTemplate) };
                        }
                    }
                    smModels.Add(model);
                }
                else
                {
                    var model = await BuildOsuModelAsync(info, request.Rate, request.StrictSync, request.Meter,
                        request.Approximate, request.MinimumHoldMs, request.CorrectTimingDrift,
                        request.AutoSyncAudio ? beatSync : null, ct);
                    if (request.AutoSyncAudio && model.SyncGridMs is { } grid)
                    {
                        progress?.Report((0.35 * i / entries.Count, $"Checking audio sync · {info.Title}"));
                        try
                        {
                            var shift = await beatSync.FindShiftAsync(model.AudioPath, grid.Anchor, grid.Beat,
                                grid.Start, grid.End, ct);
                            if (shift != 0)
                            {
                                model.Song.Tags["OFFSET"] = (-(grid.Anchor + shift) / 1000).ToString("F9", CultureInfo.InvariantCulture);
                                model.Warnings.Add($"Audio sync moved notes by {shift:+0;-0} ms.");
                            }
                        }
                        catch (Exception ex) when (ex is IOException or System.ComponentModel.Win32Exception or UnauthorizedAccessException)
                        {
                            model.Warnings.Add($"Audio sync skipped. {ex.Message}");
                        }
                    }
                    ct.ThrowIfCancellationRequested();
                    osuModels.Add(model);
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                failures.Add($"{info.Title} [{info.Version}]: {ex.Message}");
            }
            progress?.Report((0.35 * (i + 1) / entries.Count, $"Read {info.Title} [{info.Version}]"));
        }

        if (confirmBpmNormalization is not null)
        {
            var detected = Enumerable.Range(0, smModels.Count)
                .Where(index => smModels[index].NormalizationTimingLine is not null)
                .ToList();
            ct.ThrowIfCancellationRequested();
            if (detected.Count > 0 && await confirmBpmNormalization(detected.Select(index => smModels[index].Entry).ToList()))
            {
                foreach (var index in detected)
                {
                    var model = smModels[index];
                    var timing = new List<string> { model.NormalizationTimingLine! };
                    model.Warnings.Add(NormalizedBpmMessage(OsuFile.MainBpm(timing)));
                    smModels[index] = model with { TimingLines = timing };
                }
            }
            ct.ThrowIfCancellationRequested();
        }

        var isOneX = Math.Abs(request.Rate - 1.0) < 1e-9;
        var work = Path.Combine(Path.GetTempPath(), $"jatotrainer-convert-{Guid.NewGuid():N}");
        Directory.CreateDirectory(work);

        try
        {
            if (request.Direction == ConversionDirection.SmToOsu)
            {
                var groups = request.SeparatePackSongs
                    ? smModels.GroupBy(m => Path.GetDirectoryName(m.Entry.Path), pathComparer)
                        .SelectMany(song => song.GroupBy(m => m.AudioPath, pathComparer))
                        .Select(group => group.ToList()).ToList()
                    : smModels.GroupBy(m => GetPackDirectory(m.Entry.Path), pathComparer)
                        .Select(group => group.ToList()).ToList();

                for (var gIdx = 0; gIdx < groups.Count; gIdx++)
                {
                    ct.ThrowIfCancellationRequested();
                    var models = groups[gIdx];
                    var folder = Path.Combine(work, $"pack-{gIdx}");
                    Directory.CreateDirectory(folder);
                    var failedModels = new HashSet<SmToOsuModel>();

                    try
                    {
                        var pack = Path.GetFileName(GetPackDirectory(models[0].Entry.Path));
                        if (string.IsNullOrWhiteSpace(pack)) pack = "StepMania pack";
                        var mediaCache = new Dictionary<(string Audio, double Pad), string>();
                        var backgrounds = new Dictionary<string, string>(pathComparer);
                        var usedNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                        var hashes = new List<string>();

                        async Task<string> PrepareAudioAsync(string srcAudio, double pad)
                        {
                            var key = (srcAudio, pad);
                            if (mediaCache.TryGetValue(key, out var cached))
                                return cached;

                            var suffix = isOneX && pad == 0 ? Path.GetExtension(srcAudio) : pad > 0 ? ".wav" : ".mp3";
                            var name = $"audio-{mediaCache.Count + 1}{suffix}";
                            var dest = Path.Combine(folder, name);

                            var intermediate = Path.Combine(work, $"rate-{Guid.NewGuid():N}.mp3");
                            try
                            {
                                if (isOneX && pad == 0)
                                {
                                    File.Copy(srcAudio, dest);
                                }
                                else
                                {
                                    if (string.IsNullOrWhiteSpace(request.FfmpegPath) || !File.Exists(request.FfmpegPath))
                                        throw new InvalidOperationException("FFmpeg is required for rates and negative-time audio padding.");

                                    if (!isOneX)
                                        await FfmpegService.EncodeAudioAsync(request.FfmpegPath, srcAudio, intermediate, request.Rate, request.Pitch, 320, ct);

                                    if (pad > 0)
                                        await FfmpegService.PadAudioToWavAsync(request.FfmpegPath, isOneX ? srcAudio : intermediate, dest, pad, ct);
                                    else
                                        File.Move(intermediate, dest);
                                }
                            }
                            catch
                            {
                                File.Delete(dest);
                                throw;
                            }
                            finally
                            {
                                File.Delete(intermediate);
                            }

                            mediaCache[key] = name;
                            return name;
                        }

                        foreach (var m in models)
                        {
                            ct.ThrowIfCancellationRequested();
                            try
                            {
                                var audioName = await PrepareAudioAsync(m.AudioPath, m.PadSeconds);
                                var titlePlain = NullIfEmpty(m.Song.GetTag("TITLETRANSLIT")) ?? NullIfEmpty(m.Song.GetTag("TITLE")) ?? m.Entry.Title;
                                var artistPlain = NullIfEmpty(m.Song.GetTag("ARTISTTRANSLIT")) ?? NullIfEmpty(m.Song.GetTag("ARTIST")) ?? m.Entry.Artist;
                                var songTitle = NullIfEmpty(m.Song.GetTag("TITLE")) ?? m.Entry.Title;
                                var songArtist = NullIfEmpty(m.Song.GetTag("ARTIST")) ?? m.Entry.Artist;
                                var bgFile = "";
                                if (m.BackgroundPath is { } artwork && !backgrounds.TryGetValue(artwork, out bgFile))
                                {
                                    bgFile = CopyOptionalBackground(artwork, folder, warnings);
                                    backgrounds.Add(artwork, bgFile);
                                }
                                var tags = string.Join(" ", pack.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Append("jatotrainer").Distinct());

                                var evLines = string.IsNullOrEmpty(bgFile) ? new List<string>() : [$"0,0,\"{bgFile}\",0,0"];
                                var objLines = m.Objects.Select(o =>
                                {
                                    var x = (int)Math.Floor((o.Column + 0.5) * 512.0 / m.Keys);
                                    return o.EndMs is { } end
                                        ? $"{x},192,{o.StartMs},128,0,{end}:0:0:0:0:"
                                        : $"{x},192,{o.StartMs},1,0,0:0:0:0:";
                                }).ToList();

                                var osuDoc = new OsuDocument("osu file format v14",
                                [
                                    new OsuSection("General", [
                                        $"AudioFilename:{audioName}",
                                        $"PreviewTime:{m.PreviewTimeMs}",
                                        "Mode:3",
                                        "SampleSet:Normal"
                                    ]),
                                    new OsuSection("Metadata", [
                                        $"Title:{CleanLine(titlePlain)}",
                                        $"TitleUnicode:{CleanLine(songTitle)}",
                                        $"Artist:{CleanLine(artistPlain)}",
                                        $"ArtistUnicode:{CleanLine(songArtist)}",
                                        $"Creator:{CleanLine(m.Entry.Creator)}",
                                        $"Version:{CleanLine(m.Version)}",
                                        "BeatmapID:0",
                                        "BeatmapSetID:-1",
                                        $"Source:{CleanLine(pack)}",
                                        $"Tags:{CleanLine(tags)}"
                                    ]),
                                    new OsuSection("Difficulty", [
                                        $"HPDrainRate:{m.Hp.ToString("G", CultureInfo.InvariantCulture)}",
                                        $"CircleSize:{m.Keys}",
                                        $"OverallDifficulty:{m.Od.ToString("G", CultureInfo.InvariantCulture)}",
                                        "ApproachRate:5",
                                        "SliderMultiplier:1.4",
                                        "SliderTickRate:1"
                                    ]),
                                    new OsuSection("Events", evLines),
                                    new OsuSection("TimingPoints", m.TimingLines),
                                    new OsuSection("HitObjects", objLines)
                                ]);

                                var rawName = RateBuilder.SafeName($"{artistPlain} - {titlePlain} ({m.Entry.Creator}) [{m.Version}]");
                                if (rawName.Length > 170) rawName = rawName[..170];
                                if (string.IsNullOrEmpty(rawName)) rawName = "chart";
                                var osuFilename = $"{rawName}.osu";
                                var dup = 2;
                                while (!usedNames.Add(osuFilename))
                                {
                                    osuFilename = $"{rawName} ({dup}).osu";
                                    dup++;
                                }
                                var bytes = Encoding.UTF8.GetBytes(osuDoc.Serialize());
                                var stagedChart = Path.Combine(work, "chart.tmp");
                                await File.WriteAllBytesAsync(stagedChart, bytes, ct);
                                File.Move(stagedChart, Path.Combine(folder, osuFilename));
                                hashes.Add(Convert.ToHexString(MD5.HashData(bytes)).ToLowerInvariant());
                                warnings.AddRange(m.Warnings.Select(w => $"{m.Entry.Title} [{m.Version}]: {w}"));
                            }
                            catch (Exception ex) when (ex is not OperationCanceledException)
                            {
                                failedModels.Add(m);
                                failures.Add($"{m.Entry.Title} [{m.Version}]: {ex.Message}");
                            }
                        }

                        if (hashes.Count == 0)
                            continue;

                        var packageTitle = request.SeparatePackSongs
                            ? $"{models[0].Entry.Artist} - {models[0].Entry.Title}"
                            : pack;
                        var label = RateBuilder.SafeName(packageTitle).Trim();
                        if (label.Length > 100) label = label[..100];
                        if (string.IsNullOrWhiteSpace(label)) label = "StepMania pack";
                        var rateSuffix = isOneX ? "" : $" x{RateBuilder.FormatRate(request.Rate)}";
                        var preferred = $"{label} [jt{rateSuffix}]";

                        var tempZip = Path.Combine(outputRoot, $".jato-tmp-{Guid.NewGuid():N}.tmp");
                        string archivePath;
                        bool created;
                        try
                        {
                            using (var zip = ZipFile.Open(tempZip, ZipArchiveMode.Create))
                            {
                                foreach (var file in Directory.EnumerateFiles(folder).OrderBy(Path.GetFileName, StringComparer.Ordinal))
                                {
                                    ct.ThrowIfCancellationRequested();
                                    var entry = zip.CreateEntry(Path.GetFileName(file), CompressionLevel.Optimal);
                                    // Stable timestamps give identical ZIP bytes on repeated exports.
                                    entry.LastWriteTime = new DateTimeOffset(2000, 1, 1, 0, 0, 0, TimeSpan.Zero);
                                    using var input = File.OpenRead(file);
                                    using var output = entry.Open();
                                    await input.CopyToAsync(output, ct);
                                }
                            }
                            (archivePath, created) = await PublishPackAsync(tempZip, outputRoot, preferred, ct);
                        }
                        finally
                        {
                            File.Delete(tempZip);
                        }

                        paths.Add(archivePath);
                        if (created) newPackages.Add(archivePath);
                        else warnings.Add($"Reused identical pack: {Path.GetFileName(archivePath)}");

                        if (request.SeparatePackSongs)
                        {
                            progress?.Report((0.35 + 0.65 * (gIdx + 1) / groups.Count, $"Saved {packageTitle}"));
                            continue;
                        }

                        try
                        {
                            var collectionName = Path.GetFileNameWithoutExtension(archivePath);
                            var collectionPath = await PublishCollectionAsync(
                                outputRoot, collectionName, PackCollection.Serialize(collectionName, hashes), ct);
                            collections.Add(collectionPath);
                        }
                        catch (Exception ex) when (ex is not OperationCanceledException)
                        {
                            warnings.Add($"{pack}: archive saved, but the collection file could not be written. {ex.Message}");
                        }

                        progress?.Report((0.35 + 0.65 * (gIdx + 1) / groups.Count, $"Saved {pack}"));
                    }
                    catch (Exception ex) when (ex is not OperationCanceledException)
                    {
                        // Charts already rejected while preparing the pack have their own errors.
                        failures.AddRange(models.Where(m => !failedModels.Contains(m))
                            .Select(m => $"{m.Entry.Title} [{m.Version}]: {ex.Message}"));
                    }
                }
            }
            else
            {
                var groups = osuModels.GroupBy(m => (
                    Dir: Path.GetDirectoryName(m.Entry.Path) ?? "",
                    Title: m.Song.GetTag("TITLE"),
                    Artist: m.Song.GetTag("ARTIST"),
                    m.AudioPath,
                    m.BackgroundPath ?? "",
                    Preview: m.Song.GetTag("SAMPLESTART"),
                    Subtitle: m.Song.GetTag("SUBTITLE"),
                    Origin: m.Song.GetTag("ORIGIN")
                )).ToList();

                for (var gIdx = 0; gIdx < groups.Count; gIdx++)
                {
                    ct.ThrowIfCancellationRequested();
                    var models = groups[gIdx].ToList();
                    var folder = Path.Combine(work, $"song-{gIdx}");
                    Directory.CreateDirectory(folder);

                    try
                    {
                        var first = models[0];
                        var songTitle = NullIfEmpty(RateBuilder.SafeName(first.Song.GetTag("TITLETRANSLIT").Trim()))
                            ?? NullIfEmpty(RateBuilder.SafeName(first.Song.GetTag("TITLE").Trim())) ?? "Untitled";
                        if (System.Text.RegularExpressions.Regex.IsMatch(songTitle, @"^(CON|PRN|AUX|NUL|COM[1-9]|LPT[1-9])(\.|$)",
                            System.Text.RegularExpressions.RegexOptions.IgnoreCase))
                            songTitle = "_" + songTitle;
                        songTitle = FitSongName(songTitle, 160);
                        var mediaCache = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

                        async Task<string> PrepareAudioAsync(string srcAudio)
                        {
                            if (mediaCache.TryGetValue(srcAudio, out var cached))
                                return cached;

                            var useOgg = isOneX && request.ExportOgg &&
                                !Path.GetExtension(srcAudio).Equals(".ogg", StringComparison.OrdinalIgnoreCase);
                            var useWav = isOneX && !request.ExportOgg && request.SyncMp3AsWav &&
                                !Path.GetExtension(srcAudio).Equals(".wav", StringComparison.OrdinalIgnoreCase);
                            var suffix = useOgg ? ".ogg" : useWav ? ".wav" : isOneX ? Path.GetExtension(srcAudio) : ".mp3";
                            var name = "audio" + (mediaCache.Count == 0 ? "" : $" {mediaCache.Count + 1}") + suffix;
                            var dest = Path.Combine(folder, name);

                            if (useWav || useOgg)
                            {
                                var exe = string.IsNullOrWhiteSpace(request.FfmpegPath)
                                    ? FfmpegService.FindFfmpeg() : request.FfmpegPath;
                                if (exe == null) throw new IOException("Missing FFmpeg. Choose Original to copy source audio.");
                                if (useOgg) await VorbisExport.EncodeAsync(exe, srcAudio, dest, ct);
                                else await FfmpegService.DecodeToWavAsync(exe, srcAudio, dest, ct: ct);
                            }
                            else if (isOneX)
                            {
                                File.Copy(srcAudio, dest, overwrite: true);
                            }
                            else
                            {
                                if (string.IsNullOrWhiteSpace(request.FfmpegPath) || !File.Exists(request.FfmpegPath))
                                    throw new InvalidOperationException("FFmpeg is required for rates.");
                                await FfmpegService.EncodeAudioAsync(request.FfmpegPath, srcAudio, dest, request.Rate, request.Pitch, 320, ct);
                            }

                            mediaCache[srcAudio] = name;
                            return name;
                        }

                        var bgFile = CopyOptionalBackground(first.BackgroundPath, folder, warnings);
                        var merged = first.Song;
                        merged.Charts.Clear();
                        merged.Tags["MUSIC"] = await PrepareAudioAsync(first.AudioPath);
                        merged.Tags["BACKGROUND"] = bgFile;
                        merged.Tags["BANNER"] = bgFile;

                        var usedChartNames = new HashSet<string>(StringComparer.Ordinal);
                        foreach (var m in models)
                        {
                            var chart = m.Chart;
                            chart.Tags["MUSIC"] = await PrepareAudioAsync(m.AudioPath);
                            foreach (var tf in new[] { "BPMS", "STOPS", "DELAYS", "WARPS", "OFFSET", "TIMESIGNATURES", "SCROLLS", "SPEEDS", "FAKES" })
                                chart.Tags[tf] = m.Song.Tags.TryGetValue(tf, out var val) ? val : (tf == "OFFSET" ? "0" : "");

                            var baseName = chart.GetTag("CHARTNAME");
                            var candidate = baseName;
                            var dup = 2;
                            while (!usedChartNames.Add(candidate))
                            {
                                candidate = $"{baseName} ({dup})";
                                dup++;
                            }
                            chart.Tags["CHARTNAME"] = candidate;
                            merged.Charts.Add(chart);
                        }

                        await File.WriteAllBytesAsync(Path.Combine(folder, songTitle + ".ssc"), Encoding.UTF8.GetBytes(merged.SerializeSsc()), ct);

                        var difficulty = RateBuilder.SafeName(first.Song.GetTag("SUBTITLE")).Trim();
                        var preferred = difficulty.Length == 0 ? songTitle : $"{songTitle} [{FitSongName(difficulty, 75)}]";
                        if (!isOneX) preferred += $" [jt x{RateBuilder.FormatRate(request.Rate)}]";

                        var targetDir = outputRoot;
                        var origin = NullIfEmpty(first.Song.GetTag("ORIGIN"));
                        if (origin is not null)
                        {
                            var packName = RateBuilder.SafeName(origin);
                            if (packName.Length > 100) packName = packName[..100];
                            packName = packName.TrimEnd(' ', '.');
                            if (!string.IsNullOrEmpty(packName) &&
                                !string.Equals(Path.GetFileName(targetDir), packName, StringComparison.OrdinalIgnoreCase))
                            {
                                var sub = Path.GetFullPath(Path.Combine(targetDir, packName));
                                if (!OsuFile.IsWithinDirectory(outputRoot, sub))
                                    throw new ArgumentException("Pack folder is outside the output folder.");
                                Directory.CreateDirectory(sub);
                                targetDir = sub;
                            }
                        }

                        var destDir = Path.Combine(targetDir, preferred);
                        var dupDir = 2;
                        while (Directory.Exists(destDir) || File.Exists(destDir))
                        {
                            destDir = Path.Combine(targetDir, $"{preferred} ({dupDir})");
                            dupDir++;
                        }

                        Directory.CreateDirectory(destDir);
                        try
                        {
                            foreach (var file in Directory.EnumerateFiles(folder))
                                File.Copy(file, Path.Combine(destDir, Path.GetFileName(file)), overwrite: true);
                        }
                        catch
                        {
                            try { Directory.Delete(destDir, recursive: true); } catch { }
                            throw;
                        }

                        paths.Add(destDir);
                        foreach (var m in models)
                        {
                            warnings.AddRange(m.Warnings.Select(w => $"{m.Entry.Title} [{m.Version}]: {w}"));
                            progress?.Report((0.35 + 0.65 * (gIdx + 1) / groups.Count,
                                $"Saved {m.Entry.Title} [{m.Version}] · sync deviation ≤{m.SyncErrorMs:F3} ms"));
                        }
                    }
                    catch (Exception ex)
                    {
                        failures.AddRange(models.Select(m => $"{m.Entry.Title} [{m.Version}]: {ex.Message}"));
                    }
                }
            }
        }
        finally
        {
            try
            {
                if (Directory.Exists(work))
                    Directory.Delete(work, recursive: true);
            }
            catch
            {
            }
        }

        progress?.Report((1.0, $"Finished: {paths.Count} export(s); {failures.Count} rejected difficulty(s)"));
        var result = new ConversionBatchResult(paths, warnings, failures, entries.Count - failures.Count);
        result.CollectionPaths.AddRange(collections);
        result.NewPackages.AddRange(newPackages);
        return result;
    }

    private static string FitSongName(string value, int byteLimit)
    {
        var result = new StringBuilder();
        foreach (var rune in value.EnumerateRunes())
        {
            byteLimit -= rune.Utf8SequenceLength;
            if (byteLimit < 0) break;
            result.Append(rune.ToString());
        }
        return NullIfEmpty(result.ToString().TrimEnd(' ', '.')) ?? "Untitled";
    }

    private static string GetPackDirectory(string chartPath)
    {
        var songFolder = Path.GetDirectoryName(Path.GetFullPath(chartPath))!;
        var parent = Directory.GetParent(songFolder);
        // Flat packs immediately under Songs can contain simfiles directly.
        return parent is null || parent.Name.Equals("Songs", StringComparison.OrdinalIgnoreCase)
            ? songFolder : parent.FullName;
    }

    private static bool IsMiniHold(double durationMs, int threshold)
        => threshold > 0 && durationMs >= 0 && durationMs + 1e-6 < threshold;

    private static async Task<(string Path, bool Created)> PublishPackAsync(
        string stagedPath, string directory, string name, CancellationToken ct)
    {
        var stagedLength = new FileInfo(stagedPath).Length;
        byte[]? stagedHash = null;
        for (var number = 1; ; number++)
        {
            ct.ThrowIfCancellationRequested();
            var path = Path.Combine(directory, (number == 1 ? name : $"{name} ({number})") + ".osz");
            try
            {
                File.Move(stagedPath, path);
                return (path, true);
            }
            catch (IOException) when (File.Exists(path))
            {
                using var existing = File.OpenRead(path);
                if (existing.Length != stagedLength) continue;
                if (stagedHash is null)
                {
                    using var staged = File.OpenRead(stagedPath);
                    stagedHash = await SHA256.HashDataAsync(staged, ct);
                }
                var currentHash = await SHA256.HashDataAsync(existing, ct);
                if (currentHash.AsSpan().SequenceEqual(stagedHash))
                    return (path, false);
            }
        }
    }

    private static async Task<string> PublishCollectionAsync(
        string directory, string name, byte[] content, CancellationToken ct)
    {
        var temporary = Path.Combine(directory, $".jato-tmp-{Guid.NewGuid():N}.tmp");
        try
        {
            await File.WriteAllBytesAsync(temporary, content, ct);
            for (var number = 1; ; number++)
            {
                ct.ThrowIfCancellationRequested();
                var stem = number == 1 ? name : $"{name} ({number})";
                var path = Path.Combine(directory, stem + ".db");
                try
                {
                    File.Move(temporary, path);
                    return path;
                }
                catch (IOException) when (File.Exists(path))
                {
                    if (new FileInfo(path).Length == content.Length &&
                        (await File.ReadAllBytesAsync(path, ct)).SequenceEqual(content))
                        return path;
                }
            }
        }
        finally
        {
            File.Delete(temporary);
        }
    }

    private static string CopyOptionalBackground(string? bgPath, string folder, List<string> warnings)
    {
        if (string.IsNullOrEmpty(bgPath))
            return "";
        try
        {
            var ext = Path.GetExtension(bgPath).ToLowerInvariant();
            var convert = ext is not (".png" or ".jpg" or ".jpeg" or ".bmp");
            var stem = string.Concat(Path.GetFileNameWithoutExtension(bgPath)
                .Select(c => Path.GetInvalidFileNameChars().Contains(c) ? '_' : c));
            // Commas and quotes delimit osu! event fields.
            stem = stem.Replace(',', '_').Replace('"', '_');
            if (string.IsNullOrWhiteSpace(stem)) stem = "background";
            var outputExt = convert ? ".png" : ext;
            var name = stem + outputExt;
            var suffix = 2;
            while (Directory.EnumerateFileSystemEntries(folder)
                       .Any(p => string.Equals(Path.GetFileName(p), name, StringComparison.OrdinalIgnoreCase)))
                name = $"{stem} {suffix++}{outputExt}";
            var destination = Path.Combine(folder, name);
            if (convert)
            {
                using var img = ImageFiles.Load(bgPath);
                ImageFiles.SavePng(img, destination);
            }
            else
            {
                // Validate optional artwork before packaging it.
                using var img = ImageFiles.Load(bgPath);
                File.Copy(bgPath, destination);
            }
            return name;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            warnings.Add($"Background omitted ({Path.GetFileName(bgPath)}): {ex.Message}");
            return "";
        }
    }

    private static string? ResolveAsset(string folder, string? name, bool required)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            if (required) throw new FileNotFoundException("Chart has no music filename");
            return null;
        }
        var root = Path.GetFullPath(folder);
        var rel = name.Trim().Replace('\\', Path.DirectorySeparatorChar).Replace('/', Path.DirectorySeparatorChar);
        var full = Path.GetFullPath(Path.Combine(root, rel));
        if (!OsuFile.IsWithinDirectory(root, full))
            throw new ArgumentException($"Attachment outside chart folder: {name}");
        if (!File.Exists(full))
        {
            if (required) throw new FileNotFoundException($"Missing attachment: {name}", full);
            return null;
        }
        return full;
    }

    private static void EnsureObjects(List<(int StartMs, int Column, int? EndMs)> objects)
    {
        var ends = new Dictionary<int, int>();
        foreach (var (start, col, end) in objects.OrderBy(o => o.StartMs).ThenBy(o => o.Column).ThenBy(o => o.EndMs ?? -1))
        {
            if (start < 0)
                throw new ArgumentException("Negative note timestamp after audio preparation.");
            if (end is { } e && e <= start)
                throw new ArgumentException("A hold collapses to zero length after conversion.");
            if (ends.TryGetValue(col, out var prevEnd) && start <= prevEnd)
                throw new ArgumentException("Two notes or a hold/tap collide in the same lane after timing conversion.");
            ends[col] = end ?? start;
        }
    }

    private static List<(double Beat, double Num, double Denom)> ParseTimeSignatures(string? raw)
    {
        var list = new List<(double, double, double)>();
        var src = NullIfEmpty(raw) ?? "0=4=4";
        foreach (var entry in src.Split(','))
        {
            if (string.IsNullOrWhiteSpace(entry))
                continue;
            var parts = entry.Trim().Split('=');
            if (parts.Length >= 3)
            {
                list.Add((
                    ParseFinite(parts[0], "sig beat"),
                    ParseFinite(parts[1], "sig num"),
                    ParseFinite(parts[2], "sig denom")));
            }
        }
        if (list.Count == 0)
            list.Add((0, 4, 4));
        return list;
    }

    private static double ParseFinite(string raw, string label)
    {
        if (!double.TryParse(raw.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var val) || !double.IsFinite(val))
            throw new ArgumentException($"Invalid {label}");
        return val;
    }

    private static int UpperBound(List<double> sorted, double target)
    {
        var lo = 0;
        var hi = sorted.Count;
        while (lo < hi)
        {
            var mid = lo + (hi - lo) / 2;
            if (sorted[mid] <= target)
                lo = mid + 1;
            else
                hi = mid;
        }
        return lo;
    }

    private static string CleanLine(string value)
        => (value ?? "").Replace('\r', ' ').Replace('\n', ' ');

    private static string? NullIfEmpty(string? value)
        => string.IsNullOrWhiteSpace(value) ? null : value.Trim();
}
