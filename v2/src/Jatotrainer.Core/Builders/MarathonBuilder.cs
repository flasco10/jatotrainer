using System.Buffers.Binary;
using System.Globalization;
using System.Text;
using Jatotrainer.Core.Audio;
using Jatotrainer.Core.Osu;
using Jatotrainer.Core.Transform;
using Jatotrainer.Core.Imaging;
using SkiaSharp;

namespace Jatotrainer.Core.Builders;

public readonly record struct CollageRect(int X, int Y, int Width, int Height);

public readonly record struct CropFocus(double Fx = 0.5, double Fy = 0.5, double Zoom = 1.0);

public sealed class MarathonChartEntry
{
    public required string OsuPath { get; init; }
    public double Rate { get; init; } = 1.0;
    public bool Pitch { get; init; } = true;
    public bool Mirror { get; init; }
    /// <summary>A lane order for this song; when set it replaces <see cref="Mirror"/>.</summary>
    public LaneOrder? Lanes { get; init; }
    public double BreakAfterSeconds { get; init; }
    public string? CustomBackgroundPath { get; init; }
    public double? Weight { get; init; }
    public int? Row { get; init; }
    public CropFocus Focus { get; init; } = new();
}

public sealed class MarathonBuildRequest
{
    public required string SongsDir { get; init; }
    public required string Name { get; init; }
    public required string Creator { get; init; }
    public string OdText { get; init; } = "8";
    public string HpText { get; init; } = "5";
    public required IReadOnlyList<MarathonChartEntry> Entries { get; init; }
    public string? FfmpegPath { get; init; }
    public int Bitrate { get; init; } = 192;
    public string Version { get; init; } = "Marathon";
    public int Gap { get; init; } = 4;
    public int? PerRow { get; init; } = 4;
    public bool Trim { get; init; } = true;
    public bool StopAtLastNote { get; init; }  // with Trim: no tail after the last note
    public bool SizeTilesByLength { get; init; }  // Auto weight: song length instead of equal tiles
    public bool Overwrite { get; init; }  // same name + difficulty already built: replace it instead of refusing
}

/// <summary>The set already has this difficulty; build again with Overwrite to replace it.</summary>
public sealed class DifficultyExistsException(string message) : ArgumentException(message);

public sealed record MarathonBuildResult(string DestinationFolder, List<int> SongOffsetsMs);

public static class MarathonBuilder
{
    // jatotrainer tags every marathon it writes, so a matching .osu marks the folder as ours.
    internal static bool IsJatotrainerSet(string folder)
        => Directory.EnumerateFiles(folder, "*.osu").Any(f =>
            File.ReadLines(f).Any(l => l.StartsWith("Tags:", StringComparison.Ordinal) && l.Contains("jatotrainer", StringComparison.Ordinal)));

    private static string FreeName(string folder, string stem, string ext, ICollection<string> freed)
    {
        bool Taken(string n) => File.Exists(Path.Combine(folder, n)) && !freed.Contains(n);
        var name = stem + ext;
        for (var i = 2; Taken(name); i++)
            name = $"{stem} {i}{ext}";
        return name;
    }

    /// <summary>Deletes audio/images no .osu in the set refers to (a replaced difficulty's old files). Files osu! still has
    /// open are skipped; the next build of this set tries again.</summary>
    private static void DeleteUnusedMedia(string folder)
    {
        var used = string.Concat(Directory.EnumerateFiles(folder, "*.osu").Select(File.ReadAllText));
        foreach (var file in Directory.EnumerateFiles(folder))
        {
            var ext = Path.GetExtension(file).ToLowerInvariant();
            if (ext is not (".mp3" or ".ogg" or ".wav" or ".jpg" or ".jpeg" or ".png") ||
                used.Contains(Path.GetFileName(file), StringComparison.OrdinalIgnoreCase))
                continue;
            try { File.Delete(file); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
    }

    /// <summary>The difficulty's .osu plus its audio and background, unless another difficulty still uses them.</summary>
    private static List<string> FilesOfDifficulty(string folder, string osuName)
    {
        var doc = OsuFile.Parse(Path.Combine(folder, osuName));
        var own = new List<string> { osuName };
        var audio = OsuFile.GetKv(doc.GetSection("General"), "AudioFilename");
        if (!string.IsNullOrWhiteSpace(audio))
            own.Add(audio.Trim());
        foreach (var line in doc.GetSection("Events"))
        {
            var p = line.Split(',');
            if (p.Length >= 3 && p[0].Trim() == "0")
                own.Add(p[2].Trim().Trim('"'));
        }
        var others = Directory.EnumerateFiles(folder, "*.osu")
            .Where(f => !Path.GetFileName(f).Equals(osuName, StringComparison.OrdinalIgnoreCase))
            .Select(File.ReadAllText).ToList();
        return own.Distinct(StringComparer.OrdinalIgnoreCase)
            .Where(n => n == osuName || (File.Exists(Path.Combine(folder, n)) && !others.Any(t => t.Contains(n, StringComparison.OrdinalIgnoreCase))))
            .ToList();
    }

    public const int CollageWidth = 1920;
    public const int CollageHeight = 1080;
    public const int SampleRate = 44100;
    public const int LeadMs = 2000;
    public const int TailMs = 1000;
    public const int MaxBackgroundBytes = 2_500_000;

    public static List<int> AutoWeights(IReadOnlyList<double> lengths)
    {
        if (lengths.Count == 0)
            return [];

        var sorted = lengths.OrderBy(x => x).ToList();
        var median = sorted[sorted.Count / 2];
        if (median <= 0)
            median = 1.0;

        var result = new List<int>(lengths.Count);
        foreach (var len in lengths)
            result.Add(Math.Clamp((int)Math.Round(len / median), 1, 4));
        return result;
    }

    public static int AutoRowCount(double totalWeight, int? perRow = 4)
        => perRow is null
            ? 1
            : Math.Max(1, (int)Math.Ceiling(Math.Round(totalWeight, 6) / Math.Max(1, perRow.Value)));

    private static List<List<int>> BalancedRows(IReadOnlyList<double> weights, int rows)
    {
        var n = weights.Count;
        rows = Math.Clamp(rows, 1, n);
        var prefix = new double[n + 1];
        for (var i = 0; i < n; i++)
            prefix[i + 1] = prefix[i] + weights[i];

        var target = prefix[n] / rows;
        var best = new double[rows + 1, n + 1];
        var cut = new int[rows + 1, n + 1];
        for (var r = 0; r <= rows; r++)
            for (var j = 0; j <= n; j++)
                best[r, j] = double.PositiveInfinity;
        best[0, 0] = 0.0;

        for (var r = 1; r <= rows; r++)
        {
            for (var j = r; j <= n; j++)
            {
                for (var i = r - 1; i < j; i++)
                {
                    var cost = best[r - 1, i] + Math.Pow(prefix[j] - prefix[i] - target, 2);
                    if (cost <= best[r, j])
                    {
                        best[r, j] = cost;
                        cut[r, j] = i;
                    }
                }
            }
        }

        var groups = new List<List<int>>(rows);
        var end = n;
        for (var r = rows; r >= 1; r--)
        {
            var start = cut[r, end];
            var row = new List<int>(end - start);
            for (var k = start; k < end; k++)
                row.Add(k);
            groups.Add(row);
            end = start;
        }
        groups.Reverse();
        return groups;
    }

    public static List<CollageRect> CollageLayout(
        IReadOnlyList<double> weights,
        IReadOnlyList<int?>? rows = null,
        int width = CollageWidth,
        int height = CollageHeight,
        int gap = 4,
        int? perRow = 4)
    {
        var n = weights.Count;
        if (n == 0)
            return [];

        var clamped = weights.Select(w => Math.Max(0.1, w)).ToList();
        var rowList = rows is not null ? rows.ToList() : Enumerable.Repeat<int?>(null, n).ToList();

        List<List<int>> groups;
        if (rowList.All(r => r is null))
        {
            groups = BalancedRows(clamped, AutoRowCount(clamped.Sum(), perRow));
        }
        else
        {
            var current = 1;
            var numbered = new SortedDictionary<int, List<int>>();
            for (var i = 0; i < n; i++)
            {
                current = rowList[i] ?? current;
                if (!numbered.TryGetValue(current, out var bucket))
                {
                    bucket = [];
                    numbered[current] = bucket;
                }
                bucket.Add(i);
            }
            groups = numbered.Values.ToList();
        }

        var rects = new CollageRect[n];
        var half = gap / 2;
        for (var r = 0; r < groups.Count; r++)
        {
            var group = groups[r];
            var y0 = (int)Math.Round((double)r * height / groups.Count);
            var y1 = (int)Math.Round((double)(r + 1) * height / groups.Count);
            var total = group.Sum(i => clamped[i]);
            var running = 0.0;

            foreach (var i in group)
            {
                var x0 = (int)Math.Round(running / total * width);
                running += clamped[i];
                var x1 = (int)Math.Round(running / total * width);

                var left = x0 + (x0 > 0 ? half : 0);
                var right = x1 - (x1 < width ? gap - half : 0);
                var top = y0 + (y0 > 0 ? half : 0);
                var bottom = y1 - (y1 < height ? gap - half : 0);
                rects[i] = new CollageRect(left, top, Math.Max(1, right - left), Math.Max(1, bottom - top));
            }
        }

        return rects.ToList();
    }

    public static (double Left, double Top, double Width, double Height) ComputeCropBox(
        int imgW,
        int imgH,
        int tileW,
        int tileH,
        CropFocus focus)
    {
        double cw, ch;
        if ((double)imgW / imgH > (double)tileW / tileH)
        {
            cw = (double)imgH * tileW / tileH;
            ch = imgH;
        }
        else
        {
            cw = imgW;
            ch = (double)imgW * tileH / tileW;
        }

        var zoom = Math.Max(1.0, focus.Zoom);
        cw /= zoom;
        ch /= zoom;
        var fx = Math.Clamp(focus.Fx, 0.0, 1.0);
        var fy = Math.Clamp(focus.Fy, 0.0, 1.0);
        var left = (imgW - cw) * fx;
        var top = (imgH - ch) * fy;
        return (left, top, cw, ch);
    }

    public static void RenderAndSaveCollage(
        IReadOnlyList<string?> imagePaths,
        IReadOnlyList<CollageRect> rects,
        IReadOnlyList<CropFocus>? focuses,
        string outputJpegPath,
        int width = CollageWidth,
        int height = CollageHeight)
    {
        using var surface = SKSurface.Create(new SKImageInfo(width, height, SKColorType.Rgba8888, SKAlphaType.Opaque));
        var canvas = surface.Canvas;
        canvas.Clear(SKColors.Black);
        using var paint = new SKPaint { FilterQuality = SKFilterQuality.High, IsAntialias = true };

        for (var i = 0; i < rects.Count; i++)
        {
            var rect = rects[i];
            var path = i < imagePaths.Count ? imagePaths[i] : null;
            var focus = focuses is not null && i < focuses.Count ? focuses[i] : new CropFocus();

            var drew = false;
            if (!string.IsNullOrWhiteSpace(path) && File.Exists(path))
            {
                try
                {
                    using var src = ImageFiles.Load(path);
                    var (cl, ct, cw, ch) = ComputeCropBox(src.Width, src.Height, rect.Width, rect.Height, focus);
                    var x = Math.Clamp((int)Math.Round(cl), 0, Math.Max(0, src.Width - 1));
                    var y = Math.Clamp((int)Math.Round(ct), 0, Math.Max(0, src.Height - 1));
                    var w = Math.Clamp((int)Math.Round(cw), 1, src.Width - x);
                    var h = Math.Clamp((int)Math.Round(ch), 1, src.Height - y);

                    canvas.DrawBitmap(src, SKRect.Create(x, y, w, h), SKRect.Create(rect.X, rect.Y, rect.Width, rect.Height), paint);
                    drew = true;
                }
                catch
                {
                }
            }

            if (!drew)
            {
                using var fill = new SKPaint { Color = new SKColor(0x2a, 0x2f, 0x3d) };
                canvas.DrawRect(SKRect.Create(rect.X, rect.Y, rect.Width, rect.Height), fill);
            }
        }

        foreach (var quality in new[] { 92, 85, 78, 70, 60 })
        {
            var jpeg = ImageFiles.EncodeJpeg(surface, quality);
            File.WriteAllBytes(outputJpegPath, jpeg);
            if (jpeg.Length <= MaxBackgroundBytes)
                return;
        }

        throw new InvalidOperationException("The collage background could not be compressed under 2.5 MB.");
    }

    public static (int FirstMs, int LastMs) ObjectSpan(IReadOnlyList<string> hitObjects)
    {
        var first = int.MaxValue;
        var last = int.MinValue;
        var found = false;

        foreach (var raw in hitObjects)
        {
            var line = raw.Trim();
            if (line.Length == 0 || line.StartsWith("//", StringComparison.Ordinal))
                continue;
            var p = line.Split(',');
            if (p.Length < 5)
                continue;
            if (!double.TryParse(p[2].Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var startD) ||
                !int.TryParse(p[3].Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var kind))
            {
                continue;
            }

            var start = (int)startD;
            var end = start;
            if ((kind & 128) != 0 && p.Length > 5)
            {
                var headEnd = p[5].Split(':', 2)[0].Trim();
                if (double.TryParse(headEnd, NumberStyles.Float, CultureInfo.InvariantCulture, out var endD))
                    end = (int)endD;
            }

            found = true;
            if (start < first) first = start;
            if (end > first && end > last) last = end;
            if (start > last) last = start;
            if (end < first) first = end;
        }

        if (!found)
            throw new ArgumentException("Chart has no hit objects.");
        return (first, last);
    }

    public static double ChartLengthMs(string osuPath, double rate = 1.0)
    {
        var doc = OsuFile.Parse(osuPath);
        var (first, last) = ObjectSpan(doc.GetSection("HitObjects"));
        return (last - first) / rate;
    }

    private static string ShiftField(string value, int ms)
        => ((int)Math.Round(double.Parse(value.Trim(), CultureInfo.InvariantCulture)) + ms).ToString(CultureInfo.InvariantCulture);

    public static List<string> ShiftTiming(IReadOnlyList<string> lines, int offsetMs, int floorMs)
    {
        var result = new List<string>(lines.Count);
        foreach (var line in lines)
        {
            if (string.IsNullOrWhiteSpace(line))
                continue;
            var p = line.Split(',');
            if (p.Length < 2)
                continue;
            var t = (int)Math.Round(double.Parse(p[0].Trim(), CultureInfo.InvariantCulture)) + offsetMs;
            p[0] = Math.Max(t, floorMs).ToString(CultureInfo.InvariantCulture);
            result.Add(string.Join(",", p));
        }
        return result;
    }

    public static List<string> ShiftObjects(IReadOnlyList<string> lines, int offsetMs)
    {
        var result = new List<string>(lines.Count);
        foreach (var line in lines)
        {
            if (string.IsNullOrWhiteSpace(line))
                continue;
            var p = line.Split(',');
            if (p.Length < 5)
                continue;
            p[2] = ShiftField(p[2], offsetMs);
            var kind = int.TryParse(p[3].Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var k) ? k : 0;
            if ((kind & 128) != 0 && p.Length > 5)
            {
                var parts = p[5].Split(':');
                parts[0] = ShiftField(parts[0], offsetMs);
                if (parts.Length > 5)
                    parts[^1] = "";
                p[5] = string.Join(":", parts);
            }
            else if (p.Length > 5)
            {
                var parts = p[5].Split(':');
                if (parts.Length > 4)
                    parts[^1] = "";
                p[5] = string.Join(":", parts);
            }
            result.Add(string.Join(",", p));
        }
        return result;
    }

    public static List<string> ShiftBreaks(IReadOnlyList<string> eventLines, double rate, int offsetMs)
    {
        var breakLines = eventLines
            .Where(l => !string.IsNullOrWhiteSpace(l) && l.Split(',')[0].Trim() is "2" or "Break")
            .ToList();
        var scaled = Math.Abs(rate - 1.0) >= 1e-9 ? RateBuilder.ScaleEvents(breakLines, rate) : breakLines;
        var outLines = new List<string>(scaled.Count);
        foreach (var line in scaled)
        {
            var p = line.Split(',');
            if (p.Length < 3)
                continue;
            p[1] = ShiftField(p[1], offsetMs);
            p[2] = ShiftField(p[2], offsetMs);
            outLines.Add(string.Join(",", p));
        }
        return outLines;
    }

    public static double? MainBeat(IReadOnlyList<string> lines, double endMs)
    {
        var reds = new List<(double Time, double Beat)>();
        foreach (var line in lines)
        {
            var p = line.Split(',');
            if (p.Length < 2)
                continue;
            if (double.TryParse(p[0].Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var t) &&
                double.TryParse(p[1].Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var b) &&
                b > 0)
            {
                reds.Add((t, b));
            }
        }
        if (reds.Count == 0)
            return null;

        reds.Sort((a, b) => a.Time.CompareTo(b.Time));
        var totals = new Dictionary<double, double>();
        for (var i = 0; i < reds.Count; i++)
        {
            var (t, beat) = reds[i];
            var nxt = i + 1 < reds.Count ? reds[i + 1].Time : endMs;
            totals[beat] = totals.GetValueOrDefault(beat) + Math.Max(0.0, Math.Min(nxt, endMs) - t);
        }

        return totals
            .OrderByDescending(kv => kv.Value)
            .ThenBy(kv => kv.Key)
            .First()
            .Key;
    }

    public static List<string> RescaleScroll(IReadOnlyList<string> lines, double factor)
    {
        if (Math.Abs(factor - 1.0) < 1e-9)
            return lines.ToList();

        static string FormatSv(double value)
        {
            var clamped = Math.Clamp(value, 0.01, 10.0);
            return (-100.0 / clamped).ToString("G12", CultureInfo.InvariantCulture);
        }

        var greenTimes = new HashSet<string>(StringComparer.Ordinal);
        foreach (var line in lines)
        {
            var p = line.Split(',');
            if (p.Length >= 2 && double.TryParse(p[1].Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var b) && b < 0)
                greenTimes.Add(p[0].Trim());
        }

        var outLines = new List<string>(lines.Count * 2);
        foreach (var line in lines)
        {
            var p = line.Split(',');
            if (p.Length < 2 || !double.TryParse(p[1].Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var beat))
                continue;

            if (beat < 0)
            {
                p[1] = FormatSv((-100.0 / beat) * factor);
                outLines.Add(string.Join(",", p));
                continue;
            }

            outLines.Add(line);
            if (!greenTimes.Contains(p[0].Trim()))
            {
                var green = new string[Math.Max(8, p.Length)];
                Array.Fill(green, "0");
                for (var idx = 0; idx < p.Length; idx++)
                    green[idx] = p[idx];
                green[1] = FormatSv(factor);
                green[6] = "0";
                outLines.Add(string.Join(",", green));
            }
        }
        return outLines;
    }

    public static List<long> JoinWavs(
        IReadOnlyList<(string? WavPath, long SilenceFrames)> parts,
        string destWavPath)
    {
        const int bytesPerFrame = 4; // 16-bit stereo PCM
        var starts = new List<long>(parts.Count);
        long totalFrames = 0;

        var copyBuffer = new byte[1 << 18];
        var zeroBuffer = new byte[1 << 18];

        using var outFs = new FileStream(destWavPath, FileMode.Create, FileAccess.Write, FileShare.None);
        var header = new byte[44];
        Encoding.ASCII.GetBytes("RIFF", header.AsSpan(0, 4));
        Encoding.ASCII.GetBytes("WAVE", header.AsSpan(8, 4));
        Encoding.ASCII.GetBytes("fmt ", header.AsSpan(12, 4));
        BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(16, 4), 16);
        BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(20, 2), 1); // PCM
        BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(22, 2), 2); // Stereo
        BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(24, 4), SampleRate);
        BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(28, 4), SampleRate * bytesPerFrame);
        BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(32, 2), bytesPerFrame);
        BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(34, 2), 16);
        Encoding.ASCII.GetBytes("data", header.AsSpan(36, 4));
        outFs.Write(header);

        foreach (var (wavPath, silenceFrames) in parts)
        {
            starts.Add(totalFrames);
            if (!string.IsNullOrEmpty(wavPath))
            {
                using var inFs = new FileStream(wavPath, FileMode.Open, FileAccess.Read, FileShare.Read);
                var dataBytes = LocateWaveDataChunk(inFs);
                var remainingBytes = dataBytes;
                while (remainingBytes > 0)
                {
                    var toRead = (int)Math.Min(remainingBytes, copyBuffer.Length);
                    var read = inFs.Read(copyBuffer, 0, toRead);
                    if (read <= 0)
                        break;
                    outFs.Write(copyBuffer, 0, read);
                    remainingBytes -= read;
                }
                totalFrames += (dataBytes - remainingBytes) / bytesPerFrame;
            }

            var silenceRemaining = Math.Max(0, silenceFrames);
            while (silenceRemaining > 0)
            {
                var frames = (int)Math.Min(silenceRemaining, zeroBuffer.Length / bytesPerFrame);
                outFs.Write(zeroBuffer, 0, frames * bytesPerFrame);
                silenceRemaining -= frames;
                totalFrames += frames;
            }
        }

        var dataSize = (uint)Math.Min(uint.MaxValue - 36, totalFrames * bytesPerFrame);
        outFs.Position = 4;
        BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(4, 4), 36 + dataSize);
        outFs.Write(header.AsSpan(4, 4));
        outFs.Position = 40;
        BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(40, 4), dataSize);
        outFs.Write(header.AsSpan(40, 4));
        outFs.Flush();

        return starts;
    }

    private static long LocateWaveDataChunk(FileStream fs)
    {
        Span<byte> buf = stackalloc byte[12];
        if (fs.Read(buf) < 12 ||
            !buf[..4].SequenceEqual("RIFF"u8) ||
            !buf[8..12].SequenceEqual("WAVE"u8))
        {
            throw new InvalidDataException("Invalid WAV stream produced by FFmpeg.");
        }

        Span<byte> chunkHeader = stackalloc byte[8];
        while (fs.Read(chunkHeader) == 8)
        {
            var chunkSize = BinaryPrimitives.ReadUInt32LittleEndian(chunkHeader[4..8]);
            if (chunkHeader[..4].SequenceEqual("data"u8))
                return chunkSize;

            var skip = (long)chunkSize + (chunkSize & 1);
            fs.Seek(skip, SeekOrigin.Current);
        }

        throw new InvalidDataException("WAV stream has no data chunk.");
    }

    private sealed class PreparedEntry
    {
        public required string Path { get; init; }
        public required OsuDocument Doc { get; init; }
        public required string Title { get; init; }
        public required string Artist { get; init; }
        public required double Rate { get; init; }
        public required bool Pitch { get; init; }
        public required double BreakAfter { get; init; }
        public required string AudioSource { get; init; }
        public string? BackgroundPath { get; init; }
        public long CutStartMs { get; init; }
        public long? CutEndMs { get; init; }
        public double? Weight { get; init; }
        public int? Row { get; init; }
        public CropFocus Focus { get; init; }
    }

    /// <summary>True when a build with these settings would hit "this marathon already has [version]": the set exists,
    /// jatotrainer made it, and it already has this difficulty's .osu. Settings that wouldn't validate count as false.</summary>
    public static bool DifficultyExists(string? songsDir, string name, string creator, string odText, string hpText, string? version)
    {
        if (string.IsNullOrWhiteSpace(songsDir) || !Directory.Exists(songsDir))
            return false;
        try
        {
            var (validName, validCreator, _, _, folderName) = PackBuilder.ValidateSettings(name, creator, odText, hpText, "marathon");
            var destination = Path.Combine(Path.GetFullPath(songsDir), folderName);
            if (!Directory.Exists(destination) || !IsJatotrainerSet(destination))
                return false;
            var ver = string.IsNullOrWhiteSpace(version) ? "Marathon" : version.Trim();
            var rawStem = $"Various Artists - {PackBuilder.PlainTitle(validName)} ({validCreator}) [{ver}]";
            var filename = RateBuilder.FitStem(
                destination, rawStem, ".osu", maxStem: 180, fallbackPrefix: "marathon", fallbackSeed: rawStem) + ".osu";
            return File.Exists(Path.Combine(destination, filename));
        }
        catch (Exception ex) when (ex is ArgumentException or IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    public static async Task<MarathonBuildResult> BuildMarathonAsync(
        MarathonBuildRequest request,
        IProgress<(double Fraction, string Message)>? progress = null,
        CancellationToken ct = default)
    {
        var (name, creator, od, hp, folderName) = PackBuilder.ValidateSettings(
            request.Name, request.Creator, request.OdText, request.HpText, "marathon");

        var version = string.IsNullOrWhiteSpace(request.Version) ? "Marathon" : request.Version.Trim();
        if (version.Contains('\r') || version.Contains('\n'))
            throw new ArgumentException("Difficulty name must be on a single line.");
        if (request.Entries.Count < 2)
            throw new ArgumentException("Add at least two charts to make a marathon.");
        if (string.IsNullOrWhiteSpace(request.FfmpegPath) || !File.Exists(request.FfmpegPath))
            throw new InvalidOperationException("FFmpeg is required to join the songs.");

        var songsDir = Path.GetFullPath(request.SongsDir);
        if (!Directory.Exists(songsDir))
            throw new ArgumentException("Choose your osu! Songs folder.");

        var destination = Path.Combine(songsDir, folderName);
        if (File.Exists(destination))
            throw new ArgumentException($"Folder already exists: {folderName}. Choose a new marathon name.");
        // Same marathon name, new difficulty name: add it to the existing set, but only to a set jatotrainer made.
        var addingToSet = Directory.Exists(destination);
        if (addingToSet && !IsJatotrainerSet(destination))
            throw new ArgumentException($"Folder already exists and wasn't made by jatotrainer: {folderName}. Choose a new marathon name.");

        var rawStem = $"Various Artists - {PackBuilder.PlainTitle(name)} ({creator}) [{version}]";
        var filename = RateBuilder.FitStem(
            destination, rawStem, ".osu", maxStem: 180, fallbackPrefix: "marathon", fallbackSeed: rawStem) + ".osu";
        var replaced = new List<string>();
        if (addingToSet && File.Exists(Path.Combine(destination, filename)))
        {
            if (!request.Overwrite)
                throw new DifficultyExistsException($"This marathon already has [{version}].");
            replaced = FilesOfDifficulty(destination, filename);
        }

        // Each difficulty has its own song order, so it needs its own audio and collage inside a shared folder.
        var audioName = "audio.mp3";
        var backgroundName = "background.jpg";
        if (addingToSet)
        {
            var tag = RateBuilder.SafeName(version);
            // Always fresh names, even when replacing: osu! keeps the shown map's audio/background open, so those
            // files can't be replaced in place, and new names make osu! reload the difficulty.
            audioName = FreeName(destination, $"audio ({tag})", ".mp3", []);
            backgroundName = FreeName(destination, $"background ({tag})", ".jpg", []);
        }

        var prepared = new List<PreparedEntry>(request.Entries.Count);
        string? keys = null;

        foreach (var entry in request.Entries)
        {
            var path = Path.GetFullPath(entry.OsuPath);
            var folder = Path.GetDirectoryName(path) ?? throw new ArgumentException($"Invalid chart path: {entry.OsuPath}");
            var doc = OsuFile.Parse(path);
            if (entry.Lanes is { IsIdentity: false } lanes)
                MapMirror.Apply(doc, order: lanes);
            else if (entry.Mirror)
                MapMirror.Apply(doc);
            var general = doc.GetSection("General");
            var meta = doc.GetSection("Metadata");
            var diff = doc.GetSection("Difficulty");

            var title = OsuFile.GetKv(meta, "Title") ?? Path.GetFileNameWithoutExtension(path);
            if (OsuFile.GetKv(general, "Mode") != "3")
                throw new ArgumentException($"{title}: marathons support osu!mania charts only.");

            var chartKeys = OsuFile.GetKv(diff, "CircleSize") ?? "4";
            if (keys is null)
                keys = chartKeys;
            else if (!string.Equals(chartKeys, keys, StringComparison.Ordinal))
                throw new ArgumentException($"{title} is {chartKeys}K but the marathon is {keys}K. All charts need the same key count.");

            var rate = entry.Rate;
            if (Math.Abs(rate - 1.0) >= 1e-9)
                RateBuilder.ValidateRate(rate);

            if (!double.IsFinite(entry.BreakAfterSeconds) || entry.BreakAfterSeconds < 0 || entry.BreakAfterSeconds > 600)
                throw new ArgumentException($"{title}: break must be between 0 and 600 seconds.");

            var audio = PackBuilder.SafeSource(folder, OsuFile.GetKv(general, "AudioFilename") ?? "");
            var bg = !string.IsNullOrWhiteSpace(entry.CustomBackgroundPath) && File.Exists(entry.CustomBackgroundPath)
                ? entry.CustomBackgroundPath
                : OsuFile.FindBackgroundPath(path);

            long cutStart = 0;
            long? cutEnd = null;
            if (request.Trim)
            {
                var scaledHits = Math.Abs(rate - 1.0) >= 1e-9
                    ? RateBuilder.ScaleObjects(doc.GetSection("HitObjects"), rate)
                    : doc.GetSection("HitObjects");
                var (first, last) = ObjectSpan(scaledHits);
                cutStart = Math.Max(0L, ((first - LeadMs) / 10L) * 10L);
                cutEnd = last + (request.StopAtLastNote ? 0 : TailMs);
            }

            prepared.Add(new PreparedEntry
            {
                Path = path,
                Doc = doc,
                Title = title,
                Artist = OsuFile.GetKv(meta, "Artist") ?? "",
                Rate = rate,
                Pitch = entry.Pitch,
                BreakAfter = entry.BreakAfterSeconds,
                AudioSource = audio,
                BackgroundPath = bg,
                CutStartMs = cutStart,
                CutEndMs = cutEnd,
                Weight = entry.Weight,
                Row = entry.Row,
                Focus = entry.Focus
            });
        }

        var work = Path.Combine(Path.GetTempPath(), $"jatotrainer-marathon-{Guid.NewGuid():N}");
        var stage = Path.Combine(work, "stage");
        Directory.CreateDirectory(stage);

        try
        {
            progress?.Report((0.02, "Decoding songs…"));
            var wavs = Enumerable.Range(0, prepared.Count).Select(i => Path.Combine(work, $"part{i}.wav")).ToList();

            var doneCount = 0;
            using (var gate = new SemaphoreSlim(Math.Min(prepared.Count, 6)))
            {
                var tasks = prepared.Select(async (item, idx) =>
                {
                    await gate.WaitAsync(ct);
                    try
                    {
                        await FfmpegService.DecodeToWavTrimmedAsync(
                            request.FfmpegPath!,
                            item.AudioSource,
                            wavs[idx],
                            item.Rate,
                            item.Pitch,
                            item.CutStartMs,
                            item.CutEndMs,
                            ct);
                        var nowDone = Interlocked.Increment(ref doneCount);
                        progress?.Report((0.02 + 0.5 * nowDone / prepared.Count, $"Decoded {nowDone}/{prepared.Count} songs"));
                    }
                    finally
                    {
                        gate.Release();
                    }
                });
                await Task.WhenAll(tasks);
            }

            var joinParts = new List<(string? WavPath, long SilenceFrames)>(prepared.Count);
            for (var i = 0; i < prepared.Count; i++)
            {
                var silence = i == prepared.Count - 1 ? 0L : (long)Math.Round(prepared[i].BreakAfter * SampleRate);
                joinParts.Add((wavs[i], silence));
            }

            var marathonWav = Path.Combine(work, "marathon.wav");
            var startFrames = JoinWavs(joinParts, marathonWav);
            var offsetsMs = startFrames.Select(f => (int)Math.Round((double)f * 1000.0 / SampleRate)).ToList();

            progress?.Report((0.6, "Encoding marathon audio…"));
            await FfmpegService.EncodeAudioAsync(
                request.FfmpegPath!,
                marathonWav,
                Path.Combine(stage, audioName),
                1.0,
                false,
                request.Bitrate,
                ct);

            progress?.Report((0.85, "Merging charts…"));
            var songTiming = new List<List<string>>(prepared.Count);
            var objects = new List<string>();
            var breaks = new List<string>();
            var spans = new List<(int First, int Last)>(prepared.Count);

            for (var i = 0; i < prepared.Count; i++)
            {
                var chart = prepared[i];
                var songStart = offsetsMs[i];
                var offset = (int)(songStart - chart.CutStartMs);
                var floor = spans.Count > 0 ? spans[^1].Last + 1 : 0;

                var timingLines = Math.Abs(chart.Rate - 1.0) >= 1e-9
                    ? RateBuilder.ScaleTiming(chart.Doc.GetSection("TimingPoints"), chart.Rate)
                    : chart.Doc.GetSection("TimingPoints");
                songTiming.Add(ShiftTiming(timingLines, offset, floor));

                var objLines = Math.Abs(chart.Rate - 1.0) >= 1e-9
                    ? RateBuilder.ScaleObjects(chart.Doc.GetSection("HitObjects"), chart.Rate)
                    : chart.Doc.GetSection("HitObjects");
                var shifted = ShiftObjects(objLines, offset);
                objects.AddRange(shifted);
                breaks.AddRange(ShiftBreaks(chart.Doc.GetSection("Events"), chart.Rate, offset));
                spans.Add(ObjectSpan(shifted));
            }

            var timing = new List<string>();
            var mainBeat = MainBeat(songTiming.SelectMany(l => l).ToList(), spans[^1].Last);
            for (var i = 0; i < songTiming.Count; i++)
            {
                var lines = songTiming[i];
                var end = spans[i].Last;
                var own = MainBeat(lines, end);
                timing.AddRange(own is { } ownVal && mainBeat is { } mainVal ? RescaleScroll(lines, ownVal / mainVal) : lines);
            }

            for (var i = 0; i < spans.Count - 1; i++)
            {
                var prevEnd = spans[i].Last;
                var nextStart = spans[i + 1].First;
                if (nextStart - prevEnd >= 3000)
                    breaks.Add($"2,{prevEnd + 1000},{nextStart - 1000}");
            }

            timing.Sort((a, b) =>
            {
                var ta = int.TryParse(a.Split(',')[0].Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var va) ? va : 0;
                var tb = int.TryParse(b.Split(',')[0].Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var vb) ? vb : 0;
                return ta.CompareTo(tb);
            });

            progress?.Report((0.9, "Building background…"));
            // A typed weight wins per song; "Auto" songs are equal unless tiles are sized by length.
            var auto = request.SizeTilesByLength
                ? AutoWeights(spans.Select(s => (double)(s.Last - s.First)).ToList())
                : Enumerable.Repeat(1, prepared.Count).ToList();
            var weights = prepared.Select((p, i) => p.Weight ?? auto[i]).ToList();

            var rows = prepared.Select(p => p.Row).ToList();
            var rects = CollageLayout(weights, rows, CollageWidth, CollageHeight, request.Gap, request.PerRow);
            RenderAndSaveCollage(
                prepared.Select(p => p.BackgroundPath).ToList(),
                rects,
                prepared.Select(p => p.Focus).ToList(),
                Path.Combine(stage, backgroundName));

            var firstDoc = prepared[0].Doc;
            var preview = OsuFile.GetKv(firstDoc.GetSection("General"), "PreviewTime");
            if (!string.IsNullOrEmpty(preview) && preview != "-1" &&
                int.TryParse(RateBuilder.ScaleTimestamp(preview, prepared[0].Rate), NumberStyles.Integer, CultureInfo.InvariantCulture, out var scaledPreview))
            {
                preview = Math.Max(0L, scaledPreview - prepared[0].CutStartMs).ToString(CultureInfo.InvariantCulture);
            }
            else
            {
                preview = "-1";
            }

            var titles = string.Join(" ", prepared.Select(c => c.Title).Distinct());
            var artists = string.Join(" ", prepared.Select(c => c.Artist).Where(a => !string.IsNullOrEmpty(a)).Distinct());
            var tags = string.Join(" ", $"{titles} {artists} marathon jatotrainer".Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));

            var outSections = new List<OsuSection>
            {
                new("General", [
                    $"AudioFilename: {audioName}", "AudioLeadIn: 0", $"PreviewTime: {preview}", "Countdown: 0",
                    "SampleSet: Normal", "StackLeniency: 0.7", "Mode: 3", "LetterboxInBreaks: 0",
                    "SpecialStyle: 0", "WidescreenStoryboard: 0"
                ]),
                new("Editor", [
                    "Bookmarks: " + string.Join(",", offsetsMs.Select(o => o.ToString(CultureInfo.InvariantCulture))),
                    "DistanceSpacing: 1", "BeatDivisor: 4", "GridSize: 4", "TimelineZoom: 1"
                ]),
                new("Metadata", [
                    $"Title:{PackBuilder.PlainTitle(name)}", $"TitleUnicode:{name}",
                    "Artist:Various Artists", "ArtistUnicode:Various Artists",
                    $"Creator:{creator}", $"Version:{version}", "Source:",
                    $"Tags:{tags}", "BeatmapID:0", "BeatmapSetID:-1"
                ]),
                new("Difficulty", [
                    $"HPDrainRate:{hp.ToString("G", CultureInfo.InvariantCulture)}",
                    $"CircleSize:{keys}",
                    $"OverallDifficulty:{od.ToString("G", CultureInfo.InvariantCulture)}",
                    "ApproachRate:5", "SliderMultiplier:1.4", "SliderTickRate:1"
                ]),
                new("Events", [
                    "//Background and Video events",
                    $"0,0,\"{backgroundName}\",0,0",
                    "//Break Periods",
                    .. breaks
                ]),
                new("TimingPoints", timing),
                new("HitObjects", objects)
            };

            var outDoc = new OsuDocument("osu file format v14", outSections);
            await File.WriteAllBytesAsync(Path.Combine(stage, filename), Encoding.UTF8.GetBytes(outDoc.Serialize()), ct);

            if (!addingToSet && Directory.Exists(destination))
                throw new ArgumentException($"Folder already exists: {folderName}. Choose a new marathon name.");

            Directory.CreateDirectory(destination);
            var copied = new List<string>();
            // A replaced difficulty's files are moved aside (not deleted) until the new ones are in, so a failure can put them back.
            var aside = Path.Combine(work, "replaced");
            Directory.CreateDirectory(aside);
            var movedAside = new List<string>();
            try
            {
                // Only the .osu is swapped; the old audio/background (maybe held open by osu!) are cleared afterwards.
                foreach (var oldFile in replaced.Where(n => n.EndsWith(".osu", StringComparison.OrdinalIgnoreCase)))
                {
                    File.Move(Path.Combine(destination, oldFile), Path.Combine(aside, oldFile));
                    movedAside.Add(oldFile);
                }
                // Never overwrite: every file name here is new or was just moved aside.
                foreach (var file in Directory.EnumerateFiles(stage))
                {
                    var target = Path.Combine(destination, Path.GetFileName(file));
                    File.Copy(file, target, overwrite: false);
                    copied.Add(target);
                }
            }
            catch
            {
                if (addingToSet)
                {
                    foreach (var f in copied) { try { File.Delete(f); } catch { } }
                    foreach (var oldFile in movedAside) { try { File.Move(Path.Combine(aside, oldFile), Path.Combine(destination, oldFile)); } catch { } }
                }
                else
                    try { Directory.Delete(destination, recursive: true); } catch { }
                throw;
            }
            if (addingToSet)
                DeleteUnusedMedia(destination);

            progress?.Report((1.0, $"Created {destination}"));
            return new MarathonBuildResult(destination, offsetsMs);
        }
        finally
        {
            try
            {
                if (Directory.Exists(work))
                    Directory.Delete(work, recursive: true);
            }
            catch
            {
            }
        }
    }
}
