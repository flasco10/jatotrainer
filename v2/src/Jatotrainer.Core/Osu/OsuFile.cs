using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Jatotrainer.Core.Models;

namespace Jatotrainer.Core.Osu;

public sealed class OsuSection
{
    public string Name { get; }
    public List<string> Lines { get; }

    public OsuSection(string name, List<string> lines)
    {
        Name = name;
        Lines = lines;
    }
}

public sealed class OsuDocument
{
    public string Header { get; }
    public List<OsuSection> Sections { get; }

    public OsuDocument(string header, List<OsuSection> sections)
    {
        Header = header;
        Sections = sections;
    }

    public List<string> GetSection(string name)
    {
        foreach (var section in Sections)
        {
            if (section.Name == name)
                return section.Lines;
        }
        return [];
    }

    public OsuDocument Clone()
    {
        var cloned = new List<OsuSection>(Sections.Count);
        foreach (var section in Sections)
            cloned.Add(new OsuSection(section.Name, [.. section.Lines]));
        return new OsuDocument(Header, cloned);
    }

    public string Serialize()
    {
        var sb = new StringBuilder();
        sb.Append(Header).Append("\r\n");
        foreach (var section in Sections)
        {
            sb.Append("\r\n[").Append(section.Name).Append("]\r\n");
            if (section.Lines.Count > 0)
            {
                sb.Append(string.Join("\r\n", section.Lines)).Append("\r\n");
            }
        }
        return sb.ToString();
    }
}

public static partial class OsuFile
{
    private static readonly string[] HeaderSections = ["General", "Metadata", "Difficulty"];

    [GeneratedRegex(@"^\[(.+)\]\s*$")]
    private static partial Regex SectionRegex();

    public static OsuDocument Parse(string path)
        => ParseText(File.ReadAllText(path, Encoding.UTF8));

    public static OsuDocument ParseText(string text)
    {
        if (text.StartsWith('\uFEFF'))
            text = text[1..];

        var lines = SplitLines(text);
        var header = lines.Count > 0 ? lines[0] : "osu file format v14";
        var sections = new List<OsuSection>();
        string? name = null;
        var current = new List<string>();

        for (var i = 1; i < lines.Count; i++)
        {
            var line = lines[i];
            var match = SectionRegex().Match(line);
            if (match.Success)
            {
                if (name is not null)
                {
                    TrimTrailingBlanks(current);
                    sections.Add(new OsuSection(name, current));
                }
                name = match.Groups[1].Value;
                current = [];
            }
            else
            {
                current.Add(line);
            }
        }

        if (name is not null)
        {
            TrimTrailingBlanks(current);
            sections.Add(new OsuSection(name, current));
        }

        return new OsuDocument(header, sections);
    }

    private static List<string> SplitLines(string text)
    {
        var lines = new List<string>();
        using var reader = new StringReader(text);
        string? line;
        while ((line = reader.ReadLine()) is not null)
            lines.Add(line);
        return lines;
    }

    private static void TrimTrailingBlanks(List<string> lines)
    {
        while (lines.Count > 0 && string.IsNullOrWhiteSpace(lines[^1]))
            lines.RemoveAt(lines.Count - 1);
    }

    public static string? GetKv(IReadOnlyList<string> lines, string key)
    {
        var prefix = key + ":";
        foreach (var line in lines)
        {
            if (line.StartsWith(prefix, StringComparison.Ordinal))
                return line[prefix.Length..].Trim();
        }
        return null;
    }

    public static void SetKv(List<string> lines, string key, string value)
    {
        var prefix = key + ":";
        var formatted = key is "AudioFilename" or "PreviewTime" ? $"{key}: {value}" : $"{key}:{value}";
        for (var i = 0; i < lines.Count; i++)
        {
            if (lines[i].StartsWith(prefix, StringComparison.Ordinal))
            {
                lines[i] = formatted;
                return;
            }
        }
        lines.Add(formatted);
    }

    public static double MainBpm(IEnumerable<string> timingLines)
    {
        foreach (var line in timingLines)
        {
            var p = line.Split(',');
            if (p.Length < 2)
                continue;
            if (!double.TryParse(p[1], NumberStyles.Float, CultureInfo.InvariantCulture, out var beat))
                continue;
            var uninherited = p.Length > 6 ? p[6].Trim() != "0" : beat > 0;
            if (uninherited && beat > 0)
                return 60000.0 / beat;
        }
        return 0.0;
    }

    public static BeatmapInfo? ReadHeaderInfo(string path, string genTag = "mmr-gen", bool isRecentImport = false)
    {
        var lines = new Dictionary<string, List<string>>
        {
            ["General"] = [],
            ["Metadata"] = [],
            ["Difficulty"] = [],
            ["TimingPoints"] = []
        };
        var seen = new HashSet<string>(StringComparer.Ordinal);
        string? section = null;

        using (var reader = new StreamReader(path, Encoding.UTF8, detectEncodingFromByteOrderMarks: true))
        {
            string? line;
            while ((line = reader.ReadLine()) is not null)
            {
                if (line.StartsWith('['))
                {
                    var m = SectionRegex().Match(line);
                    if (m.Success)
                    {
                        if (section == "General" && GetKv(lines["General"], "Mode") != "3")
                            return null;
                        section = m.Groups[1].Value;
                        seen.Add(section);
                        if (section == "HitObjects")
                            break;
                        continue;
                    }
                }

                if (section is not null && lines.TryGetValue(section, out var target))
                {
                    target.Add(line);
                    if (section == "TimingPoints" && HeaderSections.All(seen.Contains) && MainBpm([line]) > 0)
                        break;
                }
            }
        }

        var general = lines["General"];
        if (GetKv(general, "Mode") != "3")
            return null;

        var meta = lines["Metadata"];
        var diff = lines["Difficulty"];
        var timing = lines["TimingPoints"];

        var tags = (GetKv(meta, "Tags") ?? "").Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        var bidRaw = GetKv(meta, "BeatmapID") ?? "0";
        var bid = int.TryParse(bidRaw, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsedBid) ? parsedBid : 0;
        var csRaw = GetKv(diff, "CircleSize") ?? "4";
        var keys = double.TryParse(csRaw, NumberStyles.Float, CultureInfo.InvariantCulture, out var parsedCs) ? (int)parsedCs : 4;

        return new BeatmapInfo
        {
            Generated = tags.Contains(genTag, StringComparer.Ordinal),
            IsRecentImport = isRecentImport,
            Path = path,
            Artist = string.IsNullOrEmpty(GetKv(meta, "Artist")) ? "?" : GetKv(meta, "Artist")!,
            Title = string.IsNullOrEmpty(GetKv(meta, "Title")) ? "?" : GetKv(meta, "Title")!,
            Creator = string.IsNullOrEmpty(GetKv(meta, "Creator")) ? "?" : GetKv(meta, "Creator")!,
            Version = string.IsNullOrEmpty(GetKv(meta, "Version")) ? "?" : GetKv(meta, "Version")!,
            BeatmapId = bid,
            Keys = keys,
            Od = GetKv(diff, "OverallDifficulty") ?? "?",
            Bpm = (int)Math.Round(MainBpm(timing))
        };
    }

    public static string? FindBackgroundPath(string osuPath)
    {
        var baseDir = Path.GetFullPath(Path.GetDirectoryName(osuPath) ?? "");
        var inEvents = false;
        using var reader = new StreamReader(osuPath, Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
        string? line;
        while ((line = reader.ReadLine()) is not null)
        {
            if (line.StartsWith('['))
            {
                var m = SectionRegex().Match(line);
                if (m.Success)
                {
                    if (inEvents)
                        break;
                    inEvents = m.Groups[1].Value == "Events";
                    continue;
                }
            }
            if (!inEvents || string.IsNullOrWhiteSpace(line) || line.TrimStart().StartsWith("//", StringComparison.Ordinal))
                continue;

            var fields = SplitCsvLine(line);
            if (fields.Count >= 3 && fields[0].Trim() is "0" or "Background")
            {
                var rel = fields[2].Replace('\\', Path.DirectorySeparatorChar).Replace('/', Path.DirectorySeparatorChar);
                var candidate = Path.GetFullPath(Path.Combine(baseDir, rel));
                if (IsWithinDirectory(baseDir, candidate) && File.Exists(candidate))
                    return candidate;
                return null;
            }
        }
        return null;
    }

    public static bool IsWithinDirectory(string baseDir, string candidatePath)
    {
        var normalizedBase = Path.GetFullPath(baseDir).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
            + Path.DirectorySeparatorChar;
        var normalizedCandidate = Path.GetFullPath(candidatePath);
        return normalizedCandidate.StartsWith(normalizedBase, StringComparison.OrdinalIgnoreCase);
    }

    public static List<string> SplitCsvLine(string line)
    {
        var result = new List<string>();
        var current = new StringBuilder();
        var inQuotes = false;
        for (var i = 0; i < line.Length; i++)
        {
            var c = line[i];
            if (c == '"')
            {
                if (inQuotes && i + 1 < line.Length && line[i + 1] == '"')
                {
                    current.Append('"');
                    i++;
                }
                else
                {
                    inQuotes = !inQuotes;
                }
            }
            else if (c == ',' && !inQuotes)
            {
                result.Add(current.ToString());
                current.Clear();
            }
            else
            {
                current.Append(c);
            }
        }
        result.Add(current.ToString());
        return result;
    }
}
