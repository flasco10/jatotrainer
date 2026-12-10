namespace Jatotrainer.Core.Models;

public enum LnMode
{
    Off,
    LnToNotes,
    NotesToLn
}

public enum LnDensity
{
    Head,
    HeadTail,
    Beat1_1,
    Beat1_2,
    Beat1_3,
    Beat1_4,
    Beat1_6,
    Beat1_8
}

public enum LnGap
{
    Beat1_1,
    Beat1_2,
    Beat1_3,
    Beat1_4,
    Beat1_6,
    Beat1_8
}

public sealed class BeatmapInfo
{
    public bool Generated { get; init; }
    public bool IsRecentImport { get; init; }
    public string Path { get; init; } = "";
    public string Artist { get; init; } = "?";
    public string Title { get; init; } = "?";
    public string Creator { get; init; } = "?";
    public string Version { get; init; } = "?";
    public int BeatmapId { get; init; }
    public int Keys { get; init; } = 4;
    public string Od { get; init; } = "?";
    public int Bpm { get; init; }

    public string ArtistTitle => $"{Artist} - {Title}";
    public string KeysLabel => $"{Keys}K";
    public string BpmLabel => $"{Bpm}";
    /// <summary>"Difficulty · mapper", leaving out parts the scan couldn't read (stored as "?" or empty).</summary>
    public string DetailLine => string.Join(" · ", new[] { Version, Creator }.Where(s => !string.IsNullOrWhiteSpace(s) && s.Trim() != "?"));

    private string? _searchHaystack;
    public string SearchHaystack => _searchHaystack ??= $"{Artist} {Title} {Creator} {Version}".ToLowerInvariant();
}

public static class ChartLibrarySorter
{
    public static readonly IReadOnlyList<string> Options =
    [
        "Sort: Title",
        "Sort: Mapper",
        "Sort: BPM ↑",
        "Sort: BPM ↓",
        "Sort: Keys"
    ];

    /// <summary>Column-header click: sort by that column, or flip its direction if it's already the sort.
    /// column is "Title", "Mapper", "Keys" or "BPM".</summary>
    public static string Toggle(string? current, string column)
    {
        var ascending = column == "BPM" ? "Sort: BPM ↑" : $"Sort: {column}";
        return current == ascending ? $"Sort: {column} ↓" : ascending;
    }

    /// <summary>"▲" / "▼" when this column is the current sort, otherwise "".</summary>
    public static string Arrow(string? current, string column) =>
        current == $"Sort: {column} ↓" ? "▼"
        : current == (column == "BPM" ? "Sort: BPM ↑" : $"Sort: {column}") ? "▲"
        : "";

    public static IEnumerable<BeatmapInfo> Apply(IEnumerable<BeatmapInfo> source, string? sortOption) =>
        sortOption is not null && sortOption.EndsWith(" ↓") && sortOption != "Sort: BPM ↓"
            ? Apply(source, sortOption[..^2]).Reverse()  // descending Title / Mapper / Keys
            : ApplyAscending(source, sortOption);

    private static IEnumerable<BeatmapInfo> ApplyAscending(IEnumerable<BeatmapInfo> source, string? sortOption) => sortOption switch
    {
        "Sort: Mapper" => source
            .OrderBy(m => m.Creator, StringComparer.OrdinalIgnoreCase)
            .ThenBy(m => m.Artist, StringComparer.OrdinalIgnoreCase)
            .ThenBy(m => m.Title, StringComparer.OrdinalIgnoreCase)
            .ThenBy(m => m.Version, StringComparer.OrdinalIgnoreCase),
        "Sort: BPM ↑" => source
            .OrderBy(m => m.Bpm)
            .ThenBy(m => m.Artist, StringComparer.OrdinalIgnoreCase)
            .ThenBy(m => m.Title, StringComparer.OrdinalIgnoreCase),
        "Sort: BPM ↓" => source
            .OrderByDescending(m => m.Bpm)
            .ThenBy(m => m.Artist, StringComparer.OrdinalIgnoreCase)
            .ThenBy(m => m.Title, StringComparer.OrdinalIgnoreCase),
        "Sort: Keys" => source
            .OrderBy(m => m.Keys)
            .ThenBy(m => m.Artist, StringComparer.OrdinalIgnoreCase)
            .ThenBy(m => m.Title, StringComparer.OrdinalIgnoreCase)
            .ThenBy(m => m.Version, StringComparer.OrdinalIgnoreCase),
        _ => source
            .OrderBy(m => m.Artist, StringComparer.OrdinalIgnoreCase)
            .ThenBy(m => m.Title, StringComparer.OrdinalIgnoreCase)
            .ThenBy(m => m.Keys)
            .ThenBy(m => m.Version, StringComparer.OrdinalIgnoreCase)
    };
}

public sealed record OsuSelection(
    string? Path,
    string? Folder,
    string? File,
    string? SongsDir,
    int BeatmapId,
    string? Artist,
    string? Title,
    string? Mapper,
    string? Version,
    string? Md5
);

public sealed class ScanStats
{
    public int Folders { get; set; }
    public int Files { get; set; }
    public int Mania { get; set; }
    public int FromOsuDb { get; set; }
    public int Errors { get; set; }
}

public sealed record RateResult(
    string Path,
    string Version,
    double Rate,
    bool Created,
    string AudioPath,
    bool Updated = false
);

public sealed record RateGenerationRequest(
    BeatmapInfo Beatmap,
    IReadOnlyList<double> Rates,
    string Format,
    bool Pitch,
    bool ScaleOd,
    double? OdOverride = null,
    double? HpOverride = null,
    int Bitrate = 192,
    LnMode LnMode = LnMode.Off,
    LnDensity LnDensity = LnDensity.Head,
    LnGap LnGap = LnGap.Beat1_4,
    bool TrimAudio = true,
    string MsdVersion = "0.72.3",
    bool IncludeBaseMsd = false,
    string BaseMsdFormat = "{diff} [{msd} MSD]",
    Jatotrainer.Core.Transform.MirrorRange? Mirror = null,
    // "Different random per rate": each rate's own lane order (falls back to Mirror for a rate not listed).
    IReadOnlyDictionary<double, Jatotrainer.Core.Transform.MirrorRange>? MirrorByRate = null
);
