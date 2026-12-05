using System.Diagnostics;
using Jatotrainer.Core.Difficulty;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using Jatotrainer.Core.Models;
using Jatotrainer.Core.Osu;
using Jatotrainer.Core.Transform;

namespace Jatotrainer.Core.Audio;

public delegate Task AudioEncoderDelegate(
    string ffmpegPath,
    string sourcePath,
    string destPath,
    double rate,
    bool pitch,
    int bitrate,
    CancellationToken ct,
    double? endSeconds);

public static class FfmpegService
{
    public static string ManagedFfmpegPath()
    {
        var baseDir = OperatingSystem.IsWindows()
            ? Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData)
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".local", "share");
        var exe = OperatingSystem.IsWindows() ? "ffmpeg.exe" : "ffmpeg";
        return Path.Combine(baseDir, "Jatotrainer", "tools", exe);
    }

    public static string? FindFfmpeg()
    {
        var baseDir = AppContext.BaseDirectory;
        var exe = OperatingSystem.IsWindows() ? "ffmpeg.exe" : "ffmpeg";
        var candidates = new List<string>
        {
            Path.Combine(baseDir, exe),
            Path.Combine(baseDir, "build-tools", "audio", exe),
            ManagedFfmpegPath()
        };

        // Walk up a few parent directories during source development so repo build-tools/audio is found.
        var dir = new DirectoryInfo(baseDir);
        for (var i = 0; i < 6 && dir is not null; i++)
        {
            candidates.Add(Path.Combine(dir.FullName, "build-tools", "audio", exe));
            candidates.Add(Path.Combine(dir.FullName, exe));
            dir = dir.Parent;
        }

        foreach (var candidate in candidates)
        {
            if (File.Exists(candidate))
                return candidate;
        }

        var pathEnv = Environment.GetEnvironmentVariable("PATH") ?? "";
        foreach (var segment in pathEnv.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            var probe = Path.Combine(segment.Trim(), exe);
            if (File.Exists(probe))
                return probe;
        }

        return null;
    }

    public static string BuildRateFilter(double rate, bool pitch)
    {
        var rStr = rate.ToString("R", CultureInfo.InvariantCulture);
        if (pitch)
            return $"aresample=44100,asetrate=44100*{rStr},aresample=44100";

        var stages = new List<string>();
        var r = rate;
        while (r > 2.0)
        {
            stages.Add("atempo=2.0");
            r /= 2.0;
        }
        while (r < 0.5)
        {
            stages.Add("atempo=0.5");
            r /= 0.5;
        }
        stages.Add($"atempo={r.ToString("R", CultureInfo.InvariantCulture)}");
        return string.Join(",", stages);
    }

    public static async Task<int?> ProbeAudioBitrateAsync(
        string ffmpegPath,
        string audioPath,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(ffmpegPath) || !File.Exists(ffmpegPath) || !File.Exists(audioPath))
            return null;

        var psi = new ProcessStartInfo
        {
            FileName = ffmpegPath,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardError = true,
            RedirectStandardOutput = true,
            RedirectStandardInput = true
        };
        foreach (var arg in new[] { "-hide_banner", "-i", audioPath })
            psi.ArgumentList.Add(arg);

        using var proc = Process.Start(psi);
        if (proc is null)
            return null;
        proc.StandardInput.Close();

        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeoutCts.CancelAfter(TimeSpan.FromSeconds(20));

        var stderrTask = proc.StandardError.ReadToEndAsync(timeoutCts.Token);
        await proc.WaitForExitAsync(timeoutCts.Token);
        var output = await stderrTask;

        var audioLine = output
            .Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries)
            .FirstOrDefault(l => l.Contains("Audio:", StringComparison.Ordinal)) ?? "";

        var match = Regex.Match(audioLine, @"(\d+)\s*kb/s", RegexOptions.IgnoreCase);
        if (!match.Success)
            match = Regex.Match(output, @"Duration:.*bitrate:\s*(\d+)\s*kb/s", RegexOptions.IgnoreCase);

        return match.Success && int.TryParse(match.Groups[1].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var kbps)
            ? kbps
            : null;
    }

    public static async Task EncodeAudioAsync(
        string ffmpegPath,
        string sourcePath,
        string destPath,
        double rate,
        bool pitch,
        int bitrate = 192,
        CancellationToken ct = default,
        double? endSeconds = null)
    {
        if (bitrate is < 32 or > 320)
            throw new ArgumentOutOfRangeException(nameof(bitrate), "MP3 bitrate must be between 32 and 320 kbps.");

        var filter = Math.Abs(rate - 1.0) < 1e-9 ? "aresample=44100" : BuildRateFilter(rate, pitch);
        if (endSeconds is > 0)  // cut after the rate change, so the time is in the output's (rate-scaled) timeline
            filter += $",atrim=end={endSeconds.Value.ToString("0.###", CultureInfo.InvariantCulture)}";
        var args = new[]
        {
            "-nostdin", "-y", "-loglevel", "error", "-i", sourcePath,
            "-map", "0:a:0", "-vn", "-filter:a", filter,
            "-codec:a", "libmp3lame", "-b:a", $"{bitrate}k", "-ar", "44100",
            "-write_xing", "1", "-f", "mp3", destPath
        };
        await RunFfmpegAsync(ffmpegPath, args, destPath, ct);
    }

    public static async Task DecodeToWavAsync(
        string ffmpegPath,
        string sourcePath,
        string destWavPath,
        double rate = 1.0,
        bool pitch = true,
        CancellationToken ct = default)
    {
        await DecodeToWavTrimmedAsync(ffmpegPath, sourcePath, destWavPath, rate, pitch, 0, null, ct);
    }

    public static async Task DecodeToWavTrimmedAsync(
        string ffmpegPath,
        string sourcePath,
        string destWavPath,
        double rate = 1.0,
        bool pitch = true,
        long startMs = 0,
        long? endMs = null,
        CancellationToken ct = default)
    {
        const long sampleRate = 44100;
        var flt = Math.Abs(rate - 1.0) < 1e-9
            ? "aresample=44100"
            : BuildRateFilter(rate, pitch) + ",aresample=44100";

        if (startMs != 0 || endMs is not null)
        {
            flt += $",atrim=start_sample={startMs * sampleRate / 1000}";
            if (endMs is not null)
                flt += $":end_sample={endMs.Value * sampleRate / 1000}";
            flt += ",asetpts=PTS-STARTPTS";
        }

        var args = new[]
        {
            "-nostdin", "-y", "-loglevel", "error", "-i", sourcePath,
            "-map", "0:a:0", "-vn", "-filter:a", flt,
            "-ac", "2", "-ar", "44100", "-c:a", "pcm_s16le", "-f", "wav", destWavPath
        };
        await RunFfmpegAsync(ffmpegPath, args, destWavPath, ct);
    }

    public static async Task PadAudioToWavAsync(
        string ffmpegPath,
        string sourcePath,
        string destWavPath,
        double padSeconds,
        CancellationToken ct = default)
    {
        var padMs = (padSeconds * 1000.0).ToString("F6", CultureInfo.InvariantCulture);
        var args = new[]
        {
            "-nostdin", "-y", "-loglevel", "error", "-i", sourcePath,
            "-af", $"adelay={padMs}:all=1",
            "-c:a", "pcm_s16le", destWavPath
        };
        await RunFfmpegAsync(ffmpegPath, args, destWavPath, ct);
    }

    private static async Task RunFfmpegAsync(
        string ffmpegPath,
        IEnumerable<string> args,
        string destPath,
        CancellationToken ct)
    {
        var psi = new ProcessStartInfo
        {
            FileName = ffmpegPath,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardError = true,
            RedirectStandardOutput = true,
            RedirectStandardInput = true
        };
        foreach (var arg in args)
            psi.ArgumentList.Add(arg);

        using var proc = Process.Start(psi) ?? throw new InvalidOperationException("Failed to start FFmpeg.");
        proc.StandardInput.Close();
        var stderrTask = proc.StandardError.ReadToEndAsync(ct);
        await proc.WaitForExitAsync(ct);
        var stderr = (await stderrTask).Trim();

        if (proc.ExitCode != 0)
            throw new InvalidOperationException(string.IsNullOrEmpty(stderr) ? "FFmpeg failed." : stderr);
        if (!File.Exists(destPath) || new FileInfo(destPath).Length == 0)
            throw new InvalidOperationException("FFmpeg produced no audio.");
    }
}

public sealed class AudioCacheRecord
{
    [JsonPropertyName("identity")]
    public string Identity { get; set; } = "";

    [JsonPropertyName("sha256")]
    public string Sha256 { get; set; } = "";
}

public sealed class AudioCache
{
    private readonly object _lock = new();
    private readonly string _cachePath;

    public AudioCache(string? cachePath = null)
    {
        _cachePath = cachePath ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
            ".mania_multirate_audio_cache.json");
    }

    public static string KeyFor(string path)
        => Path.GetFullPath(path).ToLowerInvariant();

    public static string FileSha256(string path)
    {
        using var stream = File.OpenRead(path);
        return Convert.ToHexString(SHA256.HashData(stream)).ToLowerInvariant();
    }

    public Dictionary<string, AudioCacheRecord> Load()
    {
        lock (_lock)
        {
            try
            {
                if (!File.Exists(_cachePath))
                    return new Dictionary<string, AudioCacheRecord>(StringComparer.OrdinalIgnoreCase);
                var parsed = JsonSerializer.Deserialize<Dictionary<string, AudioCacheRecord>>(
                    File.ReadAllText(_cachePath, Encoding.UTF8));
                return parsed is not null
                    ? new Dictionary<string, AudioCacheRecord>(parsed, StringComparer.OrdinalIgnoreCase)
                    : new Dictionary<string, AudioCacheRecord>(StringComparer.OrdinalIgnoreCase);
            }
            catch
            {
                return new Dictionary<string, AudioCacheRecord>(StringComparer.OrdinalIgnoreCase);
            }
        }
    }

    public void SaveUpdates(Dictionary<string, AudioCacheRecord> updates)
    {
        lock (_lock)
        {
            var records = Load();
            foreach (var (k, v) in updates)
                records[k] = v;

            var dir = Path.GetDirectoryName(Path.GetFullPath(_cachePath))!;
            Directory.CreateDirectory(dir);
            var temp = Path.Combine(dir, $".mmr-cache-{Guid.NewGuid():N}.json");
            try
            {
                var json = JsonSerializer.Serialize(records);
                File.WriteAllText(temp, json, Encoding.UTF8);
                File.Move(temp, _cachePath, overwrite: true);
            }
            finally
            {
                if (File.Exists(temp))
                    File.Delete(temp);
            }
        }
    }

    public static bool IsVerified(string path, AudioCacheRecord? record, string? expectedIdentity = null)
    {
        if (record is null || !record.Identity.StartsWith("mmr-audio-", StringComparison.Ordinal))
            return false;
        if (expectedIdentity is not null && record.Identity != expectedIdentity)
            return false;
        if (!File.Exists(path) || new FileInfo(path).Length == 0)
            return false;
        return string.Equals(record.Sha256, FileSha256(path), StringComparison.OrdinalIgnoreCase);
    }
}

public sealed class RateGenerator
{
    private readonly AudioCache _cache;
    private readonly AudioEncoderDelegate _encoder;

    public RateGenerator(AudioCache? cache = null, AudioEncoderDelegate? encoder = null)
    {
        _cache = cache ?? new AudioCache();
        _encoder = encoder ?? FfmpegService.EncodeAudioAsync;
    }

    public async Task<List<RateResult>> GenerateAsync(
        RateGenerationRequest request,
        string? ffmpegPath,
        Action<double>? onProgress = null,
        Action<string>? onLog = null,
        CancellationToken ct = default)
    {
        var lnActive = request.LnMode != LnMode.Off;
        var useMsd = RateBuilder.UsesMsd(request.Format);
        var updateBase = useMsd && request.IncludeBaseMsd;
        var originalBytes = updateBase ? File.ReadAllBytes(request.Beatmap.Path) : null;
        var originalText = updateBase ? File.ReadAllText(request.Beatmap.Path, Encoding.UTF8) : null;
        var baseUpdate = updateBase ? OsuMsd.RenameBase(originalText!, request.BaseMsdFormat, request.MsdVersion) : default;
        var doc = OsuFile.Parse(request.Beatmap.Path);
        var folder = Path.GetDirectoryName(Path.GetFullPath(request.Beatmap.Path))!;

        if (OsuFile.GetKv(doc.GetSection("General"), "Mode") != "3")
            throw new InvalidOperationException("Select an osu!mania map.");

        var audio = OsuFile.GetKv(doc.GetSection("General"), "AudioFilename") ?? "";
        if (audio.Length == 0 && request.Rates.Count > 0)
            throw new InvalidOperationException("The source map has no AudioFilename.");

        var srcAudio = Path.Combine(folder, audio);
        if (!File.Exists(srcAudio) && request.Rates.Count > 0)
            throw new FileNotFoundException($"Source audio missing: {audio}");

        var rates = request.Rates.Distinct().ToList();
        MirrorRange? MirrorFor(double rate) => request.MirrorByRate?.GetValueOrDefault(rate) ?? request.Mirror;
        foreach (var rate in rates)
            RateBuilder.ValidateRate(rate, allowOriginal: lnActive || MirrorFor(rate) is not null || request.OdOverride is not null || request.HpOverride is not null);

        var hasScaledRate = rates.Any(r => Math.Abs(r - 1.0) >= 1e-9);
        var events = doc.GetSection("Events");
        if (hasScaledRate)
        {
            if (Directory.EnumerateFiles(folder, "*.osb").Any())
                throw new InvalidOperationException("External .osb storyboards are not supported safely. Use a separate copy of the beatmap set without the .osb file.");
            if (events.Any(l => Regex.IsMatch(l, @"^\s*(?:1|Video)\s*,")))
                throw new InvalidOperationException("Video playback cannot be rate-scaled by timestamp edits. Use a separate copy of the set without its video event.");
            if (doc.GetSection("Variables").Count > 0 || events.Any(l => l.Contains('$')))
                throw new InvalidOperationException("Storyboard variables are not supported; expand them before generating rates.");
        }

        var records = _cache.Load();
        var sourceHash = rates.Count > 0 ? AudioCache.FileSha256(srcAudio) : "";

        // Rate audio only has to cover the chart. Cutting it a few seconds after the last note keeps sets under
        // Bancho's upload limit (5 MB + 10 MB per minute of the shortest difficulty), which full-length audio per rate
        // breaks for short charts cut from long songs. Only the end is cut, so no note timing moves.
        var chartEndMs = request.TrimAudio ? ChartEndMs(doc) : 0;
        double? EndSecondsFor(double rate) => chartEndMs > 0 ? (chartEndMs / rate + TrimTailMs) / 1000.0 : null;

        string IdentityFor(double rate)
            => $"mmr-audio-v4-cbr{request.Bitrate}:{sourceHash}:{rate.ToString("R", CultureInfo.InvariantCulture)}:{request.Pitch}"
               + $":end{EndSecondsFor(rate)?.ToString("0.###", CultureInfo.InvariantCulture) ?? "full"}";

        var knownIdentities = records.Values.Select(r => r.Identity).ToHashSet(StringComparer.Ordinal);
        var jobs = new Dictionary<double, (string TempPath, Task Task)>();

        (string TempPath, Task Task) StartEncode(double rate)
        {
            if (string.IsNullOrEmpty(ffmpegPath))
                throw new InvalidOperationException("FFmpeg not found. Install FFmpeg and add it to PATH, then restart Jatotrainer. No beatmap was written.");
            var temp = Path.Combine(folder, $".mmr-{Guid.NewGuid():N}.mp3");
            var task = _encoder(ffmpegPath, srcAudio, temp, rate, request.Pitch, request.Bitrate, ct, EndSecondsFor(rate));
            return (temp, task);
        }

        var results = new List<RateResult>(rates.Count);
        using var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(ct);

        try
        {
            if (!string.IsNullOrEmpty(ffmpegPath) && hasScaledRate)
            {
                foreach (var rate in rates)
                {
                    if (Math.Abs(rate - 1.0) >= 1e-9 && !knownIdentities.Contains(IdentityFor(rate)))
                        jobs[rate] = StartEncode(rate);
                }
            }

            for (var idx = 0; idx < rates.Count; idx++)
            {
                var rate = rates[idx];
                var isOriginal = Math.Abs(rate - 1.0) < 1e-9;
                string newAudio;
                string dstAudio;
                string osuText;
                string newVer;

                if (isOriginal)
                {
                    newAudio = audio;
                    dstAudio = srcAudio;
                    (osuText, newVer, _, _) = RateBuilder.BuildRate(
                        doc, rate, request.Format, request.ScaleOd, newAudio,
                        request.OdOverride, request.HpOverride,
                        request.LnMode, request.LnDensity, request.LnGap, request.MsdVersion, MirrorFor(rate));
                    onLog?.Invoke("        using original audio");
                }
                else
                {
                    var identity = IdentityFor(rate);
                    var originalStem = Path.GetFileNameWithoutExtension(audio.Split(['/', '\\'])[^1]);
                    var audioSuffix = $" x{RateBuilder.FormatRate(rate)} mmr";
                    var audioStem = RateBuilder.FitStem(
                        folder, originalStem, audioSuffix + ".mp3",
                        maxStem: 140, fallbackPrefix: "audio", fallbackSeed: identity);
                    var preferredAudio = $"{audioStem}{audioSuffix}";

                    var reusable = false;
                    newAudio = "";
                    dstAudio = "";
                    for (var n = 0; n < 100_000; n++)
                    {
                        var numSuffix = n == 0 ? "" : $" ({n + 1})";
                        newAudio = $"{preferredAudio}{numSuffix}.mp3";
                        dstAudio = Path.Combine(folder, newAudio);
                        records.TryGetValue(AudioCache.KeyFor(dstAudio), out var manifest);
                        reusable = AudioCache.IsVerified(dstAudio, manifest, identity);
                        if (reusable || (!File.Exists(dstAudio) && !File.Exists(dstAudio + ".json")))
                            break;
                    }

                    (osuText, newVer, _, _) = RateBuilder.BuildRate(
                        doc, rate, request.Format, request.ScaleOd, newAudio,
                        request.OdOverride, request.HpOverride,
                        request.LnMode, request.LnDensity, request.LnGap, request.MsdVersion, MirrorFor(rate));

                    if (reusable)
                    {
                        onLog?.Invoke("        verified audio already exists, reused");
                    }
                    else
                    {
                        if (!jobs.Remove(rate, out var job))
                            job = StartEncode(rate);
                        try
                        {
                            await job.Task;
                            using (var src = File.OpenRead(job.TempPath))
                            using (var dst = new FileStream(dstAudio, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                            {
                                await src.CopyToAsync(dst, ct);
                            }
                            var record = new AudioCacheRecord
                            {
                                Identity = identity,
                                Sha256 = AudioCache.FileSha256(dstAudio)
                            };
                            var key = AudioCache.KeyFor(dstAudio);
                            _cache.SaveUpdates(new Dictionary<string, AudioCacheRecord> { [key] = record });
                            records[key] = record;
                        }
                        finally
                        {
                            if (File.Exists(job.TempPath))
                                File.Delete(job.TempPath);
                        }
                        onLog?.Invoke($"        audio -> {newAudio}");
                    }
                }

                var osuSuffix = $" [mmr-x{RateBuilder.FormatRate(rate)}].osu";
                var rawStem = $"{request.Beatmap.Artist} - {request.Beatmap.Title} ({request.Beatmap.Creator}) [{newVer}]";
                var stem = RateBuilder.FitStem(
                    folder, rawStem, osuSuffix, maxStem: 160,
                    fallbackPrefix: "chart", fallbackSeed: $"{rawStem}:{rate}");
                var fileName = $"{stem}{osuSuffix}";

                var (published, created) = PublishUnique(folder, fileName, osuText);
                onLog?.Invoke($"[{RateBuilder.FormatRate(rate)}x] {(created ? "wrote" : "already exists")} {published}");
                var outputPath = Path.Combine(folder, published);

                results.Add(new RateResult(outputPath, newVer, rate, created, dstAudio));
                onProgress?.Invoke((double)(idx + 1) / rates.Count);
            }

            if (updateBase)
            {
                ct.ThrowIfCancellationRequested();
                var changed = baseUpdate.Text != originalText;
                if (changed)
                {
                    if (!File.ReadAllBytes(request.Beatmap.Path).SequenceEqual(originalBytes!))
                        throw new IOException("The source difficulty changed during generation. Its base name was left untouched; retry with the updated file.");
                    var temp = Path.Combine(folder, $".mmr-msd-{Guid.NewGuid():N}.tmp");
                    try
                    {
                        // Preserve the source's UTF-8 BOM, if it had one.
                        var bom = originalBytes!.AsSpan().StartsWith(new byte[] { 239, 187, 191 });
                        File.WriteAllText(temp, baseUpdate.Text, new UTF8Encoding(bom));
                        File.Move(temp, request.Beatmap.Path, overwrite: true);
                    }
                    finally { if (File.Exists(temp)) File.Delete(temp); }
                }
                results.Add(new RateResult(request.Beatmap.Path, baseUpdate.Version!, 1, false, srcAudio, Updated: changed));
                onLog?.Invoke(changed ? "[1x] Updated the base difficulty's MSD name; audio and notes preserved." : "[1x] Base MSD name is already up to date.");
                onProgress?.Invoke(1);
            }
            return results;
        }
        finally
        {
            linkedCts.Cancel();
            foreach (var (_, job) in jobs)
            {
                try { await job.Task; } catch { /* ignore cleanup errors */ }
                if (File.Exists(job.TempPath))
                {
                    try { File.Delete(job.TempPath); } catch { }
                }
            }
        }
    }

    /// <summary>Audio kept after the chart's end. Also covers Notes → LN turning the last note into a hold (one beat at most).</summary>
    public const double TrimTailMs = 3000;

    /// <summary>Latest moment the chart needs audio for, in original-rate ms: the last note or hold end, or the
    /// song-select preview point if that comes later. 0 when the chart has no notes (then nothing is trimmed).</summary>
    public static double ChartEndMs(OsuDocument doc)
    {
        double end = 0;
        foreach (var line in doc.GetSection("HitObjects"))
        {
            var p = line.Split(',');
            if (p.Length < 5 || !double.TryParse(p[2], NumberStyles.Float, CultureInfo.InvariantCulture, out var t))
                continue;
            if (int.TryParse(p[3], out var typ) && (typ & 128) != 0 && p.Length > 5
                && double.TryParse(p[5].Split(':')[0], NumberStyles.Float, CultureInfo.InvariantCulture, out var holdEnd))
                t = Math.Max(t, holdEnd);
            end = Math.Max(end, t);
        }
        if (end > 0 && double.TryParse(OsuFile.GetKv(doc.GetSection("General"), "PreviewTime"),
                NumberStyles.Float, CultureInfo.InvariantCulture, out var preview))
            end = Math.Max(end, preview);
        return end;
    }

    internal static (string FileName, bool Created) PublishUnique(string folder, string fileName, string data)
    {
        var stem = Path.GetFileNameWithoutExtension(fileName);
        var ext = Path.GetExtension(fileName);
        var utf8NoBom = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);

        for (var n = 0; n < 100_000; n++)
        {
            var candidate = n == 0 ? fileName : $"{stem} ({n + 1}){ext}";
            var path = Path.Combine(folder, candidate);
            try
            {
                using var stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
                using var writer = new StreamWriter(stream, utf8NoBom);
                writer.Write(data);
                return (candidate, true);
            }
            catch (IOException) when (File.Exists(path))
            {
                if (File.ReadAllText(path, Encoding.UTF8) == data)
                    return (candidate, false);
            }
        }
        throw new InvalidOperationException("Too many output filename collisions.");
    }
}
