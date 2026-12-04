using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Jatotrainer.Core.Audio;
using Jatotrainer.Core.Osu;
using Jatotrainer.Core.Transform;
using Jatotrainer.Core.Imaging;

namespace Jatotrainer.Core.Builders;

public sealed class PackChartEntry
{
    public required string OsuPath { get; init; }
    public string Title { get; init; } = "";
    public string Artist { get; init; } = "";
    public string Creator { get; init; } = "";
    public required IReadOnlyList<double> Rates { get; init; }
    public string? Diffname { get; init; }
    public string? ArtistOverride { get; init; }
    public string? ArtistUnicodeOverride { get; init; }
    public string? TagsOverride { get; init; }
    public bool? PitchOverride { get; init; }
    public bool Mirror { get; init; }
    /// <summary>A lane order for this chart; when set it replaces <see cref="Mirror"/>.</summary>
    public Jatotrainer.Core.Transform.LaneOrder? Lanes { get; init; }
    public bool? VariousArtistsOverride { get; init; }
}

public sealed class PackBuildRequest
{
    public required string SongsDir { get; init; }
    public required string PackName { get; init; }
    public required string Creator { get; init; }
    public string OdText { get; init; } = "8";
    public string HpText { get; init; } = "5";
    public required IReadOnlyList<PackChartEntry> Charts { get; init; }
    public string? FfmpegPath { get; init; }
    public bool DefaultPitch { get; init; }
    public bool VariousArtists { get; init; }
    public string AudioQuality { get; init; } = "Original";
    // "Compress backgrounds": re-encodes them as JPEG. The name is from when this made 8-bit PNGs (kept for saved drafts).
    public bool Backgrounds8Bit { get; init; }
    public bool IncludeArtistInDiffname { get; init; }
}

public sealed record PackBuildResult(string DestinationFolder, int ChartsCreated);

public static class PackBuilder
{
    public const int CompressedBackgroundQuality = 85;  // JPEG: map art stays clean, files are a fraction of a PNG
    public static IReadOnlyList<string> AudioQualityOptions { get; } =
    [
        "Original", "128 kbps", "160 kbps", "192 kbps", "256 kbps", "320 kbps"
    ];

    private static readonly int[] Mp3BitrateChoices =
    [
        32, 40, 48, 56, 64, 80, 96, 112, 128, 160, 192, 224, 256, 320
    ];

    private static readonly HashSet<string> DisallowedEventKinds = new(StringComparer.OrdinalIgnoreCase)
    {
        "1", "Video", "Sprite", "Animation", "Sample", "4", "5", "6"
    };

    public static string PlainTitle(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
            return "Pack";
        var normalized = value.Normalize(NormalizationForm.FormKD);
        var sb = new StringBuilder(normalized.Length);
        foreach (var ch in normalized)
        {
            if (ch <= 0x7F)
                sb.Append(ch);
        }
        var ascii = sb.ToString().Trim();
        return string.IsNullOrEmpty(ascii) ? "Pack" : ascii;
    }

    public static List<double> ParsePackRates(string text)
    {
        var result = new List<double>();
        var tokens = Regex.Split((text ?? "").Trim(), @"[,;\s]+");
        foreach (var raw in tokens)
        {
            if (string.IsNullOrEmpty(raw))
                continue;
            var cleaned = raw.TrimEnd('x', 'X');
            if (!double.TryParse(cleaned, NumberStyles.Float, CultureInfo.InvariantCulture, out var rate))
                throw new ArgumentException($"Invalid rate: {raw}");
            if (!double.IsFinite(rate) || rate < 0.1 || rate > 5.0)
                throw new ArgumentException("Rates must be between 0.1 and 5 (1 = original).");

            var normalized = Math.Abs(rate - 1.0) <= 1e-9 ? 1.0 : rate;
            if (!result.Any(r => Math.Abs(r - normalized) <= 1e-9))
                result.Add(normalized);
        }

        if (result.Count == 0)
            throw new ArgumentException("Choose at least one rate for each chart (1 = original).");
        return result;
    }

    public static string SafeSource(string folder, string filename)
    {
        if (string.IsNullOrWhiteSpace(filename))
            throw new ArgumentException($"Missing or invalid attached file: {filename}");

        var baseDir = Path.GetFullPath(folder);
        var rel = filename.Trim()
            .Replace('\\', Path.DirectorySeparatorChar)
            .Replace('/', Path.DirectorySeparatorChar);
        var candidate = Path.GetFullPath(Path.Combine(baseDir, rel));
        if (!OsuFile.IsWithinDirectory(baseDir, candidate) || !File.Exists(candidate))
            throw new ArgumentException($"Missing or invalid attached file: {filename}");
        return candidate;
    }

    public static (string PackName, string Creator, double Od, double Hp, string FolderName) ValidateSettings(
        string packName,
        string creator,
        string odText,
        string hpText,
        string what = "pack")
    {
        packName = (packName ?? "").Trim();
        creator = (creator ?? "").Trim();
        if (string.IsNullOrEmpty(packName) || string.IsNullOrEmpty(creator) ||
            packName.Contains('\r') || packName.Contains('\n') ||
            creator.Contains('\r') || creator.Contains('\n'))
        {
            throw new ArgumentException($"Enter a {what} name and creator on a single line.");
        }

        var od = ParseRating(odText, "OD");
        var hp = ParseRating(hpText, "HP");
        var folderName = RateBuilder.SafeName($"Various Artists - {packName}");
        if (string.IsNullOrEmpty(folderName) || folderName.Length > 160)
            throw new ArgumentException($"Use a shorter {what} name (up to 140 characters).");

        return (packName, creator, od, hp, folderName);
    }

    private static double ParseRating(string raw, string label)
    {
        if (!double.TryParse((raw ?? "").Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var n))
            throw new ArgumentException($"{label} must be a number between 0 and 10.");
        if (!double.IsFinite(n) || n < 0.0 || n > 10.0)
            throw new ArgumentException($"{label} must be between 0 and 10.");
        return n;
    }

    public static int TargetBitrate(string quality, int? sourceBitrate)
    {
        var ceiling = Math.Min(320, sourceBitrate ?? 320);
        int requested;
        if (string.Equals(quality, "Original", StringComparison.OrdinalIgnoreCase))
        {
            requested = ceiling;
        }
        else
        {
            var cleaned = quality.Replace("kbps", "", StringComparison.OrdinalIgnoreCase).Trim();
            if (!int.TryParse(cleaned, NumberStyles.Integer, CultureInfo.InvariantCulture, out requested))
                throw new ArgumentException("Choose Original or an audio bitrate from 128 to 320 kbps.");
            if (requested is < 128 or > 320)
                throw new ArgumentException("Audio compression must be between 128 and 320 kbps.");
            requested = Math.Min(requested, ceiling);
        }

        var chosen = 32;
        foreach (var choice in Mp3BitrateChoices)
        {
            if (choice <= requested)
                chosen = choice;
        }
        return chosen;
    }

    public static async Task<PackBuildResult> BuildPackAsync(
        PackBuildRequest request,
        IProgress<(double Fraction, string Message)>? progress = null,
        CancellationToken ct = default)
    {
        var (packName, creator, od, hp, folderName) = ValidateSettings(
            request.PackName, request.Creator, request.OdText, request.HpText);

        var songsDir = Path.GetFullPath(request.SongsDir);
        if (!Directory.Exists(songsDir))
            throw new ArgumentException("Choose your osu! Songs folder.");

        var destination = Path.Combine(songsDir, folderName);
        if (Directory.Exists(destination) || File.Exists(destination))
            throw new ArgumentException($"Folder already exists: {folderName}. Choose a new pack name.");

        if (request.Charts.Count == 0)
            throw new ArgumentException("Add at least one chart.");

        var validatedEntries = new List<(PackChartEntry Entry, List<double> Rates)>(request.Charts.Count);
        foreach (var entry in request.Charts)
        {
            var rates = ParsePackRates(string.Join(",", entry.Rates.Select(r => r.ToString("G", CultureInfo.InvariantCulture))));
            validatedEntries.Add((entry, rates));
        }

        var totalSteps = validatedEntries.Sum(e => e.Rates.Count);
        var completed = 0;

        var stage = Path.Combine(Path.GetTempPath(), $"jatotrainer-pack-{Guid.NewGuid():N}");
        Directory.CreateDirectory(stage);

        try
        {
            var usedNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var sharedBackgrounds = new Dictionary<(string Sha256, bool EightBit), string>();
            var bitrateCache = new Dictionary<string, int?>(StringComparer.OrdinalIgnoreCase);

            string UniqueName(string proposed)
            {
                var stem = Path.GetFileNameWithoutExtension(proposed);
                var ext = Path.GetExtension(proposed);
                var candidate = proposed;
                var number = 2;
                while (!usedNames.Add(candidate))
                {
                    candidate = $"{stem} ({number}){ext}";
                    number++;
                }
                return candidate;
            }

            foreach (var (entry, rates) in validatedEntries)
            {
                ct.ThrowIfCancellationRequested();
                var sourcePath = Path.GetFullPath(entry.OsuPath);
                var sourceFolder = Path.GetDirectoryName(sourcePath)
                    ?? throw new ArgumentException($"Invalid chart path: {entry.OsuPath}");

                var sourceDoc = OsuFile.Parse(sourcePath);
                if (OsuFile.GetKv(sourceDoc.GetSection("General"), "Mode") != "3")
                    throw new ArgumentException("Pack maker supports osu!mania charts only.");
                var lanes = entry.Lanes is { IsIdentity: false } order ? order
                    : entry.Mirror ? LaneOrder.Mirror(MapMirror.Keys(sourceDoc)) : null;
                if (lanes is not null)
                    MapMirror.Apply(sourceDoc, order: lanes);

                var meta = sourceDoc.GetSection("Metadata");
                var title = OsuFile.GetKv(meta, "Title") ?? (string.IsNullOrEmpty(entry.Title) ? Path.GetFileNameWithoutExtension(sourcePath) : entry.Title);
                var charter = OsuFile.GetKv(meta, "Creator") ?? (string.IsNullOrEmpty(entry.Creator) ? "?" : entry.Creator);
                var artist = entry.ArtistOverride ?? OsuFile.GetKv(meta, "Artist") ?? (string.IsNullOrEmpty(entry.Artist) ? "?" : entry.Artist);
                var origUnicode = OsuFile.GetKv(meta, "ArtistUnicode");
                var artistUnicode = entry.ArtistUnicodeOverride ?? origUnicode ?? artist;
                var useVarious = entry.VariousArtistsOverride ?? request.VariousArtists;
                var diffArtist = artist;
                if (useVarious)
                {
                    artist = "Various Artists";
                    artistUnicode = "Various Artists";
                }

                var baseVersion = !string.IsNullOrWhiteSpace(entry.Diffname)
                    ? entry.Diffname
                    : $"{title} [{charter}]";
                if (lanes is not null && MapMirror.TagFor(null, null, lanes) is var lanesTag &&
                    !baseVersion.Contains(lanesTag, StringComparison.OrdinalIgnoreCase))
                    baseVersion += $" [{lanesTag}]";
                if (useVarious && request.IncludeArtistInDiffname)
                {
                    var prefix = $"{diffArtist} - ";
                    if (!baseVersion.StartsWith(prefix, StringComparison.Ordinal))
                        baseVersion = prefix + baseVersion;
                }

                var tags = entry.TagsOverride;
                foreach (var (label, val) in new[]
                {
                    ("Artist", artist),
                    ("ArtistUnicode", artistUnicode),
                    ("Diffname", baseVersion),
                    ("Tags", tags ?? "")
                })
                {
                    if (val.Contains('\r') || val.Contains('\n') ||
                        (label is not "Tags" and not "ArtistUnicode" && string.IsNullOrWhiteSpace(val)))
                    {
                        throw new ArgumentException($"{label} must be nonempty and on a single line.");
                    }
                }

                var chartPitch = entry.PitchOverride ?? request.DefaultPitch;
                var origAudio = OsuFile.GetKv(sourceDoc.GetSection("General"), "AudioFilename") ?? "";
                var audioSource = SafeSource(sourceFolder, origAudio);

                if (Directory.EnumerateFiles(sourceFolder, "*.osb", SearchOption.TopDirectoryOnly).Any())
                    throw new ArgumentException($"{title}: external storyboards require extra attachments; use a chart without its .osb.");

                var backgrounds = new List<(int Index, List<string> Row, string SourcePath)>();
                var events = sourceDoc.GetSection("Events");
                for (var i = 0; i < events.Count; i++)
                {
                    var line = events[i];
                    if (string.IsNullOrWhiteSpace(line) || line.TrimStart().StartsWith("//", StringComparison.Ordinal))
                        continue;

                    var row = OsuFile.SplitCsvLine(line);
                    if (row.Count == 0)
                        continue;
                    var kind = row[0].Trim();
                    if (kind is "0" or "Background" && row.Count >= 3)
                        backgrounds.Add((i, row, SafeSource(sourceFolder, row[2])));
                    else if (DisallowedEventKinds.Contains(kind))
                        throw new ArgumentException($"{title}: video/storyboard/sample attachments need more than the three pack files; use a chart without them.");
                }

                if (backgrounds.Count == 0)
                    throw new ArgumentException($"{title}: no background image in [Events].");

                foreach (var objLine in sourceDoc.GetSection("HitObjects"))
                {
                    if (string.IsNullOrWhiteSpace(objLine))
                        continue;
                    var fields = objLine.Split(',');
                    if (fields.Length < 6)
                        continue;

                    var objType = int.TryParse(fields[3].Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var t) ? t : 0;
                    string sample;
                    if ((objType & 128) != 0)
                    {
                        var colon = fields[5].IndexOf(':');
                        sample = colon >= 0 ? fields[5][(colon + 1)..] : "";
                    }
                    else
                    {
                        sample = fields[^1];
                    }

                    var sampleParts = sample.Split(':', 5);
                    if (sampleParts.Length == 5 && !string.IsNullOrWhiteSpace(sampleParts[4]))
                        throw new ArgumentException($"{title}: custom hitsound file {sampleParts[4]} is outside the three-file pack export.");
                }

                var stem = RateBuilder.FitStem(
                    destination, title, " x1.25.mp3",
                    maxStem: 100, fallbackPrefix: "Song", fallbackSeed: $"{title}:{sourcePath}");

                var bgNames = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                foreach (var (_, _, bgSource) in backgrounds)
                {
                    var bytes = await File.ReadAllBytesAsync(bgSource, ct);
                    var digest = Convert.ToHexString(SHA256.HashData(bytes));
                    var bgKey = (digest, request.Backgrounds8Bit);
                    if (!sharedBackgrounds.TryGetValue(bgKey, out var cachedBgName))
                    {
                        var ext = request.Backgrounds8Bit ? ".jpg" : Path.GetExtension(bgSource);
                        cachedBgName = UniqueName(stem + ext);
                        var destBg = Path.Combine(stage, cachedBgName);
                        if (request.Backgrounds8Bit)
                        {
                            using var img = ImageFiles.Load(bgSource);
                            await File.WriteAllBytesAsync(destBg, ImageFiles.EncodeJpeg(img, CompressedBackgroundQuality), ct);
                        }
                        else
                        {
                            File.Copy(bgSource, destBg, overwrite: true);
                        }
                        sharedBackgrounds[bgKey] = cachedBgName;
                    }
                    bgNames[bgSource] = cachedBgName;
                }

                var needsEncoding = rates.Any(r => Math.Abs(r - 1.0) >= 1e-9) ||
                                    !string.Equals(request.AudioQuality, "Original", StringComparison.OrdinalIgnoreCase);
                int? sourceKbps = null;
                if (needsEncoding && !string.IsNullOrEmpty(request.FfmpegPath))
                {
                    if (!bitrateCache.TryGetValue(audioSource, out sourceKbps))
                    {
                        sourceKbps = await FfmpegService.ProbeAudioBitrateAsync(request.FfmpegPath, audioSource, ct);
                        bitrateCache[audioSource] = sourceKbps;
                    }
                    if (sourceKbps is null && !string.Equals(request.AudioQuality, "Original", StringComparison.OrdinalIgnoreCase))
                        throw new ArgumentException($"{title}: source bitrate could not be read; use Original quality.");
                }
                var bitrate = TargetBitrate(request.AudioQuality, sourceKbps);

                foreach (var rate in rates)
                {
                    ct.ThrowIfCancellationRequested();
                    var isOneX = Math.Abs(rate - 1.0) < 1e-9;
                    var suffix = isOneX ? "" : $" x{RateBuilder.FormatRate(rate)}";
                    var copyAudio = isOneX && string.Equals(request.AudioQuality, "Original", StringComparison.OrdinalIgnoreCase);
                    var audioName = UniqueName(stem + suffix + (copyAudio ? Path.GetExtension(audioSource) : ".mp3"));
                    var stageAudioPath = Path.Combine(stage, audioName);

                    OsuDocument outDoc;
                    if (isOneX)
                    {
                        if (copyAudio)
                        {
                            File.Copy(audioSource, stageAudioPath, overwrite: true);
                        }
                        else
                        {
                            if (string.IsNullOrEmpty(request.FfmpegPath))
                                throw new InvalidOperationException("FFmpeg is required for audio compression.");
                            await FfmpegService.EncodeAudioAsync(request.FfmpegPath, audioSource, stageAudioPath, 1.0, false, bitrate, ct);
                        }
                        outDoc = sourceDoc.Clone();
                    }
                    else
                    {
                        if (string.IsNullOrEmpty(request.FfmpegPath))
                            throw new InvalidOperationException("FFmpeg is required for chart rates. Install FFmpeg or use rate 1.");
                        var (builtText, _, _, _) = RateBuilder.BuildRate(
                            sourceDoc, rate, "{diff}", scaleOdFlag: false, audioName: audioName, odOverride: od);
                        outDoc = OsuFile.ParseText(builtText);
                        await FfmpegService.EncodeAudioAsync(request.FfmpegPath, audioSource, stageAudioPath, rate, chartPitch, bitrate, ct);
                    }

                    var outGeneral = outDoc.GetSection("General");
                    var outMeta = outDoc.GetSection("Metadata");
                    var outDiff = outDoc.GetSection("Difficulty");
                    var outEvents = outDoc.GetSection("Events");

                    for (var i = 0; i < outEvents.Count; i++)
                    {
                        var evLine = outEvents[i];
                        if (string.IsNullOrWhiteSpace(evLine) || evLine.TrimStart().StartsWith("//", StringComparison.Ordinal))
                            continue;
                        var row = OsuFile.SplitCsvLine(evLine);
                        if (row.Count < 3 || row[0].Trim() is not ("0" or "Background"))
                            continue;
                        var srcPath = SafeSource(sourceFolder, row[2]);
                        var quotedBg = $"\"{bgNames[srcPath]}\"";
                        var rest = row.Count > 3 ? "," + string.Join(",", row.Skip(3)) : "";
                        outEvents[i] = $"{row[0]},{row[1]},{quotedBg}{rest}";
                    }

                    OsuFile.SetKv(outGeneral, "AudioFilename", audioName);

                    var version = baseVersion + suffix;
                    var preferred = version;
                    var dupNum = 2;
                    string MapFilename(string v)
                    {
                        var raw = $"Various Artists - {PlainTitle(packName)} ({creator}) [{v}]";
                        return RateBuilder.FitStem(destination, raw, ".osu", maxStem: 180, fallbackPrefix: "chart", fallbackSeed: raw) + ".osu";
                    }

                    while (usedNames.Contains(MapFilename(version)))
                    {
                        version = $"{preferred} ({dupNum})";
                        dupNum++;
                    }
                    var osuFilename = MapFilename(version);
                    usedNames.Add(osuFilename);

                    OsuFile.SetKv(outMeta, "Title", PlainTitle(packName));
                    OsuFile.SetKv(outMeta, "TitleUnicode", packName);
                    OsuFile.SetKv(outMeta, "Artist", artist);
                    OsuFile.SetKv(outMeta, "ArtistUnicode", artistUnicode);
                    OsuFile.SetKv(outMeta, "Creator", creator);
                    OsuFile.SetKv(outMeta, "Version", version);
                    OsuFile.SetKv(outMeta, "BeatmapID", "0");
                    OsuFile.SetKv(outMeta, "BeatmapSetID", "-1");
                    if (tags is not null)
                        OsuFile.SetKv(outMeta, "Tags", tags);

                    OsuFile.SetKv(outDiff, "OverallDifficulty", od.ToString("G", CultureInfo.InvariantCulture));
                    OsuFile.SetKv(outDiff, "HPDrainRate", hp.ToString("G", CultureInfo.InvariantCulture));

                    await File.WriteAllBytesAsync(Path.Combine(stage, osuFilename), Encoding.UTF8.GetBytes(outDoc.Serialize()), ct);
                    completed++;
                    progress?.Report(((double)completed / totalSteps, $"Prepared {title}{suffix}"));
                }
            }

            if (Directory.Exists(destination))
                throw new ArgumentException($"Folder already exists: {folderName}. Choose a new pack name.");

            Directory.CreateDirectory(destination);
            try
            {
                foreach (var stagedFile in Directory.EnumerateFiles(stage))
                    File.Copy(stagedFile, Path.Combine(destination, Path.GetFileName(stagedFile)), overwrite: true);
            }
            catch
            {
                try { Directory.Delete(destination, recursive: true); } catch { }
                throw;
            }

            progress?.Report((1.0, $"Created {destination}"));
            return new PackBuildResult(destination, completed);
        }
        finally
        {
            try
            {
                if (Directory.Exists(stage))
                    Directory.Delete(stage, recursive: true);
            }
            catch
            {
            }
        }
    }
}
