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
    double SyncErrorMs);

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

    public static OsuToSmModel BuildOsuToSmModel(
        ConversionCatalogEntry entry,
        double rate = 1.0,
        bool strict = true,
        int meter = 12,
        bool approximate = false,
        int minimumHoldMs = 0)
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

        var anchor = points[0].TimeSec;
        var firstLen = 60.0 / points[0].Bpm;
        var minNoteTime = rawNotes.Min(n => n.StartSec);
        if (minNoteTime < anchor)
            anchor -= Math.Ceiling((anchor - minNoteTime) / (4.0 * firstLen)) * 4.0 * firstLen;

        points = [(anchor, points[0].Bpm, points[0].Meter), .. points.Where(p => p.TimeSec > anchor)];
        var beats = new List<double>(points.Count) { 0.0 };
        for (var i = 1; i < points.Count; i++)
            beats.Add(beats[^1] + (points[i].TimeSec - points[i - 1].TimeSec) * points[i - 1].Bpm / 60.0);

        var gridMap = new SortedDictionary<double, (double Bpm, int Meter)>();
        for (var i = 0; i < points.Count; i++)
            gridMap[SmNoteData.RoundToTick(beats[i])] = (points[i].Bpm, points[i].Meter);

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
        song.Tags["TITLE"] = OsuFile.GetKv(md, "TitleUnicode") ?? OsuFile.GetKv(md, "Title") ?? entry.Title;
        song.Tags["TITLETRANSLIT"] = OsuFile.GetKv(md, "Title") ?? entry.Title;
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
        song.Tags["TIMESIGNATURES"] = string.Join(",", grid.Select(g =>
            string.Format(CultureInfo.InvariantCulture, "{0:G}={1}=4", g.TickBeat, g.Meter)));
        song.Tags["SCROLLS"] = sv.Count > 0
            ? string.Join(",", sv.Select(s => string.Format(CultureInfo.InvariantCulture, "{0:G}={1:F9}", BeatAt(s.TimeSec), s.Ratio)))
            : "0=1";

        var noteEvents = new List<(long Tick, int Col, char Code)>();
        var taken = new HashSet<(long Tick, int Col)>();
        var pairs = new List<(double Beat, double OrigTimeSec)>();

        foreach (var (tSec, col, endSec) in rawNotes)
        {
            var headBeat = BeatAt(tSec);
            var headTick = SmNoteData.BeatToTick(headBeat);
            if (!taken.Add((headTick, col)))
                throw new ArgumentException("StepMania tick quantization collides notes in one lane; cannot preserve the chart.");

            noteEvents.Add((headTick, col, endSec is not null ? '2' : '1'));
            pairs.Add((headBeat, tSec));

            if (endSec is { } es)
            {
                var tailBeat = BeatAt(es);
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
        var errorMs = pairs.Max(p => Math.Abs(checkEngine.TimeAt(p.Beat) - p.OrigTimeSec / rate) * 1000.0);
        if (strict && errorMs > 2.0)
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

        var folder = Path.GetDirectoryName(entry.Path) ?? "";
        var audio = ResolveAsset(folder, OsuFile.GetKv(general, "AudioFilename"), required: true)
            ?? throw new FileNotFoundException("Missing audio attachment.");
        var bg = OsuFile.FindBackgroundPath(entry.Path);

        return new OsuToSmModel(
            entry,
            song,
            smChart,
            keys,
            subtitle,
            audio,
            bg,
            warnings.Distinct().OrderBy(w => w).ToList(),
            errorMs);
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
                    osuModels.Add(BuildOsuToSmModel(info, request.Rate, request.StrictSync, request.Meter, request.Approximate, request.MinimumHoldMs));
            }
            catch (Exception ex)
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
                        var songTitle = first.Song.GetTag("TITLE");
                        var songArtist = first.Song.GetTag("ARTIST");
                        var mediaCache = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

                        async Task<string> PrepareAudioAsync(string srcAudio)
                        {
                            if (mediaCache.TryGetValue(srcAudio, out var cached))
                                return cached;

                            var suffix = isOneX ? Path.GetExtension(srcAudio) : ".mp3";
                            var name = "audio" + (mediaCache.Count == 0 ? "" : $" {mediaCache.Count + 1}") + suffix;
                            var dest = Path.Combine(folder, name);

                            if (isOneX)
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
                                chart.Tags[tf] = merged.Tags.TryGetValue(tf, out var val) ? val : (tf == "OFFSET" ? "0" : "");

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

                        await File.WriteAllBytesAsync(Path.Combine(folder, "charts.ssc"), Encoding.UTF8.GetBytes(merged.SerializeSsc()), ct);

                        var baseLabel = RateBuilder.SafeName($"{songArtist} - {songTitle} [{first.Song.GetTag("SUBTITLE")}]");
                        if (baseLabel.Length > 100) baseLabel = baseLabel[..100];
                        var preferred = $"{baseLabel} [jt x{RateBuilder.FormatRate(request.Rate)}]";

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
