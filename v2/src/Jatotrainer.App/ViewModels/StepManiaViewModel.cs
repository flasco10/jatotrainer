using System.Collections.ObjectModel;
using System.ComponentModel;
using Avalonia.Media.Imaging;
using Jatotrainer.Core.Config;
using Jatotrainer.Core.Difficulty;
using Jatotrainer.Core.Models;
using System.Globalization;
using System.Text;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Jatotrainer.Core.Builders;
using Jatotrainer.Core.Osu;

namespace Jatotrainer.App.ViewModels;

public sealed partial class ConversionCatalogItem : ObservableObject
{
    private readonly Action _onCheckedChanged;

    public ConversionCatalogItem(ConversionCatalogEntry entry, Action onCheckedChanged, bool isSelected = true)
    {
        Entry = entry;
        _onCheckedChanged = onCheckedChanged;
        _isSelected = isSelected;
    }

    public ConversionCatalogEntry Entry { get; }

    [ObservableProperty] private bool _isSelected;

    public string DisplayTitle => $"{Entry.Artist} - {Entry.Title}";
    public string DisplayMeta
    {
        get
        {
            var meterOrOd = !string.IsNullOrEmpty(Entry.Meter) ? $"Lv.{Entry.Meter}" : $"OD {Entry.Od ?? "?"}";
            return $"{Entry.Format} · {Entry.Keys}K · [{Entry.Version}] · {meterOrOd} · {Entry.Creator}";
        }
    }

    partial void OnIsSelectedChanged(bool value) => _onCheckedChanged();
}

public sealed partial class StepManiaViewModel : ObservableObject
{
    private readonly List<ConversionCatalogItem> _allItems = new();
    private string? _songsDir;
    private string? _ffmpegPath;
    private string? _lastOutputFolder;
    private ConversionDirection _resultDirection;
    private List<string> _resultPaths = new();
    private readonly HashSet<string> _sentPackages = new(StringComparer.OrdinalIgnoreCase);
    public bool HasCollectionFiles { get; private set; }
    public bool IsResultOpenEnabled => !IsBusy && (_resultDirection != ConversionDirection.SmToOsu || _resultPaths.Any(path => !_sentPackages.Contains(path)));
    private ConverterPreferences _preferences = new();
    private Action? _savePreferences;
    private bool _restoring;
    private bool _following;
    private bool _disposed;
    private string? _followPath;
    private ConversionCatalogEntry? _followedEntry;

    [ObservableProperty] private bool _followOsu = true;
    [ObservableProperty] private bool _includeFollowedChart = true;
    [ObservableProperty] private string _followedTitle = "Select a mania chart in osu!";
    [ObservableProperty] private string _followedMeta = "Follow osu! to add the selected beatmap to this conversion.";
    [ObservableProperty] private Bitmap? _followedBackground;
    public string ResultOpenLabel => _resultDirection == ConversionDirection.SmToOsu ? "Open in osu! ↗" : "Open folder ↗";
    public string OutputLabel => IsSmToOsu ? "Save .osz packages to" : "StepMania pack folder";
    [ObservableProperty] private string _followedMsd = "";
    private string? _followedMsdKey;
    private async Task RefreshFollowedMsdAsync(string? path)
    {
        if (path is null) { FollowedMsd = ""; _followedMsdKey = null; return; }
        var version = MsdVersion;
        var key = $"{path}|{File.GetLastWriteTimeUtc(path).Ticks}|{version}";
        if (key == _followedMsdKey) return;
        _followedMsdKey = key;
        FollowedMsd = "MSD calculating…";
        try
        {
            var msd = await Task.Run(() => OsuMsd.Calculate(OsuFile.Parse(path), version));
            if (!_disposed && key == _followedMsdKey) FollowedMsd = "MSD " + msd.ToString("F2", CultureInfo.InvariantCulture);
        }
        catch (NotSupportedException) { if (!_disposed && key == _followedMsdKey) FollowedMsd = "MSD: 4K only"; }
        catch { if (!_disposed && key == _followedMsdKey) FollowedMsd = "MSD unavailable"; }
    }

    public IReadOnlyList<string> MsdVersions => MsdCalculator.Versions;
    public IReadOnlyList<string> MsdPlacements { get; } = new[] { "Prefix", "Suffix", "Custom template" };
    [ObservableProperty] private bool _includeMsd = true;
    [ObservableProperty] private string _msdVersion = MsdCalculator.DefaultVersion;
    [ObservableProperty] private string _msdPlacement = "Prefix";
    [ObservableProperty] private string _msdCustomTemplate = MsdCalculator.SuffixTemplate;
    public bool IsCustomMsdTemplate => MsdPlacement == "Custom template";
    public bool ShowChordjackWarning => IncludeMsd && MsdVersion == "0.75.0";
    public string MsdNameTemplate => MsdPlacement switch
    {
        "Suffix" => MsdCalculator.SuffixTemplate,
        "Custom template" => MsdCustomTemplate,
        _ => MsdCalculator.PrefixTemplate
    };
    public string MsdNamePreview => MsdCalculator.ValidateTemplate(MsdNameTemplate) is { } error
        ? error : "Example: " + MsdCalculator.FormatName("Hard x1.2", 24.56, MsdNameTemplate);
    partial void OnIncludeMsdChanged(bool value) => OnPropertyChanged(nameof(ShowChordjackWarning));
    partial void OnMsdVersionChanged(string value) => OnPropertyChanged(nameof(ShowChordjackWarning));
    partial void OnMsdPlacementChanged(string value)
    {
        OnPropertyChanged(nameof(IsCustomMsdTemplate));
        OnPropertyChanged(nameof(MsdNamePreview));
    }
    partial void OnMsdCustomTemplateChanged(string value) => OnPropertyChanged(nameof(MsdNamePreview));

    public string OutputHint => IsSmToOsu ? "Save packages here, then open them in osu!." : "Each beatmap set gets its own song folder with .ssc, audio and artwork.";

    public void LoadPreferences(ConverterPreferences preferences, Action save)
    {
        _restoring = true;
        _preferences = preferences;
        var upgradeDefaults = preferences.DefaultOptionsVersion < 1;
        if (upgradeDefaults)
        {
            preferences.SmToOsu.IncludeExternalAssets = preferences.OsuToSm.IncludeExternalAssets = true;
            preferences.SmToOsu.Approximate = preferences.OsuToSm.Approximate = true;
            preferences.DefaultOptionsVersion = 1;
        }
        _savePreferences = save;
        FollowOsu = preferences.FollowOsu;
        IncludeFollowedChart = preferences.IncludeFollowedChart;
        Direction = preferences.Direction;
        RestoreProfile();
        _restoring = false;
        if (upgradeDefaults) SavePreferences();
    }

    private ConverterProfile CurrentProfile => IsSmToOsu ? _preferences.SmToOsu : _preferences.OsuToSm;

    private void CaptureProfile(ConverterProfile profile)
    {
        profile.SourcePath = SourcePath;
        profile.OutputPath = OutputPath;
        profile.FilterText = FilterText;
        profile.RemoveMiniHolds = RemoveMiniHolds;
        profile.MinimumHoldText = MinimumHoldText;
        profile.OdText = OdText;
        profile.HpText = HpText;
        profile.StrictSync = StrictSync;
        profile.Approximate = Approximate;
        profile.IncludeExternalAssets = IncludeExternalAssets;
        profile.IncludeMsd = IncludeMsd;
        profile.MsdVersion = MsdVersion;
        profile.MsdPlacement = MsdPlacement;
        profile.MsdCustomTemplate = MsdCustomTemplate;
        profile.Catalog = _allItems.Select(i => new ConverterCatalogSelection(i.Entry, i.IsSelected)).ToList();
    }

    private void RestoreProfile()
    {
        var p = CurrentProfile;
        _allItems.Clear();
        foreach (var item in p.Catalog)
            _allItems.Add(new ConversionCatalogItem(item.Entry, OnSelectionCountChanged, item.IsSelected));
        SourcePath = p.SourcePath;
        OutputPath = p.OutputPath;
        RemoveMiniHolds = p.RemoveMiniHolds;
        MinimumHoldText = p.MinimumHoldText;
        OdText = p.OdText;
        HpText = p.HpText;
        StrictSync = p.StrictSync;
        Approximate = p.Approximate;
        IncludeExternalAssets = p.IncludeExternalAssets;
        IncludeMsd = p.IncludeMsd;
        MsdVersion = MsdCalculator.Versions.Contains(p.MsdVersion) ? p.MsdVersion : MsdCalculator.DefaultVersion;
        MsdPlacement = MsdPlacements.Contains(p.MsdPlacement) ? p.MsdPlacement : "Prefix";
        MsdCustomTemplate = p.MsdCustomTemplate;
        FilterText = p.FilterText;
        ApplyFilter();
        OnSelectionCountChanged();
    }

    private void SavePreferences()
    {
        if (_restoring) return;
        CaptureProfile(CurrentProfile);
        _preferences.Direction = Direction;
        _preferences.FollowOsu = FollowOsu;
        _preferences.IncludeFollowedChart = IncludeFollowedChart;
        _savePreferences?.Invoke();
    }

    protected override void OnPropertyChanged(PropertyChangedEventArgs e)
    {
        base.OnPropertyChanged(e);
        if (e.PropertyName is nameof(SourcePath) or nameof(OutputPath) or nameof(FilterText)
            or nameof(RemoveMiniHolds) or nameof(MinimumHoldText) or nameof(OdText) or nameof(HpText)
            or nameof(StrictSync) or nameof(Approximate)
            or nameof(IncludeMsd) or nameof(MsdVersion) or nameof(MsdPlacement) or nameof(MsdCustomTemplate)
            or nameof(IncludeExternalAssets) or nameof(FollowOsu) or nameof(IncludeFollowedChart))
            SavePreferences();
    }

    private List<ConversionCatalogEntry> SelectedEntries()
    {
        var entries = _allItems.Where(i => i.IsSelected).Select(i => i.Entry).ToList();
        if (IsOsuToSm && FollowOsu && IncludeFollowedChart && _followedEntry is not null)
            entries.Add(_followedEntry);
        return entries.DistinctBy(e => (e.Path, e.ChartIndex)).ToList();
    }

    partial void OnFollowOsuChanged(bool value) => RefreshSelectionCount();
    partial void OnIncludeFollowedChartChanged(bool value) => RefreshSelectionCount();

    // Uses the existing osu! poller, independently of the rate changer's follow switch.
    public async Task ObserveOsuSelectionAsync(OsuSelection? selection)
    {
        if (_disposed || !FollowOsu || !IsOsuToSm || IsBusy || _following) return;
        if (selection is null)
        {
            _followPath = null;
            _followedEntry = null;
            await RefreshFollowedMsdAsync(null);
            FollowedTitle = "Select a mania chart in osu!";
            FollowedMeta = "Start osu!stable and select a chart to follow it here.";
            FollowedBackground?.Dispose();
            FollowedBackground = null;
            RefreshSelectionCount();
            return;
        }
        _following = true;
        try
        {
            var songs = _songsDir;
            var result = await Task.Run(() =>
            {
                var path = selection.Path;
                if (string.IsNullOrWhiteSpace(path) && !string.IsNullOrWhiteSpace(selection.Folder) && !string.IsNullOrWhiteSpace(selection.File))
                {
                    var baseDir = selection.SongsDir ?? songs;
                    if (Path.IsPathRooted(selection.Folder)) path = Path.Combine(selection.Folder, selection.File);
                    else if (!string.IsNullOrWhiteSpace(baseDir)) path = Path.Combine(baseDir, selection.Folder, selection.File);
                }
                if (path is null) return (Path: (string?)null, Entry: (ConversionCatalogEntry?)null, Background: (Bitmap?)null);
                if (path == _followPath) return (Path: path, Entry: _followedEntry, Background: (Bitmap?)null);
                var (entries, _) = StepManiaConverter.Catalog(path, ConversionDirection.OsuToSm);
                Bitmap? bg = null;
                try
                {
                    var bgPath = OsuFile.FindBackgroundPath(path);
                    if (bgPath is not null && File.Exists(bgPath))
                    {
                        using var stream = File.OpenRead(bgPath);
                        bg = Bitmap.DecodeToWidth(stream, 900);
                    }
                }
                catch { /* Artwork is optional. */ }
                return (Path: path, Entry: entries.FirstOrDefault(), Background: bg);
            });
            if (_disposed || !FollowOsu || !IsOsuToSm) { result.Background?.Dispose(); return; }
            if (result.Path == _followPath && result.Path is not null)
            {
                await RefreshFollowedMsdAsync(result.Path);
                return;
            }
            _followPath = result.Path;
            _followedEntry = result.Entry;
            var old = FollowedBackground;
            FollowedBackground = result.Background;
            old?.Dispose();
            FollowedTitle = result.Entry is { } entry ? $"{entry.Artist} - {entry.Title}" : "No mania chart detected";
            FollowedMeta = result.Entry is { } item ? $"{item.Keys}K · [{item.Version}] · {item.Creator}" : "Select an osu!mania difficulty to convert.";
            RefreshSelectionCount();
            await RefreshFollowedMsdAsync(result.Entry is not null ? result.Path : null);
        }
        catch (Exception ex) { FollowedMeta = $"Could not read selected chart: {ex.Message}"; }
        finally { _following = false; }
    }

    public void Dispose()
    {
        _disposed = true;
        FollowedBackground?.Dispose();
    }

    public ObservableCollection<ConversionCatalogItem> VisibleItems { get; } = new();

    [ObservableProperty] private ConversionDirection _direction = ConversionDirection.SmToOsu;
    [ObservableProperty] private string _sourcePath = "";
    [ObservableProperty] private string _outputPath = "";
    [ObservableProperty] private string _filterText = "";

    [ObservableProperty] private bool _removeMiniHolds;
    [ObservableProperty] private string _minimumHoldText = "50";
    [ObservableProperty] private string _odText = "8";
    [ObservableProperty] private string _hpText = "5";
    [ObservableProperty] private bool _strictSync = true;
    [ObservableProperty] private bool _approximate = true;
    [ObservableProperty] private bool _includeExternalAssets = true;

    [ObservableProperty] private bool _isBusy;
    [ObservableProperty] private double _progressValue;
    [ObservableProperty] private string _progressLabel = "Choose a StepMania or osu! source folder/file";
    [ObservableProperty] private string _statusText = "";
    [ObservableProperty] private string _logText = "";
    [ObservableProperty] private bool _showResultCard;
    [ObservableProperty] private string _resultTitle = "";
    [ObservableProperty] private string _resultSubtitle = "";

    public bool IsSmToOsu => Direction == ConversionDirection.SmToOsu;
    public bool IsOsuToSm => Direction == ConversionDirection.OsuToSm;
    public bool IsCatalogEmpty => VisibleItems.Count == 0;
    public int SelectedCount => SelectedEntries().Count;
    public string ConvertButtonLabel => IsBusy
        ? "Converting…"
        : IsSmToOsu
            ? $"Export .osz ({SelectedCount} selected)"
            : $"Export .ssc ({SelectedCount} selected)";

    public Func<Task<string?>>? BrowseFolderHandler { get; set; }
    public Func<bool, Task<string?>>? BrowseFileHandler { get; set; }
    public Action? OnSongsExportCompleted { get; set; }

    /// <summary>Set by the main view model from the shared "send to osu!" setting.</summary>
    public bool SendToOsu { get; set; } = true;

    public void UpdateContext(string? songsDir, string? ffmpegPath)
    {
        _songsDir = songsDir;
        _ffmpegPath = ffmpegPath;
    }

    partial void OnDirectionChanging(ConversionDirection value)
    {
        if (!_restoring) CaptureProfile(CurrentProfile);
    }

    partial void OnDirectionChanged(ConversionDirection value)
    {
        OnPropertyChanged(nameof(IsSmToOsu));
        OnPropertyChanged(nameof(IsOsuToSm));
        OnPropertyChanged(nameof(OutputLabel));
        OnPropertyChanged(nameof(OutputHint));
        if (_restoring) return;
        _restoring = true;
        RestoreProfile();
        ShowResultCard = false;
        ShowConversionWarning = false;
        StatusText = "";
        LogText = "";
        ProgressLabel = "Choose charts to convert";
        _restoring = false;
        SavePreferences();
    }

    partial void OnFilterTextChanged(string value) => ApplyFilter();

    partial void OnIsBusyChanged(bool value)
    {
        OnPropertyChanged(nameof(IsResultOpenEnabled));
        OnPropertyChanged(nameof(ConvertButtonLabel));
        ConvertSelectedCommand.NotifyCanExecuteChanged();
        ScanSourceCommand.NotifyCanExecuteChanged();
        SetDirectionSmToOsuCommand.NotifyCanExecuteChanged();
        SetDirectionOsuToSmCommand.NotifyCanExecuteChanged();
    }

    private void OnSelectionCountChanged()
    {
        RefreshSelectionCount();
        SavePreferences();
    }

    private void RefreshSelectionCount()
    {
        OnPropertyChanged(nameof(SelectedCount));
        OnPropertyChanged(nameof(ConvertButtonLabel));
        ConvertSelectedCommand.NotifyCanExecuteChanged();
    }

    [RelayCommand(CanExecute = nameof(CanScan))]
    private void SetDirectionSmToOsu() => Direction = ConversionDirection.SmToOsu;

    [RelayCommand(CanExecute = nameof(CanScan))]
    private void SetDirectionOsuToSm() => Direction = ConversionDirection.OsuToSm;

    [RelayCommand]
    private async Task BrowseSourceFolderAsync()
    {
        if (BrowseFolderHandler is null)
            return;
        var picked = await BrowseFolderHandler();
        if (!string.IsNullOrWhiteSpace(picked))
        {
            SourcePath = picked;
            await ScanSourceAsync();
        }
    }

    [RelayCommand]
    private async Task BrowseSourceFileAsync()
    {
        if (BrowseFileHandler is null)
            return;
        var picked = await BrowseFileHandler(IsSmToOsu);
        if (!string.IsNullOrWhiteSpace(picked))
        {
            SourcePath = picked;
            await ScanSourceAsync();
        }
    }

    [RelayCommand]
    private async Task UseSongsAsSourceAsync()
    {
        if (!string.IsNullOrWhiteSpace(_songsDir) && Directory.Exists(_songsDir))
        {
            SourcePath = _songsDir;
            await ScanSourceAsync();
        }
    }

    [RelayCommand]
    private async Task BrowseOutputFolderAsync()
    {
        if (BrowseFolderHandler is null)
            return;
        var picked = await BrowseFolderHandler();
        if (!string.IsNullOrWhiteSpace(picked))
            OutputPath = picked;
    }

    private bool CanScan() => !IsBusy;

    [RelayCommand(CanExecute = nameof(CanScan))]
    private async Task ScanSourceAsync()
    {
        if (string.IsNullOrWhiteSpace(SourcePath))
        {
            StatusText = "Choose a chart file or folder first.";
            return;
        }

        IsBusy = true;
        StatusText = "Scanning charts…";
        try
        {
            var dir = Direction;
            var src = SourcePath;
            var (items, errors) = await Task.Run(() => StepManiaConverter.Catalog(src, dir));

            _allItems.Clear();
            foreach (var entry in items)
                _allItems.Add(new ConversionCatalogItem(entry, OnSelectionCountChanged, isSelected: true));

            ApplyFilter();
            OnSelectionCountChanged();

            StatusText = errors.Count > 0
                ? $"Found {items.Count} charts ({errors.Count} skipped with errors)."
                : $"Found {items.Count} chart{(items.Count == 1 ? "" : "s")}.";
            if (errors.Count > 0)
                LogText = string.Join(Environment.NewLine, errors);
        }
        catch (Exception ex)
        {
            StatusText = $"Scan failed: {ex.Message}";
        }
        finally
        {
            IsBusy = false;
        }
    }

    private void ApplyFilter()
    {
        var query = (FilterText ?? "").Trim();
        var terms = query.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        VisibleItems.Clear();

        foreach (var item in _allItems)
        {
            if (terms.Length > 0)
            {
                var hay = $"{item.Entry.Artist} {item.Entry.Title} {item.Entry.Version} {item.Entry.Creator} {item.Entry.Pack}";
                if (!terms.All(t => hay.Contains(t, StringComparison.OrdinalIgnoreCase)))
                    continue;
            }
            VisibleItems.Add(item);
            if (VisibleItems.Count >= 120)
                break;
        }
        OnPropertyChanged(nameof(IsCatalogEmpty));
    }

    [RelayCommand]
    private void SelectAllVisible()
    {
        foreach (var item in VisibleItems)
            item.IsSelected = true;
        OnSelectionCountChanged();
    }

    [RelayCommand]
    private void SelectNone()
    {
        if (IsOsuToSm && FollowOsu) IncludeFollowedChart = false;
        foreach (var item in _allItems)
            item.IsSelected = false;
        OnSelectionCountChanged();
    }

    private bool CanConvert() => !IsBusy && SelectedCount > 0;

    [RelayCommand(CanExecute = nameof(CanConvert))]
    private async Task ConvertSelectedAsync()
    {
        var selected = SelectedEntries();
        if (selected.Count == 0)
            return;

        var od = 8.0;
        var hp = 5.0;
        if (IsSmToOsu && (!double.TryParse(OdText.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out od) ||
                         !double.TryParse(HpText.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out hp)))
        {
            StatusText = "OD and HP must be numbers between 0 and 10.";
            PresentConversionFailure(new[] { StatusText });
            return;
        }

        var minimumHoldMs = 0;
        if (RemoveMiniHolds && (!int.TryParse(MinimumHoldText, NumberStyles.Integer, CultureInfo.InvariantCulture, out minimumHoldMs) ||
                                minimumHoldMs is < 1 or > 1000))
        {
            StatusText = "Enter a minimum LN length from 1 to 1000 ms.";
            PresentConversionFailure(new[] { StatusText });
            return;
        }

        if (IsSmToOsu && IncludeMsd && MsdCalculator.ValidateTemplate(MsdNameTemplate) is { } templateError)
        {
            StatusText = templateError;
            PresentConversionFailure(new[] { StatusText });
            return;
        }

        IsBusy = true;
        ShowConversionWarning = false;
        ShowResultCard = false;
        ProgressValue = 0;
        ProgressLabel = "Converting…";
        StatusText = "Running StepMania conversion…";

        try
        {
            var req = new ConversionBatchRequest
            {
                Entries = selected,
                OutputDir = OutputPath,
                Direction = Direction,
                MinimumHoldMs = minimumHoldMs,
                Od = od,
                Hp = hp,
                StrictSync = StrictSync,
                Approximate = Approximate,
                IncludeExternalAssets = IncludeExternalAssets,
                IncludeMsd = IsSmToOsu && IncludeMsd,
                MsdVersion = MsdVersion,
                MsdNameTemplate = MsdNameTemplate,
                FfmpegPath = _ffmpegPath
            };

            var progress = new Progress<(double Fraction, string Message)>(p =>
            {
                ProgressValue = p.Fraction;
                ProgressLabel = $"{p.Message} · {(int)Math.Round(p.Fraction * 100)}%";
            });

            var result = await Task.Run(() => StepManiaConverter.ConvertBatchAsync(req, progress));

            var sb = new StringBuilder();
            if (result.Warnings.Count > 0)
            {
                sb.AppendLine("Warnings:");
                foreach (var w in result.Warnings.Distinct())
                    sb.AppendLine($"  • {w}");
            }
            if (result.Failures.Count > 0)
            {
                sb.AppendLine("Failures:");
                foreach (var f in result.Failures)
                    sb.AppendLine($"  ✕ {f}");
            }
            LogText = sb.ToString().Trim();
            if (result.Failures.Count > 0)
                PresentConversionFailure(result.Failures, result.OutputPaths.Count);

            _lastOutputFolder = req.OutputDir;
            _resultDirection = req.Direction;
            _resultPaths = result.OutputPaths.ToList();
            HasCollectionFiles = result.CollectionPaths.Count > 0;
            OnPropertyChanged(nameof(HasCollectionFiles));
            OnPropertyChanged(nameof(IsResultOpenEnabled));
            OnPropertyChanged(nameof(ResultOpenLabel));
            ProgressValue = 1.0;
            ProgressLabel = result.Failures.Count > 0 ? "Conversion finished with errors · 100%" : "Conversion finished · 100%";

            if (result.OutputPaths.Count > 0)
            {
                ResultTitle = $"Exported {result.ConvertedCharts} chart{(result.ConvertedCharts == 1 ? "" : "s")} ({result.OutputPaths.Count} package{(result.OutputPaths.Count == 1 ? "" : "s")})";
                ResultSubtitle = result.Failures.Count > 0
                    ? $"{result.Failures.Count} rejected · see log above"
                    : OutputPath;
                // Exported .osz packages go straight to a running osu!stable (it imports each one at once).
                if (IsSmToOsu && SendToOsu && result.Failures.Count == 0 && OsuImport.IsStableRunning(_songsDir))
                {
                    var songs = _songsDir;
                    var candidates = result.NewPackages.Where(p => !_sentPackages.Contains(p)).ToList();
                    var sent = await Task.Run(() => candidates.Where(p => OsuImport.SendPackCopy(p, songs)).ToList());
                    foreach (var path in sent) _sentPackages.Add(path);
                    OnPropertyChanged(nameof(IsResultOpenEnabled));
                    if (sent.Count > 0)
                        ResultSubtitle = $"Sent {sent.Count} package{(sent.Count == 1 ? "" : "s")} to osu!";
                }
                ShowResultCard = true;
                if (IsSmToOsu && string.Equals(OutputPath, _songsDir, StringComparison.OrdinalIgnoreCase))
                    OnSongsExportCompleted?.Invoke();
            }

            StatusText = result.Failures.Count > 0
                ? $"Finished: {result.OutputPaths.Count} export(s), {result.Failures.Count} rejected."
                : $"Finished: {result.OutputPaths.Count} export(s) saved to {OutputPath}.";
        }
        catch (Exception ex)
        {
            ProgressLabel = "Conversion failed";
            StatusText = $"Conversion failed: {ex.Message}";
            LogText = ex.Message;
            PresentConversionFailure(new[] { ex.Message });
        }
        finally
        {
            IsBusy = false;
        }
    }

    [ObservableProperty] private bool _showConversionWarning;
    [ObservableProperty] private string _failureSummary = "";
    [ObservableProperty] private string _failureAdvice = "";
    [ObservableProperty] private string _failureDetails = "";
    [ObservableProperty] private bool _hasSuggestedOptions;
    private ConversionRecovery _recovery = new("", false, false, false, false);

    private void PresentConversionFailure(IReadOnlyList<string> failures, int exported = 0)
    {
        ShowResultCard = false;
        _recovery = ConversionFailureAdvice.For(failures, Direction, StrictSync, Approximate, IncludeExternalAssets, IncludeMsd);
        FailureSummary = exported > 0
            ? $"{failures.Count} conversion(s) failed. {exported} export(s) were saved successfully."
            : "Conversion could not be completed.";
        FailureAdvice = _recovery.Advice;
        FailureDetails = string.Join(Environment.NewLine + Environment.NewLine, failures.Distinct());
        HasSuggestedOptions = _recovery.DisableStrictSync || _recovery.EnableApproximation || _recovery.EnableExternalAssets || _recovery.DisableMsd;
        ShowConversionWarning = true;
    }

    [RelayCommand]
    private void ApplySuggestedOptions()
    {
        if (_recovery.DisableStrictSync) StrictSync = false;
        if (_recovery.EnableApproximation) Approximate = true;
        if (_recovery.EnableExternalAssets) IncludeExternalAssets = true;
        if (_recovery.DisableMsd) IncludeMsd = false;
        ShowConversionWarning = false;
        StatusText = "Suggested options applied. Review your settings, then export again.";
    }

    [RelayCommand]
    private void DismissConversionWarning() => ShowConversionWarning = false;

    [RelayCommand]
    private async Task OpenOutputFolderAsync()
    {
        if (_resultDirection == ConversionDirection.SmToOsu)
        {
            IsBusy = true;
            try
            {
                var candidates = _resultPaths.Where(path => !_sentPackages.Contains(path) && File.Exists(path)).ToList();
                var songs = _songsDir;
                var sent = await Task.Run(() => candidates
                    .Where(path => OsuImport.SendPackCopy(path, songs, useFileAssociation: true)).ToList());
                foreach (var path in sent) _sentPackages.Add(path);
                StatusText = sent.Count > 0
                    ? $"Opened {sent.Count} package(s) in osu!."
                    : "Could not open osu!. Check your osu! folder or .osz file association.";
            }
            finally
            {
                IsBusy = false;
            }
        }
        else if (!ShellHelper.OpenFolder(_lastOutputFolder))
            StatusText = "The export folder is no longer available.";
    }

    [RelayCommand]
    private void ShowCollectionFiles()
    {
        if (ShellHelper.OpenFolder(_lastOutputFolder))
            StatusText = "In Collection Manager, load your osu! collection and open the pack's .db file.";
        else
            StatusText = "The export folder is no longer available.";
    }

    [RelayCommand]
    private void DismissResultCard() => ShowResultCard = false;
}
