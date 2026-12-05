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

    /// <summary>Hands osu! a disposable copy so its importer can consume it without removing the export.</summary>
    public static bool SendPackCopy(string path, string? songsDir, bool useFileAssociation = false)
    {
        string? stagingFolder = null;
        try
        {
            // If the export is already in Songs, osu! can consume that same queued file.
            var stagedPath = Path.GetFullPath(path);
            if (string.IsNullOrEmpty(songsDir) || !OsuFile.IsWithinDirectory(Path.GetFullPath(songsDir), stagedPath))
            {
                var outbox = Path.Combine(OutboxDir, "packs");
                Directory.CreateDirectory(outbox);
                foreach (var old in Directory.EnumerateDirectories(outbox))
                {
                    if (!Guid.TryParseExact(Path.GetFileName(old), "N", out _)) continue;
                    try
                    {
                        if (Directory.GetLastWriteTimeUtc(old) < DateTime.UtcNow.AddDays(-2))
                            Directory.Delete(old, recursive: true);
                    }
                    catch (IOException) { }
                    catch (UnauthorizedAccessException) { }
                }
                stagingFolder = Path.Combine(outbox, Guid.NewGuid().ToString("N"));
                Directory.CreateDirectory(stagingFolder);
                stagedPath = Path.Combine(stagingFolder, Path.GetFileName(path));
                File.Copy(path, stagedPath);
            }

            if (Send(stagedPath, songsDir)) return true;
            if (useFileAssociation &&
                Process.Start(new ProcessStartInfo(stagedPath) { UseShellExecute = true }) is not null)
                return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception or InvalidOperationException)
        {
        }

        if (stagingFolder is not null)
        {
            try { Directory.Delete(stagingFolder, recursive: true); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
        return false;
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

    /// <summary>Send a set folder to osu!stable. Running: it imports the .osz at once. Closed: the .osz waits in the
    /// Songs folder, which osu! imports on its next start (a new folder alone would need F5). The app never launches the game.</summary>
    public static OsuSendResult SendFolder(string setFolder, string? songsDir)
    {
        if (FindStableExe(songsDir) is null)
            return OsuSendResult.Unavailable;
        if (!IsStableRunning(songsDir))
            return QueueForNextStart(setFolder) ? OsuSendResult.Queued : OsuSendResult.Unavailable;
        return Send(PackFolder(setFolder), songsDir) ? OsuSendResult.Sent : OsuSendResult.Unavailable;
    }

    /// <summary>Puts the set's .osz in the Songs folder the set lives in, for osu! to import when it starts.
    /// Packed in the outbox first so the old-file cleanup never touches the user's own .osz files in Songs.</summary>
    public static bool QueueForNextStart(string setFolder, string? outboxDir = null)
    {
        try
        {
            var songs = Path.GetDirectoryName(Path.GetFullPath(setFolder).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar))!;
            var osz = PackFolder(setFolder, outboxDir);
            File.Copy(osz, Path.Combine(songs, Path.GetFileName(osz)), overwrite: true);
            return true;
        }
        catch
        {
            return false;
        }
    }

    /// <summary>The short status shown after a build for each outcome.</summary>
    public static string Describe(OsuSendResult result) => result switch
    {
        OsuSendResult.Sent => "Sent to osu!",
        OsuSendResult.Queued => "osu! imports it next time it starts",
        _ => "Press F5 in osu! song select",
    };
}

public enum OsuSendResult
{
    Sent,
    Queued,
    Unavailable,
}
