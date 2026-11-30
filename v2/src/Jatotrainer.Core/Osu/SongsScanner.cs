using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text.RegularExpressions;
using Jatotrainer.Core.Models;
using Microsoft.Win32;

namespace Jatotrainer.Core.Osu;

public static class SongsScanner
{
    public static string? RunningOsuDir()
    {
        if (!OperatingSystem.IsWindows())
            return null;
        try
        {
            foreach (var proc in Process.GetProcessesByName("osu!"))
            {
                try
                {
                    var path = proc.MainModule?.FileName;
                    if (!string.IsNullOrEmpty(path))
                        return Path.GetDirectoryName(path);
                }
                catch
                {
                    // Access denied or exited.
                }
                finally
                {
                    proc.Dispose();
                }
            }
        }
        catch
        {
            // Ignore process enumeration issues.
        }
        return null;
    }

    public static string? RegistryOsuDir()
    {
        if (!OperatingSystem.IsWindows())
            return null;
        try
        {
            using var key = Registry.ClassesRoot.OpenSubKey(@"osu\shell\open\command");
            var cmd = key?.GetValue(null) as string;
            if (string.IsNullOrWhiteSpace(cmd))
                return null;
            var m = Regex.Match(cmd, @"^\s*""?([^""]+?osu!\.exe)", RegexOptions.IgnoreCase);
            return m.Success ? Path.GetDirectoryName(m.Groups[1].Value) : null;
        }
        catch
        {
            return null;
        }
    }

    public static string? SongsFromRoot(string root)
    {
        var songs = Path.Combine(root, "Songs");
        try
        {
            foreach (var file in Directory.EnumerateFiles(root, "osu!.*.cfg"))
            {
                foreach (var line in File.ReadLines(file))
                {
                    var m = Regex.Match(line, @"^\s*BeatmapDirectory\s*=\s*(.+?)\s*$");
                    if (m.Success)
                    {
                        var dir = m.Groups[1].Value.Trim().Trim('"');
                        songs = Path.IsPathRooted(dir) ? dir : Path.Combine(root, dir);
                    }
                }
            }
        }
        catch
        {
            // Fall back to default Songs subfolder.
        }
        return Directory.Exists(songs) ? songs : null;
    }

    public static string? NormalizeSongsDir(string? dir)
    {
        if (string.IsNullOrWhiteSpace(dir))
            return dir;
        if (!Directory.Exists(dir))
            return dir;

        var sub = SongsFromRoot(dir);
        if (sub is not null && !Directory.EnumerateFiles(dir, "*.osu").Any())
        {
            if (File.Exists(Path.Combine(dir, "osu!.exe")) || Directory.Exists(Path.Combine(dir, "Songs")))
                return sub;
        }
        return dir;
    }

    private static IEnumerable<string> CandidateOsuRoots()
    {
        var roots = new List<string>();
        if (RunningOsuDir() is { } running) roots.Add(running);
        if (RegistryOsuDir() is { } reg) roots.Add(reg);

        var localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        if (!string.IsNullOrEmpty(localAppData))
            roots.Add(Path.Combine(localAppData, "osu!"));

        foreach (var special in new[]
        {
            Environment.SpecialFolder.ProgramFiles,
            Environment.SpecialFolder.ProgramFilesX86,
            Environment.SpecialFolder.UserProfile
        })
        {
            var basePath = Environment.GetFolderPath(special);
            if (!string.IsNullOrEmpty(basePath))
                roots.Add(Path.Combine(basePath, "osu!"));
        }

        if (OperatingSystem.IsWindows())
        {
            for (var letter = 'C'; letter <= 'Z'; letter++)
            {
                foreach (var sub in new[] { "osu!", @"Games\osu!", "osu", @"Program Files\osu!" })
                    roots.Add($@"{letter}:\{sub}");
            }
        }

        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var root in roots)
        {
            if (seen.Add(root) && Directory.Exists(root))
                yield return root;
        }
    }

    private static bool LooksLikeOsuRoot(string dir)
    {
        if (!Directory.Exists(dir))
            return false;
        if (Directory.Exists(Path.Combine(dir, "Skins")) || File.Exists(Path.Combine(dir, "osu!.exe")))
            return true;
        try
        {
            return Directory.EnumerateFiles(dir, "osu!.*.cfg", SearchOption.TopDirectoryOnly).Any();
        }
        catch
        {
            return false;
        }
    }

    public static string? FindOsuRoot(string? songsDir = null)
    {
        if (!string.IsNullOrWhiteSpace(songsDir))
        {
            try
            {
                var fullSongs = Path.GetFullPath(songsDir.Trim().TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
                var parent = Directory.GetParent(fullSongs)?.FullName;
                if (parent is not null && LooksLikeOsuRoot(parent))
                    return parent;
            }
            catch
            {
            }
        }

        foreach (var root in CandidateOsuRoots())
        {
            if (LooksLikeOsuRoot(root) || SongsFromRoot(root) is not null)
                return root;
        }
        return null;
    }

    public static string? FindSongsFolder()
    {
        foreach (var root in CandidateOsuRoots())
        {
            var songs = SongsFromRoot(root);
            if (songs is not null)
                return songs;
        }
        return null;
    }

    public static bool LazerDetected()
    {
        var appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        return !string.IsNullOrEmpty(appData) && File.Exists(Path.Combine(appData, "osu", "client.realm"));
    }

    private static Dictionary<string, OsuDbEntry> LoadOsuDbEntries(string songsDir)
    {
        var candidates = new List<string>();
        var parent = Directory.GetParent(Path.GetFullPath(songsDir))?.FullName;
        if (parent is not null)
            candidates.Add(Path.Combine(parent, "osu!.db"));
        if (RunningOsuDir() is { } running)
            candidates.Add(Path.Combine(running, "osu!.db"));
        if (RegistryOsuDir() is { } reg)
            candidates.Add(Path.Combine(reg, "osu!.db"));

        foreach (var dbPath in candidates.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            if (!File.Exists(dbPath))
                continue;
            try
            {
                var (_, entries) = OsuDbReader.Read(dbPath);
                var dict = new Dictionary<string, OsuDbEntry>(entries.Count, StringComparer.OrdinalIgnoreCase);
                foreach (var entry in entries)
                {
                    var key = Path.Combine(songsDir, entry.Folder, entry.File);
                    dict[key] = entry;
                }
                return dict;
            }
            catch
            {
                // Corrupt or unknown osu!.db format: fall back to reading .osu headers.
            }
        }
        return new Dictionary<string, OsuDbEntry>(StringComparer.OrdinalIgnoreCase);
    }

    public static (List<BeatmapInfo> Maps, ScanStats Stats) ScanSongs(
        string songsDir,
        IProgress<(int Done, int Total)>? progress = null,
        CancellationToken ct = default,
        string genTag = "mmr-gen")
    {
        var stats = new ScanStats();
        var folders = Directory.GetDirectories(songsDir);
        stats.Folders = folders.Length;

        var dbEntries = LoadOsuDbEntries(songsDir);
        var maps = new ConcurrentBag<BeatmapInfo>();
        var toParse = new List<string>();

        for (var i = 0; i < folders.Length; i++)
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                foreach (var file in Directory.EnumerateFiles(folders[i], "*.osu"))
                {
                    stats.Files++;
                    if (dbEntries.TryGetValue(file, out var entry) &&
                        OsuDbReader.SameFileTime(File.GetLastWriteTimeUtc(file), entry.ModifiedTicks))
                    {
                        stats.FromOsuDb++;
                        var info = OsuDbReader.ToBeatmapInfo(entry, file, genTag);
                        if (info is not null)
                            maps.Add(info);
                    }
                    else
                    {
                        toParse.Add(file);
                    }
                }
            }
            catch (IOException)
            {
                stats.Errors++;
            }
            catch (UnauthorizedAccessException)
            {
                stats.Errors++;
            }

            if (progress is not null && i % 50 == 0)
                progress.Report((i, folders.Length));
        }

        if (toParse.Count > 0)
        {
            var errors = 0;
            Parallel.ForEach(toParse, new ParallelOptions { CancellationToken = ct, MaxDegreeOfParallelism = 4 }, path =>
            {
                try
                {
                    var info = OsuFile.ReadHeaderInfo(path, genTag);
                    if (info is not null)
                        maps.Add(info);
                }
                catch
                {
                    Interlocked.Increment(ref errors);
                }
            });
            stats.Errors += errors;
        }

        var sorted = maps.ToList();
        sorted.Sort((a, b) =>
        {
            var c = string.Compare(a.Artist, b.Artist, StringComparison.OrdinalIgnoreCase);
            if (c != 0) return c;
            c = string.Compare(a.Title, b.Title, StringComparison.OrdinalIgnoreCase);
            if (c != 0) return c;
            c = a.Keys.CompareTo(b.Keys);
            if (c != 0) return c;
            return string.Compare(a.Version, b.Version, StringComparison.OrdinalIgnoreCase);
        });

        stats.Mania = sorted.Count(m => !m.Generated);
        progress?.Report((folders.Length, folders.Length));
        return (sorted, stats);
    }
}
