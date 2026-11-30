using System.Diagnostics;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Jatotrainer.Core.Update;

public sealed record UpdateInfo(string Version, string AssetName, string Url, long Size, string Digest, string Page);

/// <summary>
/// In-app updates from the GitHub releases page, same contract as v1's updater.py: find the latest release's
/// "*-Setup.exe", download it, check GitHub's SHA-256, run it silently. The installer closes the app, updates it in
/// place and reopens it. v1's updater looks for the same asset, which is how v1 installs move up to v2.
/// </summary>
public static class Updater
{
    public const string Repo = "flasco10/jatotrainer";
    public const string LatestUrl = $"https://api.github.com/repos/{Repo}/releases/latest";
    public const string ReleasesPage = $"https://github.com/{Repo}/releases/latest";

    private static readonly HttpClient Http = CreateClient();

    private static HttpClient CreateClient()
    {
        var client = new HttpClient { Timeout = TimeSpan.FromSeconds(30) };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("jatotrainer-updater");
        client.DefaultRequestHeaders.Accept.ParseAdd("application/vnd.github+json");
        return client;
    }

    /// <summary>"v1.6.0" / "2.0" -> (1, 6, 0); suffixes like "-beta1" are ignored.</summary>
    public static (int, int, int) VersionTuple(string? text)
    {
        var m = Regex.Match((text ?? "").Trim(), @"^v?(\d+(?:\.\d+)*)");
        var nums = m.Success ? m.Groups[1].Value.Split('.').Select(int.Parse).ToList() : [0];
        while (nums.Count < 3)
            nums.Add(0);
        return (nums[0], nums[1], nums[2]);
    }

    /// <summary>True for the installed copy (it can update in place); false for a portable copy or a dev build.</summary>
    public static bool IsInstalled() => File.Exists(Path.Combine(AppContext.BaseDirectory, "unins000.exe"));

    /// <summary>The newer release's installer asset from a GitHub release JSON, or null.</summary>
    public static UpdateInfo? PickUpdate(JsonElement release, string currentVersion)
    {
        string? Str(JsonElement e, string key) => e.TryGetProperty(key, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
        bool Flag(string key) => release.TryGetProperty(key, out var v) && v.ValueKind == JsonValueKind.True;

        var tag = Str(release, "tag_name") ?? "";
        if (Flag("draft") || Flag("prerelease") || VersionTuple(tag).CompareTo(VersionTuple(currentVersion)) <= 0)
            return null;
        if (!release.TryGetProperty("assets", out var assets) || assets.ValueKind != JsonValueKind.Array)
            return null;
        foreach (var asset in assets.EnumerateArray())
        {
            var name = Str(asset, "name") ?? "";
            var url = Str(asset, "browser_download_url");
            if (!name.EndsWith("-setup.exe", StringComparison.OrdinalIgnoreCase) || url is null)
                continue;
            var size = asset.TryGetProperty("size", out var s) && s.TryGetInt64(out var n) ? n : 0;
            return new UpdateInfo(tag.TrimStart('v'), name, url, size, Str(asset, "digest") ?? "", Str(release, "html_url") ?? ReleasesPage);
        }
        return null;
    }

    public static async Task<UpdateInfo?> CheckAsync(string currentVersion, CancellationToken ct = default)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(8));
        await using var stream = await Http.GetStreamAsync(LatestUrl, timeout.Token);
        using var doc = await JsonDocument.ParseAsync(stream, cancellationToken: timeout.Token);
        return PickUpdate(doc.RootElement, currentVersion);
    }

    /// <summary>Throws unless the file's SHA-256 matches GitHub's "sha256:..." digest (and deletes a bad file).</summary>
    public static void VerifyDigest(string path, string digest)
    {
        var parts = (digest ?? "").Split(':', 2);
        if (parts.Length != 2 || !parts[0].Equals("sha256", StringComparison.OrdinalIgnoreCase) || parts[1].Length == 0)
            // GitHub gives every release asset a digest; without one we can't tell the download is intact.
            throw new InvalidOperationException("The release has no checksum, so the download can't be verified.");
        string actual;
        using (var file = File.OpenRead(path))
            actual = Convert.ToHexString(SHA256.HashData(file));
        if (!actual.Equals(parts[1], StringComparison.OrdinalIgnoreCase))
        {
            File.Delete(path);
            throw new InvalidOperationException("The download didn't match its checksum and was deleted. Try again later.");
        }
    }

    /// <summary>Downloads the installer to a fresh temp folder and verifies it; returns its path.</summary>
    public static async Task<string> DownloadAsync(UpdateInfo update, IProgress<double>? progress = null, CancellationToken ct = default)
    {
        var dir = Path.Combine(Path.GetTempPath(), "jatotrainer-update-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(dir);
        var path = Path.Combine(dir, Path.GetFileName(update.AssetName));

        using (var response = await Http.GetAsync(update.Url, HttpCompletionOption.ResponseHeadersRead, ct))
        {
            response.EnsureSuccessStatusCode();
            var total = response.Content.Headers.ContentLength ?? update.Size;
            await using var input = await response.Content.ReadAsStreamAsync(ct);
            await using var output = File.Create(path);
            var buffer = new byte[256 * 1024];
            long done = 0;
            int read;
            while ((read = await input.ReadAsync(buffer, ct)) > 0)
            {
                await output.WriteAsync(buffer.AsMemory(0, read), ct);
                done += read;
                if (total > 0)
                    progress?.Report((double)done / total);
            }
        }
        VerifyDigest(path, update.Digest);
        return path;
    }

    /// <summary>Starts the installer silently; it closes this app, updates in place and reopens it.</summary>
    public static void RunInstaller(string path)
    {
        var psi = new ProcessStartInfo(path) { UseShellExecute = false };
        foreach (var arg in new[] { "/SILENT", "/SUPPRESSMSGBOXES", "/NORESTART", "/CLOSEAPPLICATIONS" })
            psi.ArgumentList.Add(arg);
        Process.Start(psi);
    }
}
