using System.Collections.ObjectModel;
using System.Globalization;
using System.Text;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Jatotrainer.Core.Audio;
using Jatotrainer.Core.Config;
using Jatotrainer.Core.Models;
using Jatotrainer.Core.Difficulty;
using Jatotrainer.Core.Osu;
using Jatotrainer.Core.Transform;
using Jatotrainer.Core.Update;

namespace Jatotrainer.App.ViewModels;

public enum AppTab
{
    Rates,
    Pack,
    Marathon,
    StepMania
}

public sealed record BadgeItem(string Text, bool IsLnBadge = false, bool IsMsdBadge = false);

/// <summary>One difficulty about to be written, shown in the review list before converting. Rate null = base MSD rename.
/// Settings every row shares (LN, mirror, pitch, OD/HP, bitrate) are review chips, not repeated per row.</summary>
public sealed record ReviewItem(string Title, string RateText, string BpmText, string Note, double? Rate)
{
    public bool IsBase => Rate is null;
    public bool HasNote => Note.Length > 0;
}

/// <summary>A setting that applies to every difficulty in the review. Strong = it changes the chart itself (LN, mirror).</summary>
public sealed record ReviewChip(string Text, bool Strong);

public sealed partial class RateChipItem : ObservableObject
{
    private readonly Action<double> _toggle;

    public RateChipItem(double rateValue, Action<double> toggle)
    {
        RateValue = rateValue;
        RateText = RateBuilder.FormatRate(rateValue) + "x";
        _toggle = toggle;
    }

    public double RateValue { get; }
    public string RateText { get; }

    [ObservableProperty]
    private bool _isSelected;

    /// <summary>False for the 1x chip while nothing changes the chart (no LN, mirror or fixed OD/HP).</summary>
    [ObservableProperty]
    private bool _isAvailable = true;

    [RelayCommand]
    private void Toggle() => _toggle(RateValue);
}

public sealed partial class MainViewModel : ObservableObject, IDisposable
{
    private const int ListLimit = 3000;
    // From <Version> in the csproj (the release build sets it from the git tag), without the "+commit" suffix.
    public static readonly string AppVersion =
        (System.Reflection.Assembly.GetExecutingAssembly()
            .GetCustomAttributes(typeof(System.Reflection.AssemblyInformationalVersionAttribute), false)
            .OfType<System.Reflection.AssemblyInformationalVersionAttribute>().FirstOrDefault()?.InformationalVersion ?? "0.0.0")
        .Split('+')[0];

    private readonly AppConfig _config;
    private readonly OsuMemoryService _memoryService = new();
    private readonly RateGenerator _generator = new();
    private readonly Dictionary<string, Bitmap?> _bgCache = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<string> _bgCacheOrder = [];
    private List<BeatmapInfo> _allMaps = [];
    private bool _hasLoadedLibrary;
    private CancellationTokenSource? _searchDebounceCts;
    private CancellationTokenSource? _followCts;
    private string? _lastOutputFolder;
    private string? _pendingScanSelectionKey;
    private bool _suppressOptions;
    private bool _syncingOd;

    public PreviewViewModel Preview { get; } = new();
    public PackViewModel Pack { get; }
    public MarathonViewModel Marathon { get; }
    public StepManiaViewModel StepMania { get; } = new();

    private readonly string? _configPath;

    public MainViewModel(string? configPath = null)
    {
        _configPath = configPath;
        // Drafts sit next to the config, so a test's temp config never touches the real drafts.
        Pack = new PackViewModel(configPath is null ? null : DraftStore.DraftPath(configPath, "pack"));
        Marathon = new MarathonViewModel(configPath is null ? null : DraftStore.DraftPath(configPath, "marathon"));
        _config = ConfigStore.Load(configPath);
        LaneStore = new LaneOrderStore(_config.LaneOrders, () => ConfigStore.Save(_config, _configPath));
        Lanes = new LanesViewModel(LaneStore);
        Lanes.Changed += OnMirrorChanged;
        Pack.LaneStore = Marathon.LaneStore = LaneStore;
        StepMania.LoadPreferences(_config.Converter, () => ConfigStore.Save(_config, _configPath));
        SongsDir = SongsScanner.NormalizeSongsDir(_config.SongsDir) ?? SongsScanner.FindSongsFolder();
        Preview.RefreshSkins(SongsDir);
        Preview.LoadPreferences(_config.PreviewNoteSpeed, _config.PreviewDimOpacity, _config.PreviewVolume, _config.PreviewSkinName);
        Preview.PreferencesChanged += SavePreviewPreferences;
        Preview.SectionResult += OnSectionResult;
        FfmpegPath = FfmpegService.FindFfmpeg();
        Pack.OnBuildCompleted = () => _ = ScanSongsAsync();
        Pack.PreviewRequested = PreviewCard;
        Marathon.PreviewRequested = PreviewCard;
        Marathon.OnBuildCompleted = () => _ = ScanSongsAsync();
        StepMania.OnSongsExportCompleted = () => _ = ScanSongsAsync();
        SyncBuildersContext();

        QuickChips = RateBuilder.QuickRates
            .Select(r => double.Parse(r, CultureInfo.InvariantCulture))
            .Append(1.0)
            .Order()
            .Select(r => new RateChipItem(r, ToggleRate))
            .ToList();

        CompactChips = Enumerable.Range(0, 13)
            .Select(i => (80 + i * 5) / 100.0)
            .Select(v => new RateChipItem(v, ToggleRate))
            .ToList();

        KeyFilters = ["All keys", .. Enumerable.Range(1, 10).Select(k => $"{k}K")];
        FormatOptions = RateBuilder.FormatPresets;
        BitrateOptions = RateBuilder.Bitrates.Select(b => $"{b} kbps").ToList();
        LnModeOptions = Enum.GetValues<LnMode>().Select(LnTransformer.ModeLabel).ToList();
        LnDensityOptions = Enum.GetValues<LnDensity>().Select(LnTransformer.DensityLabel).ToList();
        LnGapOptions = Enum.GetValues<LnGap>().Select(LnTransformer.GapLabel).ToList();

        _suppressOptions = true;
        _sidebarExpanded = _config.SidebarExpanded;
        _logsExpanded = _config.LogsExpanded;
        _followOsu = _config.FollowOsu;
        _ratesText = _config.Rates;
        _formatText = _config.Format;
        _rateMsdVersion = MsdCalculator.Versions.Contains(_config.RateMsdVersion) ? _config.RateMsdVersion : MsdCalculator.DefaultVersion;
        _includeBaseMsd = _config.IncludeBaseMsd;
        _baseMsdFormat = _config.BaseMsdFormat;
        _pitchEnabled = _config.Pitch;
        _scaleOdEnabled = _config.ScaleOd;
        _trimRateAudio = _config.TrimRateAudio;
        _sendToOsu = _config.SendToOsu;
        _reviewBeforeConvert = _config.ReviewBeforeConvert;
        _fixedOdEnabled = _config.OdOverrideEnabled;
        _fixedOdText = _config.OdOverride;
        _fixedHpEnabled = _config.HpOverrideEnabled;
        _fixedHpText = _config.HpOverride;
        _selectedBitrateOption = $"{(RateBuilder.Bitrates.Contains(_config.Bitrate) ? _config.Bitrate : RateBuilder.DefaultBitrate)} kbps";
        _selectedLnModeOption = LnTransformer.ModeLabel(_config.LnMode);
        _selectedLnDensityOption = LnTransformer.DensityLabel(_config.LnDensity);
        _selectedLnGapOption = LnTransformer.GapLabel(_config.LnGap);
        _suppressOptions = false;

        RefreshDerivedOptions();
    }

    public string VersionBadge => $"v{AppVersion}";
    public IReadOnlyList<RateChipItem> QuickChips { get; }
    public IReadOnlyList<RateChipItem> CompactChips { get; }
    public IReadOnlyList<string> KeyFilters { get; }
    public IReadOnlyList<string> FormatOptions { get; }
    public IReadOnlyList<string> RateMsdVersions => MsdCalculator.Versions;
    public IReadOnlyList<string> BaseMsdFormats { get; } = new[] { "{diff} [{msd} MSD]", "[{msd} MSD] {diff}" };
    [ObservableProperty] private string _rateMsdVersion = MsdCalculator.DefaultVersion;
    [ObservableProperty] private bool _includeBaseMsd;
    [ObservableProperty] private string _baseMsdFormat = "{diff} [{msd} MSD]";
    [ObservableProperty] private string _cardMsdText = "";
    partial void OnCardMsdTextChanged(string value)
    {
        var badges = CardBadges.Where(b => !b.IsMsdBadge).ToList();
        if (value.Length > 0) badges.Add(new BadgeItem(value, IsMsdBadge: true));
        CardBadges = badges;
    }

    [RelayCommand]
    private void AddMsd()
    {
        if (!IsMsdEnabled) FormatText = FormatText.TrimEnd() + " [{msd} MSD]";
    }

    [RelayCommand]
    private void RemoveMsd() => FormatText = RateBuilder.RemoveMsd(FormatText);

    public bool IsMsdEnabled => RateBuilder.UsesMsd(FormatText);
    public bool ShowRateChordjackWarning => IsMsdEnabled && RateMsdVersion == "0.75.0";
    private string? _msdDisplayKey;
    private string _calculatedNamePreview = "";
    private long _msdDisplayRevision;
    private bool _msdDisposed;

    partial void OnRateMsdVersionChanged(string value) { SaveRateMsdPreferences(); RefreshDerivedOptions(); }
    partial void OnIncludeBaseMsdChanged(bool value) { SaveRateMsdPreferences(); RefreshDerivedOptions(); }
    partial void OnBaseMsdFormatChanged(string value) { SaveRateMsdPreferences(); RefreshDerivedOptions(); }
    private void SaveRateMsdPreferences()
    {
        if (_suppressOptions) return;
        _config.RateMsdVersion = RateMsdVersion;
        _config.IncludeBaseMsd = IncludeBaseMsd;
        _config.BaseMsdFormat = BaseMsdFormat;
        _config.Format = FormatText;
        ConfigStore.Save(_config, _configPath);
    }

    private async void RefreshMsdDisplay()
    {
        var map = SelectedMap;
        if (map is null)
        {
            _msdDisplayKey = null;
            _msdDisplayRevision++;
            CardMsdText = "";
            return;
        }
        var version = RateMsdVersion;
        var format = FormatText;
        var lnMode = CurrentLnMode;
        var density = CurrentLnDensity;
        var gap = CurrentLnGap;
        var rates = RateBuilder.SplitRates(RatesText, AllowOriginalRate).Rates.Take(3).ToArray();
        var mirrors = rates.Select(MirrorFor).ToArray();
        var mirror = string.Join(";", mirrors.Select(m => m?.ToString() ?? "-"));
        var path = map.Path;
        var includeBase = IsMsdEnabled && IncludeBaseMsd;
        var baseFormat = BaseMsdFormat;
        string key;
        try { var info = new FileInfo(path); key = $"{path}|{info.LastWriteTimeUtc.Ticks}|{info.Length}|{version}|{format}|{RatesText}|{lnMode}|{density}|{gap}|{FixedOdText}|{FixedOdEnabled}|{FixedHpText}|{FixedHpEnabled}|{ScaleOdEnabled}|{includeBase}|{baseFormat}|{mirror}"; }
        catch { key = path + "|missing|" + version; }
        if (_msdDisplayKey == key) return;
        _msdDisplayKey = key;
        _calculatedNamePreview = "";
        var revision = ++_msdDisplayRevision;
        CardMsdText = map.Keys == 4 ? "MSD calculating…" : "MSD: 4K only";
        var enabled = IsMsdEnabled;
        var scaleOd = ScaleOdEnabled;
        double? od;
        try { od = ParseOdOverride(); } catch { od = null; }
        double? hp;
        try { hp = ParseHpOverride(); } catch { hp = null; }
        try
        {
            var display = await Task.Run(() =>
            {
                var document = OsuFile.Parse(path);
                var msd = OsuMsd.Calculate(document, version);
                var names = enabled ? rates.Select((r, i) => (Rate: r, Mirror: mirrors[i]))
                    .Where(x => Math.Abs(x.Rate - 1) > 1e-9 || lnMode != LnMode.Off || x.Mirror is not null || od is not null || hp is not null)
                    .Select(x => RateBuilder.BuildRate(document, x.Rate, format, scaleOd, odOverride: od, hpOverride: hp,
                        lnMode: lnMode, lnDensity: density, lnGap: gap, msdVersion: version, mirror: x.Mirror).NewVersion).ToArray() : Array.Empty<string>();
                if (includeBase)
                {
                    var baseName = RateBuilder.FormatVersion(baseFormat, OsuMsd.OriginalName(document), 1,
                        OsuFile.MainBpm(document.GetSection("TimingPoints")),
                        OsuFile.GetKv(document.GetSection("Difficulty"), "OverallDifficulty") ?? "?", msd: msd);
                    names = new[] { "Base: " + baseName }.Concat(names).ToArray();
                }
                return (Msd: msd, Names: names);
            });
            if (_msdDisposed || revision != _msdDisplayRevision) return;
            CardMsdText = "MSD " + display.Msd.ToString("F2", CultureInfo.InvariantCulture);
            if (enabled && display.Names.Length > 0)
            {
                _calculatedNamePreview = "Preview:  " + string.Join("   |   ", display.Names);
                PreviewText = _calculatedNamePreview;
            }
        }
        catch (Exception ex)
        {
            if (_msdDisposed || revision != _msdDisplayRevision) return;
            CardMsdText = map.Keys == 4 ? "MSD unavailable" : "MSD: 4K only";
            if (enabled) PreviewText = "MSD preview unavailable: " + ex.Message;
        }
    }
    public IReadOnlyList<string> BitrateOptions { get; }
    public IReadOnlyList<string> LnModeOptions { get; }
    public IReadOnlyList<string> LnDensityOptions { get; }
    public IReadOnlyList<string> LnGapOptions { get; }

    public Func<Task<string?>>? BrowseFolderHandler { get; set; }
    public Action? EnterCompactRequested { get; set; }
    public Action? ExitCompactRequested { get; set; }

    [ObservableProperty] private AppTab _activeTab = AppTab.Rates;
    [ObservableProperty] private string? _songsDir;
    [ObservableProperty] private string? _ffmpegPath;
    [ObservableProperty] private string _searchText = "";
    [ObservableProperty] private string _selectedKeyFilter = "All keys";
    [ObservableProperty] private string _selectedSortOption = ChartLibrarySorter.Options[0];
    [ObservableProperty] private IReadOnlyList<BeatmapInfo> _visibleMaps = [];
    [ObservableProperty] private BeatmapInfo? _selectedMap;
    [ObservableProperty] private string _mapCountText = "0 difficulties";
    [ObservableProperty] private bool _sidebarExpanded = true;
    [ObservableProperty] private bool _logsExpanded;
    [ObservableProperty] private bool _followOsu = true;
    [ObservableProperty] private bool _isBusy;
    [ObservableProperty] private bool _isDetecting;
    [ObservableProperty] private bool _isCompactActive;

    [ObservableProperty] private string _cardTitle = "Choose a chart to begin";
    [ObservableProperty] private string _cardDifficulty = "";
    [ObservableProperty] private string _cardMapper = "";
    [ObservableProperty] private Bitmap? _cardBackground;
    [ObservableProperty] private IReadOnlyList<BadgeItem> _cardBadges = [];
    [ObservableProperty] private IReadOnlyList<string> _cardRateBadges = [];

    [ObservableProperty] private string _ratesText = "1.1, 1.2, 1.3";
    [ObservableProperty] private string _ratesWarning = "";
    [ObservableProperty, NotifyPropertyChangedFor(nameof(CompactSliderText))] private double _rateSliderValue = 1.25;
    [ObservableProperty] private string _rateSliderLabel = "1.25×";

    [ObservableProperty] private string _formatText = RateBuilder.DefaultFormat;
    [ObservableProperty] private string _previewText = "";
    [ObservableProperty] private bool _pitchEnabled = true;
    [ObservableProperty] private bool _scaleOdEnabled;
    [ObservableProperty] private bool _trimRateAudio = true;
    // New sets / rates are zipped to an .osz and handed to a running osu!stable, so no F5 rescan is needed.
    [ObservableProperty] private bool _sendToOsu = true;
    [ObservableProperty] private bool _fixedOdEnabled = true;
    [ObservableProperty] private string _fixedOdText = "8";
    [ObservableProperty] private bool _fixedHpEnabled;
    [ObservableProperty] private string _fixedHpText = "5";
    [ObservableProperty] private string _selectedBitrateOption = "192 kbps";
    [ObservableProperty] private string _bitrateWarning = "";

    [ObservableProperty] private string _selectedLnModeOption = "Off";
    [ObservableProperty] private string _selectedLnDensityOption = "Head only";
    [ObservableProperty] private string _selectedLnGapOption = "1/4 beat";
    [ObservableProperty] private string _lnHintText = "";

    // Lanes (mirror and other orders): not saved to the config on purpose, so a restart never moves lanes by surprise.
    // Only the list of saved orders persists.
    public LaneOrderStore LaneStore { get; }
    public LanesViewModel Lanes { get; }
    public IReadOnlyList<string> LaneScopeOptions { get; } = ["Whole map", "Section"];
    [ObservableProperty] private string _selectedLaneScope = "Whole map";
    [ObservableProperty] private string _mirrorStartText = "";
    [ObservableProperty] private string _mirrorEndText = "";
    /// <summary>Optional name for the typed section, shown in the difficulty name instead of its times.</summary>
    [ObservableProperty] private string _mirrorSectionName = "";

    [ObservableProperty, NotifyPropertyChangedFor(nameof(CompactOdText))] private double _compactOd = 8.0;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(CompactHpText))] private double _compactHp = 5.0;
    // Always a dot for decimals (the window's own number formatting follows the PC's locale: "1,25").
    public string CompactSliderText => $"{RateBuilder.FormatRate(RateSliderValue)}×";
    public string CompactOdText => CompactOd.ToString("0.#", CultureInfo.InvariantCulture);
    public string CompactHpText => CompactHp.ToString("0.#", CultureInfo.InvariantCulture);
    [ObservableProperty] private string _compactBpmSummary = "Base — BPM  →  New — BPM";

    [ObservableProperty] private double _progressValue;
    [ObservableProperty] private string _progressLabel = "Ready to convert";
    [ObservableProperty] private string _statusText = "";
    [ObservableProperty] private string _logText = "";
    [ObservableProperty] private bool _showResultCard;
    [ObservableProperty] private string _resultTitle = "";
    [ObservableProperty] private string _resultSubtitle = "";

    // Review list shown before converting: each item can be removed (x), removals undone, then Continue or Cancel.
    [ObservableProperty] private bool _reviewBeforeConvert = true;
    [ObservableProperty] private bool _isReviewOpen;
    [ObservableProperty] private string _reviewHeader = "";
    public ObservableCollection<ReviewItem> ReviewItems { get; } = new();
    public ObservableCollection<ReviewChip> ReviewChips { get; } = new();
    public string ReviewSummary
    {
        get
        {
            var created = ReviewItems.Count(i => !i.IsBase);
            var parts = new List<string>();
            if (created > 0) parts.Add($"{created} new difficult{(created == 1 ? "y" : "ies")} will be added to this set");
            if (ReviewItems.Any(i => i.IsBase)) parts.Add("the base difficulty gets its MSD name");
            return parts.Count == 0 ? "Nothing left to create: Undo, or go back to the settings." : string.Join(" · ", parts);
        }
    }
    public string ConfirmReviewLabel
    {
        get
        {
            var created = ReviewItems.Count(i => !i.IsBase);
            return created > 0 ? $"Create {created} rate{(created == 1 ? "" : "s")}" : ReviewItems.Count > 0 ? "Update base MSD" : "Create";
        }
    }
    private readonly Stack<(int Index, ReviewItem Item)> _reviewRemoved = new();
    public bool CanUndoReviewRemove => _reviewRemoved.Count > 0;

    public bool IsRatesTab => ActiveTab == AppTab.Rates;
    public bool IsPackTab => ActiveTab == AppTab.Pack;
    public bool IsMarathonTab => ActiveTab == AppTab.Marathon;
    public bool IsStepManiaTab => ActiveTab == AppTab.StepMania;

    // Preview on the Rates tab (replaces the old Preview tab): a full-height column on the right, toggled from the
    // chart card, so it stays in view while the settings scroll.
    [ObservableProperty] private bool _isInlinePreviewOpen;
    [ObservableProperty] private IReadOnlyList<string> _previewRateOptions = [];
    [ObservableProperty] private string? _selectedPreviewRate;
    public double LibraryWidth => IsInlinePreviewOpen ? 340 : 470;  // the library narrows to make room for the preview
    public string PreviewToggleLabel => IsInlinePreviewOpen ? "Hide preview" : "Preview notes";

    partial void OnIsInlinePreviewOpenChanged(bool value)
    {
        ApplyNarrowLayout();
        OnPropertyChanged(nameof(LibraryWidth));
        OnPropertyChanged(nameof(PreviewToggleLabel));
        SyncPreviewContext();
    }
    partial void OnSelectedPreviewRateChanged(string? value) => SyncPreviewContext();

    [RelayCommand]
    private void ToggleInlinePreview() => IsInlinePreviewOpen = !IsInlinePreviewOpen;

    // The chips already show the chosen rates; the text box is only for typing odd rates, so it's hidden until asked for.
    [ObservableProperty] private bool _showRatesText;
    public string RatesTextToggleLabel => ShowRatesText ? "Hide text" : "Edit as text";
    partial void OnShowRatesTextChanged(bool value) => OnPropertyChanged(nameof(RatesTextToggleLabel));

    [RelayCommand]
    private void ToggleRatesText() => ShowRatesText = !ShowRatesText;
    public bool IsFfmpegMissing => string.IsNullOrEmpty(FfmpegPath);
    public string SidebarToggleLabel => SidebarExpanded ? "Hide library" : "Show library";
    /// <summary>The Keys column only says something when the list mixes key counts.</summary>
    public bool ShowKeysColumn => VisibleMaps.Select(m => m.Keys).Distinct().Skip(1).Any();
    public string LogsToggleLabel => LogsExpanded ? "Hide log  ▴" : "Show log  ▾";
    private bool _scanning;  // a library scan also sets IsBusy; the button must not claim it's creating rates
    public string CreateButtonLabel => !IsBusy ? (IsMsdEnabled && IncludeBaseMsd && RateBuilder.SplitRates(RatesText, AllowOriginalRate).Rates.Count == 0 ? "Update base MSD" : "Create rates") : _scanning ? "Scanning library…" : "Creating rates…";
    public string CompactPitchLabel => PitchEnabled ? "Pitch on" : "Pitch off";

    public LnMode CurrentLnMode => Enum.GetValues<LnMode>().FirstOrDefault(m => LnTransformer.ModeLabel(m) == SelectedLnModeOption);
    public LnDensity CurrentLnDensity => Enum.GetValues<LnDensity>().FirstOrDefault(d => LnTransformer.DensityLabel(d) == SelectedLnDensityOption);
    public LnGap CurrentLnGap => Enum.GetValues<LnGap>().FirstOrDefault(g => LnTransformer.GapLabel(g) == SelectedLnGapOption);
    public bool IsLnActive => CurrentLnMode != LnMode.Off;
    public bool IsLnToNotes => CurrentLnMode == LnMode.LnToNotes;
    public bool IsNotesToLn => CurrentLnMode == LnMode.NotesToLn;
    public bool IsMirrorActive => Lanes.IsActive;
    public bool IsMirrorSection => IsMirrorActive && SelectedLaneScope == "Section";
    /// <summary>LN, mirror and fixed OD/HP change the chart, so a 1.0x copy is worth making (e.g. a separate leaderboard).</summary>
    public bool AllowOriginalRate => IsLnActive || IsMirrorActive || FixedOdEnabled || FixedHpEnabled;

    /// <summary>The mirror to apply, or null when it's off or its section isn't valid yet.</summary>
    public MirrorRange? CurrentMirror
    {
        get
        {
            if (!IsMirrorActive || Lanes.Order is not { } order) return null;
            if (!IsMirrorSection) return new MirrorRange(Order: order);
            var typedEmpty = string.IsNullOrWhiteSpace(MirrorStartText) && string.IsNullOrWhiteSpace(MirrorEndText);
            var typed = TypedMirrorSection();
            if (!typedEmpty && typed is null) return null;  // a half-typed section must not be silently dropped
            var sections = MirrorSections.Concat(typed is { } t ? [t] : []).Distinct().ToList();
            return sections.Count > 0 ? new MirrorRange(sections, order) : null;
        }
    }

    /// <summary>Sections added with Add; the one still in the start/end boxes counts too.</summary>
    public ObservableCollection<MirrorSection> MirrorSections { get; } = new();

    private MirrorSection? TypedMirrorSection()
    {
        var start = SectionCutter.ParseTime(MirrorStartText);
        var end = SectionCutter.ParseTime(MirrorEndText);
        var name = MirrorSectionName.Trim();
        return start is { } s && end is { } e && e > s ? new MirrorSection(s, e, name.Length > 0 ? name : null) : null;
    }

    [RelayCommand]
    private void AddMirrorSection()
    {
        if (TypedMirrorSection() is not { } section) return;
        if (!MirrorSections.Contains(section))
            MirrorSections.Add(section);
        MirrorStartText = "";
        MirrorEndText = "";
        MirrorSectionName = "";
        OnMirrorChanged();
    }

    [RelayCommand]
    private void RemoveMirrorSection(MirrorSection section)
    {
        MirrorSections.Remove(section);
        OnMirrorChanged();
    }

    // "Different random per rate": each rate gets its own order, kept until the lanes change or Reroll is pressed.
    // The first rate uses the order shown in the box.
    private readonly Dictionary<double, LaneOrder> _perRateOrders = new();
    public bool IsRandomPerRate => Lanes.RandomPerRate && Lanes.IsRandomChoice && IsMirrorActive;

    /// <summary>The lanes to apply at this rate.</summary>
    public MirrorRange? MirrorFor(double rate)
    {
        var range = CurrentMirror;
        if (range is null || !IsRandomPerRate) return range;
        var first = RateBuilder.SplitRates(RatesText, AllowOriginalRate).Rates.FirstOrDefault();
        if (Math.Abs(rate - first) < 1e-9) return range;
        if (!_perRateOrders.TryGetValue(rate, out var order))
            _perRateOrders[rate] = order = Lanes.NextRandom()!;
        return range with { Order = order };
    }

    public string MirrorHint => !IsMirrorActive || !Lanes.IsValid ? ""
        : !IsMirrorSection ? (IsRandomPerRate ? "Every rate gets its own random order; the names show each one. 1× speed is allowed."
            : "Read left to right as the new lanes: each digit is the column that lane plays. 1× speed is allowed.")
        : CurrentMirror is null ? "Type the section like 1:05 – 1:30 (times on the original map), or take it from the preview. Press Add to change more than one part."
        : "Only notes starting in these sections move; holds that would run into a moved note are shortened. Press Add to keep a section and type another.";

    partial void OnSelectedLaneScopeChanged(string value) => OnMirrorChanged();
    partial void OnMirrorStartTextChanged(string value) => OnMirrorChanged();
    partial void OnMirrorEndTextChanged(string value) => OnMirrorChanged();
    partial void OnMirrorSectionNameChanged(string value) => OnMirrorChanged();

    private void OnMirrorChanged()
    {
        _perRateOrders.Clear();
        OnPropertyChanged(nameof(IsRandomPerRate));
        OnPropertyChanged(nameof(IsMirrorActive));
        OnPropertyChanged(nameof(IsMirrorSection));
        OnPropertyChanged(nameof(MirrorHint));
        RefreshDerivedOptions();
    }

    [RelayCommand]
    private void UsePreviewSection()
    {
        MirrorStartText = Preview.SectionStartText;
        MirrorEndText = Preview.SectionEndText;
    }

    public int CurrentBitrate => int.TryParse(SelectedBitrateOption.Split(' ')[0], out var b) ? b : RateBuilder.DefaultBitrate;

    public void Initialize()
    {
        if (!string.IsNullOrEmpty(SongsDir) && Directory.Exists(SongsDir))
        {
            _ = ScanSongsAsync();
        }
        else
        {
            var msg = "Couldn't find your osu! Songs folder — click Browse… and pick it.";
            if (SongsScanner.LazerDetected())
                msg += "\nNote: osu!lazer stores maps differently and isn't supported; this tool needs osu!stable.";
            StatusText = msg;
        }

        StartFollowLoop();
        if (!_config.DisableUpdateCheck)
            _ = CheckForUpdateAsync();
    }

    // ---- Updates (same flow as v1: GitHub release -> verified Setup.exe -> silent install, app reopens) ----

    [ObservableProperty] private UpdateInfo? _availableUpdate;
    [ObservableProperty] private string _updateButtonText = "";
    [ObservableProperty] private bool _isUpdating;
    private bool _updateFailed;

    /// <summary>Asks the window to close so the installer can replace the exe.</summary>
    public Action? ExitForUpdate { get; set; }

    public bool HasUpdate => AvailableUpdate is not null;
    public string UpdateConfirmText => AvailableUpdate is not { } u
        ? ""
        : _updateFailed || !Updater.IsInstalled()
            ? $"jatotrainer v{u.Version} is out. This copy can't update itself" + (_updateFailed ? " right now" : " (it wasn't installed with the installer)") + ", so get it from the download page."
            : $"Download and install jatotrainer v{u.Version}{(u.Size > 0 ? $" ({u.Size / 1_000_000.0:0} MB)" : "")}? jatotrainer will close, update and reopen by itself.";
    public string UpdateActionText => _updateFailed || !Updater.IsInstalled() ? "Open download page" : "Update now";

    partial void OnAvailableUpdateChanged(UpdateInfo? value) => RefreshUpdateTexts();

    private void RefreshUpdateTexts()
    {
        OnPropertyChanged(nameof(HasUpdate));
        OnPropertyChanged(nameof(UpdateConfirmText));
        OnPropertyChanged(nameof(UpdateActionText));
        if (AvailableUpdate is { } u && !IsUpdating)
            UpdateButtonText = $"Update to v{u.Version}";
    }

    private async Task CheckForUpdateAsync()
    {
        try
        {
            AvailableUpdate = await Updater.CheckAsync(AppVersion);
        }
        catch
        {
            // offline or rate-limited: just try again next launch
        }
    }

    [RelayCommand]
    private async Task InstallUpdate()
    {
        if (AvailableUpdate is not { } update || IsUpdating)
            return;
        if (_updateFailed || !Updater.IsInstalled())
        {
            // Portable copy (nothing to install over) or a failed download: the release page has the files.
            ShellHelper.OpenUrl(update.Page);
            return;
        }
        if (IsBusy)
        {
            StatusText = "Wait for the current job to finish, then update.";
            return;
        }

        IsUpdating = true;
        UpdateButtonText = "Downloading…";
        try
        {
            var progress = new Progress<double>(f => UpdateButtonText = $"Downloading {f:P0}");
            var path = await Updater.DownloadAsync(update, progress);
            UpdateButtonText = "Installing…";
            Updater.RunInstaller(path);
            ExitForUpdate?.Invoke();
        }
        catch (Exception ex)
        {
            IsUpdating = false;
            _updateFailed = true;
            StatusText = $"Update failed: {ex.Message} The download page has the new version.";
            RefreshUpdateTexts();
        }
    }

    partial void OnSongsDirChanged(string? value)
    {
        Preview.RefreshSkins(value);
        SyncBuildersContext();
    }

    partial void OnActiveTabChanged(AppTab value)
    {
        OnPropertyChanged(nameof(IsRatesTab));
        OnPropertyChanged(nameof(IsPackTab));
        OnPropertyChanged(nameof(IsMarathonTab));
        OnPropertyChanged(nameof(IsStepManiaTab));
        SyncPreviewContext();
    }

    partial void OnSearchTextChanged(string value)
    {
        _searchDebounceCts?.Cancel();
        var cts = new CancellationTokenSource();
        _searchDebounceCts = cts;
        _ = Task.Delay(90, cts.Token).ContinueWith(t =>
        {
            if (!t.IsCanceled)
                Dispatcher.UIThread.Post(RefreshList);
        }, TaskScheduler.Default);
    }

    partial void OnSelectedKeyFilterChanged(string value) => RefreshList();

    partial void OnSelectedMapChanged(BeatmapInfo? value)
    {
        if (value is null)
        {
            CardTitle = "Choose a chart to begin";
            CardDifficulty = "";
            CardMapper = "";
            CardBackground = null;
        }
        else
        {
            CardTitle = value.Title;
            CardDifficulty = value.Version.Trim(' ', '<', '>', '‹', '›');
            CardMapper = $" · by {value.Creator}";
            LoadBackgroundAsync(value.Path);
            LoadChartHpAsync(value.Path);
            Lanes.SetChart(value.Keys, LaneOrder.SpecialColumn(value.Path));
        }
        RefreshDerivedOptions();
        SyncBuildersContext();
    }

    private void SyncBuildersContext()
    {
        Pack.SendToOsu = Marathon.SendToOsu = StepMania.SendToOsu = SendToOsu;
        Pack.UpdateContext(SongsDir, FfmpegPath, _allMaps, SelectedMap);
        Marathon.UpdateContext(SongsDir, FfmpegPath, _allMaps, SelectedMap);
        StepMania.UpdateContext(SongsDir, FfmpegPath, _hasLoadedLibrary ? _allMaps : null);
    }

    partial void OnSelectedSortOptionChanged(string value) => RefreshList();

    [RelayCommand]
    private void SortBy(string column) => SelectedSortOption = ChartLibrarySorter.Toggle(SelectedSortOption, column);

    partial void OnRatesTextChanged(string value) => RefreshDerivedOptions();
    partial void OnReviewBeforeConvertChanged(bool value)
    {
        _config.ReviewBeforeConvert = value;
        ConfigStore.Save(_config, _configPath);
    }
    partial void OnIsReviewOpenChanged(bool value) => CreateRatesCommand.NotifyCanExecuteChanged();
    partial void OnSendToOsuChanged(bool value)
    {
        _config.SendToOsu = value;
        ConfigStore.Save(_config, _configPath);
        SyncBuildersContext();
    }
    partial void OnFormatTextChanged(string value)
    {
        OnPropertyChanged(nameof(IsMsdEnabled));
        OnPropertyChanged(nameof(ShowRateChordjackWarning));
        SaveRateMsdPreferences();
        RefreshDerivedOptions();
    }
    partial void OnScaleOdEnabledChanged(bool value) => RefreshDerivedOptions();
    partial void OnFixedOdEnabledChanged(bool value) => RefreshDerivedOptions();
    partial void OnFixedOdTextChanged(string value) => RefreshDerivedOptions();
    partial void OnFixedHpEnabledChanged(bool value) => RefreshDerivedOptions();
    partial void OnPitchEnabledChanged(bool value)
    {
        OnPropertyChanged(nameof(CompactPitchLabel));
        SyncPreviewContext();
    }
    partial void OnRateSliderValueChanged(double value)
    {
        var rounded = Math.Round(value, 2);
        if (Math.Abs(rounded - value) > 1e-6)
            RateSliderValue = rounded;
        UpdateSliderLabel();
    }

    partial void OnSelectedBitrateOptionChanged(string value)
    {
        BitrateWarning = CurrentBitrate > RateBuilder.DefaultBitrate
            ? "Above 192 kbps breaks osu! ranking criteria and may make the map too large to upload to Bancho."
            : "";
    }

    partial void OnSelectedLnModeOptionChanged(string value)
    {
        OnPropertyChanged(nameof(CurrentLnMode));
        OnPropertyChanged(nameof(IsLnActive));
        OnPropertyChanged(nameof(IsLnToNotes));
        OnPropertyChanged(nameof(IsNotesToLn));
        LnHintText = CurrentLnMode switch
        {
            LnMode.LnToNotes => "Head only strips holds to single taps; beat snaps fill holds with tap notes. 1× speed is allowed.",
            LnMode.NotesToLn => "Extends tap notes into holds, leaving the chosen beat gap before the next note in the same column. 1× speed is allowed.",
            _ => ""
        };
        RefreshDerivedOptions();
    }

    partial void OnSelectedLnDensityOptionChanged(string value) => RefreshDerivedOptions();
    partial void OnSelectedLnGapOptionChanged(string value) => RefreshDerivedOptions();
    partial void OnSidebarExpandedChanged(bool value) => OnPropertyChanged(nameof(SidebarToggleLabel));
    partial void OnLogsExpandedChanged(bool value) => OnPropertyChanged(nameof(LogsToggleLabel));
    partial void OnIsBusyChanged(bool value)
    {
        OnPropertyChanged(nameof(CreateButtonLabel));
        CreateRatesCommand.NotifyCanExecuteChanged();
    }

    partial void OnCompactOdChanged(double value)
    {
        if (_syncingOd)
            return;
        var rounded = Math.Round(value, 1);
        _syncingOd = true;
        try
        {
            if (Math.Abs(rounded - value) > 1e-6)
                CompactOd = rounded;
            FixedOdEnabled = true;
            FixedOdText = rounded.ToString("G", CultureInfo.InvariantCulture);
        }
        finally
        {
            _syncingOd = false;
        }
    }

    partial void OnCompactHpChanged(double value)
    {
        var rounded = Math.Round(value, 1);
        if (Math.Abs(rounded - value) > 1e-6)
            CompactHp = rounded;
    }

    partial void OnFollowOsuChanged(bool value)
    {
        if (!IsCompactActive)
        {
            _config.FollowOsu = value;
            ConfigStore.Save(_config, _configPath);
        }
        // The converter has an independent follow switch; keep the shared poller alive.
        if (value) StartFollowLoop();
    }

    private void LoadBackgroundAsync(string osuPath)
    {
        if (_bgCache.TryGetValue(osuPath, out var cached))
        {
            CardBackground = cached;
            return;
        }

        _ = Task.Run(() =>
        {
            Bitmap? bmp = null;
            try
            {
                var bgPath = OsuFile.FindBackgroundPath(osuPath);
                if (bgPath is not null)
                {
                    using var stream = File.OpenRead(bgPath);
                    bmp = Bitmap.DecodeToWidth(stream, 960);
                }
            }
            catch
            {
                bmp = null;
            }

            Dispatcher.UIThread.Post(() =>
            {
                if (_bgCache.Count >= 16)
                {
                    var oldest = _bgCacheOrder[0];
                    _bgCacheOrder.RemoveAt(0);
                    if (_bgCache.Remove(oldest, out var oldBmp) && oldBmp != CardBackground)
                        oldBmp?.Dispose();
                }
                _bgCache[osuPath] = bmp;
                _bgCacheOrder.Add(osuPath);
                if (SelectedMap?.Path == osuPath)
                    CardBackground = bmp;
            });
        });
    }

    private void LoadChartHpAsync(string osuPath)
    {
        _ = Task.Run(() =>
        {
            var hp = 5.0;
            try
            {
                var doc = OsuFile.Parse(osuPath);
                var raw = OsuFile.GetKv(doc.GetSection("Difficulty"), "HPDrainRate");
                if (double.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out var parsed))
                    hp = Math.Clamp(parsed, 0, 10);
            }
            catch
            {
                // Keep default 5.
            }
            Dispatcher.UIThread.Post(() =>
            {
                if (SelectedMap?.Path == osuPath)
                    CompactHp = Math.Round(hp, 1);
            });
        });
    }

    private double? ParseOdOverride()
    {
        if (!FixedOdEnabled)
            return null;
        if (!double.TryParse(FixedOdText, NumberStyles.Float, CultureInfo.InvariantCulture, out var v) ||
            !double.IsFinite(v) || v < 0 || v > 10)
        {
            throw new ArgumentException("OD must be a number between 0 and 10.");
        }
        return v;
    }

    private double? ParseHpOverride()
    {
        if (!FixedHpEnabled)
            return null;
        if (!double.TryParse(FixedHpText, NumberStyles.Float, CultureInfo.InvariantCulture, out var v) ||
            !double.IsFinite(v) || v < 0 || v > 10)
        {
            throw new ArgumentException("HP must be a number between 0 and 10.");
        }
        return v;
    }

    private void UpdateSliderLabel()
    {
        var r = Math.Round(RateSliderValue, 2);
        var bpm = SelectedMap is not null ? $" · {Math.Round(SelectedMap.Bpm * r)} BPM" : "";
        RateSliderLabel = $"New rate {RateBuilder.FormatRate(r)}×{bpm}";
    }

    private void RefreshDerivedOptions()
    {
        if (_suppressOptions)
            return;
        IsReviewOpen = false;  // a setting or the map changed: the list no longer matches what would be made
        OnPropertyChanged(nameof(IsMsdEnabled));
        OnPropertyChanged(nameof(ShowRateChordjackWarning));

        var (rates, ignored) = RateBuilder.SplitRates(RatesText, AllowOriginalRate);
        var rule = AllowOriginalRate ? "rates must be 0.1–5" : "rates must be 0.1–5 and not 1";
        RatesWarning = ignored.Count > 0
            ? $"Ignored: {string.Join(", ", ignored)} ({rule}, use a dot for decimals)"
            : "";

        foreach (var chip in QuickChips)
        {
            chip.IsSelected = rates.Any(r => Math.Abs(r - chip.RateValue) < 1e-9);
            chip.IsAvailable = AllowOriginalRate || Math.Abs(chip.RateValue - 1.0) > 1e-9;
        }
        foreach (var chip in CompactChips)
            chip.IsSelected = rates.Any(r => Math.Abs(r - chip.RateValue) < 1e-9);

        UpdateSliderLabel();
        CardRateBadges = rates.Select(RateBuilder.FormatRate).ToList();

        var bpmStr = SelectedMap is not null && rates.Count > 0
            ? string.Join(", ", rates.Select(r => Math.Round(SelectedMap.Bpm * r).ToString(CultureInfo.InvariantCulture)))
            : "—";
        CompactBpmSummary = $"Base {(SelectedMap is not null ? SelectedMap.Bpm.ToString(CultureInfo.InvariantCulture) : "—")} BPM  →  New {bpmStr} BPM";

        var badges = new List<BadgeItem>();
        var lnTag = LnTransformer.ModeTag(CurrentLnMode, CurrentLnDensity, CurrentLnGap);
        if (SelectedMap is not null)
        {
            string cardOd;
            try
            {
                cardOd = ParseOdOverride() is { } ov ? ov.ToString("G", CultureInfo.InvariantCulture) : SelectedMap.Od;
            }
            catch
            {
                cardOd = "?";
            }
            badges.Add(new BadgeItem($"{SelectedMap.Keys}K"));
            badges.Add(new BadgeItem($"{SelectedMap.Bpm} BPM"));
            badges.Add(new BadgeItem($"OD {cardOd}"));
            if (!string.IsNullOrEmpty(lnTag))
                badges.Add(new BadgeItem(lnTag, IsLnBadge: true));
            if (CurrentMirror is { } cardMirror)
                badges.Add(new BadgeItem(cardMirror.Tag, IsLnBadge: true));
        }
        if (SelectedMap is not null && CardMsdText.Length > 0) badges.Add(new BadgeItem(CardMsdText, IsMsdBadge: true));
        CardBadges = badges;
        RefreshMsdDisplay();

        try
        {
            var sample = rates.Count > 0 ? rates[0] : 1.25;
            var map = SelectedMap;
            var ver = map?.Version ?? "Insane";
            var bpm = map?.Bpm ?? 180.0;
            var od = map?.Od ?? "8";
            var ov = ParseOdOverride();
            if (!_syncingOd && ov is { } validOv && Math.Abs(CompactOd - validOv) > 1e-6)
            {
                _syncingOd = true;
                try { CompactOd = Math.Round(validOv, 1); }
                finally { _syncingOd = false; }
            }
            var previewRates = rates.Count > 0 ? rates.Take(3) : [sample];
            var names = previewRates.Select(r => FormatRateName(r, ver, bpm, od, ov, lnTag));
            PreviewText = "Preview:  " + string.Join("   |   ", names);
            if (IsMsdEnabled && IncludeBaseMsd)
            {
                if (!RateBuilder.UsesMsd(BaseMsdFormat)) throw new FormatException("The base difficulty format must contain {msd}.");
                _ = RateBuilder.FormatVersion(BaseMsdFormat, ver, 1, bpm, od);
            }
            _formatValid = true;
            if (IsMsdEnabled && _calculatedNamePreview.Length > 0) PreviewText = _calculatedNamePreview;
        }
        catch (Exception ex)
        {
            PreviewText = $"Invalid format ({ex.Message})";
            _formatValid = false;
        }

        CreateRatesCommand.NotifyCanExecuteChanged();
        OnPropertyChanged(nameof(CreateButtonLabel));
        SyncPreviewContext();
    }

    // A Pack / Marathon queue card being previewed in its own window. While set, the Rates tab doesn't drive the preview.
    private (BeatmapInfo Map, List<double> Rates, bool Pitch, string Title, MirrorRange? Lanes)? _cardPreview;

    /// <summary>Set by the main window: shows (or brings forward) the card preview window.</summary>
    public Action? OpenCardPreviewWindow { get; set; }
    public string CardPreviewTitle => _cardPreview is { } c ? $"Preview · {c.Title}" : "Preview";

    /// <summary>Play a queue card's chart at its own rate(s), pitch and lanes (no LN: cards don't have it).</summary>
    public void PreviewCard(BeatmapInfo map, List<double> rates, bool pitch, MirrorRange? lanes)
    {
        _cardPreview = (map, rates.Count > 0 ? rates : [1.0], pitch, $"{map.ArtistTitle} [{map.Version}]", lanes);
        OnPropertyChanged(nameof(CardPreviewTitle));
        SyncPreviewContext();
        OpenCardPreviewWindow?.Invoke();
    }

    /// <summary>The card preview window closed: hand the preview back to the Rates tab.</summary>
    public void EndCardPreview()
    {
        _cardPreview = null;
        Preview.Pause();
        SyncPreviewContext();
    }

    private void SyncPreviewContext()
    {
        var card = _cardPreview;
        var rates = card?.Rates ?? RateBuilder.SplitRates(RatesText, AllowOriginalRate).Rates;
        // One chip per chosen rate, so any of them can be previewed (it used to always be the first).
        var labels = rates.Select(r => r.ToString("0.###", CultureInfo.InvariantCulture) + "x").ToList();
        if (!labels.SequenceEqual(PreviewRateOptions))
            PreviewRateOptions = labels;
        var index = SelectedPreviewRate is null ? -1 : labels.IndexOf(SelectedPreviewRate);
        if (index < 0 && labels.Count > 0)
        {
            SelectedPreviewRate = labels[0];  // re-enters this method once with a valid choice
            return;
        }
        var previewRate = index >= 0 ? rates[index] : 1.0;
        if (card is { } c)
        {
            Preview.SyncContext(c.Map, previewRate, c.Pitch, LnMode.Off, CurrentLnDensity, CurrentLnGap, isTabActive: true, lanes: c.Lanes);
            return;
        }
        Preview.SyncContext(
            SelectedMap,
            previewRate,
            PitchEnabled,
            CurrentLnMode,
            CurrentLnDensity,
            CurrentLnGap,
            IsRatesTab && IsInlinePreviewOpen,
            MirrorFor(previewRate));
    }

    private string FormatRateName(double r, string ver, double bpm, string od, double? ov, string lnTag)
    {
        var effOd = ov is { } ovVal
            ? ovVal.ToString("G", CultureInfo.InvariantCulture)
            : ScaleOdEnabled && double.TryParse(od, NumberStyles.Float, CultureInfo.InvariantCulture, out var odNum)
                ? RateBuilder.ScaleOd(odNum, r).ToString("G", CultureInfo.InvariantCulture)
                : od;
        return RateBuilder.FormatVersion(FormatText, ver, r, bpm, effOd, lnTag, mirror: MirrorFor(r)?.Tag ?? "");
    }

    private bool _formatValid = true;
    private bool CanGenerate() => !IsBusy && !IsReviewOpen && (!IsMirrorActive || CurrentMirror is not null) && _formatValid && SelectedMap is not null &&
                                  (RateBuilder.SplitRates(RatesText, AllowOriginalRate).Rates.Count > 0 || IsMsdEnabled && IncludeBaseMsd);

    [RelayCommand]
    private void SelectTab(AppTab tab) => ActiveTab = tab;

    // Library + settings + preview need ~1400 px; below that the settings column gets crushed. While the preview is
    // open on a narrow window, hide the library (not saved: only a manual toggle is) and bring it back afterwards.
    private bool _libraryAutoHidden;
    private double _windowWidth = double.MaxValue;

    public void UpdateWindowWidth(double width)
    {
        _windowWidth = width;
        ApplyNarrowLayout();
    }

    private void ApplyNarrowLayout()
    {
        var cramped = IsInlinePreviewOpen && _windowWidth < 1400;
        if (cramped && SidebarExpanded)
        {
            SidebarExpanded = false;
            _libraryAutoHidden = true;
        }
        else if (!cramped && _libraryAutoHidden)
        {
            _libraryAutoHidden = false;
            SidebarExpanded = true;
        }
    }

    [RelayCommand]
    private void ToggleSidebar()
    {
        _libraryAutoHidden = false;  // the user's own choice wins
        SidebarExpanded = !SidebarExpanded;
        _config.SidebarExpanded = SidebarExpanded;
        ConfigStore.Save(_config, _configPath);
    }

    [RelayCommand]
    private void ToggleLogs()
    {
        LogsExpanded = !LogsExpanded;
        _config.LogsExpanded = LogsExpanded;
        ConfigStore.Save(_config, _configPath);
    }

    [RelayCommand]
    private async Task BrowseSongsAsync()
    {
        if (IsBusy || BrowseFolderHandler is null)
            return;
        var chosen = await BrowseFolderHandler();
        if (string.IsNullOrWhiteSpace(chosen))
            return;
        SongsDir = SongsScanner.NormalizeSongsDir(chosen) ?? chosen;
        _config.SongsDir = SongsDir;
        ConfigStore.Save(_config, _configPath);
        await ScanSongsAsync();
    }

    // A section cut from the preview: hand the set to osu! like a rate, then rescan so the new difficulty is listed.
    private async void OnSectionResult(string message, string? path)
    {
        if (path is null)
        {
            StatusText = message;
            return;
        }
        try
        {
            var folder = Path.GetDirectoryName(path)!;
            var send = SendToOsu ? await Task.Run(() => OsuImport.SendFolder(folder, SongsDir)) : OsuSendResult.Unavailable;
            StatusText = $"{message} {OsuImport.Describe(send)}.";
            await ScanSongsCoreAsync(keepStatus: true);  // lists the new difficulty
        }
        catch (Exception ex)
        {
            StatusText = $"{message} (couldn't send it to osu!: {ex.Message})";
        }
    }

    [RelayCommand]
    public Task ScanSongsAsync() => ScanSongsCoreAsync(keepStatus: false);

    // keepStatus: a rescan right after a build keeps that build's result in the status line instead of the scan summary.
    private async Task ScanSongsCoreAsync(bool keepStatus)
    {
        if (IsBusy)
            return;
        if (string.IsNullOrWhiteSpace(SongsDir) || !Directory.Exists(SongsDir))
        {
            StatusText = "Choose a valid osu! Songs folder first.";
            return;
        }

        _scanning = true;
        IsBusy = true;
        var selectedPath = SelectedMap?.Path;
        var progress = new Progress<(int Done, int Total)>(p =>
            MapCountText = $"Scanning… {p.Done}/{p.Total} folders");

        try
        {
            var dir = SongsDir;
            var (maps, stats) = await Task.Run(() =>
            {
                var result = SongsScanner.ScanSongs(dir, progress);
                // The scan leaves ~30 MB of parse garbage that the GC would otherwise keep committed for a long time.
                GC.Collect(2, GCCollectionMode.Forced, blocking: true, compacting: true);
                return result;
            });
            _allMaps = maps;
            _hasLoadedLibrary = true;
            RefreshList();
            SyncBuildersContext();

            if (selectedPath is not null)
            {
                var found = _allMaps.FirstOrDefault(m => string.Equals(m.Path, selectedPath, StringComparison.OrdinalIgnoreCase));
                if (found is not null)
                    SelectMap(found);
            }

            if (!keepStatus)
                StatusText = $"Songs: {SongsDir}\n{stats.Folders} folders, {stats.Files} .osu files, {stats.Mania} mania difficulties"
                + (stats.FromOsuDb > 0 ? $" ({stats.FromOsuDb} from osu!.db)" : "")
                + (IsFfmpegMissing ? "\n(ffmpeg missing - audio can't be made)" : "");
        }
        catch (Exception ex)
        {
            StatusText = $"Scan failed: {ex.Message}";
        }
        finally
        {
            _scanning = false;
            IsBusy = false;
        }
    }

    public void RefreshList()
    {
        var words = SearchText.Trim().ToLowerInvariant().Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var keyTarget = SelectedKeyFilter != "All keys" && int.TryParse(SelectedKeyFilter.TrimEnd('K'), out var k)
            ? k
            : (int?)null;

        var matched = new List<BeatmapInfo>(Math.Min(_allMaps.Count, 4096));
        foreach (var m in _allMaps)
        {
            if (m.Generated)
                continue;
            if (keyTarget is { } kt && m.Keys != kt)
                continue;
            if (words.Length > 0)
            {
                var hay = m.SearchHaystack;
                var ok = true;
                for (var i = 0; i < words.Length; i++)
                {
                    if (!hay.Contains(words[i], StringComparison.Ordinal))
                    {
                        ok = false;
                        break;
                    }
                }
                if (!ok)
                    continue;
            }
            matched.Add(m);
        }

        var totalMatches = matched.Count;
        var ordered = SelectedSortOption == ChartLibrarySorter.Options[0]
            ? (IEnumerable<BeatmapInfo>)matched
            : ChartLibrarySorter.Apply(matched, SelectedSortOption);

        VisibleMaps = ordered.Take(ListLimit).ToList();
        OnPropertyChanged(nameof(ShowKeysColumn));
        MapCountText = totalMatches <= ListLimit
            ? $"{totalMatches} difficulties"
            : $"{totalMatches} difficulties (showing first {ListLimit}, refine search)";
    }

    public bool SelectMap(BeatmapInfo map)
    {
        var idx = -1;
        for (var i = 0; i < VisibleMaps.Count; i++)
        {
            if (VisibleMaps[i].Path == map.Path)
            {
                idx = i;
                break;
            }
        }
        if (idx < 0)
        {
            SelectedKeyFilter = "All keys";
            SearchText = $"{map.Title} {map.Version}";
            RefreshList();
        }
        SelectedMap = map;
        return VisibleMaps.Any(m => m.Path == map.Path);
    }

    private string ApplySelection(OsuSelection? sel, string verb)
    {
        if (sel is null)
            return "No selected chart detected. Start osu!stable and select a chart. tosu also works as a fallback.";

        var (match, count) = OsuMemoryService.MatchSelection(_allMaps, sel, SongsDir);
        var name = $"{sel.Artist ?? "?"} - {sel.Title ?? "?"} [{sel.Version ?? "?"}]";
        if (match is not null && match.Generated)
            return $"osu! has a rate you generated selected ({name}). Select the original difficulty to make more rates.";
        if (match is not null && SelectMap(match))
        {
            var extra = count > 1
                ? $"\n{count} identical-looking copies exist; picked '{Path.GetFileName(Path.GetDirectoryName(match.Path))}'."
                : "";
            return $"{verb}: {match.Artist} - {match.Title} [{match.Version}]{extra}";
        }
        return $"osu! has {name} selected, but it wasn't found in this Songs folder (try Rescan).";
    }

    [RelayCommand]
    private async Task DetectFromOsuAsync()
    {
        if (IsDetecting)
            return;
        IsDetecting = true;
        StatusText = "Reading your selected osu! chart…";
        try
        {
            var sel = await Task.Run(() => _memoryService.PollCurrentSelection());
            StatusText = ApplySelection(sel, "Selected");
        }
        catch (Exception ex)
        {
            StatusText = $"Detection failed: {ex.Message}";
        }
        finally
        {
            IsDetecting = false;
        }
    }

    private void StartFollowLoop()
    {
        StopFollowLoop();
        var cts = new CancellationTokenSource();
        _followCts = cts;
        _ = Task.Run(async () =>
        {
            string? lastKey = null;
            var warned = false;
            while (!cts.Token.IsCancellationRequested)
            {
                OsuSelection? sel = null;
                try { sel = _memoryService.PollCurrentSelection(); } catch { }
                if (cts.Token.IsCancellationRequested)
                    return;

                var selection = sel;
                Dispatcher.UIThread.Post(() => _ = StepMania.ObserveOsuSelectionAsync(selection));

                if (sel is null)
                {
                    if (!warned)
                    {
                        warned = true;
                        lastKey = null;
                        Dispatcher.UIThread.Post(() =>
                        {
                            if (FollowOsu && !IsBusy)
                                StatusText = "No selected chart detected. Start osu!stable and select a chart.";
                        });
                    }
                }
                else
                {
                    warned = false;
                    var key = $"{sel.Path}|{sel.Folder}|{sel.File}|{sel.BeatmapId}|{sel.Title}|{sel.Version}|{sel.Md5}";
                    if (key != lastKey)
                    {
                        lastKey = key;
                        Dispatcher.UIThread.Post(() => HandleFollowSelection(sel, key));
                    }
                }

                try { await Task.Delay(1000, cts.Token); } catch (OperationCanceledException) { return; }
            }
        }, cts.Token);
    }

    private void HandleFollowSelection(OsuSelection sel, string key)
    {
        if (!FollowOsu)
            return;
        var (match, _) = OsuMemoryService.MatchSelection(_allMaps, sel, SongsDir);
        if (match is null && !string.IsNullOrEmpty(SongsDir) && _pendingScanSelectionKey != key && !IsBusy)
        {
            _pendingScanSelectionKey = key;
            _ = ScanSongsAsync().ContinueWith(_ =>
                Dispatcher.UIThread.Post(() => StatusText = ApplySelection(sel, "Following osu!")),
                TaskScheduler.Default);
        }
        else
        {
            StatusText = ApplySelection(sel, "Following osu!");
        }
    }

    private void StopFollowLoop()
    {
        _followCts?.Cancel();
        _followCts?.Dispose();
        _followCts = null;
    }

    public void ToggleRate(double rate)
    {
        var (cur, _) = RateBuilder.SplitRates(RatesText, AllowOriginalRate);
        var updated = cur.Any(x => Math.Abs(x - rate) < 1e-9)
            ? cur.Where(x => Math.Abs(x - rate) >= 1e-9).ToList()
            : cur.Append(rate).OrderBy(x => x).ToList();
        RatesText = string.Join(", ", updated.Select(RateBuilder.FormatRate));
    }

    [RelayCommand]
    private void AddSliderRate()
    {
        var r = Math.Round(RateSliderValue, 2);
        if (!AllowOriginalRate && Math.Abs(r - 1.0) <= 1e-9)
            return;
        var (cur, _) = RateBuilder.SplitRates(RatesText, AllowOriginalRate);
        if (!cur.Any(x => Math.Abs(x - r) < 1e-9))
            RatesText = string.Join(", ", cur.Append(r).OrderBy(x => x).Select(RateBuilder.FormatRate));
    }

    [RelayCommand]
    private void SelectAllRates() => RatesText = string.Join(", ", RateBuilder.QuickRates);

    [RelayCommand]
    private void ClearRates() => RatesText = "";

    [RelayCommand]
    private void ApplyPreset(string? preset)
    {
        if (!string.IsNullOrEmpty(preset))
            FormatText = preset;
    }

    [RelayCommand]
    private void ToggleCompactPitch() => PitchEnabled = !PitchEnabled;

    [RelayCommand]
    private void EnterCompact()
    {
        IsReviewOpen = false;
        IsCompactActive = true;
        EnterCompactRequested?.Invoke();
    }

    [RelayCommand]
    private void ExitCompact()
    {
        IsCompactActive = false;
        ExitCompactRequested?.Invoke();
    }

    [RelayCommand]
    private void OpenOutputFolder()
    {
        if (!ShellHelper.OpenFolder(_lastOutputFolder))
            StatusText = $"Could not open folder: {_lastOutputFolder}";
    }

    [RelayCommand]
    private void DismissResultCard() => ShowResultCard = false;

    [RelayCommand(CanExecute = nameof(CanGenerate))]
    private async Task CreateRatesAsync()
    {
        if (IsBusy || SelectedMap is null)
            return;

        var (rates, _) = RateBuilder.SplitRates(RatesText, AllowOriginalRate);
        var includeBase = IsMsdEnabled && IncludeBaseMsd;
        if (rates.Count == 0 && !includeBase)
            return;
        if (ReviewBeforeConvert && !IsCompactActive)  // Compact mode hides the main window, so the list would be unseen
        {
            OpenReview(SelectedMap, rates, includeBase);
            return;
        }
        await RunCreateRatesAsync(rates, includeBase);
    }

    private void OpenReview(BeatmapInfo map, List<double> rates, bool includeBase)
    {
        double? ov;
        try { ov = ParseOdOverride(); }
        catch (Exception ex) { StatusText = ex.Message; return; }
        var lnTag = LnTransformer.ModeTag(CurrentLnMode, CurrentLnDensity, CurrentLnGap);
        ReviewItems.Clear();
        _reviewRemoved.Clear();
        if (includeBase)
            ReviewItems.Add(new ReviewItem($"{map.Version} (base, 1.0x)", "1x", map.Bpm.ToString(CultureInfo.InvariantCulture),
                "renamed with its MSD; chart unchanged", null));
        foreach (var r in rates)
            ReviewItems.Add(new ReviewItem(
                FormatRateName(r, map.Version, map.Bpm, map.Od, ov, lnTag),
                $"{RateBuilder.FormatRate(r)}x",
                Math.Round(map.Bpm * r).ToString(CultureInfo.InvariantCulture),
                "",
                r));
        ReviewHeader = $"About to create on {map.ArtistTitle} [{map.Version}]";
        ReviewChips.Clear();
        if (rates.Count > 0)
        {
            if (IsLnActive)
                ReviewChips.Add(new ReviewChip($"LN: {SelectedLnModeOption}{(string.IsNullOrEmpty(lnTag) ? "" : $" ({lnTag})")}", true));
            if (CurrentMirror is { } mirror)
                ReviewChips.Add(new ReviewChip(IsRandomPerRate ? $"Lanes: {Lanes.SelectedChoice.Label}, different per rate" : mirror.Tag, true));
            if (rates.Any(r => Math.Abs(r - 1) > 1e-9))
                ReviewChips.Add(new ReviewChip(PitchEnabled ? "Pitch changed" : "Pitch kept", false));
            if (ov is { } od)
                ReviewChips.Add(new ReviewChip($"OD {od.ToString(CultureInfo.InvariantCulture)}", false));
            else if (ScaleOdEnabled)
                ReviewChips.Add(new ReviewChip("OD scaled like DT/HT", false));
            if (FixedHpEnabled)
                ReviewChips.Add(new ReviewChip($"HP {FixedHpText}", false));
            ReviewChips.Add(new ReviewChip($"{CurrentBitrate} kbps", false));
            if (TrimRateAudio)
                ReviewChips.Add(new ReviewChip("Audio cut after last note", false));
        }
        NotifyReviewCounts();
        ConfirmReviewCommand.NotifyCanExecuteChanged();
        IsReviewOpen = true;
    }

    [RelayCommand]
    private void RemoveReviewItem(ReviewItem item)
    {
        var index = ReviewItems.IndexOf(item);
        if (index < 0) return;
        ReviewItems.RemoveAt(index);
        _reviewRemoved.Push((index, item));
        NotifyReviewCounts();
        ConfirmReviewCommand.NotifyCanExecuteChanged();
    }

    [RelayCommand]
    private void UndoReviewRemove()
    {
        if (!_reviewRemoved.TryPop(out var last)) return;
        ReviewItems.Insert(Math.Min(last.Index, ReviewItems.Count), last.Item);
        NotifyReviewCounts();
        ConfirmReviewCommand.NotifyCanExecuteChanged();
    }

    private void NotifyReviewCounts()
    {
        OnPropertyChanged(nameof(CanUndoReviewRemove));
        OnPropertyChanged(nameof(ReviewSummary));
        OnPropertyChanged(nameof(ConfirmReviewLabel));
    }

    [RelayCommand]
    private void CancelReview() => IsReviewOpen = false;

    [RelayCommand(CanExecute = nameof(CanConfirmReview))]
    private async Task ConfirmReviewAsync()
    {
        var rates = ReviewItems.Where(i => i.Rate is not null).Select(i => i.Rate!.Value).ToList();
        var includeBase = ReviewItems.Any(i => i.Rate is null);
        IsReviewOpen = false;
        await RunCreateRatesAsync(rates, includeBase);
    }

    private bool CanConfirmReview() => ReviewItems.Count > 0 && !IsBusy;

    private async Task RunCreateRatesAsync(List<double> rates, bool includeBase)
    {
        if (IsBusy || SelectedMap is null || rates.Count == 0 && !includeBase)
            return;

        double? odOverride;
        double? hpOverride;
        try
        {
            odOverride = ParseOdOverride();
            hpOverride = IsCompactActive ? CompactHp : ParseHpOverride();
        }
        catch (Exception ex)
        {
            StatusText = ex.Message;
            return;
        }

        _config.Rates = RatesText;
        _config.Format = FormatText;
        _config.Pitch = PitchEnabled;
        _config.ScaleOd = ScaleOdEnabled;
        _config.TrimRateAudio = TrimRateAudio;
        _config.OdOverrideEnabled = FixedOdEnabled;
        _config.OdOverride = FixedOdText;
        _config.HpOverrideEnabled = FixedHpEnabled;
        _config.HpOverride = FixedHpText;
        _config.Bitrate = CurrentBitrate;
        _config.LnMode = CurrentLnMode;
        _config.LnDensity = CurrentLnDensity;
        _config.LnGap = CurrentLnGap;
        ConfigStore.Save(_config, _configPath);

        ShowResultCard = false;
        IsBusy = true;
        ProgressValue = 0;
        ProgressLabel = "Creating rates · 0%";
        var logSb = new StringBuilder();
        LogText = "";

        var request = new RateGenerationRequest(
            Beatmap: SelectedMap,
            Rates: rates,
            Format: FormatText,
            Pitch: PitchEnabled,
            ScaleOd: ScaleOdEnabled,
            OdOverride: odOverride,
            HpOverride: hpOverride,
            Bitrate: CurrentBitrate,
            LnMode: CurrentLnMode,
            LnDensity: CurrentLnDensity,
            LnGap: CurrentLnGap,
            TrimAudio: TrimRateAudio,
            MsdVersion: RateMsdVersion,
            IncludeBaseMsd: includeBase,
            BaseMsdFormat: BaseMsdFormat,
            Mirror: CurrentMirror,
            MirrorByRate: IsRandomPerRate ? rates.Distinct().ToDictionary(r => r, r => MirrorFor(r)!) : null);

        try
        {
            var results = await _generator.GenerateAsync(
                request,
                FfmpegPath,
                onProgress: p => Dispatcher.UIThread.Post(() =>
                {
                    ProgressValue = p;
                    ProgressLabel = $"Creating rates · {p:P0}";
                }),
                onLog: line => Dispatcher.UIThread.Post(() =>
                {
                    logSb.AppendLine(line);
                    LogText = logSb.ToString();
                }));

            ProgressValue = 1.0;
            ProgressLabel = "Complete · 100%";
            var created = results.Count(r => r.Created);
            var updated = results.Count(r => r.Updated);
            var reused = results.Count - created - updated;

            if (results.Count > 0)
            {
                var folder = Path.GetDirectoryName(results[0].Path)!;
                _lastOutputFolder = folder;
                ResultTitle = updated > 0
                    ? (created > 0 ? $"Created {created} rate(s) · updated base MSD" : "Updated base difficulty MSD")
                    : created > 0 ? $"Created {created} rate{(created == 1 ? "" : "s")}" : $"All {reused} difficulties already up to date";
                // The set already exists in osu!: the .osz holds the whole set, so importing it updates the set in place.
                var send = (created > 0 || updated > 0) && SendToOsu
                    ? await Task.Run(() => OsuImport.SendFolder(folder, SongsDir))
                    : OsuSendResult.Unavailable;
                var where = OsuImport.Describe(send);
                ResultSubtitle = $"{Path.GetFileName(folder)} · {where}";
                ShowResultCard = true;
                StatusText = created > 0 || updated > 0
                    ? $"Created {created}; updated base {updated}; already up to date {reused}. {where}."
                    : $"All {reused} difficulty name(s) are already up to date.";
            }
            else
            {
                StatusText = "Conversion finished.";
            }

            IsBusy = false;
            if (created > 0 || updated > 0)
                await ScanSongsCoreAsync(keepStatus: true);
        }
        catch (Exception ex)
        {
            IsBusy = false;
            LogsExpanded = true;
            ProgressLabel = "Creating rates failed";
            logSb.AppendLine($"ERROR: {ex.Message}");
            LogText = logSb.ToString();
            StatusText = $"Conversion failed: {ex.Message}";
        }
    }

    private void SavePreviewPreferences()
    {
        _config.PreviewNoteSpeed = Preview.NoteSpeed;
        _config.PreviewDimOpacity = Preview.DimOpacity;
        _config.PreviewVolume = Preview.Volume;
        _config.PreviewSkinName = Preview.SelectedSkin?.Name;
        ConfigStore.Save(_config, _configPath);
    }

    public (int X, int Y, int Width, int Height, bool Maximized)? SavedWindow =>
        _config.WindowRect is [var x, var y, var w, var h] ? (x, y, w, h, _config.WindowMaximized) : null;

    public void SaveWindow(int x, int y, int width, int height)
    {
        _config.WindowRect = [x, y, width, height];
        _config.WindowMaximized = false;
        ConfigStore.Save(_config, _configPath);
    }

    /// <summary>Closed while maximised (or minimised): keep the last normal size, just record the state.</summary>
    public void SaveWindowMaximized(bool maximized)
    {
        _config.WindowMaximized = maximized;
        ConfigStore.Save(_config, _configPath);
    }

    public void Dispose()
    {
        _msdDisposed = true;
        _msdDisplayRevision++;
        Preview.PreferencesChanged -= SavePreviewPreferences;
        Preview.Dispose();
        StepMania.Dispose();
        _searchDebounceCts?.Cancel();
        StopFollowLoop();
        _memoryService.Dispose();
        foreach (var bmp in _bgCache.Values)
            bmp?.Dispose();
        _bgCache.Clear();
    }
}
