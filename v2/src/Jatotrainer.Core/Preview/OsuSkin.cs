using System.Globalization;
using Jatotrainer.Core.Osu;

namespace Jatotrainer.Core.Preview;

public enum BuiltInSkinStyle
{
    None,
    Bars,
    Circles
}

public enum NoteBodyStyle
{
    Stretch = 0,
    CascadeTop = 1,
    CascadeBottom = 2
}

public sealed record SkinEntry(
    string Name,
    string? DirectoryPath,
    BuiltInSkinStyle BuiltInStyle)
{
    public override string ToString() => Name;
}

public sealed class ManiaColumnSkin
{
    public int Column { get; init; }
    public double Width { get; init; } = 30.0;
    public string? NoteImagePath { get; init; }
    public string? NoteHeadPath { get; init; }
    public string? NoteBodyPath { get; init; }
    public string? NoteTailPath { get; init; }
    public string? KeyImagePath { get; init; }
    public string? KeyImageDownPath { get; init; }
    public NoteBodyStyle NoteBodyStyle { get; init; } = NoteBodyStyle.CascadeTop;
    public bool KeyFlipWhenUpsideDown { get; init; } = true;
    public bool NoteFlipWhenUpsideDown { get; init; } = true;
    public bool NoteHeadFlipWhenUpsideDown { get; init; } = true;
    public bool NoteBodyFlipWhenUpsideDown { get; init; } = true;
    public bool NoteTailFlipWhenUpsideDown { get; init; } = true;
}

public sealed class ManiaSkinConfig
{
    public string Name { get; init; } = "Built-in Bars";
    public BuiltInSkinStyle BuiltInStyle { get; init; } = BuiltInSkinStyle.Bars;
    public int Keys { get; init; } = 4;
    public double HitPosition { get; init; } = 402.0;
    public bool UpsideDown { get; init; }
    public bool KeysUnderNotes { get; init; }
    public double? WidthForNoteHeightScale { get; init; }
    public NoteBodyStyle NoteBodyStyle { get; init; } = NoteBodyStyle.CascadeTop;
    public double ColumnLineWidth { get; init; } = 1.0;
    public string? StageHintPath { get; init; }
    public List<ManiaColumnSkin> Columns { get; init; } = new();

    public double TotalWidth => Columns.Sum(c => c.Width);
    public double MinimumColumnWidth => Columns.Count > 0 ? Columns.Min(c => c.Width) : 30.0;
}

public static class OsuSkinLoader
{
    public static SkinEntry BuiltInBars { get; } = new("Built-in Bars", null, BuiltInSkinStyle.Bars);
    public static SkinEntry BuiltInCircles { get; } = new("Built-in Circles", null, BuiltInSkinStyle.Circles);

    public static string? ReadActiveSkinName(string? osuRoot)
    {
        if (string.IsNullOrWhiteSpace(osuRoot) || !Directory.Exists(osuRoot))
            return null;

        try
        {
            var cfgFiles = Directory.EnumerateFiles(osuRoot, "osu!.*.cfg", SearchOption.TopDirectoryOnly)
                .OrderByDescending(File.GetLastWriteTimeUtc);

            foreach (var cfg in cfgFiles)
            {
                foreach (var raw in File.ReadLines(cfg))
                {
                    var line = raw.Trim();
                    if (line.Length == 0 || line.StartsWith('#') || line.StartsWith("//", StringComparison.Ordinal))
                        continue;

                    var eq = line.IndexOf('=');
                    if (eq <= 0)
                        continue;

                    var key = line[..eq].Trim();
                    if (!key.Equals("Skin", StringComparison.OrdinalIgnoreCase))
                        continue;

                    var value = line[(eq + 1)..].Trim();
                    if (!string.IsNullOrEmpty(value))
                        return value;
                }
            }
        }
        catch
        {
        }

        return null;
    }

    public static List<SkinEntry> DiscoverSkins(string? osuRoot)
    {
        var result = new List<SkinEntry>();

        if (!string.IsNullOrWhiteSpace(osuRoot))
        {
            var skinsDir = Path.Combine(osuRoot, "Skins");
            if (Directory.Exists(skinsDir))
            {
                try
                {
                    foreach (var dir in Directory.EnumerateDirectories(skinsDir))
                    {
                        var name = Path.GetFileName(dir);
                        if (string.IsNullOrWhiteSpace(name) || name.StartsWith('.'))
                            continue;
                        result.Add(new SkinEntry(name, dir, BuiltInSkinStyle.None));
                    }
                    result.Sort((a, b) => StringComparer.OrdinalIgnoreCase.Compare(a.Name, b.Name));
                }
                catch
                {
                }
            }
        }

        result.Add(BuiltInBars);
        result.Add(BuiltInCircles);
        return result;
    }

    public static bool Is2xImage(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
            return false;
        var stem = Path.GetFileNameWithoutExtension(path);
        return stem.EndsWith("@2x", StringComparison.OrdinalIgnoreCase);
    }

    public static ManiaSkinConfig LoadManiaSkin(SkinEntry? skin, int keys)
    {
        keys = Math.Max(1, keys);
        var builtInWidth = keys switch
        {
            <= 5 => 44.0,
            <= 7 => 38.0,
            _ => 34.0
        };

        if (skin is null || skin.BuiltInStyle != BuiltInSkinStyle.None ||
            string.IsNullOrWhiteSpace(skin.DirectoryPath) || !Directory.Exists(skin.DirectoryPath))
        {
            var style = skin?.BuiltInStyle is BuiltInSkinStyle.Circles
                ? BuiltInSkinStyle.Circles
                : BuiltInSkinStyle.Bars;
            var name = skin?.Name ?? BuiltInBars.Name;
            return new ManiaSkinConfig
            {
                Name = name,
                BuiltInStyle = style,
                Keys = keys,
                HitPosition = 402.0,
                UpsideDown = false,
                KeysUnderNotes = true,
                ColumnLineWidth = 1.0,
                Columns = Enumerable.Range(0, keys)
                    .Select(c => new ManiaColumnSkin { Column = c, Width = builtInWidth })
                    .ToList()
            };
        }

        var skinDir = Path.GetFullPath(skin.DirectoryPath);
        var iniPath = FindSkinIni(skinDir);
        var section = iniPath is not null ? ParseManiaSection(iniPath, keys) : new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        var widths = ParseColumnWidths(section.GetValueOrDefault("ColumnWidth"), keys, 30.0);
        var hitPos = ParseHitPosition(section.GetValueOrDefault("HitPosition"), 402.0);
        var upsideDown = ParseBool(section.GetValueOrDefault("UpsideDown"));
        var keysUnderNotes = ParseBool(section.GetValueOrDefault("KeysUnderNotes"));
        var widthForNoteHeightScale = ParseOptionalPositiveDouble(section.GetValueOrDefault("WidthForNoteHeightScale"));
        var noteBodyStyle = ParseNoteBodyStyle(section.GetValueOrDefault("NoteBodyStyle"));
        var columnLineWidth = ParseColumnLineWidth(section.GetValueOrDefault("ColumnLineWidth"));
        var stageHintPath = ResolveSkinImage(skinDir, section.GetValueOrDefault("StageHint"), "mania-stage-hint");

        var globalKeyFlip = ParseBool(section.GetValueOrDefault("KeyFlipWhenUpsideDown"), true);
        var globalNoteFlip = ParseBool(section.GetValueOrDefault("NoteFlipWhenUpsideDown"), true);
        var globalHeadFlip = ParseBool(section.GetValueOrDefault("NoteFlipWhenUpsideDownH"), globalNoteFlip);
        var globalBodyFlip = ParseBool(section.GetValueOrDefault("NoteFlipWhenUpsideDownL"), globalNoteFlip);
        var globalTailFlip = ParseBool(section.GetValueOrDefault("NoteFlipWhenUpsideDownT"), globalNoteFlip);

        var columns = new List<ManiaColumnSkin>(keys);
        for (var i = 0; i < keys; i++)
        {
            var slot = DefaultSlotToken(keys, i);
            var notePath = ResolveSkinImage(skinDir, section.GetValueOrDefault($"NoteImage{i}"), $"mania-note{slot}");
            var headPath = ResolveSkinImage(skinDir, section.GetValueOrDefault($"NoteImage{i}H"), $"mania-note{slot}H") ?? notePath;
            var bodyPath = ResolveSkinImage(skinDir, section.GetValueOrDefault($"NoteImage{i}L"), $"mania-note{slot}L") ?? notePath;
            var tailPath = ResolveSkinImage(skinDir, section.GetValueOrDefault($"NoteImage{i}T"), $"mania-note{slot}T") ?? headPath;
            var keyPath = ResolveSkinImage(skinDir, section.GetValueOrDefault($"KeyImage{i}"), $"mania-key{slot}");
            var keyDownPath = ResolveSkinImage(skinDir, section.GetValueOrDefault($"KeyImage{i}D"), $"mania-key{slot}D") ?? keyPath;
            var colBodyStyle = ParseNoteBodyStyle(section.GetValueOrDefault($"NoteBodyStyle{i}"), noteBodyStyle);
            var keyFlip = ParseBool(section.GetValueOrDefault($"KeyFlipWhenUpsideDown{i}"), globalKeyFlip);
            var colHasNoteFlip = section.TryGetValue($"NoteFlipWhenUpsideDown{i}", out var rawColNoteFlip);
            var noteFlip = ParseBool(rawColNoteFlip, globalNoteFlip);
            var headFlip = ParseBool(section.GetValueOrDefault($"NoteFlipWhenUpsideDown{i}H"), colHasNoteFlip ? noteFlip : globalHeadFlip);
            var bodyFlip = ParseBool(section.GetValueOrDefault($"NoteFlipWhenUpsideDown{i}L"), colHasNoteFlip ? noteFlip : globalBodyFlip);
            var tailFlip = ParseBool(section.GetValueOrDefault($"NoteFlipWhenUpsideDown{i}T"), colHasNoteFlip ? noteFlip : globalTailFlip);

            columns.Add(new ManiaColumnSkin
            {
                Column = i,
                Width = widths[i],
                NoteImagePath = notePath,
                NoteHeadPath = headPath,
                NoteBodyPath = bodyPath,
                NoteTailPath = tailPath,
                KeyImagePath = keyPath,
                KeyImageDownPath = keyDownPath,
                NoteBodyStyle = colBodyStyle,
                KeyFlipWhenUpsideDown = keyFlip,
                NoteFlipWhenUpsideDown = noteFlip,
                NoteHeadFlipWhenUpsideDown = headFlip,
                NoteBodyFlipWhenUpsideDown = bodyFlip,
                NoteTailFlipWhenUpsideDown = tailFlip
            });
        }

        var hasAnySprite = columns.Any(c => c.NoteImagePath is not null || c.NoteHeadPath is not null);
        return new ManiaSkinConfig
        {
            Name = skin.Name,
            BuiltInStyle = hasAnySprite ? BuiltInSkinStyle.None : BuiltInSkinStyle.Bars,
            Keys = keys,
            HitPosition = hitPos,
            UpsideDown = upsideDown,
            KeysUnderNotes = hasAnySprite ? keysUnderNotes : true,
            WidthForNoteHeightScale = widthForNoteHeightScale,
            NoteBodyStyle = noteBodyStyle,
            ColumnLineWidth = hasAnySprite ? columnLineWidth : 1.0,
            StageHintPath = stageHintPath,
            Columns = columns
        };
    }

    private static string? FindSkinIni(string skinDir)
    {
        var exact = Path.Combine(skinDir, "skin.ini");
        if (File.Exists(exact))
            return exact;

        try
        {
            return Directory.EnumerateFiles(skinDir, "skin.ini", SearchOption.TopDirectoryOnly).FirstOrDefault();
        }
        catch
        {
            return null;
        }
    }

    private static Dictionary<string, string> ParseManiaSection(string iniPath, int keys)
    {
        var sections = new List<Dictionary<string, string>>();
        Dictionary<string, string>? current = null;

        foreach (var raw in File.ReadLines(iniPath))
        {
            var line = StripIniComment(raw).Trim();
            if (line.Length == 0)
                continue;

            if (line.StartsWith('[') && line.EndsWith(']'))
            {
                var name = line[1..^1].Trim();
                if (name.Equals("Mania", StringComparison.OrdinalIgnoreCase))
                {
                    current = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                    sections.Add(current);
                }
                else
                {
                    current = null;
                }
                continue;
            }

            if (current is null)
                continue;

            var colon = line.IndexOf(':');
            if (colon <= 0)
                continue;

            var k = line[..colon].Trim();
            var v = line[(colon + 1)..].Trim();
            if (!string.IsNullOrEmpty(k))
                current[k] = v;
        }

        foreach (var sec in sections)
        {
            if (sec.TryGetValue("Keys", out var ks) &&
                int.TryParse(ks, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed) &&
                parsed == keys)
            {
                return sec;
            }
        }

        return new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
    }

    private static string StripIniComment(string line)
    {
        var idx = line.IndexOf("//", StringComparison.Ordinal);
        if (idx < 0)
            return line;
        return line[..idx];
    }

    private static double[] ParseColumnWidths(string? raw, int keys, double fallback)
    {
        var result = Enumerable.Repeat(fallback, keys).ToArray();
        if (string.IsNullOrWhiteSpace(raw))
            return result;

        var parts = raw.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (parts.Length == 0)
            return result;

        for (var i = 0; i < keys; i++)
        {
            var token = i < parts.Length ? parts[i] : parts[^1];
            if (double.TryParse(token, NumberStyles.Float, CultureInfo.InvariantCulture, out var parsed))
                result[i] = Math.Clamp(parsed, 10.0, 200.0);
        }
        return result;
    }

    private static double ParseHitPosition(string? raw, double fallback)
    {
        if (string.IsNullOrWhiteSpace(raw))
            return fallback;
        if (double.TryParse(raw.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var parsed))
            return Math.Clamp(parsed, 160.0, 480.0);
        return fallback;
    }

    private static double? ParseOptionalPositiveDouble(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
            return null;
        if (double.TryParse(raw.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var parsed) && parsed > 0)
            return parsed;
        return null;
    }

    private static NoteBodyStyle ParseNoteBodyStyle(string? raw, NoteBodyStyle fallback = NoteBodyStyle.CascadeTop)
    {
        if (!string.IsNullOrWhiteSpace(raw) &&
            int.TryParse(raw.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed))
        {
            return parsed switch
            {
                0 => NoteBodyStyle.Stretch,
                2 => NoteBodyStyle.CascadeBottom,
                _ => NoteBodyStyle.CascadeTop
            };
        }
        return fallback;
    }

    private static double ParseColumnLineWidth(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
            return 1.0;

        var parts = raw.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var values = new List<double>();
        foreach (var part in parts)
        {
            if (double.TryParse(part, NumberStyles.Float, CultureInfo.InvariantCulture, out var parsed))
                values.Add(Math.Clamp(parsed, 0.0, 8.0));
        }

        if (values.Count == 0)
            return 1.0;
        var max = values.Max();
        return max <= 0.01 ? 0.0 : values.FirstOrDefault(v => v > 0.01, max);
    }

    private static bool ParseBool(string? raw, bool defaultValue = false)
    {
        if (string.IsNullOrWhiteSpace(raw))
            return defaultValue;
        var v = raw.Trim();
        if (v == "1" || v.Equals("true", StringComparison.OrdinalIgnoreCase) || v.Equals("yes", StringComparison.OrdinalIgnoreCase))
            return true;
        if (v == "0" || v.Equals("false", StringComparison.OrdinalIgnoreCase) || v.Equals("no", StringComparison.OrdinalIgnoreCase))
            return false;
        return defaultValue;
    }

    private static string DefaultSlotToken(int keys, int col)
    {
        if (keys <= 1)
            return "S";
        if (keys % 2 == 1 && col == keys / 2)
            return "S";

        var distFromEdge = Math.Min(col, keys - 1 - col);
        return distFromEdge % 2 == 0 ? "1" : "2";
    }

    private static string? ResolveSkinImage(string skinDir, string? iniValue, string fallbackStem)
    {
        foreach (var candidateStem in new[] { iniValue, fallbackStem })
        {
            var resolved = ResolveSingleImage(skinDir, candidateStem);
            if (resolved is not null)
                return resolved;
        }
        return null;
    }

    private static string? ResolveSingleImage(string skinDir, string? relSpec)
    {
        if (string.IsNullOrWhiteSpace(relSpec))
            return null;

        var cleaned = relSpec.Trim().TrimStart('/', '\\')
            .Replace('/', Path.DirectorySeparatorChar)
            .Replace('\\', Path.DirectorySeparatorChar);

        if (string.IsNullOrWhiteSpace(cleaned))
            return null;

        var ext = Path.GetExtension(cleaned);
        var hasImageExt = ext.Equals(".png", StringComparison.OrdinalIgnoreCase) ||
                          ext.Equals(".jpg", StringComparison.OrdinalIgnoreCase) ||
                          ext.Equals(".jpeg", StringComparison.OrdinalIgnoreCase);

        var candidates = new List<string>();
        if (hasImageExt)
        {
            var stem = cleaned[..^ext.Length];
            candidates.Add($"{stem}@2x{ext}");
            candidates.Add(cleaned);
            candidates.Add($"{stem}-0@2x{ext}");
            candidates.Add($"{stem}-0{ext}");
        }
        else
        {
            candidates.Add($"{cleaned}@2x.png");
            candidates.Add($"{cleaned}.png");
            candidates.Add($"{cleaned}-0@2x.png");
            candidates.Add($"{cleaned}-0.png");
            candidates.Add($"{cleaned}.jpg");
        }

        foreach (var candidate in candidates)
        {
            try
            {
                var full = Path.GetFullPath(Path.Combine(skinDir, candidate));
                if (!OsuFile.IsWithinDirectory(skinDir, full))
                    continue;
                if (File.Exists(full))
                    return full;
            }
            catch
            {
            }
        }

        return null;
    }
}
