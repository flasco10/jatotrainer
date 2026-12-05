using System.Globalization;
using Jatotrainer.Core.Difficulty;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Jatotrainer.Core.Models;
using Jatotrainer.Core.Osu;

namespace Jatotrainer.Core.Transform;

public static partial class RateBuilder
{
    public const string GenTag = "mmr-gen";
    public const int MaxWindowsPath = 245;
    public const int DefaultBitrate = 192;
    public const string DefaultFormat = "{diff} ({rate}x)";

    public static readonly int[] Bitrates = [128, 192, 256, 320];

    public static readonly string[] FormatPresets =
    [
        "{diff} x{rate} [{bpm}]",
        "{diff} x{rate}",
        "{diff} ({rate}x)",
        "{diff} {rate}x",
        "{rate}x {diff}",
        "{diff} [{bpm} BPM]",
        "{diff} - {rate}x ({bpm}bpm)",
        "{diff} {pct}%",
        "{diff} ({rate}x) [{msd} MSD]"
    ];

    public static readonly string[] QuickRates = Enumerable
        .Range(16, 25) // 0.80 .. 2.00 step 0.05
        .Select(i => i * 5)
        .Where(x => x != 100)
        .Select(x => FormatRate(x / 100.0))
        .ToArray();

    [GeneratedRegex(@"[<>:""/\\|?*\x00-\x1f]")]
    private static partial Regex UnsafeFilenameChars();

    [GeneratedRegex(@",(?=(?:[^""]*""[^""]*"")*[^""]*$)")]
    private static partial Regex CsvOutsideQuotes();

    public static string FormatRate(double rate)
    {
        var rounded = Math.Round(rate, 6);
        return rounded.ToString("G", CultureInfo.InvariantCulture);
    }

    public static void ValidateRate(double rate, bool allowOriginal = false)
    {
        if (!double.IsFinite(rate) || rate < 0.1 || rate > 5.0 || (!allowOriginal && Math.Abs(rate - 1.0) <= 1e-9))
            throw new ArgumentException("Rate must be finite, between 0.1 and 5, and different from 1.");
    }

    public static (List<double> Rates, List<string> Ignored) SplitRates(string text, bool allowOriginal = false)
    {
        var result = new List<double>();
        var ignored = new List<string>();
        var seen = new HashSet<double>();
        var tokens = Regex.Split((text ?? "").Trim(), @"[,\s;]+");

        foreach (var token in tokens)
        {
            if (string.IsNullOrEmpty(token))
                continue;
            var stripped = token.TrimEnd('x', 'X');
            if (double.TryParse(stripped, NumberStyles.Float, CultureInfo.InvariantCulture, out var val) &&
                double.IsFinite(val) && val >= 0.1 && val <= 5.0 &&
                (allowOriginal || Math.Abs(val - 1.0) > 1e-9))
            {
                var normalized = Math.Abs(val - 1.0) <= 1e-9 ? 1.0 : val;
                if (seen.Add(normalized))
                    result.Add(normalized);
                continue;
            }
            ignored.Add(token);
        }

        return (result, ignored);
    }

    public static string SafeName(string s)
        => UnsafeFilenameChars().Replace(s ?? "", "").TrimEnd(' ', '.');

    public static string FitStem(
        string folder,
        string stem,
        string suffix,
        int maxStem = 160,
        string fallbackPrefix = "mmr",
        string? fallbackSeed = null,
        int maxPath = MaxWindowsPath)
    {
        var folderLen = Path.GetFullPath(folder).Length + 1;
        var available = maxPath - folderLen - suffix.Length;
        var budget = Math.Min(maxStem, available);
        var cleaned = SafeName(stem);

        if (budget > 0 && cleaned.Length <= budget)
            return string.IsNullOrEmpty(cleaned) ? fallbackPrefix : cleaned;

        if (budget >= 20)
        {
            if (cleaned.EndsWith(']') && cleaned.Contains('['))
            {
                var cut = SafeName(cleaned[..(budget - 1)]);
                if (cut.Contains('['))
                    return cut + "]";
            }
            var sliced = SafeName(cleaned[..budget]);
            return string.IsNullOrEmpty(sliced) ? fallbackPrefix : sliced;
        }

        if (folderLen + suffix.Length + 4 > 255)
            throw new InvalidOperationException("This beatmap folder path is too long for Windows (260-character limit). Move your osu! Songs folder to a shorter path.");

        var seedBytes = Encoding.UTF8.GetBytes(fallbackSeed ?? stem ?? fallbackPrefix);
        var digest = Convert.ToHexString(SHA256.HashData(seedBytes)).ToLowerInvariant()[..8];
        var candidate = $"{fallbackPrefix}-{digest}";
        if (folderLen + candidate.Length + suffix.Length <= 250)
            return candidate;

        var maxDigest = Math.Min(digest.Length, Math.Max(4, 250 - folderLen - suffix.Length));
        return digest[..maxDigest];
    }

    public static string ScaleTimestamp(string value, double rate)
        => ((int)Math.Round(double.Parse(value, CultureInfo.InvariantCulture) / rate)).ToString(CultureInfo.InvariantCulture);

    public static double ScaleOd(double od, double rate)
    {
        var window = (64.0 - 3.0 * od) / rate;
        return Math.Round(Math.Max(0.0, Math.Min(10.0, (64.0 - window) / 3.0)), 1);
    }

    public static List<string> ScaleTiming(IEnumerable<string> lines, double rate)
    {
        var outLines = new List<string>();
        foreach (var line in lines)
        {
            var p = line.Split(',');
            if (p.Length < 2 || string.IsNullOrWhiteSpace(line))
            {
                outLines.Add(line);
                continue;
            }
            p[0] = ScaleTimestamp(p[0], rate);
            var beat = double.Parse(p[1], CultureInfo.InvariantCulture);
            var uninherited = p.Length > 6 ? p[6].Trim() != "0" : beat > 0;
            if (uninherited && beat > 0)
                p[1] = (beat / rate).ToString("G12", CultureInfo.InvariantCulture);
            outLines.Add(string.Join(",", p));
        }
        return outLines;
    }

    public static List<string> ScaleEvents(IEnumerable<string> lines, double rate)
    {
        var outLines = new List<string>();
        foreach (var line in lines)
        {
            if (line.TrimStart().StartsWith("//", StringComparison.Ordinal))
            {
                outLines.Add(line);
                continue;
            }
            var p = CsvOutsideQuotes().Split(line);
            var kind = p[0].Trim(' ', '_');
            int[] indices = kind switch
            {
                "2" or "Break" => [1, 2],
                "1" or "Video" or "5" or "Sample" or "0" or "Background" => [1],
                "L" => [1],
                "T" => [2, 3],
                "F" or "M" or "MX" or "MY" or "S" or "V" or "R" or "C" or "P" => [2, 3],
                "Animation" or "6" => [7],
                _ => []
            };
            foreach (var idx in indices)
            {
                if (idx < p.Length && !string.IsNullOrWhiteSpace(p[idx]))
                    p[idx] = ScaleTimestamp(p[idx], rate);
            }
            outLines.Add(string.Join(",", p));
        }
        return outLines;
    }

    public static List<string> ScaleObjects(IEnumerable<string> lines, double rate)
    {
        var outLines = new List<string>();
        foreach (var line in lines)
        {
            var p = line.Split(',');
            if (p.Length < 5)
            {
                outLines.Add(line);
                continue;
            }
            p[2] = ScaleTimestamp(p[2], rate);
            var typ = int.Parse(p[3], CultureInfo.InvariantCulture);
            if ((typ & 128) != 0 && p.Length > 5)
            {
                var colon = p[5].IndexOf(':');
                if (colon >= 0)
                    p[5] = ScaleTimestamp(p[5][..colon], rate) + p[5][colon..];
                else
                    p[5] = ScaleTimestamp(p[5], rate);
            }
            outLines.Add(string.Join(",", p));
        }
        return outLines;
    }

    public static bool UsesMsd(string? format)
    {
        if (format is null) return false;
        for (var i = 0; i < format.Length; i++)
        {
            if (format[i] != '{') continue;
            if (i + 1 < format.Length && format[i + 1] == '{') { i++; continue; }
            var end = format.IndexOf('}', i + 1);
            if (end < 0) return false;
            if (format[(i + 1)..end] == "msd") return true;
            i = end;
        }
        return false;
    }

    public static string RemoveMsd(string format)
    {
        // Keep escaped literal braces intact; remove only real placeholder tokens.
        const string marker = "\uE000";
        var text = new StringBuilder();
        for (var i = 0; i < format.Length; i++)
        {
            if (i + 1 < format.Length && (format[i] == '{' && format[i + 1] == '{' || format[i] == '}' && format[i + 1] == '}'))
            {
                text.Append(format[i]).Append(format[++i]);
                continue;
            }
            if (format.AsSpan(i).StartsWith("{msd}")) { text.Append(marker); i += 4; }
            else text.Append(format[i]);
        }
        var result = text.ToString();
        result = Regex.Replace(result, @"\[\s*" + marker + @"(?:\s+MSD)?\s*\]|\(\s*" + marker + @"(?:\s+MSD)?\s*\)", "", RegexOptions.IgnoreCase);
        result = Regex.Replace(result, @"\bMSD\s*" + marker + "|" + marker + @"\s*MSD\b", "", RegexOptions.IgnoreCase);
        result = Regex.Replace(result.Replace(marker, ""), @"[ \t]{2,}", " ").Trim();
        return string.IsNullOrWhiteSpace(result) ? DefaultFormat : result;
    }

    public static string FormatVersion(string fmt, string origVer, double rate, double origBpm, string od, string ln = "", double? msd = null, string mirror = "")
    {
        // Validate only known placeholders are used (and cleanly replace them).
        var rateStr = FormatRate(rate);
        var bpm = ((int)Math.Round(origBpm * rate)).ToString(CultureInfo.InvariantCulture);
        var bpmOrig = ((int)Math.Round(origBpm)).ToString(CultureInfo.InvariantCulture);
        var pctVal = (int)Math.Round((rate - 1.0) * 100.0);
        var pct = (pctVal >= 0 ? "+" : "") + pctVal.ToString(CultureInfo.InvariantCulture);

        var sb = new StringBuilder(fmt.Length + 32);
        for (var i = 0; i < fmt.Length; i++)
        {
            if (fmt[i] == '{')
            {
                if (i + 1 < fmt.Length && fmt[i + 1] == '{')
                {
                    sb.Append('{');
                    i++;
                    continue;
                }
                var close = fmt.IndexOf('}', i + 1);
                if (close < 0)
                    throw new FormatException("Unclosed '{' in difficulty format.");
                var key = fmt[(i + 1)..close];
                sb.Append(key switch
                {
                    "diff" => origVer,
                    "rate" => rateStr,
                    "bpm" => bpm,
                    "bpm_orig" => bpmOrig,
                    "od" => od,
                    "pct" => pct,
                    "ln" => ln,
                    "mirror" => mirror,
                    "msd" => msd?.ToString("F2", CultureInfo.InvariantCulture) ?? "…",
                    _ => throw new FormatException($"Unknown placeholder '{{{key}}}'")
                });
                i = close;
            }
            else if (fmt[i] == '}')
            {
                if (i + 1 < fmt.Length && fmt[i + 1] == '}')
                {
                    sb.Append('}');
                    i++;
                    continue;
                }
                throw new FormatException("Unmatched '}' in difficulty format.");
            }
            else
            {
                sb.Append(fmt[i]);
            }
        }

        var result = sb.ToString();
        if (!string.IsNullOrEmpty(ln) && !fmt.Contains("{ln", StringComparison.Ordinal))
            result = $"{result} [{ln}]";
        if (!string.IsNullOrEmpty(mirror) && !fmt.Contains("{mirror", StringComparison.Ordinal))
            result = $"{result} [{mirror}]";
        return result;
    }

    public static (string Text, string NewVersion, string OriginalAudio, string NewAudio) BuildRate(
        OsuDocument sourceDoc,
        double rate,
        string fmt,
        bool scaleOdFlag,
        string? audioName = null,
        double? odOverride = null,
        double? hpOverride = null,
        LnMode lnMode = LnMode.Off,
        LnDensity lnDensity = LnDensity.Head,
        LnGap lnGap = LnGap.Beat1_4,
        string msdVersion = MsdCalculator.DefaultVersion,
        MirrorRange? mirror = null)
    {
        var lnActive = lnMode != LnMode.Off;
        ValidateRate(rate, allowOriginal: lnActive || mirror is not null || odOverride is not null || hpOverride is not null);
        var isOriginalRate = Math.Abs(rate - 1.0) < 1e-9;

        var doc = sourceDoc.Clone();
        var gen = doc.GetSection("General");
        var meta = doc.GetSection("Metadata");
        var diff = doc.GetSection("Difficulty");
        var timing = doc.GetSection("TimingPoints");

        var origBpm = OsuFile.MainBpm(timing);
        var origVer = OsuMsd.OriginalName(sourceDoc);
        var audio = OsuFile.GetKv(gen, "AudioFilename") ?? "audio.mp3";
        var newAudio = audioName ?? (isOriginalRate
            ? audio
            : $"{Path.GetFileNameWithoutExtension(audio)}_{FormatRate(rate)}x.mp3");

        if (odOverride is { } odVal)
        {
            if (!double.IsFinite(odVal) || odVal < 0 || odVal > 10)
                throw new ArgumentException("OD must be between 0 and 10.");
            OsuFile.SetKv(diff, "OverallDifficulty", odVal.ToString("G", CultureInfo.InvariantCulture));
        }
        else if (scaleOdFlag && !isOriginalRate && OsuFile.GetKv(diff, "OverallDifficulty") is { } rawOd &&
                 double.TryParse(rawOd, NumberStyles.Float, CultureInfo.InvariantCulture, out var parsedOd))
        {
            OsuFile.SetKv(diff, "OverallDifficulty", ScaleOd(parsedOd, rate).ToString("G", CultureInfo.InvariantCulture));
        }

        if (hpOverride is { } hpVal)
        {
            if (!double.IsFinite(hpVal) || hpVal < 0 || hpVal > 10)
                throw new ArgumentException("HP must be between 0 and 10.");
            OsuFile.SetKv(diff, "HPDrainRate", hpVal.ToString("G", CultureInfo.InvariantCulture));
        }

        var lnTag = LnTransformer.ModeTag(lnMode, lnDensity, lnGap);
        var mirrorTag = mirror?.Tag ?? "";
        var newVer = FormatVersion(fmt, origVer, rate, origBpm, OsuFile.GetKv(diff, "OverallDifficulty") ?? "?", lnTag, mirror: mirrorTag);

        OsuFile.SetKv(gen, "AudioFilename", newAudio);
        if (!isOriginalRate)
        {
            var prev = OsuFile.GetKv(gen, "PreviewTime");
            if (!string.IsNullOrEmpty(prev) && prev != "-1")
                OsuFile.SetKv(gen, "PreviewTime", ScaleTimestamp(prev, rate));
            var lead = OsuFile.GetKv(gen, "AudioLeadIn");
            if (!string.IsNullOrEmpty(lead))
                OsuFile.SetKv(gen, "AudioLeadIn", ScaleTimestamp(lead, rate));
        }

        OsuFile.SetKv(meta, "Version", newVer);
        OsuFile.SetKv(meta, "BeatmapID", "0");
        var tags = OsuFile.GetKv(meta, "Tags") ?? "";
        OsuFile.SetKv(meta, "Tags", $"{tags} {GenTag}".Trim());

        var editor = doc.GetSection("Editor");
        var bookmarks = OsuFile.GetKv(editor, "Bookmarks");
        if (!string.IsNullOrEmpty(bookmarks) && !isOriginalRate)
        {
            var scaled = bookmarks.Split(',')
                .Where(x => !string.IsNullOrWhiteSpace(x))
                .Select(x => ScaleTimestamp(x, rate));
            OsuFile.SetKv(editor, "Bookmarks", string.Join(",", scaled));
        }

        var rawTiming = timing.ToList();
        var rawEvents = doc.GetSection("Events").ToList();
        var keysStr = OsuFile.GetKv(diff, "CircleSize") ?? "4";
        var keys = double.TryParse(keysStr, NumberStyles.Float, CultureInfo.InvariantCulture, out var kVal) ? kVal : 4.0;

        foreach (var section in doc.Sections)
        {
            if (section.Name == "TimingPoints" && !isOriginalRate)
            {
                var scaled = ScaleTiming(section.Lines, rate);
                section.Lines.Clear();
                section.Lines.AddRange(scaled);
            }
            else if (section.Name == "Events" && !isOriginalRate)
            {
                var scaled = ScaleEvents(section.Lines, rate);
                section.Lines.Clear();
                section.Lines.AddRange(scaled);
            }
            else if (section.Name == "HitObjects")
            {
                if (mirror is not null)  // before LN and rate scaling: its section times are on the original map
                {
                    var mirrored = MapMirror.MirrorObjects(section.Lines, (int)Math.Round(keys), mirror.StartMs, mirror.EndMs, mirror.Order);
                    section.Lines.Clear();
                    section.Lines.AddRange(mirrored);
                }
                if (lnActive)
                {
                    var transformed = LnTransformer.TransformHitObjects(
                        section.Lines, rawTiming, keys, lnMode, lnDensity, lnGap, rawEvents);
                    section.Lines.Clear();
                    section.Lines.AddRange(transformed);
                }
                if (!isOriginalRate)
                {
                    var scaled = ScaleObjects(section.Lines, rate);
                    section.Lines.Clear();
                    section.Lines.AddRange(scaled);
                }
            }
        }

        if (UsesMsd(fmt))
        {
            var msd = OsuMsd.Calculate(doc, msdVersion);
            newVer = FormatVersion(fmt, origVer, rate, origBpm, OsuFile.GetKv(diff, "OverallDifficulty") ?? "?", lnTag, msd, mirrorTag);
            if (newVer.IndexOfAny(new[] { '\r', '\n' }) >= 0) throw new FormatException("Difficulty names must fit on one line.");
            OsuFile.SetKv(meta, "Version", newVer);
            // Preserve a clean display name when using this difficulty as a later source.
            OsuMsd.RecordName(doc, origVer + $" ({FormatRate(rate)}x)" +
                (string.IsNullOrEmpty(lnTag) ? "" : $" [{lnTag}]") + (mirrorTag.Length == 0 ? "" : $" [{mirrorTag}]"), newVer);
        }
        return (doc.Serialize(), newVer, audio, newAudio);
    }
}
