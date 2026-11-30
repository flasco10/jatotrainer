using System.Diagnostics;
using System.IO.Compression;

namespace Jatotrainer.Core.Osu;

/// <summary>
/// Hands a finished beatmap set to osu!stable as an .osz so it shows up straight away, without an F5 rescan.
/// osu!.exe given an .osz path imports just that set; a running instance gets the file passed over and imports it at once.
/// The set folder in Songs is left in place, so if the import doesn't happen nothing is lost and F5 still works.
/// </summary>
public static class OsuImport
{
    /// <summary>Where the .osz files are written. Old ones are tidied up on the next send.</summary>
    public static string OutboxDir => Path.Combine(Path.GetTempPath(), "jatotrainer-osz");

    /// <summary>osu!stable's exe next to the Songs folder. Launching it directly (not via the .osz file association)
    /// keeps the set out of osu!lazer when both are installed.</summary>
    public static string? FindStableExe(string? songsDir)
    {
        var root = SongsScanner.FindOsuRoot(songsDir);
        if (root is null)
            return null;
        var exe = Path.Combine(root, "osu!.exe");
        return File.Exists(exe) ? exe : null;
    }

    /// <summary>Zips a set folder into an .osz named after it (osu! names the imported folder after the file).
    /// Leaves out jatotrainer's half-written temp files.</summary>
    public static string PackFolder(string setFolder, string? outboxDir = null)
    {
        var outbox = outboxDir ?? OutboxDir;
        Directory.CreateDirectory(outbox);
        foreach (var old in Directory.EnumerateFiles(outbox, "*.osz"))
        {
            try
            {
                if (File.GetLastWriteTimeUtc(old) < DateTime.UtcNow.AddDays(-2))
                    File.Delete(old);
            }
            catch
            {
                // in use or already gone: try again next time
            }
        }

        var root = Path.GetFullPath(setFolder).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        var osz = Path.Combine(outbox, Path.GetFileName(root) + ".osz");
        if (File.Exists(osz))
            File.Delete(osz);

        using (var zip = ZipFile.Open(osz, ZipArchiveMode.Create))
        {
            foreach (var file in Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories))
            {
                var name = Path.GetFileName(file);
                if (name.StartsWith(".mmr-", StringComparison.Ordinal) || name.StartsWith(".jato-tmp-", StringComparison.Ordinal))
                    continue;
                var entry = Path.GetRelativePath(root, file).Replace('\\', '/');
                zip.CreateEntryFromFile(file, entry, CompressionLevel.Fastest);
            }
        }
        return osz;
    }

    /// <summary>Passes an .osz to osu!stable. False when osu!stable can't be found or started (then F5 is the fallback).</summary>
    public static bool Send(string oszPath, string? songsDir)
    {
        var exe = FindStableExe(songsDir);
        if (exe is null || !File.Exists(oszPath))
            return false;
        try
        {
            var psi = new ProcessStartInfo(exe) { UseShellExecute = false, WorkingDirectory = Path.GetDirectoryName(exe)! };
            psi.ArgumentList.Add(oszPath);
            Process.Start(psi);
            return true;
        }
        catch
        {
            return false;
        }
    }

    /// <summary>True when osu!stable (not lazer, which is also "osu!") is running from the folder next to Songs.</summary>
    public static bool IsStableRunning(string? songsDir)
    {
        var exe = FindStableExe(songsDir);
        if (exe is null)
            return false;
        foreach (var p in Process.GetProcessesByName("osu!"))
        {
            try
            {
                if (string.Equals(p.MainModule?.FileName, exe, StringComparison.OrdinalIgnoreCase))
                    return true;
            }
            catch
            {
                // can't read the path (other user / elevated): don't guess
            }
            finally
            {
                p.Dispose();
            }
        }
        return false;
    }

    /// <summary>Send a set folder to a running osu!stable. If osu! isn't running nothing is sent: it picks up new
    /// folders by itself on start, and the app shouldn't launch the game on its own.</summary>
    public static OsuSendResult SendFolder(string setFolder, string? songsDir)
    {
        if (FindStableExe(songsDir) is null)
            return OsuSendResult.Unavailable;
        if (!IsStableRunning(songsDir))
            return OsuSendResult.OsuNotRunning;
        return Send(PackFolder(setFolder), songsDir) ? OsuSendResult.Sent : OsuSendResult.Unavailable;
    }

    /// <summary>The short status shown after a build for each outcome.</summary>
    public static string Describe(OsuSendResult result) => result switch
    {
        OsuSendResult.Sent => "Sent to osu!",
        OsuSendResult.OsuNotRunning => "osu! will load it when it starts",
        _ => "Press F5 in osu! song select",
    };
}

public enum OsuSendResult
{
    Sent,
    OsuNotRunning,
    Unavailable,
}
