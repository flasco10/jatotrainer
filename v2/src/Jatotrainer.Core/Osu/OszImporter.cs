using System.IO.Compression;
using System.Security.Cryptography;
using Jatotrainer.Core.Models;

namespace Jatotrainer.Core.Osu;

public static class OszImporter
{
    public static (List<BeatmapInfo> Maps, List<string> Errors) Import(
        IEnumerable<string> archives, string cacheRoot, CancellationToken ct = default)
    {
        var maps = new List<BeatmapInfo>();
        var errors = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var path in archives)
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                var imported = ImportArchive(path, cacheRoot, ct);
                maps.AddRange(imported.Where(map => seen.Add(map.Path)));
            }
            catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or ArgumentException)
            {
                errors.Add($"{Path.GetFileName(path)}: {ex.Message}");
            }
        }

        return (maps, errors);
    }

    private static List<BeatmapInfo> ImportArchive(string path, string cacheRoot, CancellationToken ct)
    {
        if (!Path.GetExtension(path).Equals(".osz", StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("Choose an .osz file.");

        using var input = File.OpenRead(path);
        var digest = Convert.ToHexString(SHA256.HashData(input));
        var final = Path.Combine(cacheRoot, digest);
        if (Directory.Exists(final))
            return ReadMaps(final, ct);

        Directory.CreateDirectory(cacheRoot);
        var stage = Path.Combine(cacheRoot, $".import-{Guid.NewGuid():N}");
        try
        {
            ct.ThrowIfCancellationRequested();
            input.Position = 0;
            using var zip = new ZipArchive(input, ZipArchiveMode.Read);
            // .NET confines every extracted entry to this staging directory. Reject Windows stream names too.
            if (zip.Entries.Any(entry => entry.FullName.Contains(':')))
                throw new InvalidDataException("The package contains an invalid filename.");
            zip.ExtractToDirectory(stage);
            ReadMaps(stage, ct);

            try { Directory.Move(stage, final); }
            catch (IOException) when (Directory.Exists(final)) { }
            return ReadMaps(final, ct);
        }
        finally
        {
            if (Directory.Exists(stage))
                Directory.Delete(stage, recursive: true);
        }
    }

    private static List<BeatmapInfo> ReadMaps(string directory, CancellationToken ct)
    {
        var maps = new List<BeatmapInfo>();
        foreach (var path in Directory.EnumerateFiles(directory, "*", SearchOption.AllDirectories)
                     .Where(path => Path.GetExtension(path).Equals(".osu", StringComparison.OrdinalIgnoreCase))
                     .Order(StringComparer.OrdinalIgnoreCase))
        {
            ct.ThrowIfCancellationRequested();
            if (OsuFile.ReadHeaderInfo(path, isRecentImport: true) is { } map)
                maps.Add(map);
        }

        if (maps.Count == 0)
            throw new InvalidDataException("No osu!mania difficulties found.");
        return maps;
    }
}
