using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Jatotrainer.Core.Builders;
using Jatotrainer.Core.Config;
using Jatotrainer.Core.Models;
using Jatotrainer.Core.Osu;
using Jatotrainer.Core.Transform;

namespace Jatotrainer.App.ViewModels;

public sealed partial class MarathonEntryItem : ObservableObject
{
    private readonly Action<MarathonEntryItem> _moveUp;
    private readonly Action<MarathonEntryItem> _moveDown;
    private readonly Action<MarathonEntryItem> _remove;
    private readonly Action<MarathonEntryItem> _select;
    private readonly Action _onChanged;

    public MarathonEntryItem(
        BeatmapInfo info,
        string? originalBg,
        double baseLengthMs,
        Action<MarathonEntryItem> moveUp,
        Action<MarathonEntryItem> moveDown,
        Action<MarathonEntryItem> remove,
        Action<MarathonEntryItem> select,
        Action onChanged)
    {
        Info = info;
        OriginalBackgroundPath = originalBg;
        BaseLengthMs = baseLengthMs;
        _moveUp = moveUp;
        _moveDown = moveDown;
        _remove = remove;
        _select = select;
        _onChanged = onChanged;
    }

    public BeatmapInfo Info { get; }
    public string? OriginalBackgroundPath { get; }
    public double BaseLengthMs { get; }

    [ObservableProperty] private int _index;
    [ObservableProperty] private string _rateText = "1";
    [ObservableProperty] private bool _pitch = true;
    [ObservableProperty] private string _breakAfterText = "0";
    [ObservableProperty] private string _weightText = "Auto";
    [ObservableProperty] private string _selectedRowOption = "Auto";
    [ObservableProperty] private double _focusX = 0.5;
    [ObservableProperty] private double _focusY = 0.5;
    [ObservableProperty] private double _zoom = 1.0;
    [ObservableProperty] private string? _customBackgroundPath;
    [ObservableProperty] private bool _isSelected;

    public string? EffectiveBackgroundPath => !string.IsNullOrWhiteSpace(CustomBackgroundPath) ? CustomBackgroundPath : OriginalBackgroundPath;
    public string TitleLine => $"{Info.Artist} - {Info.Title}";
    public string MetaLine => $"{Info.Keys}K · {Info.Bpm} BPM · [{Info.Version}] · mapped by {Info.Creator}";

    partial void OnRateTextChanged(string value) => _onChanged();
    partial void OnPitchChanged(bool value) => _onChanged();
    partial void OnBreakAfterTextChanged(string value) => _onChanged();
    partial void OnWeightTextChanged(string value) => _onChanged();
    partial void OnSelectedRowOptionChanged(string value) => _onChanged();
    partial void OnFocusXChanged(double value) => _onChanged();
    partial void OnFocusYChanged(double value) => _onChanged();
    partial void OnZoomChanged(double value) => _onChanged();
    partial void OnCustomBackgroundPathChanged(string? value)
    {
        OnPropertyChanged(nameof(EffectiveBackgroundPath));
        _onChanged();
    }

    [RelayCommand] private void MoveUp() => _moveUp(this);
    [RelayCommand] private void MoveDown() => _moveDown(this);
    [RelayCommand] private void Remove() => _remove(this);
    [RelayCommand] private void Select() => _select(this);
}

public sealed partial class MarathonViewModel : ObservableObject
{
    private readonly string _draftPath = DraftStore.DraftPath(ConfigStore.ConfigPath, "marathon");
    private IReadOnlyList<BeatmapInfo> _allMaps = Array.Empty<BeatmapInfo>();
    private string? _songsDir;
    private string? _ffmpegPath;
    private string? _lastOutputFolder;
    private bool _suppressUpdates;
    private MarathonDraft? _pendingDraft;

    public ObservableCollection<MarathonEntryItem> Entries { get; } = new();
    public ObservableCollection<BeatmapInfo> FilteredLibrary { get; } = new();

    public IReadOnlyList<string> KeyFilters { get; } = ["All keys", "4K", "5K", "6K", "7K", "8K", "10K"];
    public IReadOnlyList<string> RowOptions { get; } = ["Auto", "1", "2", "3", "4"];
    public IReadOnlyList<string> PerRowOptions { get; } = ["One row", "2", "3", "4", "5", "6"];
    public IReadOnlyList<string> BitrateOptions { get; } = RateBuilder.Bitrates.Select(b => $"{b} kbps").ToList();

    [ObservableProperty] private BeatmapInfo? _selectedLibraryMap;
    [ObservableProperty] private BeatmapInfo? _globalSelectedMap;
    [ObservableProperty] private string _librarySearchText = "";
    [ObservableProperty] private string _selectedKeyFilter = "All keys";
    [ObservableProperty] private string _selectedSortOption = ChartLibrarySorter.Options[0];

    [ObservableProperty] private string _marathonName = "";
    [ObservableProperty] private string _creator = "";
    [ObservableProperty] private string _version = "Marathon";
    [ObservableProperty] private string _odText = "8";
    [ObservableProperty] private string _hpText = "5";
    [ObservableProperty] private string _selectedBitrateOption = "192 kbps";
    [ObservableProperty] private bool _trim = true;
    [ObservableProperty] private bool _stopAtLastNote;
    [ObservableProperty] private bool _sizeTilesByLength;
    [ObservableProperty] private bool _canOverwrite;  // shows the red Overwrite button after "already has this difficulty"
    private bool _overwriteNext;
    [ObservableProperty] private string _breakAllText = "";
    [ObservableProperty] private int _gap = 4;
    [ObservableProperty] private string _selectedPerRowOption = "4";

    [ObservableProperty] private IReadOnlyList<CollageRect> _collageRects = Array.Empty<CollageRect>();
    [ObservableProperty] private IReadOnlyList<string?> _collagePaths = Array.Empty<string?>();
    [ObservableProperty] private IReadOnlyList<CropFocus> _collageFocuses = Array.Empty<CropFocus>();
    [ObservableProperty] private IReadOnlyList<string> _collageLabels = Array.Empty<string>();
    [ObservableProperty] private int _selectedTileIndex = -1;
    [ObservableProperty] private MarathonEntryItem? _selectedTile;

    [ObservableProperty] private bool _isBusy;
    [ObservableProperty] private double _progressValue;
    [ObservableProperty] private string _progressLabel = "Add at least 2 maps with matching key count";
    [ObservableProperty] private string _statusText = "";
    [ObservableProperty] private bool _showResultCard;
    [ObservableProperty] private string _resultTitle = "";
    [ObservableProperty] private string _resultSubtitle = "";

    [ObservableProperty] private bool _hasPendingDraft;
    [ObservableProperty] private string _pendingDraftSummary = "";

    public bool HasGlobalSelectedMap => GlobalSelectedMap is not null;
    public bool HasSelectedTile => SelectedTile is not null;
    public bool HasNoSelectedTile => SelectedTile is null;
    public bool HasEntries => Entries.Count > 0;
    public bool IsQueueEmpty => Entries.Count == 0;
    public double SelectedTileZoom
    {
        get => SelectedTile?.Zoom ?? 1.0;
        set
        {
            if (SelectedTile is not null)
                SelectedTile.Zoom = Math.Clamp(value, 1.0, 3.0);
            OnPropertyChanged();
            OnPropertyChanged(nameof(SelectedTileZoomLabel));
        }
    }
    public string SelectedTileZoomLabel => SelectedTile is null
        ? "1.0×"
        : $"Tile {SelectedTileIndex + 1} · {SelectedTile.Zoom.ToString("0.0", CultureInfo.InvariantCulture)}×";

    // Dragging a tile keeps the same song selected but changes its position, so refresh the "Tile N" label too.
    partial void OnSelectedTileIndexChanged(int value) => OnPropertyChanged(nameof(SelectedTileZoomLabel));

    public string SummaryStatsLine
    {
        get
        {
            if (Entries.Count == 0)
                return "No songs queued yet";
            var totalMs = Entries.Sum(e =>
            {
                var r = ParseEntryRate(e.RateText);
                var brk = double.TryParse(e.BreakAfterText, NumberStyles.Float, CultureInfo.InvariantCulture, out var b) ? Math.Max(0, b) : 0.0;
                return e.BaseLengthMs / r + brk * 1000.0;
            });
            var sec = Math.Max(0, (int)Math.Round(totalMs / 1000.0));
            return $"{Entries[0].Info.Keys}K · {Entries.Count} song{(Entries.Count == 1 ? "" : "s")} · ~{sec / 60}:{sec % 60:D2} runtime";
        }
    }

    public string OutputFolderPreview => string.IsNullOrWhiteSpace(MarathonName)
        ? "Various Artists - (enter marathon name)"
        : $"Various Artists - {MarathonName.Trim()}" + (ExistingSetFolder ? " · adds a difficulty to this existing set" : "");

    // Same name as a marathon already in Songs: the build adds this difficulty to it (see MarathonBuilder).
    private bool ExistingSetFolder
    {
        get
        {
            if (string.IsNullOrWhiteSpace(MarathonName) || string.IsNullOrWhiteSpace(_songsDir))
                return false;
            // Same folder name the builder uses; computed directly so an empty Creator/OD box doesn't hide the hint.
            var folderName = RateBuilder.SafeName($"Various Artists - {MarathonName.Trim()}");
            return folderName.Length > 0 && Directory.Exists(Path.Combine(_songsDir, folderName));
        }
    }

    public string GlobalSelectedChipText => GlobalSelectedMap is { } m ? $"+ From osu!: {m.Title} [{m.Version}]" : "";
    public string GlobalSelectedTooltip => GlobalSelectedMap is { } m
        ? $"Add {m.ArtistTitle} [{m.Version}]"
        : "Select a chart in the Rates tab first";

    public string KeyMismatchWarning
    {
        get
        {
            if (Entries.Count < 2)
                return "";
            var first = Entries[0].Info.Keys;
            return Entries.Any(e => e.Info.Keys != first)
                ? $"Key mismatch detected ({string.Join(", ", Entries.Select(e => $"{e.Info.Keys}K").Distinct())}). Marathons require identical key count."
                : "";
        }
    }

    public string BuildButtonLabel => IsBusy ? "Building Marathon…" : $"Build Marathon ({Entries.Count} song{(Entries.Count == 1 ? "" : "s")})";

    public Func<Task<string?>>? BrowseImageHandler { get; set; }
    public Action? OnBuildCompleted { get; set; }
    /// <summary>Set by the main view model: preview a chart at the given rates and pitch.</summary>
    public Action<BeatmapInfo, List<double>, bool>? PreviewRequested { get; set; }

    [RelayCommand]
    private void PreviewEntry(MarathonEntryItem item)
        => PreviewRequested?.Invoke(item.Info, RateBuilder.SplitRates(item.RateText, allowOriginal: true).Rates, item.Pitch);

    public MarathonViewModel()
    {
        Entries.CollectionChanged += (_, _) =>
        {
            RenumberEntries();
            if (Entries.Count == 0)
                SelectTile(-1);
            else if (SelectedTileIndex >= Entries.Count)
                SelectTile(Entries.Count - 1);
            RebuildCollagePreview();
            NotifyQueueSummary();
            BuildMarathonCommand.NotifyCanExecuteChanged();
        };

        var draft = DraftStore.LoadDraft<MarathonDraft>(_draftPath);
        if (draft is { Entries.Count: > 0 })
        {
            _pendingDraft = draft;
            PendingDraftSummary = $"Saved draft: {DraftStore.DraftSummary(draft.Name, draft.Entries.Count, "songs")}";
            HasPendingDraft = true;
        }
    }

    /// <summary>Set by the main view model from the shared "send to osu!" setting.</summary>
    public bool SendToOsu { get; set; } = true;

    public void UpdateContext(
        string? songsDir,
        string? ffmpegPath,
        IReadOnlyList<BeatmapInfo> allMaps,
        BeatmapInfo? selectedMap)
    {
        _songsDir = songsDir;
        _ffmpegPath = ffmpegPath;
        _allMaps = allMaps;
        GlobalSelectedMap = selectedMap;
        RefreshLibraryFilter();
    }

    partial void OnGlobalSelectedMapChanged(BeatmapInfo? value)
    {
        OnPropertyChanged(nameof(HasGlobalSelectedMap));
        OnPropertyChanged(nameof(GlobalSelectedTooltip));
        OnPropertyChanged(nameof(GlobalSelectedChipText));
        AddCurrentSelectionCommand.NotifyCanExecuteChanged();
    }

    partial void OnLibrarySearchTextChanged(string value) => RefreshLibraryFilter();
    partial void OnSelectedKeyFilterChanged(string value) => RefreshLibraryFilter();
    partial void OnSelectedSortOptionChanged(string value) => RefreshLibraryFilter();

    [RelayCommand]
    private void SortBy(string column) => SelectedSortOption = ChartLibrarySorter.Toggle(SelectedSortOption, column);
    [RelayCommand]
    private async Task OverwriteMarathon()
    {
        _overwriteNext = true;
        try { await BuildMarathonAsync(); }
        finally { _overwriteNext = false; }
    }

    partial void OnMarathonNameChanged(string value)
    {
        CanOverwrite = false;
        OnPropertyChanged(nameof(OutputFolderPreview));
        SaveDraftNow();
    }
    partial void OnCreatorChanged(string value) => SaveDraftNow();
    partial void OnVersionChanged(string value)
    {
        CanOverwrite = false;  // a different difficulty name no longer clashes
        SaveDraftNow();
    }
    partial void OnOdTextChanged(string value) => SaveDraftNow();
    partial void OnHpTextChanged(string value) => SaveDraftNow();
    partial void OnSelectedBitrateOptionChanged(string value) => SaveDraftNow();
    partial void OnTrimChanged(bool value) => SaveDraftNow();
    partial void OnStopAtLastNoteChanged(bool value) => SaveDraftNow();

    partial void OnSizeTilesByLengthChanged(bool value)
    {
        RebuildCollagePreview();
        SaveDraftNow();
    }

    // One break length for every song instead of typing it into each card.
    [RelayCommand]
    private void ApplyBreakToAll()
    {
        var text = (BreakAllText ?? "").Trim().Replace(',', '.');
        if (!double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var seconds) ||
            !double.IsFinite(seconds) || seconds < 0 || seconds > 600)
        {
            StatusText = "Break for all songs must be a number of seconds from 0 to 600.";
            return;
        }
        var value = seconds.ToString("G", CultureInfo.InvariantCulture);
        foreach (var e in Entries)
            e.BreakAfterText = value;
        StatusText = $"Set a {value}s break after all {Entries.Count} songs.";
    }

    partial void OnGapChanged(int value)
    {
        RebuildCollagePreview();
        SaveDraftNow();
    }

    partial void OnSelectedPerRowOptionChanged(string value)
    {
        RebuildCollagePreview();
        SaveDraftNow();
    }

    partial void OnSelectedTileChanged(MarathonEntryItem? value)
    {
        OnPropertyChanged(nameof(HasSelectedTile));
        OnPropertyChanged(nameof(HasNoSelectedTile));
        OnPropertyChanged(nameof(SelectedTileZoom));
        OnPropertyChanged(nameof(SelectedTileZoomLabel));
    }

    partial void OnIsBusyChanged(bool value)
    {
        OnPropertyChanged(nameof(BuildButtonLabel));
        BuildMarathonCommand.NotifyCanExecuteChanged();
    }

    private void NotifyQueueSummary()
    {
        OnPropertyChanged(nameof(BuildButtonLabel));
        OnPropertyChanged(nameof(KeyMismatchWarning));
        OnPropertyChanged(nameof(HasEntries));
        OnPropertyChanged(nameof(IsQueueEmpty));
        OnPropertyChanged(nameof(SummaryStatsLine));
        if (!IsBusy)
        {
            ProgressLabel = Entries.Count < 2
                ? "Add at least 2 charts with matching key count"
                : !string.IsNullOrEmpty(KeyMismatchWarning)
                    ? "Fix key count mismatch before building"
                    : $"Ready · {SummaryStatsLine}";
        }
    }

    [RelayCommand]
    private void MatchQueueKeyCount()
    {
        if (Entries.Count > 0)
            SelectedKeyFilter = $"{Entries[0].Info.Keys}K";
    }

    private void RefreshLibraryFilter()
    {
        var query = (LibrarySearchText ?? "").Trim();
        var keyTarget = SelectedKeyFilter != "All keys" && int.TryParse(SelectedKeyFilter.TrimEnd('K'), out var k)
            ? k
            : (int?)null;

        IEnumerable<BeatmapInfo> src = _allMaps.Where(m => !m.Generated);
        if (keyTarget is { } kt)
            src = src.Where(m => m.Keys == kt);

        if (!string.IsNullOrEmpty(query))
        {
            var terms = query.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            src = src.Where(m => terms.All(t => m.SearchHaystack.Contains(t, StringComparison.OrdinalIgnoreCase)));
        }

        if (SelectedSortOption != ChartLibrarySorter.Options[0])
            src = ChartLibrarySorter.Apply(src, SelectedSortOption);

        FilteredLibrary.Clear();
        foreach (var map in src.Take(250))
            FilteredLibrary.Add(map);
    }

    [RelayCommand(CanExecute = nameof(HasGlobalSelectedMap))]
    private void AddCurrentSelection()
    {
        if (GlobalSelectedMap is not null)
            AddMap(GlobalSelectedMap);
    }

    [RelayCommand]
    private void AddHighlightedMap()
    {
        if (SelectedLibraryMap is not null)
            AddMap(SelectedLibraryMap);
    }

    public void AddMap(BeatmapInfo map)
    {
        var bg = OsuFile.FindBackgroundPath(map.Path);
        double lengthMs;
        try
        {
            lengthMs = MarathonBuilder.ChartLengthMs(map.Path, 1.0);
        }
        catch
        {
            lengthMs = 90_000.0;
        }

        var item = new MarathonEntryItem(
            map, bg, lengthMs, MoveUp, MoveDown, RemoveItem, OnEntrySelected, OnEntryModified);
        Entries.Add(item);
        SelectTile(Entries.Count - 1);
        if (string.IsNullOrWhiteSpace(Creator) && !string.IsNullOrWhiteSpace(map.Creator) && map.Creator != "?")
            Creator = map.Creator;
        StatusText = $"Added {map.Artist} - {map.Title} [{map.Version}].";
        SaveDraftNow();
    }

    private void OnEntrySelected(MarathonEntryItem item)
    {
        var idx = Entries.IndexOf(item);
        SelectTile(idx);
    }

    public void SelectTile(int index)
    {
        for (var i = 0; i < Entries.Count; i++)
            Entries[i].IsSelected = i == index;

        if (index < 0 || index >= Entries.Count)
        {
            SelectedTileIndex = -1;
            SelectedTile = null;
        }
        else
        {
            SelectedTileIndex = index;
            SelectedTile = Entries[index];
        }
    }

    public void UpdateTileFocus(int index, double fx, double fy)
    {
        if (index < 0 || index >= Entries.Count)
            return;

        _suppressUpdates = true;
        try
        {
            Entries[index].FocusX = Math.Clamp(fx, 0.0, 1.0);
            Entries[index].FocusY = Math.Clamp(fy, 0.0, 1.0);
        }
        finally
        {
            _suppressUpdates = false;
        }
        UpdateFocusesOnly();
        SaveDraftNow();
    }

    [RelayCommand]
    private async Task BrowseSelectedTileBackgroundAsync()
    {
        if (SelectedTile is null || BrowseImageHandler is null)
            return;
        var picked = await BrowseImageHandler();
        if (!string.IsNullOrWhiteSpace(picked))
            SelectedTile.CustomBackgroundPath = picked;
    }

    [RelayCommand]
    private void ResetSelectedTileBackground()
    {
        if (SelectedTile is null)
            return;
        _suppressUpdates = true;
        try
        {
            SelectedTile.CustomBackgroundPath = null;
            SelectedTile.FocusX = 0.5;
            SelectedTile.FocusY = 0.5;
            SelectedTile.Zoom = 1.0;
        }
        finally
        {
            _suppressUpdates = false;
        }
        RebuildCollagePreview();
        SaveDraftNow();
    }

    private void MoveUp(MarathonEntryItem item)
    {
        var idx = Entries.IndexOf(item);
        if (idx > 0)
        {
            Entries.Move(idx, idx - 1);
            SelectTile(idx - 1);
            SaveDraftNow();
        }
    }

    /// <summary>A collage tile dragged by its title bar onto another tile: move that song there (the rest shift along).</summary>
    public void MoveEntry(int from, int to)
    {
        if (from == to || from < 0 || to < 0 || from >= Entries.Count || to >= Entries.Count)
            return;
        Entries.Move(from, to);
        SelectTile(to);
        SaveDraftNow();
    }

    private void MoveDown(MarathonEntryItem item)
    {
        var idx = Entries.IndexOf(item);
        if (idx >= 0 && idx < Entries.Count - 1)
        {
            Entries.Move(idx, idx + 1);
            SelectTile(idx + 1);
            SaveDraftNow();
        }
    }

    private void RemoveItem(MarathonEntryItem item)
    {
        if (Entries.Remove(item))
            SaveDraftNow();
    }

    [RelayCommand]
    private void ClearQueue()
    {
        Entries.Clear();
        DraftStore.ClearDraft(_draftPath);
        StatusText = "Cleared marathon queue.";
    }

    private void RenumberEntries()
    {
        for (var i = 0; i < Entries.Count; i++)
            Entries[i].Index = i + 1;
    }

    private void OnEntryModified()
    {
        if (_suppressUpdates)
            return;
        RebuildCollagePreview();
        NotifyQueueSummary();
        SaveDraftNow();
    }

    private void UpdateFocusesOnly()
    {
        CollageFocuses = Entries.Select(e => new CropFocus(e.FocusX, e.FocusY, e.Zoom)).ToList();
    }

    private void RebuildCollagePreview()
    {
        if (Entries.Count == 0)
        {
            CollageRects = Array.Empty<CollageRect>();
            CollagePaths = Array.Empty<string?>();
            CollageFocuses = Array.Empty<CropFocus>();
            CollageLabels = Array.Empty<string>();
            return;
        }

        var lengths = Entries.Select(e =>
        {
            var r = ParseEntryRate(e.RateText);
            return Math.Max(1000.0, e.BaseLengthMs / r);
        }).ToList();

        var autoW = SizeTilesByLength ? MarathonBuilder.AutoWeights(lengths) : Enumerable.Repeat(1, lengths.Count).ToList();
        var weights = Entries.Select((e, i) =>
            double.TryParse(e.WeightText, NumberStyles.Float, CultureInfo.InvariantCulture, out var w) && w > 0
                ? w
                : (double)autoW[i]).ToList();

        var rows = Entries.Select(e =>
            int.TryParse(e.SelectedRowOption, NumberStyles.Integer, CultureInfo.InvariantCulture, out var row)
                ? (int?)row
                : null).ToList();

        int? perRow = int.TryParse(SelectedPerRowOption, NumberStyles.Integer, CultureInfo.InvariantCulture, out var pr)
            ? pr
            : null;

        CollageRects = MarathonBuilder.CollageLayout(weights, rows, MarathonBuilder.CollageWidth, MarathonBuilder.CollageHeight, Gap, perRow);
        CollagePaths = Entries.Select(e => e.EffectiveBackgroundPath).ToList();
        CollageFocuses = Entries.Select(e => new CropFocus(e.FocusX, e.FocusY, e.Zoom)).ToList();
        CollageLabels = Entries.Select((e, i) => $"{i + 1}. {e.Info.Title}").ToList();
    }

    private static double ParseEntryRate(string text)
    {
        var cleaned = (text ?? "").Trim().TrimEnd('x', 'X');
        if (double.TryParse(cleaned, NumberStyles.Float, CultureInfo.InvariantCulture, out var r) &&
            double.IsFinite(r) && r >= 0.1 && r <= 5.0)
        {
            return Math.Abs(r - 1.0) <= 1e-9 ? 1.0 : r;
        }
        return 1.0;
    }

    [RelayCommand]
    private void ResumeDraft()
    {
        if (_pendingDraft is null)
            return;

        _suppressUpdates = true;
        try
        {
            var d = _pendingDraft;
            MarathonName = d.Name;
            Creator = d.Creator;
            Version = string.IsNullOrWhiteSpace(d.Version) ? "Marathon" : d.Version;
            OdText = d.Od;
            HpText = d.Hp;
            var brStr = $"{d.Bitrate} kbps";
            if (BitrateOptions.Contains(brStr))
                SelectedBitrateOption = brStr;
            Trim = d.Trim;
            StopAtLastNote = d.StopAtLastNote;
            SizeTilesByLength = d.SizeTilesByLength;
            Gap = d.Gap;
            SelectedPerRowOption = d.PerRow is int pr ? pr.ToString(CultureInfo.InvariantCulture) : "One row";

            Entries.Clear();
            var byPath = _allMaps.ToDictionary(m => m.Path, StringComparer.OrdinalIgnoreCase);
            foreach (var e in d.Entries)
            {
                if (!byPath.TryGetValue(e.Path, out var info))
                {
                    if (!File.Exists(e.Path))
                        continue;
                    info = OsuFile.ReadHeaderInfo(e.Path);
                    if (info is null)
                        continue;
                }

                var bg = OsuFile.FindBackgroundPath(info.Path);
                double len;
                try { len = MarathonBuilder.ChartLengthMs(info.Path, 1.0); }
                catch { len = 90_000.0; }

                var item = new MarathonEntryItem(info, bg, len, MoveUp, MoveDown, RemoveItem, OnEntrySelected, OnEntryModified)
                {
                    RateText = e.Rate.ToString("G", CultureInfo.InvariantCulture),
                    Pitch = e.Pitch,
                    BreakAfterText = e.BreakAfter.ToString("G", CultureInfo.InvariantCulture),
                    WeightText = e.Weight is { } w ? w.ToString("G", CultureInfo.InvariantCulture) : "Auto",
                    SelectedRowOption = e.Row is { } row ? row.ToString(CultureInfo.InvariantCulture) : "Auto",
                    FocusX = e.FocusX,
                    FocusY = e.FocusY,
                    Zoom = e.Zoom,
                    CustomBackgroundPath = e.BackgroundPath
                };
                Entries.Add(item);
            }

            if (Entries.Count > 0)
                SelectTile(0);

            HasPendingDraft = false;
            _pendingDraft = null;
            StatusText = $"Restored marathon draft ({Entries.Count} songs).";
        }
        finally
        {
            _suppressUpdates = false;
        }
        RebuildCollagePreview();
    }

    [RelayCommand]
    private void DiscardDraft()
    {
        _pendingDraft = null;
        HasPendingDraft = false;
        DraftStore.ClearDraft(_draftPath);
    }

    private void SaveDraftNow()
    {
        if (_suppressUpdates)
            return;

        if (Entries.Count == 0)
        {
            DraftStore.ClearDraft(_draftPath);
            return;
        }

        var bitrate = int.TryParse(SelectedBitrateOption.Split(' ')[0], out var b) ? b : 192;
        int? perRow = int.TryParse(SelectedPerRowOption, NumberStyles.Integer, CultureInfo.InvariantCulture, out var pr)
            ? pr
            : null;

        var draft = new MarathonDraft
        {
            Name = MarathonName,
            Creator = Creator,
            Version = Version,
            Od = OdText,
            Hp = HpText,
            Bitrate = bitrate,
            Trim = Trim,
            StopAtLastNote = StopAtLastNote,
            SizeTilesByLength = SizeTilesByLength,
            Gap = Gap,
            PerRow = perRow,
            Entries = Entries.Select(e => new MarathonDraftEntry
            {
                Path = e.Info.Path,
                Rate = ParseEntryRate(e.RateText),
                Pitch = e.Pitch,
                BreakAfter = double.TryParse(e.BreakAfterText, NumberStyles.Float, CultureInfo.InvariantCulture, out var brk) ? brk : 0.0,
                Weight = double.TryParse(e.WeightText, NumberStyles.Float, CultureInfo.InvariantCulture, out var w) ? w : null,
                Row = int.TryParse(e.SelectedRowOption, NumberStyles.Integer, CultureInfo.InvariantCulture, out var r) ? r : null,
                FocusX = e.FocusX,
                FocusY = e.FocusY,
                Zoom = e.Zoom,
                BackgroundPath = e.CustomBackgroundPath
            }).ToList()
        };
        DraftStore.SaveDraft(_draftPath, draft);
    }

    private bool CanBuild() => !IsBusy && Entries.Count >= 2 && string.IsNullOrEmpty(KeyMismatchWarning);

    [RelayCommand(CanExecute = nameof(CanBuild))]
    private async Task BuildMarathonAsync()
    {
        if (string.IsNullOrWhiteSpace(_songsDir) || !Directory.Exists(_songsDir))
        {
            StatusText = "Choose your osu! Songs folder first.";
            return;
        }

        if (string.IsNullOrWhiteSpace(MarathonName))
        {
            StatusText = "Type a marathon name first (Marathon name, top of the settings).";
            return;
        }

        CanOverwrite = false;
        IsBusy = true;
        ShowResultCard = false;
        ProgressValue = 0;
        ProgressLabel = "Preparing marathon…";
        StatusText = "Building marathon…";

        try
        {
            var chartEntries = new List<MarathonChartEntry>(Entries.Count);
            foreach (var e in Entries)
            {
                var rateClean = e.RateText.Trim().TrimEnd('x', 'X');
                if (!double.TryParse(rateClean, NumberStyles.Float, CultureInfo.InvariantCulture, out var rate))
                    throw new ArgumentException($"Invalid rate for {e.Info.Title}: {e.RateText}");
                if (!double.TryParse(e.BreakAfterText.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var brk))
                    throw new ArgumentException($"Invalid break seconds for {e.Info.Title}: {e.BreakAfterText}");

                double? weight = double.TryParse(e.WeightText.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var w) && w > 0
                    ? w
                    : null;
                int? row = int.TryParse(e.SelectedRowOption, NumberStyles.Integer, CultureInfo.InvariantCulture, out var r)
                    ? r
                    : null;

                chartEntries.Add(new MarathonChartEntry
                {
                    OsuPath = e.Info.Path,
                    Rate = Math.Abs(rate - 1.0) <= 1e-9 ? 1.0 : rate,
                    Pitch = e.Pitch,
                    BreakAfterSeconds = brk,
                    CustomBackgroundPath = e.CustomBackgroundPath,
                    Weight = weight,
                    Row = row,
                    Focus = new CropFocus(e.FocusX, e.FocusY, e.Zoom)
                });
            }

            var bitrate = int.TryParse(SelectedBitrateOption.Split(' ')[0], out var b) ? b : 192;
            int? perRow = int.TryParse(SelectedPerRowOption, NumberStyles.Integer, CultureInfo.InvariantCulture, out var pr)
                ? pr
                : null;

            var req = new MarathonBuildRequest
            {
                SongsDir = _songsDir,
                Name = MarathonName,
                Creator = Creator,
                OdText = OdText,
                HpText = HpText,
                Entries = chartEntries,
                FfmpegPath = _ffmpegPath,
                Bitrate = bitrate,
                Version = Version,
                Gap = Gap,
                PerRow = perRow,
                Trim = Trim,
                StopAtLastNote = StopAtLastNote,
                SizeTilesByLength = SizeTilesByLength,
                Overwrite = _overwriteNext
            };

            var progress = new Progress<(double Fraction, string Message)>(p =>
            {
                ProgressValue = p.Fraction;
                ProgressLabel = $"{p.Message} · {(int)Math.Round(p.Fraction * 100)}%";
            });

            var result = await Task.Run(() => MarathonBuilder.BuildMarathonAsync(req, progress));

            _lastOutputFolder = result.DestinationFolder;
            DraftStore.ClearDraft(_draftPath);
            HasPendingDraft = false;
            ProgressValue = 1.0;
            ProgressLabel = "Marathon complete · 100%";
            ResultTitle = $"Created marathon ({Entries.Count} songs)";
            var send = SendToOsu
                ? await Task.Run(() => OsuImport.SendFolder(result.DestinationFolder, _songsDir))
                : OsuSendResult.Unavailable;
            var where = OsuImport.Describe(send);
            ResultSubtitle = $"{Path.GetFileName(result.DestinationFolder)} · {where}";
            ShowResultCard = true;
            StatusText = $"Marathon created at {result.DestinationFolder}. {where}.";
            OnPropertyChanged(nameof(OutputFolderPreview));  // the set now exists: a rebuild would add a difficulty
            OnBuildCompleted?.Invoke();
        }
        catch (DifficultyExistsException ex)
        {
            ProgressLabel = "Already built";
            StatusText = $"{ex.Message} Click Overwrite to replace it, or change the difficulty name.";
            CanOverwrite = true;
        }
        catch (Exception ex)
        {
            ProgressLabel = "Marathon build failed";
            StatusText = $"Marathon failed: {ex.Message}";
        }
        finally
        {
            IsBusy = false;
        }
    }

    [RelayCommand]
    private void OpenOutputFolder()
    {
        if (!string.IsNullOrEmpty(_lastOutputFolder) && Directory.Exists(_lastOutputFolder))
            Process.Start(new ProcessStartInfo("explorer.exe", $"\"{_lastOutputFolder}\"") { UseShellExecute = true });
    }

    [RelayCommand]
    private void DismissResultCard() => ShowResultCard = false;
}
