using System.Collections.ObjectModel;
using System.Globalization;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Jatotrainer.App.Audio;
using Jatotrainer.Core.Models;
using Jatotrainer.Core.Osu;
using Jatotrainer.Core.Preview;
using Jatotrainer.Core.Transform;

namespace Jatotrainer.App.ViewModels;

public sealed partial class PreviewViewModel : ObservableObject, IDisposable
{
    private readonly PreviewAudioPlayer _player = new();
    private readonly DispatcherTimer _tickTimer;

    private CancellationTokenSource? _buildCts;
    private BeatmapInfo? _map;
    private double _targetRate = 1.0;
    private bool _pitch = true;
    private LnMode _lnMode = LnMode.Off;
    private LnDensity _lnDensity = LnDensity.Head;
    private LnGap _lnGap = LnGap.Beat1_4;
    private MirrorRange? _lanes;
    private bool _isTabActive;
    private bool _needsRebuild;
    private bool _updatingTimeFromTick;
    private bool _userPickedSkin;
    private bool _suppressPrefsChanged;
    private int _lastFormattedSecond = -1;
    private string? _lastOsuRoot;
    private bool _disposed;

    public event Action? PreferencesChanged;

    public ObservableCollection<SkinEntry> Skins { get; } = new();

    [ObservableProperty] private ChartPreviewData? _chart;
    [ObservableProperty] private ManiaSkinConfig? _activeSkin;
    [ObservableProperty] private SkinEntry? _selectedSkin;
    [ObservableProperty] private double _currentTimeMs;
    [ObservableProperty] private double _durationMs = 1000.0;
    [ObservableProperty] private int _noteSpeed = 26;
    [ObservableProperty] private bool _isUpscroll;
    [ObservableProperty] private double _dimOpacity = 0.78;
    [ObservableProperty] private double _volume = 0.7;
    [ObservableProperty] private bool _isPlaying;
    [ObservableProperty] private bool _useTransformedPreview = true;
    [ObservableProperty] private string _statsText = "";
    [ObservableProperty] private string _audioStatus = "No chart";
    [ObservableProperty] private string _sectionStartText = "";
    [ObservableProperty] private string _sectionEndText = "";

    private double _builtRate = 1.0;
    private string? _sectionMapPath;

    [ObservableProperty] private bool _loopSection;

    partial void OnSectionStartTextChanged(string value) => OnSectionChanged();
    partial void OnSectionEndTextChanged(string value) => OnSectionChanged();
    partial void OnChartChanged(ChartPreviewData? value) => OnSectionChanged();

    private void OnSectionChanged()
    {
        OnPropertyChanged(nameof(SectionHint));
        OnPropertyChanged(nameof(HasSection));
        OnPropertyChanged(nameof(SectionStartFraction));
        OnPropertyChanged(nameof(SectionEndFraction));
    }

    // Turning the loop on outside the section jumps into it, so the next thing heard is the part being practised.
    partial void OnLoopSectionChanged(bool value)
    {
        if (value && SectionRated is { } r && (CurrentTimeMs < r.Start || CurrentTimeMs >= r.End))
            Seek(r.Start);
    }

    /// <summary>The valid section on the preview's (rated) timeline, or null.</summary>
    private (double Start, double End)? SectionRated
    {
        get
        {
            var start = SectionCutter.ParseTime(SectionStartText);
            var end = SectionCutter.ParseTime(SectionEndText);
            if (start is null || end is null || end <= start || _builtRate <= 0)
                return null;
            return (start.Value / _builtRate, end.Value / _builtRate);
        }
    }

    public bool HasSection => SectionRated is not null && Chart is not null;
    public double SectionStartFraction => SectionRated is { } r ? r.Start / Math.Max(1.0, DurationMs) : 0;
    public double SectionEndFraction => SectionRated is { } r ? r.End / Math.Max(1.0, DurationMs) : 0;

    /// <summary>Live check under the section boxes: a problem, or how many notes the section would keep.</summary>
    public string SectionHint
    {
        get
        {
            var startText = SectionStartText.Trim();
            var endText = SectionEndText.Trim();
            if (startText.Length == 0 && endText.Length == 0)
                return "";
            var start = SectionCutter.ParseTime(startText);
            var end = SectionCutter.ParseTime(endText);
            if ((startText.Length > 0 && start is null) || (endText.Length > 0 && end is null))
                return "Type times like 1:05 or 1:05.5";
            if (start is null || end is null)
                return "";
            if (end <= start)
                return "End must be after Start";
            if (Chart is not { } chart)
                return "";
            // Preview notes run on the rated timeline; the section is on the original map's.
            var count = chart.Notes.Count(n => n.StartMs * _builtRate >= start - 0.5 && n.StartMs * _builtRate <= end + 0.5);
            return count == 0 ? "No notes in this range" : $"{count:N0} notes";
        }
    }  // the preview runs on the rated timeline; sections are cut on the original map's

    /// <summary>A section was cut (Path set) or refused (Path null); the message is for the status line.</summary>
    public event Action<string, string?>? SectionResult;
    [ObservableProperty] private string _peakNpsLabel = "Peak 0.0 NPS";

    public double EffectiveApproachMs =>
        ChartPreviewData.ComputeApproachTimeMs(NoteSpeed, ActiveSkin?.HitPosition ?? ChartPreviewData.DefaultHitPosition);

    public string CurrentTimeText => FormatTime(CurrentTimeMs);
    public string DurationText => FormatTime(DurationMs);
    public string PlayButtonText => IsPlaying ? "Pause" : "Play";
    public string NoteSpeedLabel => $"Notespeed {NoteSpeed} ({Math.Round(EffectiveApproachMs)} ms)";
    public string DimPercentLabel => $"{Math.Round(DimOpacity * 100)}%";
    public string VolumePercentLabel => $"{Math.Round(Volume * 100)}%";
    public string CompareButtonText => UseTransformedPreview ? "Showing: your settings ⇄" : "Showing: original 1.0x ⇄";

    public PreviewViewModel()
    {
        _player.Volume = (float)_volume;
        _player.PlaybackEnded += () => Dispatcher.UIThread.Post(OnAudioEnded);

        _tickTimer = new DispatcherTimer(TimeSpan.FromMilliseconds(16), DispatcherPriority.Render, (_, _) => OnTick());
        RefreshSkins(null);
    }

    private string OriginalTimeNow()
    {
        var ms = Math.Max(0, CurrentTimeMs * _builtRate);
        var t = TimeSpan.FromMilliseconds(ms);
        return $"{(int)t.TotalMinutes}:{t.Seconds:00}.{t.Milliseconds / 100}";
    }

    [RelayCommand] private void SetSectionStart() => SectionStartText = OriginalTimeNow();
    [RelayCommand] private void SetSectionEnd() => SectionEndText = OriginalTimeNow();

    // Cuts the previewed map (the original, not the rate or LN version shown) to start..end as a new difficulty.
    [RelayCommand]
    private async Task CutSection()
    {
        var map = _map;
        var start = SectionCutter.ParseTime(SectionStartText);
        var end = SectionCutter.ParseTime(SectionEndText);
        if (map is null)
        {
            SectionResult?.Invoke("Pick a chart to cut first.", null);
            return;
        }
        if (start is null || end is null)
        {
            SectionResult?.Invoke("Set a start and an end (m:ss) for the section first.", null);
            return;
        }
        try
        {
            var path = await Task.Run(() => SectionCutter.WriteSection(map.Path, start.Value, end.Value));
            SectionResult?.Invoke($"Cut {SectionCutter.FormatTime(start.Value)}-{SectionCutter.FormatTime(end.Value)} into {Path.GetFileName(path)}.", path);
        }
        catch (Exception ex)
        {
            SectionResult?.Invoke($"Couldn't cut the section: {ex.Message}", null);
        }
    }

    public void LoadPreferences(int noteSpeed, double dimOpacity, double volume, string? skinName)
    {
        _suppressPrefsChanged = true;
        try
        {
            NoteSpeed = Math.Clamp(noteSpeed, 1, 40);
            DimOpacity = Math.Clamp(dimOpacity, 0.2, 0.96);
            Volume = Math.Clamp(volume, 0.0, 1.0);

            if (!string.IsNullOrWhiteSpace(skinName))
            {
                var match = Skins.FirstOrDefault(s => s.Name.Equals(skinName, StringComparison.OrdinalIgnoreCase));
                if (match is not null)
                {
                    _userPickedSkin = true;
                    SelectedSkin = match;
                }
            }
        }
        finally
        {
            _suppressPrefsChanged = false;
        }
    }

    public void RefreshSkins(string? songsDir)
    {
        var osuRoot = SongsScanner.FindOsuRoot(songsDir);
        if (string.Equals(osuRoot, _lastOsuRoot, StringComparison.OrdinalIgnoreCase) && Skins.Count > 0)
            return;

        _lastOsuRoot = osuRoot;
        var prevName = _userPickedSkin ? SelectedSkin?.Name : null;
        var discovered = OsuSkinLoader.DiscoverSkins(osuRoot);

        Skins.Clear();
        foreach (var s in discovered)
            Skins.Add(s);

        SkinEntry? next = null;
        if (!string.IsNullOrEmpty(prevName))
            next = discovered.FirstOrDefault(s => s.Name.Equals(prevName, StringComparison.OrdinalIgnoreCase));

        if (next is null)
        {
            var cfgSkin = OsuSkinLoader.ReadActiveSkinName(osuRoot);
            if (!string.IsNullOrEmpty(cfgSkin))
                next = discovered.FirstOrDefault(s => s.Name.Equals(cfgSkin, StringComparison.OrdinalIgnoreCase));
        }

        next ??= discovered.FirstOrDefault(s => s.BuiltInStyle == BuiltInSkinStyle.None)
                 ?? OsuSkinLoader.BuiltInBars;

        SelectedSkin = next;
    }

    public void SyncContext(
        BeatmapInfo? map,
        double rate,
        bool pitch,
        LnMode lnMode,
        LnDensity lnDensity,
        LnGap lnGap,
        bool isTabActive,
        MirrorRange? lanes = null)
    {
        var mapChanged = !string.Equals(_map?.Path, map?.Path, StringComparison.OrdinalIgnoreCase);
        var transformChanged =
            Math.Abs(_targetRate - rate) >= 1e-6 ||
            _pitch != pitch ||
            _lnMode != lnMode ||
            _lnDensity != lnDensity ||
            _lnGap != lnGap ||
            _lanes?.ToString() != lanes?.ToString();

        // Only a different chart clears the section; the rescan after a cut briefly drops and reselects the same one.
        if (map is not null && !string.Equals(map.Path, _sectionMapPath, StringComparison.OrdinalIgnoreCase))
        {
            SectionStartText = "";
            SectionEndText = "";
            _sectionMapPath = map.Path;
        }
        _map = map;
        _targetRate = Math.Clamp(rate, 0.1, 5.0);
        _pitch = pitch;
        _lnMode = lnMode;
        _lnDensity = lnDensity;
        _lnGap = lnGap;
        _lanes = lanes;

        var tabJustOpened = !_isTabActive && isTabActive;
        _isTabActive = isTabActive;

        if (!isTabActive && IsPlaying)
            Pause();

        if (mapChanged || transformChanged)
        {
            if (mapChanged)
                Pause();
            _needsRebuild = true;
        }

        if (_isTabActive && (_needsRebuild || tabJustOpened && Chart is null && _map is not null))
        {
            _needsRebuild = false;
            _ = RebuildAsync(resetPosition: mapChanged);
        }
        else if (map is null)
        {
            ApplyEmptyState();
        }
    }

    // The skin ComboBox lives in the "Skin & speed" pop-up, created on first open; when it first binds it pushes null into
    // SelectedSkin, which dropped the preview to the built-in default skin (and saved that). Ignore a null while skins exist.
    partial void OnSelectedSkinChanged(SkinEntry? oldValue, SkinEntry? newValue)
    {
        if (newValue is null && oldValue is not null && Skins.Count > 0)
            Dispatcher.UIThread.Post(() => SelectedSkin = oldValue);
    }

    partial void OnSelectedSkinChanged(SkinEntry? value)
    {
        if (value is null && Skins.Count > 0)
            return;  // restored by the handler above; don't load or save the fallback skin
        if (value is not null && Skins.Contains(value) && !_suppressPrefsChanged)
            _userPickedSkin = true;

        var keys = Chart?.Keys ?? _map?.Keys ?? 4;
        var loaded = OsuSkinLoader.LoadManiaSkin(value, keys);
        ActiveSkin = loaded;
        if (value is not null && value.BuiltInStyle == BuiltInSkinStyle.None)
            IsUpscroll = loaded.UpsideDown;

        if (!_suppressPrefsChanged)
            PreferencesChanged?.Invoke();
    }

    partial void OnCurrentTimeMsChanged(double value)
    {
        var sec = Math.Max(0, (int)Math.Floor(value / 1000.0));
        if (sec != _lastFormattedSecond)
        {
            _lastFormattedSecond = sec;
            OnPropertyChanged(nameof(CurrentTimeText));
        }

        if (!_updatingTimeFromTick)
            _player.Seek(value);
    }

    partial void OnActiveSkinChanged(ManiaSkinConfig? value)
    {
        OnPropertyChanged(nameof(EffectiveApproachMs));
        OnPropertyChanged(nameof(NoteSpeedLabel));
    }

    partial void OnDurationMsChanged(double value)
    {
        OnPropertyChanged(nameof(DurationText));
        OnSectionChanged();
    }
    partial void OnIsPlayingChanged(bool value) => OnPropertyChanged(nameof(PlayButtonText));

    partial void OnNoteSpeedChanged(int value)
    {
        var clamped = Math.Clamp(value, 1, 40);
        if (clamped != value)
        {
            NoteSpeed = clamped;
            return;
        }
        OnPropertyChanged(nameof(EffectiveApproachMs));
        OnPropertyChanged(nameof(NoteSpeedLabel));
        if (!_suppressPrefsChanged)
            PreferencesChanged?.Invoke();
    }

    public void AdjustNoteSpeed(int delta) => NoteSpeed = Math.Clamp(NoteSpeed + delta, 1, 40);

    partial void OnDimOpacityChanged(double value)
    {
        OnPropertyChanged(nameof(DimPercentLabel));
        if (!_suppressPrefsChanged)
            PreferencesChanged?.Invoke();
    }

    partial void OnVolumeChanged(double value)
    {
        _player.Volume = (float)Math.Clamp(value, 0.0, 1.0);
        OnPropertyChanged(nameof(VolumePercentLabel));
        if (!_suppressPrefsChanged)
            PreferencesChanged?.Invoke();
    }

    partial void OnUseTransformedPreviewChanged(bool value)
    {
        OnPropertyChanged(nameof(CompareButtonText));
        if (_map is not null)
        {
            if (_isTabActive)
                _ = RebuildAsync(resetPosition: false);
            else
                _needsRebuild = true;
        }
    }

    public bool UsesExternalAnimationLoop { get; set; }

    [RelayCommand]
    public void TogglePlay()
    {
        if (Chart is null)
            return;

        if (IsPlaying)
        {
            Pause();
        }
        else
        {
            if (LoopSection && SectionRated is { } r && (CurrentTimeMs < r.Start || CurrentTimeMs >= r.End))
                Seek(r.Start);
            _player.Play();
            IsPlaying = true;
            if (!UsesExternalAnimationLoop)
                _tickTimer.Start();
        }
    }

    public void Pause()
    {
        if (!IsPlaying && !_tickTimer.IsEnabled)
            return;

        _player.Pause();
        IsPlaying = false;
        _tickTimer.Stop();
        SetCurrentTimeFromTick(_player.PositionMs);
    }

    [RelayCommand]
    public void Restart()
    {
        Seek(0.0);
    }

    [RelayCommand]
    private void ToggleCompare()
    {
        UseTransformedPreview = !UseTransformedPreview;
    }

    public void Seek(double positionMs)
    {
        var clamped = Math.Clamp(positionMs, 0.0, Math.Max(1.0, DurationMs));
        _player.Seek(clamped);
        SetCurrentTimeFromTick(clamped);
    }

    private async Task RebuildAsync(bool resetPosition)
    {
        if (_disposed)
            return;

        var map = _map;
        if (map is null || !File.Exists(map.Path))
        {
            ApplyEmptyState();
            return;
        }

        _buildCts?.Cancel();
        _buildCts?.Dispose();
        var cts = new CancellationTokenSource();
        _buildCts = cts;
        var ct = cts.Token;

        var effectiveRate = UseTransformedPreview ? _targetRate : 1.0;
        var effectiveLnMode = UseTransformedPreview ? _lnMode : LnMode.Off;
        var effectiveLnDensity = _lnDensity;
        var effectiveLnGap = _lnGap;
        var effectiveLanes = UseTransformedPreview ? _lanes : null;
        var effectivePitch = _pitch;
        var prevFraction = !resetPosition && DurationMs > 1.0
            ? Math.Clamp(CurrentTimeMs / DurationMs, 0.0, 1.0)
            : 0.0;
        // Changing rate / LN / pitch / compare rebuilds the same chart: keep playing at the same point of the song.
        // _resumePending carries it across a rebuild that's superseded mid-load (two quick changes in a row).
        var resumeAfterLoad = (IsPlaying || _resumePending) && !resetPosition;
        _resumePending = resumeAfterLoad;

        Pause();

        ChartPreviewData built;
        try
        {
            built = await Task.Run(
                () => ChartPreviewBuilder.Build(map.Path, effectiveRate, effectiveLnMode, effectiveLnDensity, effectiveLnGap, lanes: effectiveLanes),
                ct);
        }
        catch (OperationCanceledException)
        {
            return;
        }
        catch (Exception ex)
        {
            AudioStatus = $"Chart parse failed: {ex.Message}";
            return;
        }

        if (ct.IsCancellationRequested || _disposed)
            return;

        _builtRate = effectiveRate;
        Chart = built;
        ActiveSkin = OsuSkinLoader.LoadManiaSkin(SelectedSkin, built.Keys);

        var rateLabel = RateBuilder.FormatRate(effectiveRate);
        var lnTag = LnTransformer.ModeTag(effectiveLnMode, effectiveLnDensity, effectiveLnGap);
        var transformTag = string.IsNullOrEmpty(lnTag) ? rateLabel : $"{rateLabel} · {lnTag}";
        var bpmText = Math.Abs(built.MinBpm - built.MaxBpm) < 0.5
            ? $"{Math.Round(built.MainBpm)} BPM"
            : $"{Math.Round(built.MainBpm)} BPM ({Math.Round(built.MinBpm)}–{Math.Round(built.MaxBpm)})";

        StatsText = string.Format(
            CultureInfo.InvariantCulture,
            "{0}  ·  {1}K  ·  {2}  ·  {3:N0} notes ({4:0.0}% LN)  ·  Avg {5:0.0} / Peak {6:0.0} NPS",
            transformTag,
            built.Keys,
            bpmText,
            built.TotalNotes,
            built.LnPercent,
            built.AvgNps,
            built.PeakNps);

        PeakNpsLabel = string.Format(CultureInfo.InvariantCulture, "Peak {0:0.0}", built.PeakNps);
        AudioStatus = "Loading audio...";

        await _player.LoadAsync(built.AudioPath, effectiveRate, effectivePitch, built.TotalDurationMs, ct);
        if (ct.IsCancellationRequested || _disposed)
            return;

        DurationMs = Math.Max(1000.0, _player.DurationMs);
        AudioStatus = _player.StatusMessage;

        var targetPos = resetPosition ? 0.0 : prevFraction * DurationMs;
        Seek(targetPos);
        _resumePending = false;
        if (resumeAfterLoad && !IsPlaying)
            TogglePlay();
    }

    private bool _resumePending;

    private void ApplyEmptyState()
    {
        Pause();
        Chart = null;
        DurationMs = 1000.0;
        SetCurrentTimeFromTick(0.0);
        StatsText = "";
        PeakNpsLabel = "Peak 0.0";
        AudioStatus = "No chart";
    }

    public void TickFrame()
    {
        if (!IsPlaying)
        {
            _tickTimer.Stop();
            return;
        }

        if (_player.TickSilentPlaybackEnded())
        {
            OnAudioEnded();
            return;
        }

        SetCurrentTimeFromTick(_player.PositionMs);
        if (LoopSection && SectionRated is { } r && _player.PositionMs >= r.End)
            Seek(r.Start);
    }

    private void OnTick() => TickFrame();

    private void OnAudioEnded()
    {
        if (LoopSection && SectionRated is { } r)  // a section running to the song's very end still loops
        {
            Seek(r.Start);
            _player.Play();
            return;
        }
        IsPlaying = false;
        _tickTimer.Stop();
        SetCurrentTimeFromTick(DurationMs);
    }

    private void SetCurrentTimeFromTick(double value)
    {
        _updatingTimeFromTick = true;
        try
        {
            CurrentTimeMs = Math.Clamp(value, 0.0, Math.Max(1.0, DurationMs));
        }
        finally
        {
            _updatingTimeFromTick = false;
        }
    }

    private static string FormatTime(double ms)
    {
        var totalSec = Math.Max(0, (int)Math.Floor(ms / 1000.0));
        var mins = totalSec / 60;
        var secs = totalSec % 60;
        return $"{mins}:{secs:D2}";
    }

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;
        _tickTimer.Stop();
        _buildCts?.Cancel();
        _buildCts?.Dispose();
        _player.Dispose();
    }
}
