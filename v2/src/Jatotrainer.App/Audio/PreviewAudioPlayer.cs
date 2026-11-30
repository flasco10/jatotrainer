using System.Diagnostics;
using Jatotrainer.Core.Audio;
using NAudio.Wave;
using NAudio.Wave.SampleProviders;

namespace Jatotrainer.App.Audio;

public sealed class PreviewAudioPlayer : IDisposable
{
    private readonly object _sync = new();
    private readonly Stopwatch _clock = new();
    private readonly List<string> _tempFiles = new();
    private static readonly string TempDir = Path.Combine(Path.GetTempPath(), "jatotrainer-preview");

    // Decoded preview WAVs (~40 MB each) used to be deleted only on a clean exit, so a crash or a killed process left
    // them behind for good. Sweep leftovers once per run; a file another running copy has open just fails to delete.
    static PreviewAudioPlayer()
    {
        try
        {
            if (Directory.Exists(TempDir))
                foreach (var file in Directory.EnumerateFiles(TempDir, "*.wav"))
                    try { File.Delete(file); } catch { /* in use by another instance */ }
        }
        catch { /* temp folder unreadable: nothing to clean */ }
    }

    private CancellationTokenSource? _loadCts;
    private WaveOutEvent? _output;
    private WaveStream? _stream;
    private AudioFileReader? _audioReader;
    private SampleChannel? _sampleChannel;

    private double _anchorMs;
    private double _fallbackDurationMs = 1000.0;
    private float _volume = 0.7f;
    private bool _isPlaying;
    private bool _hasAudio;
    private bool _disposed;

    public event Action? PlaybackEnded;

    public bool HasAudio
    {
        get { lock (_sync) return _hasAudio; }
    }

    public bool IsPlaying
    {
        get { lock (_sync) return _isPlaying; }
    }

    public string StatusMessage { get; private set; } = "No map loaded";

    public double DurationMs
    {
        get
        {
            lock (_sync)
            {
                if (_stream is not null)
                    return Math.Max(_fallbackDurationMs, _stream.TotalTime.TotalMilliseconds);
                return _fallbackDurationMs;
            }
        }
    }

    public double PositionMs
    {
        get
        {
            lock (_sync)
            {
                var pos = _isPlaying ? _anchorMs + _clock.Elapsed.TotalMilliseconds : _anchorMs;
                if (_stream is not null && _isPlaying)
                {
                    try
                    {
                        var actual = _stream.CurrentTime.TotalMilliseconds;
                        if (Math.Abs(pos - actual) > 75.0)
                        {
                            _anchorMs = actual;
                            _clock.Restart();
                            pos = actual;
                        }
                    }
                    catch
                    {
                    }
                }
                return Math.Clamp(pos, 0.0, DurationMs);
            }
        }
    }

    public float Volume
    {
        get { lock (_sync) return _volume; }
        set
        {
            var clamped = Math.Clamp(value, 0f, 1f);
            lock (_sync)
            {
                _volume = clamped;
                if (_audioReader is not null)
                    _audioReader.Volume = clamped;
                if (_sampleChannel is not null)
                    _sampleChannel.Volume = clamped;
            }
        }
    }

    public async Task LoadAsync(
        string? audioPath,
        double rate,
        bool pitch,
        double chartDurationMs,
        CancellationToken outerCt = default)
    {
        CancellationToken ct;
        lock (_sync)
        {
            if (_disposed)
                return;
            _loadCts?.Cancel();
            _loadCts?.Dispose();
            _loadCts = CancellationTokenSource.CreateLinkedTokenSource(outerCt);
            ct = _loadCts.Token;
            _fallbackDurationMs = Math.Max(1000.0, chartDurationMs);
            StopAndUnloadLocked();
        }

        if (string.IsNullOrWhiteSpace(audioPath) || !File.Exists(audioPath))
        {
            StatusMessage = "No audio file (silent preview)";
            return;
        }

        var ext = Path.GetExtension(audioPath).ToLowerInvariant();
        var isOneX = Math.Abs(rate - 1.0) < 1e-6;
        var directSupported = isOneX && (ext == ".mp3" || ext == ".wav");

        if (directSupported)
        {
            try
            {
                LoadDirectAudio(audioPath);
                StatusMessage = "Audio ready";
                return;
            }
            catch (Exception ex)
            {
                StatusMessage = $"Audio load failed ({ex.Message})";
                return;
            }
        }

        var ffmpeg = FfmpegService.FindFfmpeg();
        if (ffmpeg is null)
        {
            StatusMessage = isOneX
                ? $"FFmpeg needed for {ext} (silent preview)"
                : $"FFmpeg needed for {rate.ToString("0.##", System.Globalization.CultureInfo.InvariantCulture)}x audio (silent preview)";
            return;
        }

        CleanupTempFiles();  // earlier decodes from this session; the one still playing is kept and retried next time
        Directory.CreateDirectory(TempDir);
        var wavPath = Path.Combine(TempDir, $"{Guid.NewGuid():N}.wav");
        lock (_sync)
        {
            _tempFiles.Add(wavPath);
        }

        try
        {
            StatusMessage = isOneX ? "Decoding audio..." : $"Decoding {rate.ToString("0.##", System.Globalization.CultureInfo.InvariantCulture)}x audio...";
            await FfmpegService.DecodeToWavAsync(ffmpeg, audioPath, wavPath, rate, pitch, ct);
            if (ct.IsCancellationRequested)
                return;

            LoadWavAudio(wavPath);
            StatusMessage = isOneX ? "Audio ready" : $"Audio ready ({rate.ToString("0.##", System.Globalization.CultureInfo.InvariantCulture)}x)";
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            StatusMessage = $"Audio decode failed ({ex.Message})";
        }
    }

    private void LoadDirectAudio(string path)
    {
        var reader = new AudioFileReader(path) { Volume = _volume };
        var output = new WaveOutEvent { DesiredLatency = 70 };
        output.Init(reader);

        AttachOutput(output, reader, audioReader: reader, sampleChannel: null);
    }

    private void LoadWavAudio(string wavPath)
    {
        var reader = new WaveFileReader(wavPath);
        var channel = new SampleChannel(reader, false) { Volume = _volume };
        var output = new WaveOutEvent { DesiredLatency = 70 };
        output.Init(channel);

        AttachOutput(output, reader, audioReader: null, sampleChannel: channel);
    }

    private void AttachOutput(
        WaveOutEvent output,
        WaveStream stream,
        AudioFileReader? audioReader,
        SampleChannel? sampleChannel)
    {
        output.PlaybackStopped += OnOutputPlaybackStopped;

        lock (_sync)
        {
            if (_disposed)
            {
                output.PlaybackStopped -= OnOutputPlaybackStopped;
                output.Dispose();
                stream.Dispose();
                return;
            }

            StopAndUnloadLocked();
            _output = output;
            _stream = stream;
            _audioReader = audioReader;
            _sampleChannel = sampleChannel;
            _hasAudio = true;
            _anchorMs = 0.0;
            _clock.Reset();
        }
    }

    public void Play()
    {
        lock (_sync)
        {
            if (_disposed || _isPlaying)
                return;

            var dur = DurationMs;
            if (_anchorMs >= dur - 20.0)
                SeekLocked(0.0);

            _isPlaying = true;
            _clock.Restart();
            if (_output is not null)
            {
                try
                {
                    if (_stream is not null)
                        _stream.CurrentTime = TimeSpan.FromMilliseconds(Math.Clamp(_anchorMs, 0, _stream.TotalTime.TotalMilliseconds));
                    _output.Play();
                }
                catch
                {
                }
            }
        }
    }

    public void Pause()
    {
        lock (_sync)
        {
            if (!_isPlaying)
                return;

            _anchorMs = Math.Clamp(_anchorMs + _clock.Elapsed.TotalMilliseconds, 0.0, DurationMs);
            _clock.Reset();
            _isPlaying = false;
            try
            {
                _output?.Pause();
            }
            catch
            {
            }
        }
    }

    public void Seek(double positionMs)
    {
        lock (_sync)
        {
            SeekLocked(positionMs);
        }
    }

    public bool TickSilentPlaybackEnded()
    {
        lock (_sync)
        {
            if (!_isPlaying || _stream is not null)
                return false;

            var pos = _anchorMs + _clock.Elapsed.TotalMilliseconds;
            if (pos >= _fallbackDurationMs)
            {
                _anchorMs = _fallbackDurationMs;
                _clock.Reset();
                _isPlaying = false;
                return true;
            }
            return false;
        }
    }

    private void SeekLocked(double positionMs)
    {
        var clamped = Math.Clamp(positionMs, 0.0, DurationMs);
        _anchorMs = clamped;
        if (_isPlaying)
            _clock.Restart();
        else
            _clock.Reset();

        if (_stream is not null)
        {
            try
            {
                var maxStreamMs = Math.Max(0.0, _stream.TotalTime.TotalMilliseconds - 5.0);
                _stream.CurrentTime = TimeSpan.FromMilliseconds(Math.Min(clamped, maxStreamMs));
            }
            catch
            {
            }
        }
    }

    private void OnOutputPlaybackStopped(object? sender, StoppedEventArgs e)
    {
        var notify = false;
        lock (_sync)
        {
            if (ReferenceEquals(sender, _output) && _isPlaying)
            {
                var total = DurationMs;
                _anchorMs = Math.Min(total, _anchorMs + _clock.Elapsed.TotalMilliseconds);
                _clock.Reset();
                _isPlaying = false;
                notify = true;
            }
        }
        if (notify)
            PlaybackEnded?.Invoke();
    }

    private void StopAndUnloadLocked()
    {
        _isPlaying = false;
        _hasAudio = false;
        _anchorMs = 0.0;
        _clock.Reset();

        if (_output is not null)
        {
            _output.PlaybackStopped -= OnOutputPlaybackStopped;
            try { _output.Stop(); } catch { }
            _output.Dispose();
            _output = null;
        }

        _sampleChannel = null;
        _audioReader = null;
        if (_stream is not null)
        {
            _stream.Dispose();
            _stream = null;
        }
    }

    private void CleanupTempFiles()
    {
        List<string> paths;
        lock (_sync)
        {
            paths = _tempFiles.ToList();
            _tempFiles.Clear();
        }
        foreach (var path in paths)
        {
            try
            {
                if (File.Exists(path))
                    File.Delete(path);
            }
            catch
            {
                lock (_sync)
                    _tempFiles.Add(path);  // still open: try again on the next cleanup
            }
        }
    }

    public void Dispose()
    {
        lock (_sync)
        {
            if (_disposed)
                return;
            _disposed = true;
            _loadCts?.Cancel();
            _loadCts?.Dispose();
            _loadCts = null;
            StopAndUnloadLocked();
        }
        CleanupTempFiles();
    }
}
