using System.Diagnostics;

namespace Jatotrainer.Core.Audio;

// Batch-local, bounded cache. Difficulties using the same recording can have different grids.
internal sealed class BeatSync(string? ffmpeg)
{
    private string? lastPath;
    private Envelope? lastEnvelope;

    public async Task<int> FindShiftAsync(string path, double anchorMs, double beatMs,
        double startMs, double endMs, CancellationToken ct)
    {
        if (!double.IsFinite(anchorMs) || !double.IsFinite(beatMs) || startMs < -1800000 || endMs > 1800000 ||
            beatMs < 150 || beatMs > 2000 || endMs - startMs < 36 * beatMs)
            return 0;
        var envelope = await LoadAsync(path, ct);
        return envelope.Estimate(anchorMs, beatMs, startMs, endMs);
    }

    public async Task<int?> CheckResetAsync(string path, double anchor, double beat, double start,
        double reset, double end, CancellationToken ct)
    {
        if (beat < 200 || beat > 2000 || start < -1800000 || end > 1800000 ||
            reset - start < 24 * beat || end - reset < 48 * beat) return null;
        var envelope = await LoadAsync(path, ct);
        return envelope.CheckReset(anchor, beat, start, reset, end);
    }

    internal async Task<int?> CheckRepeatedGridAsync(string path, double anchor, double beat,
        double start, double end, double[] localBeats, CancellationToken ct)
    {
        if (beat < 150 || beat > 2000 || start < -1800000 || end > 1800000 ||
            end - start < 96 * beat) return null;
        var envelope = await LoadAsync(path, ct);
        var shifts = new List<int>();
        for (int i = 0; i < localBeats.Length; i++)
        {
            ct.ThrowIfCancellationRequested();
            double from = i == 0 ? Math.Max(0, start) : anchor + localBeats[i] * beat;
            double to = i + 1 < localBeats.Length ? anchor + localBeats[i + 1] * beat : end;
            if (envelope.RepeatedPeak(anchor, beat / 2, from, to) is not int shift) return null;
            shifts.Add(shift);
        }
        shifts.Sort();
        return shifts[^1] - shifts[0] <= 3 ? shifts[shifts.Count / 2] : null;
    }

    public async Task<int> FindSectionShiftAsync(string path,
        List<(double Start, double Beat, double End)> sections, CancellationToken ct)
    {
        var envelope = await LoadAsync(path, ct);
        var offsets = new List<int>();
        int eligible = 0;
        foreach (var (start, beat, end) in sections)
        {
            ct.ThrowIfCancellationRequested();
            if (beat < 150 || beat > 2000 || start < -1800000 || end > 1800000 || end - start < 32 * beat - 1)
                continue;
            eligible++;
            if (envelope.SectionMedian(start, beat, start, end - 1) is int shift)
                offsets.Add(shift);
        }
        if (offsets.Count < 3 || offsets.Count < eligible * 0.7) return 0;
        offsets.Sort();
        var median = offsets[offsets.Count / 2];
        if (offsets.Count(x => Math.Abs(x - median) <= 5) < offsets.Count * 0.7 ||
            offsets.Any(x => Math.Abs(x - median) > 15)) return 0;
        return Math.Abs(median) is >= 5 and <= 35 ? median : 0;
    }

    internal async Task<(double Offset, double Slope)?> FitClockAsync(string path,
        List<double> starts, double beat, double end, CancellationToken ct)
    {
        if (beat is < 150 or > 2000 || end > 1800000 || starts[0] < -1800000 ||
            end - starts[0] < 256 * beat) return null;
        var envelope = await LoadAsync(path, ct);
        var samples = new List<(double X, double Y)>();
        // Sample independent windows on each original red line's local clock.
        for (int i = 0; i < starts.Count; i++)
        {
            var limit = Math.Min(end, i + 1 < starts.Count ? starts[i + 1] : end);
            var first = starts[i] + Math.Max(0, Math.Ceiling((65 - starts[i]) / beat)) * beat;
            for (var t = first; t + 64 * beat <= limit; t += 64 * beat)
            {
                ct.ThrowIfCancellationRequested();
                if (envelope.WindowPeak(t, beat) is int peak)
                    samples.Add((t + 31.5 * beat - starts[0], peak));
            }
        }
        if (samples.Count < 5) return null;
        // Median pair slopes reject isolated fills and offbeat accents.
        static double Median(IEnumerable<double> values)
        {
            var a = values.Order().ToArray();
            return (a[a.Length / 2] + a[(a.Length - 1) / 2]) / 2;
        }
        var span = end - starts[0];
        if (samples[0].X > span * .25 || samples[^1].X < span * .75) return null;
        var slope = Median(from a in samples from b in samples
                           where b.X - a.X > span * .3 select (b.Y - a.Y) / (b.X - a.X));
        var offset = Median(samples.Select(p => p.Y - slope * p.X));
        if (Math.Abs(slope) > .0005 || Math.Abs(slope * span) < 6 ||
            Math.Abs(offset) > 40 || Math.Abs(offset + slope * span) > 65 ||
            samples.Count(p => Math.Abs(p.Y - offset - p.X * slope) <= 3) < .8 * samples.Count)
            return null;
        return (offset, slope);
    }

    // Require agreement between a distinct onset after silence and recurring
    // accents in independent tempo sections. Never infer a shift from silence alone.
    internal async Task<(int Index, int Shift)?> FindTransitionAsync(string path,
        List<(double Start, double Beat, double End)> sections, CancellationToken ct)
    {
        if (sections.Count < 3 || sections[0].Start < -1800000 || sections[^1].End > 1800000)
            return null;
        var envelope = await LoadAsync(path, ct);
        var peaks = new int?[sections.Count];
        for (int i = 1; i < sections.Count; i++)
        {
            ct.ThrowIfCancellationRequested();
            var (start, beat, end) = sections[i];
            if (beat is >= 150 and <= 2000 && start >= 100 && end - start >= 48 * beat - 1)
                peaks[i] = envelope.AccentPeak(start, beat, end);
        }
        for (int i = 1; i < sections.Count; i++)
        {
            if (peaks[i] is not int peak || envelope.IsolatedAttack(sections[i].Start) is not int shift ||
                Math.Abs(shift) < 5 || Math.Abs(shift - peak) > 5) continue;
            int votes = 0;
            for (int j = i; j < peaks.Length; j++)
            {
                if (peaks[j] is not int next) continue;
                if (Math.Abs(next - shift) > 6) return null;
                votes++;
            }
            if (votes >= 2) return (i, shift);
        }
        return null;
    }

    private async Task<Envelope> LoadAsync(string path, CancellationToken ct)
    {
        if (path != lastPath)
        {
            var exe = string.IsNullOrWhiteSpace(ffmpeg) ? FfmpegService.FindFfmpeg() : ffmpeg;
            if (exe == null) throw new IOException("FFmpeg unavailable.");
            lastEnvelope = await DecodeAsync(exe, path, ct);
            lastPath = path;
        }
        return lastEnvelope!;
    }

    private static async Task<Envelope> DecodeAsync(string exe, string path, CancellationToken ct)
    {
        var settings = new ProcessStartInfo(exe)
        {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true,
            RedirectStandardError = true
        };
        foreach (var arg in new[] { "-nostdin", "-v", "error", "-i", path, "-vn", "-ac", "1",
            "-ar", "24000", "-t", "1800", "-f", "s16le", "pipe:1" })
            settings.ArgumentList.Add(arg);
        using var process = Process.Start(settings) ?? throw new IOException("Cannot start FFmpeg.");
        using var stop = ct.Register(() =>
        {
            try { process.Kill(); } catch (InvalidOperationException) { }
        });
        var errors = process.StandardError.BaseStream.CopyToAsync(Stream.Null);
        var stream = process.StandardOutput.BaseStream;
        var buffer = new byte[48 * 1000];
        var envelope = new Envelope();
        while (true)
        {
            var count = await stream.ReadAtLeastAsync(buffer, buffer.Length, false, ct);
            envelope.Append(buffer, count);
            if (count < buffer.Length) break;
        }
        await process.WaitForExitAsync(ct);
        await errors;
        ct.ThrowIfCancellationRequested();
        if (process.ExitCode != 0) throw new IOException("Cannot decode audio for sync.");
        return envelope;
    }

    private sealed class Envelope
    {
        private readonly List<float> attacks = [];
        private readonly List<float> energies = [];
        private int previous;
        private double lastEnergy;
        private int firstAttack = -1;

        public void Append(byte[] pcm, int count)
        {
            // One millisecond per bin. Positive changes in high-frequency energy
            // emphasize percussive attacks over continuous bass and sustained notes.
            for (var pos = 0; pos + 48 <= count; pos += 48)
            {
                double energy = 0;
                for (var i = pos; i < pos + 48; i += 2)
                {
                    int sample = (short)(pcm[i] | pcm[i + 1] << 8);
                    if (firstAttack < 0 && Math.Abs(sample) >= 3277) firstAttack = attacks.Count;
                    double delta = sample - previous;
                    energy += delta * delta;
                    previous = sample;
                }
                energy = Math.Sqrt(energy / 24);
                energies.Add((float)energy);
                attacks.Add((float)Math.Max(0, energy - lastEnergy));
                lastEnergy = energy;
            }
        }

        public int? IsolatedAttack(double start)
        {
            int center = (int)Math.Round(start);
            if (center < 100 || center + 80 >= energies.Count) return null;
            double high = 0;
            for (int i = center - 45; i <= center + 80; i++) high = Math.Max(high, energies[i]);
            if (high < 100) return null;
            for (int i = center - 100; i <= center + 45; i++)
            {
                if (energies[i] < high * .12) continue;
                if (i < center - 45 || attacks[i] < high * .08) return null;
                return i - center;
            }
            return null;
        }

        public int? AccentPeak(double start, double beat, double end)
        {
            const int radius = 60;
            var scores = new double[2 * radius + 1];
            int count = 0;
            for (double t = start; t < end - 1 && t + radius + 1 < attacks.Count; t += beat)
            {
                int index = (int)Math.Round(t) - radius;
                for (int j = 0; j < scores.Length; j++) scores[j] += attacks[index + j];
                count++;
            }
            if (count < 48) return null;
            double best = 0;
            int peak = 0;
            for (int j = 2; j < scores.Length - 2; j++)
            {
                var sum = scores[j-2] + scores[j-1] + scores[j] + scores[j+1] + scores[j+2];
                if (sum > best || (sum == best && scores[j] > scores[peak]))
                    (best, peak) = (sum, j);
            }
            if (best <= 5 * 1.5 * scores.Average()) return null;
            // Avoid treating a single loud downbeat as recurring accents.
            double squares = 0;
            for (int i = 0; i < count; i++)
            {
                int idx = (int)Math.Round(start + i * beat) + peak - radius;
                double strength = 0;
                for (int k = -2; k <= 2; k++) strength += attacks[idx + k];
                squares += strength * strength;
            }
            return best * best >= 6 * squares ? peak - radius : null;
        }

        public int? WindowPeak(double start, double beat)
        {
            const int radius = 62;
            if (start + 63 * beat + radius + 1 >= attacks.Count) return null;
            var scores = new double[2 * radius + 1];
            for (int i = 0; i < 64; i++)
            {
                int index = (int)Math.Round(start + i * beat) - radius;
                for (int j = 0; j < scores.Length; j++) scores[j] += attacks[index + j];
            }
            var peak = Array.IndexOf(scores, scores.Max());
            if (scores[peak] <= 2 * scores.Average() || peak == 0 || peak == 2 * radius) return null;
            return peak - radius;
        }

        public int Estimate(double anchor, double beat, double start, double end)
        {
            const int radius = 45;
            if (end > attacks.Count + beat) return 0;
            var shift = EstimateSharpAttacks(anchor, beat, start, end, radius);
            return shift ?? EstimateBroadAttacks(anchor, beat, start, end);
        }

        // Some recordings have consistent average timing, but individual drum
        // hits vary too much to produce one sharp peak at millisecond resolution.
        private int EstimateBroadAttacks(double anchor, double beat, double start, double end)
        {
            if (beat < 200 || end - start < 90 * beat) return 0;
            var medians = new List<int>();
            for (int section = 0; section < 3; section++)
            {
                var from = start + (end - start) * section / 3;
                var to = start + (end - start) * (section + 1) / 3;
                if (SectionMedian(anchor, beat, from, to) is not int median) return 0;
                medians.Add(median);
            }
            medians.Sort();
            if (medians[2] - medians[0] > 5) return 0;
            var shift = medians[1];
            return Math.Abs(shift) is >= 5 and <= 35 ? shift : 0;
        }

        // Verify the opening independently. A long section after the reset
        // must not be able to outvote a real change in the audio at the boundary.
        public int? CheckReset(double anchor, double beat, double start, double reset, double end)
        {
            if (end > attacks.Count + beat) return null;
            var middle = (reset + end) / 2;
            if (SectionMedian(anchor, beat, start, reset) is not int intro ||
                SectionMedian(anchor, beat, reset, middle) is not int body ||
                SectionMedian(anchor, beat, middle, end) is not int outro) return null;
            int[] shifts = [intro, body, outro];
            Array.Sort(shifts);
            return shifts[2] - shifts[0] <= 6 && Math.Abs(shifts[1]) <= 35 ? shifts[1] : null;
        }

        public int? SectionMedian(double anchor, double beat, double from, double to)
        {
            const int radius = 75, width = 6;
            var offsets = new List<int>();
            int examined = 0;
            for (var t = anchor + Math.Ceiling((from - anchor) / beat) * beat; t < to; t += beat)
            {
                int center = (int)Math.Round(t);
                if (center < radius + width || center + radius + width > energies.Count) continue;
                examined++;
                double best = 0.15;
                int? peak = null;
                for (int j = -radius; j <= radius; j++)
                {
                    double before = 0, after = 0;
                    for (int k = 0; k < width; k++)
                    {
                        before += energies[center + j - k - 1];
                        after += energies[center + j + k];
                    }
                    // Normalize the rise against the local volume with a noise floor.
                    var rise = (after - before) / (before + after + width * 327.68);
                    if (rise <= best) continue;
                    best = rise;
                    peak = j;
                }
                if (peak.HasValue) offsets.Add(peak.Value);
            }
            if (offsets.Count < 24 || offsets.Count < examined * 0.7) return null;
            offsets.Sort();
            var median = offsets[offsets.Count / 2];
            if (offsets.Count(v => Math.Abs(v - median) <= 15) < offsets.Count * 0.6) return null;
            return median;
        }

        // Dense mixes can obscure individual attacks. Accumulate the energy
        // at each millisecond relative to the same half-beat clock in every section.
        public int? RepeatedPeak(double anchor, double spacing, double from, double to)
        {
            int radius = Math.Min(45, (int)(spacing / 2) - 1);
            var scores = new double[radius * 2 + 1];
            var votes = new int[scores.Length];
            if (to > attacks.Count + spacing) return null;
            int count = 0;
            for (var t = anchor + Math.Ceiling((from - anchor) / spacing - 1e-7) * spacing; t < to - 0.001; t += spacing)
            {
                int offset = (int)Math.Round(t) - radius;
                if (offset < 0 || offset + scores.Length > attacks.Count) continue;
                count++;
                int peak = 0;
                for (int j = 0; j < scores.Length; j++)
                {
                    scores[j] += attacks[offset + j];
                    if (attacks[offset + j] > attacks[offset + peak]) peak = j;
                }
                if (attacks[offset + peak] > 32) votes[peak]++;
            }
            var best = Array.IndexOf(scores, scores.Max());
            if (count < 48 || scores[best] < 1.35 * scores.Average() ||
                Math.Abs(best - radius) > 35) return null;
            int support = 0;
            for (int j = 0; j < scores.Length; j++)
                if (Math.Abs(j - best) <= 2) support += votes[j];
            return support >= Math.Max(8, count * 0.1) ? best - radius : null;
        }

        // A null result allows a second pass. A confident zero stays unchanged.
        private int? EstimateSharpAttacks(double anchor, double beat, double start, double end, int radius)
        {
            var peaks = new List<int>();
            for (var section = 0; section < 3; section++)
            {
                var from = start + (end - start) * section / 3;
                var to = start + (end - start) * (section + 1) / 3;
                var scores = new double[2 * radius + 1];
                var votes = new int[scores.Length];
                for (var t = anchor + Math.Ceiling((from - anchor) / beat) * beat; t < to; t += beat)
                {
                    var offset = (int)Math.Round(t) - radius;
                    if (offset < 0 || offset + scores.Length > attacks.Count) continue;
                    var peak = 0;
                    for (var j = 0; j < scores.Length; j++)
                    {
                        scores[j] += attacks[offset + j];
                        if (attacks[offset + j] > attacks[offset + peak]) peak = j;
                    }
                    if (attacks[offset + peak] > 32) votes[peak]++;
                }
                var best = Array.IndexOf(scores, scores.Max());
                var support = 0;
                for (var j = 0; j < scores.Length; j++)
                {
                    if (Math.Abs(j - best) <= 4) support += votes[j];
                    else if (scores[j] > scores[best] * 0.85) return null;
                }
                // A sustained guitar or vocal raises the noise floor. Accept a
                // broader attack only with frequent, clearly isolated beat votes.
                var total = votes.Sum();
                var isolated = support >= 12 && support >= total * 0.45 &&
                    !scores.Where((_, j) => Math.Abs(j - best) > 4).Any(score => score > scores[best] * 0.5);
                var minContrast = isolated ? 3.0 : 4.0;
                if (scores[best] < minContrast * scores.Average() || support < 6 || support < total * 0.3)
                    return null;
                peaks.Add(best - radius);
            }
            peaks.Sort();
            if (peaks[2] - peaks[0] > 5) return null;
            var shift = peaks[1];
            // Use the leading edge only if the repeated beat evidence corroborates it.
            var leading = (int)Math.Round(firstAttack - anchor);
            if (firstAttack >= 0 && Math.Abs(leading - shift) <= 4) shift = leading;
            return Math.Abs(shift) is >= 5 and <= 35 ? shift : 0;
        }
    }
}
