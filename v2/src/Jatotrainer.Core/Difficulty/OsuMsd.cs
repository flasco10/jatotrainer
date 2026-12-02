using System.Collections.Concurrent;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Jatotrainer.Core.Osu;
using Jatotrainer.Core.Transform;

namespace Jatotrainer.Core.Difficulty;

public static class OsuMsd
{
    private const string Marker = "// jatotrainer-msd-name:";
    private sealed record NameHistory(string Original, string Applied);
    private static readonly ConcurrentDictionary<string, Lazy<double>> Cache = new();

    public static double Calculate(OsuDocument document, string version)
    {
        if (OsuFile.GetKv(document.GetSection("General"), "Mode") != "3" ||
            !double.TryParse(OsuFile.GetKv(document.GetSection("Difficulty"), "CircleSize"),
                NumberStyles.Float, CultureInfo.InvariantCulture, out var keys) || keys != 4)
            throw new NotSupportedException("MSD naming currently supports 4K osu!mania charts only.");
        var lines = document.GetSection("HitObjects");
        var key = version + ":" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(string.Join("\n", lines))));
        if (Cache.Count > 256) Cache.Clear();
        return Cache.GetOrAdd(key, _ => new Lazy<double>(() =>
        {
            var objects = new List<(int StartMs, int Column, int? EndMs)>();
            foreach (var line in lines)
            {
                if (string.IsNullOrWhiteSpace(line) || line.TrimStart().StartsWith("//")) continue;
                var fields = line.Split(',');
                if (fields.Length < 5 || !int.TryParse(fields[0], out var x) || !int.TryParse(fields[2], out var time)
                    || !int.TryParse(fields[3], out var type) || (type & (1 | 128)) == 0)
                    throw new FormatException("Cannot calculate MSD: invalid mania hit object.");
                objects.Add((time, Math.Clamp(x, 0, 511) * 4 / 512, null));
            }
            if (objects.Count > 0 && objects.Min(o => o.StartMs) is var first && first < 0)
                objects = objects.Select(o => (checked(o.StartMs - first), o.Column, o.EndMs)).ToList();
            return MsdCalculator.Calculate(objects, version);
        })).Value;
    }

    public static string OriginalName(OsuDocument document)
    {
        var metadata = document.GetSection("Metadata");
        var current = OsuFile.GetKv(metadata, "Version") ?? "Unknown";
        var marker = metadata.LastOrDefault(line => line.StartsWith(Marker));
        if (marker is not null)
        {
            try
            {
                var history = JsonSerializer.Deserialize<NameHistory>(Encoding.UTF8.GetString(Convert.FromBase64String(marker[Marker.Length..])));
                if (history?.Applied == current) return history.Original;
            }
            catch { /* A missing/edited history marker does not invalidate the beatmap. */ }
        }
        return current;
    }

    public static void RecordName(OsuDocument document, string original, string applied)
    {
        var metadata = document.GetSection("Metadata");
        metadata.RemoveAll(line => line.StartsWith(Marker));
        while (metadata.Count > 0 && string.IsNullOrWhiteSpace(metadata[^1])) metadata.RemoveAt(metadata.Count - 1);
        metadata.Add(HistoryLine(original, applied));
    }

    private static string HistoryLine(string original, string applied) => Marker +
        Convert.ToBase64String(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(new NameHistory(original, applied))));

    // Change only the Version line and our own history comment, preserving every other source line verbatim.
    public static (string Text, string Version) RenameBase(string source, string format, string calculatorVersion)
    {
        if (!RateBuilder.UsesMsd(format)) throw new ArgumentException("The base difficulty format must contain {msd}.");
        var doc = OsuFile.ParseText(source);
        var original = OriginalName(doc);
        var msd = Calculate(doc, calculatorVersion);
        var version = RateBuilder.FormatVersion(format, original, 1, OsuFile.MainBpm(doc.GetSection("TimingPoints")),
            OsuFile.GetKv(doc.GetSection("Difficulty"), "OverallDifficulty") ?? "?", msd: msd);
        if (version.IndexOfAny(new[] { '\r', '\n' }) >= 0) throw new FormatException("Difficulty names must fit on one line.");
        var section = Regex.Match(source, @"(?ms)^\[Metadata\][^\r\n]*(?:\r?\n)(.*?)(?=^\[|\z)");
        if (!section.Success) throw new FormatException("Beatmap has no Metadata section.");
        var body = section.Groups[1].Value;
        if (!Regex.IsMatch(body, @"(?m)^[ \t]*Version[ \t]*:")) throw new FormatException("Beatmap has no difficulty name.");
        body = Regex.Replace(body, @"(?m)^[ \t]*Version[ \t]*:[^\r\n]*", _ => "Version:" + version);
        body = Regex.Replace(body, @"(?m)^// jatotrainer-msd-name:[^\r\n]*(?:\r?\n)?", "");
        var newline = source.Contains("\r\n") ? "\r\n" : "\n";
        if (!body.EndsWith("\n")) body += newline;
        body += HistoryLine(original, version) + newline;
        return (source[..section.Groups[1].Index] + body + source[(section.Groups[1].Index + section.Groups[1].Length)..], version);
    }
}
