using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;
using Jatotrainer.Core.Models;
using OsuMemoryDataProvider;
using OsuMemoryDataProvider.OsuMemoryModels.Direct;

namespace Jatotrainer.Core.Osu;

public sealed class OsuMemoryService : IDisposable
{
    private static readonly string[] TosuUrls =
    [
        "http://127.0.0.1:24050/json/v2",
        "http://127.0.0.1:24050/json"
    ];

    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromMilliseconds(800) };

    private readonly object _lock = new();
    private StructuredOsuMemoryReader? _reader;
    private readonly CurrentBeatmap _beatmap = new();

    public OsuSelection? PollCurrentSelection()
    {
        if (OperatingSystem.IsWindows())
        {
            var direct = TryReadMemory();
            if (direct is not null)
                return direct;
        }

        return TryFetchTosu();
    }

    private OsuSelection? TryReadMemory()
    {
        lock (_lock)
        {
            try
            {
                _reader ??= StructuredOsuMemoryReader.Instance;
                if (!_reader.CanRead || !_reader.TryRead(_beatmap))
                    return null;
                if (string.IsNullOrWhiteSpace(_beatmap.FolderName) ||
                    string.IsNullOrWhiteSpace(_beatmap.OsuFileName) ||
                    !_beatmap.OsuFileName.EndsWith(".osu", StringComparison.OrdinalIgnoreCase))
                {
                    return null;
                }

                return new OsuSelection(
                    Path: null,
                    Folder: _beatmap.FolderName,
                    File: _beatmap.OsuFileName,
                    SongsDir: null,
                    BeatmapId: Math.Max(0, _beatmap.Id),
                    Artist: null,
                    Title: null,
                    Mapper: null,
                    Version: null,
                    Md5: _beatmap.Md5
                );
            }
            catch
            {
                return null;
            }
        }
    }

    private static OsuSelection? TryFetchTosu()
    {
        foreach (var url in TosuUrls)
        {
            try
            {
                using var stream = Http.GetStreamAsync(url).GetAwaiter().GetResult();
                using var doc = JsonDocument.Parse(stream);
                var parsed = ExtractTosuSelection(doc.RootElement);
                if (parsed is not null)
                    return parsed;
            }
            catch
            {
                // Try next endpoint.
            }
        }
        return null;
    }

    private static string? Str(JsonElement obj, params string[] path)
    {
        var cur = obj;
        foreach (var key in path)
        {
            if (cur.ValueKind != JsonValueKind.Object || !cur.TryGetProperty(key, out cur))
                return null;
        }
        return cur.ValueKind == JsonValueKind.String ? cur.GetString() : null;
    }

    private static int Int(JsonElement obj, params string[] path)
    {
        var cur = obj;
        foreach (var key in path)
        {
            if (cur.ValueKind != JsonValueKind.Object || !cur.TryGetProperty(key, out cur))
                return 0;
        }
        return cur.ValueKind == JsonValueKind.Number && cur.TryGetInt32(out var v) ? v : 0;
    }

    public static OsuSelection? ExtractTosuSelection(JsonElement root)
    {
        if (root.ValueKind != JsonValueKind.Object)
            return null;

        var path = Str(root, "directPath", "beatmapFile");
        var folder = Str(root, "folders", "beatmap") ?? Str(root, "menu", "bm", "path", "folder");
        var file = Str(root, "files", "beatmap") ?? Str(root, "menu", "bm", "path", "file");
        var songs = Str(root, "folders", "songs") ?? Str(root, "settings", "folders", "songs");

        var bid = Int(root, "beatmap", "id");
        if (bid == 0) bid = Int(root, "menu", "bm", "id");

        var artist = Str(root, "beatmap", "artist") ?? Str(root, "menu", "bm", "metadata", "artist");
        var title = Str(root, "beatmap", "title") ?? Str(root, "menu", "bm", "metadata", "title");
        var mapper = Str(root, "beatmap", "mapper") ?? Str(root, "menu", "bm", "metadata", "mapper");
        var version = Str(root, "beatmap", "version") ?? Str(root, "menu", "bm", "metadata", "difficulty");
        var md5 = Str(root, "beatmap", "checksum") ?? Str(root, "beatmap", "md5")
                  ?? Str(root, "menu", "bm", "md5") ?? Str(root, "menu", "bm", "checksum");

        if (string.IsNullOrEmpty(path) && string.IsNullOrEmpty(file) && bid == 0 &&
            (string.IsNullOrEmpty(title) || string.IsNullOrEmpty(version)))
        {
            return null;
        }

        return new OsuSelection(path, folder, file, songs, bid, artist, title, mapper, version, md5);
    }

    private static string Simplify(string? text)
        => Regex.Replace((text ?? "").ToLowerInvariant(), @"[\W_]+", "");

    private static string? FileMd5(string path)
    {
        try
        {
            using var stream = File.OpenRead(path);
            var hash = MD5.HashData(stream);
            return Convert.ToHexString(hash).ToLowerInvariant();
        }
        catch
        {
            return null;
        }
    }

    private static List<BeatmapInfo> PickByMd5(List<BeatmapInfo> hits, OsuSelection sel)
    {
        if (hits.Count > 1 && !string.IsNullOrEmpty(sel.Md5) && sel.Md5.Length == 32)
        {
            var exact = hits.Where(m => string.Equals(FileMd5(m.Path), sel.Md5, StringComparison.OrdinalIgnoreCase)).ToList();
            if (exact.Count > 0)
                return exact;
        }
        return hits;
    }

    public static (BeatmapInfo? Match, int Candidates) MatchSelection(
        IReadOnlyList<BeatmapInfo> maps,
        OsuSelection? sel,
        string? songsDir)
    {
        if (sel is null)
            return (null, 0);

        var byPath = new Dictionary<string, BeatmapInfo>(maps.Count, StringComparer.OrdinalIgnoreCase);
        foreach (var map in maps)
            byPath[Path.GetFullPath(map.Path)] = map;

        var candidates = new List<string>();
        if (!string.IsNullOrEmpty(sel.Path))
            candidates.Add(sel.Path);
        if (!string.IsNullOrEmpty(sel.File) && !string.IsNullOrEmpty(sel.Folder))
        {
            foreach (var baseDir in new[] { sel.SongsDir, songsDir })
            {
                if (!string.IsNullOrEmpty(baseDir))
                    candidates.Add(Path.Combine(baseDir, sel.Folder, sel.File));
            }
            if (Path.IsPathRooted(sel.Folder))
                candidates.Add(Path.Combine(sel.Folder, sel.File));
        }

        foreach (var candidate in candidates)
        {
            try
            {
                var full = Path.GetFullPath(candidate);
                if (byPath.TryGetValue(full, out var matched))
                    return (matched, 1);
            }
            catch
            {
                // Ignore malformed paths.
            }
        }

        if (!string.IsNullOrEmpty(sel.File))
        {
            var hits = maps.Where(m =>
                string.Equals(Path.GetFileName(m.Path), sel.File, StringComparison.OrdinalIgnoreCase) &&
                (string.IsNullOrEmpty(sel.Folder) ||
                 string.Equals(Path.GetFileName(Path.GetDirectoryName(m.Path)), sel.Folder, StringComparison.OrdinalIgnoreCase)))
                .ToList();
            hits = PickByMd5(hits, sel);
            if (hits.Count > 0)
                return (hits[0], hits.Count);
        }

        if (sel.BeatmapId > 0)
        {
            var hits = PickByMd5(maps.Where(m => m.BeatmapId == sel.BeatmapId).ToList(), sel);
            if (hits.Count == 1)
                return (hits[0], 1);
        }

        var ver = Simplify(sel.Version);
        var title = Simplify(sel.Title);
        if (!string.IsNullOrEmpty(ver) && !string.IsNullOrEmpty(title))
        {
            var artistSimple = Simplify(sel.Artist);
            var mapperSimple = Simplify(sel.Mapper);
            var scored = new List<(double Score, BeatmapInfo Map)>();

            foreach (var m in maps)
            {
                if (Simplify(m.Version) == ver && Simplify(m.Title) == title)
                {
                    var score = (!string.IsNullOrEmpty(sel.Artist) && Simplify(m.Artist) == artistSimple ? 2.0 : 0.0)
                        + (!string.IsNullOrEmpty(sel.Mapper) && Simplify(m.Creator) == mapperSimple ? 1.0 : 0.0)
                        + (sel.BeatmapId > 0 && m.BeatmapId == sel.BeatmapId ? 3.0 : 0.0)
                        + (m.Generated ? 0.0 : 0.5);
                    scored.Add((score, m));
                }
            }

            if (scored.Count > 0)
            {
                var best = scored.Max(x => x.Score);
                var top = PickByMd5(scored.Where(x => x.Score == best).Select(x => x.Map).ToList(), sel);
                return (top[0], top.Count);
            }
        }

        return (null, 0);
    }

    public void Dispose()
    {
        // Runs on app shutdown. The follow loop can be inside a long read holding _lock, and the vendored reader's own
        // Dispose can wait on its osu!-watcher thread: either one blocked the UI thread forever (window closed, process
        // alive, exe locked). So never wait long for the lock, and let the reader dispose in the background.
        if (!Monitor.TryEnter(_lock, TimeSpan.FromMilliseconds(200)))
            return;
        try
        {
            var reader = _reader;
            _reader = null;
            if (reader is not null)
                ThreadPool.QueueUserWorkItem(_ => { try { reader.Dispose(); } catch { } });
        }
        finally
        {
            Monitor.Exit(_lock);
        }
    }
}
