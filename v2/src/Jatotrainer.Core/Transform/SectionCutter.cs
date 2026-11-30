using System.Globalization;
using Jatotrainer.Core.Audio;
using Jatotrainer.Core.Osu;

namespace Jatotrainer.Core.Transform;

/// <summary>
/// Cuts one map down to a practice section: a new difficulty in the same set with only the notes from start to end.
/// The audio and timing stay as they are (no FFmpeg, no extra files); osu! offers Skip up to the section and goes to the
/// results after its last note. shortcut: the intro is skipped, not cut out of the audio; cut the audio too if Skip isn't enough.
/// </summary>
public static class SectionCutter
{
    public const string SectionTag = "jatotrainer-section";

    public static string FormatTime(int ms)
    {
        var t = TimeSpan.FromMilliseconds(Math.Max(0, ms));
        return $"{(int)t.TotalMinutes}:{t.Seconds:00}";
    }

    /// <summary>Parses "1:05", "1:05.250" or plain seconds ("65.25") into milliseconds.</summary>
    public static int? ParseTime(string? text)
    {
        var s = (text ?? "").Trim().Replace(',', '.');
        if (s.Length == 0)
            return null;
        var parts = s.Split(':');
        if (parts.Length > 2)
            return null;
        if (!double.TryParse(parts[^1], NumberStyles.Float, CultureInfo.InvariantCulture, out var sec) || sec < 0)
            return null;
        var minutes = 0;
        if (parts.Length == 2 && (!int.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out minutes)))
            return null;
        if (parts.Length == 2 && sec >= 60)
            return null;
        return (int)Math.Round((minutes * 60 + sec) * 1000);
    }

    /// <summary>Builds the section's .osu text. Keeps notes whose start time is within [startMs, endMs].</summary>
    public static (string Text, string Version, int NoteCount) BuildSection(OsuDocument source, int startMs, int endMs)
    {
        if (startMs < 0 || endMs <= startMs)
            throw new ArgumentException("The section's end must be after its start.");

        var doc = source.Clone();
        var meta = doc.GetSection("Metadata");
        var gen = doc.GetSection("General");
        var objects = doc.GetSection("HitObjects");

        var kept = objects.Where(l => StartTime(l) is { } t && t >= startMs && t <= endMs).ToList();
        if (kept.Count == 0)
            throw new ArgumentException($"No notes between {FormatTime(startMs)} and {FormatTime(endMs)}.");
        objects.Clear();
        objects.AddRange(kept);

        // Breaks outside the section would show the break overlay over nothing; keep only ones inside it.
        var events = doc.GetSection("Events");
        var keptEvents = events.Where(l =>
        {
            var p = l.Split(',');
            if (p.Length < 3 || p[0].Trim() is not ("2" or "Break"))
                return true;
            return double.TryParse(p[1], NumberStyles.Float, CultureInfo.InvariantCulture, out var b0) &&
                   double.TryParse(p[2], NumberStyles.Float, CultureInfo.InvariantCulture, out var b1) &&
                   b0 >= startMs && b1 <= endMs;
        }).ToList();
        events.Clear();
        events.AddRange(keptEvents);

        var editor = doc.GetSection("Editor");
        if (OsuFile.GetKv(editor, "Bookmarks") is { Length: > 0 } marks)
        {
            var inside = marks.Split(',').Where(m => int.TryParse(m.Trim(), out var t) && t >= startMs && t <= endMs);
            OsuFile.SetKv(editor, "Bookmarks", string.Join(",", inside));
        }

        var origVer = OsuFile.GetKv(meta, "Version") ?? "Unknown";
        var version = $"{origVer} ({FormatTime(startMs)}-{FormatTime(endMs)})";
        OsuFile.SetKv(meta, "Version", version);
        OsuFile.SetKv(meta, "BeatmapID", "0");  // a new difficulty: must not claim the original's online ID
        var tags = OsuFile.GetKv(meta, "Tags") ?? "";
        OsuFile.SetKv(meta, "Tags", $"{tags} {SectionTag}".Trim());
        OsuFile.SetKv(gen, "PreviewTime", startMs.ToString(CultureInfo.InvariantCulture));

        return (doc.Serialize(), version, kept.Count);
    }

    /// <summary>Writes the section next to the source map. Returns the new .osu path.</summary>
    public static string WriteSection(string sourceOsuPath, int startMs, int endMs)
    {
        var source = OsuFile.Parse(sourceOsuPath);
        var (text, version, _) = BuildSection(source, startMs, endMs);
        var meta = source.GetSection("Metadata");
        var folder = Path.GetDirectoryName(Path.GetFullPath(sourceOsuPath))!;
        var rawStem = $"{OsuFile.GetKv(meta, "Artist")} - {OsuFile.GetKv(meta, "Title")} ({OsuFile.GetKv(meta, "Creator")}) [{version}]";
        var stem = RateBuilder.FitStem(folder, rawStem, ".osu", maxStem: 160, fallbackPrefix: "section", fallbackSeed: rawStem);
        var (published, _) = RateGenerator.PublishUnique(folder, stem + ".osu", text);
        return Path.Combine(folder, published);
    }

    private static int? StartTime(string line)
    {
        var p = line.Split(',');
        return p.Length >= 5 && double.TryParse(p[2], NumberStyles.Float, CultureInfo.InvariantCulture, out var t)
            ? (int)Math.Round(t)
            : null;
    }
}
