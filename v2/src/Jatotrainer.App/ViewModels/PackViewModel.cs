using System.Collections.ObjectModel;
using System.Diagnostics;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Jatotrainer.Core.Builders;
using Jatotrainer.Core.Config;
using Jatotrainer.Core.Osu;
using Jatotrainer.Core.Models;
using Jatotrainer.Core.Transform;

namespace Jatotrainer.App.ViewModels;

public sealed partial class PackEntryItem : ObservableObject
{
    private readonly Action<PackEntryItem> _moveUp;
    private readonly Action<PackEntryItem> _moveDown;
    private readonly Action<PackEntryItem> _remove;
    private readonly Action _onChanged;

    public PackEntryItem(
        BeatmapInfo info,
        Action<PackEntryItem> moveUp,
        Action<PackEntryItem> moveDown,
        Action<PackEntryItem> remove,
        Action onChanged,
        LaneOrderStore? laneStore = null)
    {
        Info = info;
        _isRecentImport = info.IsRecentImport;
        Lanes = new LanesViewModel(laneStore ?? new LaneOrderStore(), info.Keys, LaneOrder.SpecialColumn(info.Path));
        Lanes.Changed += onChanged;
        _moveUp = moveUp;
        _moveDown = moveDown;
        _remove = remove;
        _onChanged = onChanged;
        _diffname = $"{info.Title} [{info.Creator}]";
        _artistOverride = info.Artist;
    }

    public BeatmapInfo Info { get; }

    /// <summary>This card's lane order (Off, a built-in, a saved order or a typed one).</summary>
    public LanesViewModel Lanes { get; }

    [ObservableProperty] private int _index;
    [ObservableProperty] private bool _isRecentImport;
    [ObservableProperty] private string _ratesText = "1";
    [ObservableProperty] private string _diffname;
    [ObservableProperty] private string _artistOverride;
    [ObservableProperty] private bool _pitch = true;

    public string TitleLine => $"{Info.Artist} - {Info.Title}";
    public string MetaLine => $"{Info.Keys}K · {Info.Bpm} BPM · OD {Info.Od} · [{Info.Version}] · mapped by {Info.Creator}";

    partial void OnRatesTextChanged(string value) => _onChanged();
    partial void OnDiffnameChanged(string value) => _onChanged();
    partial void OnArtistOverrideChanged(string value) => _onChanged();
    partial void OnPitchChanged(bool value) => _onChanged();

    [RelayCommand] private void MoveUp() => _moveUp(this);
    [RelayCommand] private void MoveDown() => _moveDown(this);
    [RelayCommand] private void Remove() => _remove(this);
}

public sealed partial class PackViewModel : ObservableObject
{
    private readonly string _draftPath;
    private IReadOnlyList<BeatmapInfo> _allMaps = Array.Empty<BeatmapInfo>();
    private readonly List<BeatmapInfo> _importedMaps = [];
    private bool _addingImports;
    private bool _isImporting;
    public Func<Task<(List<BeatmapInfo> Maps, List<string> Errors)?>>? ImportOszHandler { get; set; }
    private string? _songsDir;
    private string? _ffmpegPath;
    private string? _lastOutputFolder;
    private bool _suppressDraft;
    private PackDraft? _pendingDraft;

    public ObservableCollection<PackEntryItem> Entries { get; } = new();
    public ObservableCollection<BeatmapInfo> FilteredLibrary { get; } = new();
    public IReadOnlyList<string> AudioQualityOptions => PackBuilder.AudioQualityOptions;
    public IReadOnlyList<string> KeyFilters { get; } = ["All keys", "4K", "5K", "6K", "7K", "8K", "10K"];

    [ObservableProperty] private BeatmapInfo? _selectedLibraryMap;
    [ObservableProperty] private BeatmapInfo? _globalSelectedMap;
    [ObservableProperty] private string _librarySearchText = "";
    [ObservableProperty] private string _selectedKeyFilter = "All keys";
    [ObservableProperty] private string _selectedSortOption = ChartLibrarySorter.Options[0];
    [ObservableProperty] private string _packName = "";
    [ObservableProperty] private string _creator = "";
    [ObservableProperty] private string _odText = "8";
    [ObservableProperty] private string _hpText = "5";
    [ObservableProperty] private string _selectedAudioQuality = "Original";
    [ObservableProperty] private bool _variousArtists = true;
    [ObservableProperty] private bool _includeArtistInDiffname = true;
    [ObservableProperty] private bool _backgrounds8Bit;
    [ObservableProperty] private bool _defaultPitch = true;
    [ObservableProperty] private string _bulkRatesText = "";

    [ObservableProperty] private bool _isBusy;
    [ObservableProperty] private double _progressValue;
    [ObservableProperty] private string _progressLabel = "Add charts on the left to build a pack";
    [ObservableProperty] private string _statusText = "";
    [ObservableProperty] private bool _showResultCard;
    [ObservableProperty] private string _resultTitle = "";
    [ObservableProperty] private string _resultSubtitle = "";

    [ObservableProperty] private bool _hasPendingDraft;
    [ObservableProperty] private string _pendingDraftSummary = "";

    public string BuildButtonLabel => _isImporting ? "Importing…" : IsBusy ? "Building Pack…" : $"Build Pack ({Entries.Count} chart{(Entries.Count == 1 ? "" : "s")})";
    public bool HasGlobalSelectedMap => GlobalSelectedMap is not null;
    public bool HasEntries => Entries.Count > 0;
    public bool IsQueueEmpty => Entries.Count == 0;
    // One click flips every card: on for all unless all are already on.
    public string PitchAllLabel => Entries.Count > 0 && Entries.All(e => e.Pitch) ? "Pitch off for all" : "Pitch on for all";
    public int TotalDifficulties
    {
        get
        {
            var total = 0;
            foreach (var entry in Entries)
            {
                try { total += PackBuilder.ParsePackRates(entry.RatesText).Count; }
                catch { total += 1; }
            }
            return total;
        }
    }
    public string SummaryLine => Entries.Count == 0
        ? "No charts queued yet"
        : $"{Entries.Count} chart{(Entries.Count == 1 ? "" : "s")} · {TotalDifficulties} output difficult{(TotalDifficulties == 1 ? "y" : "ies")}";
    public string OutputFolderPreview => string.IsNullOrWhiteSpace(PackName)
        ? "Various Artists - (enter pack name)"
        : $"Various Artists - {PackName.Trim()}";
    public string GlobalSelectedChipText => GlobalSelectedMap is { } m ? $"+ From osu!: {m.Title} [{m.Version}]" : "";
    public string GlobalSelectedTooltip => GlobalSelectedMap is { } m
        ? $"Add {m.ArtistTitle} [{m.Version}]"
        : "Select a chart in the Rates tab first";

    public Action? OnBuildCompleted { get; set; }
    /// <summary>Set by the main view model: preview a chart at the given rates and pitch.</summary>
    public Action<BeatmapInfo, List<double>, bool, MirrorRange?>? PreviewRequested { get; set; }

    [RelayCommand]
    private void PreviewEntry(PackEntryItem item)
        => PreviewRequested?.Invoke(item.Info, RateBuilder.SplitRates(item.RatesText, allowOriginal: true).Rates, item.Pitch,
            item.Lanes.Order is { } order ? new MirrorRange(Order: order) : null);

    private LaneOrderStore _laneStore = new();
    /// <summary>The saved lane orders (set by the main view model, shared with the Rates tab).</summary>
    public LaneOrderStore LaneStore
    {
        get => _laneStore;
        set
        {
            _laneStore.Changed -= OnLaneStoreChanged;
            _laneStore = value;
            _laneStore.Changed += OnLaneStoreChanged;
            OnLaneStoreChanged();
        }
    }
    public IReadOnlyList<string> BulkLaneOptions => LaneBulk.Options(LaneStore);
    [ObservableProperty] private string _selectedBulkLane = LaneBulk.Off;
    [ObservableProperty] private string _bulkLanesText = "";
    public bool IsBulkLaneCustom => SelectedBulkLane == LaneBulk.Custom;
    partial void OnSelectedBulkLaneChanged(string value) => OnPropertyChanged(nameof(IsBulkLaneCustom));

    private void OnLaneStoreChanged()
    {
        var keep = SelectedBulkLane;
        OnPropertyChanged(nameof(BulkLaneOptions));
        SelectedBulkLane = BulkLaneOptions.Contains(keep) ? keep : LaneBulk.Off;
    }

    [RelayCommand]
    private void ApplyLanesToAll()
        => StatusText = LaneBulk.Apply(Entries.Select(e => e.Lanes).ToList(), SelectedBulkLane, BulkLanesText, LaneStore);

    /// <summary>A card whose typed lane order doesn't fit its chart (wrong key count or a typo) blocks the build.</summary>
    private string? LanesProblem()
        => Entries.FirstOrDefault(e => !e.Lanes.IsValid) is { } bad
            ? $"Fix the lanes on {bad.Info.Title} [{bad.Info.Version}]: {bad.Lanes.Error}"
            : null;

    public PackViewModel(string? draftPath = null)
    {
        _draftPath = draftPath ?? DraftStore.DraftPath(ConfigStore.ConfigPath, "pack");
        Entries.CollectionChanged += (_, _) =>
        {
            if (_addingImports) return;
            RenumberEntries();
            NotifyQueueSummary();
            BuildPackCommand.NotifyCanExecuteChanged();
        };

        var draft = DraftStore.LoadDraft<PackDraft>(_draftPath);
        if (draft is { Entries.Count: > 0 })
        {
            _pendingDraft = draft;
            PendingDraftSummary = $"Saved draft: {DraftStore.DraftSummary(draft.Name, draft.Entries.Count)}";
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
    partial void OnPackNameChanged(string value)
    {
        OnPropertyChanged(nameof(OutputFolderPreview));
        SaveDraftNow();
    }
    partial void OnCreatorChanged(string value) => SaveDraftNow();
    partial void OnOdTextChanged(string value) => SaveDraftNow();
    partial void OnHpTextChanged(string value) => SaveDraftNow();
    partial void OnSelectedAudioQualityChanged(string value) => SaveDraftNow();
    partial void OnVariousArtistsChanged(bool value) => SaveDraftNow();
    partial void OnIncludeArtistInDiffnameChanged(bool value) => SaveDraftNow();
    partial void OnBackgrounds8BitChanged(bool value) => SaveDraftNow();
    partial void OnDefaultPitchChanged(bool value) => SaveDraftNow();

    partial void OnIsBusyChanged(bool value)
    {
        OnPropertyChanged(nameof(BuildButtonLabel));
        BuildPackCommand.NotifyCanExecuteChanged();
        ImportOszCommand.NotifyCanExecuteChanged();
    }

    private void RefreshLibraryFilter()
    {
        var query = (LibrarySearchText ?? "").Trim();
        var keyTarget = SelectedKeyFilter != "All keys" && int.TryParse(SelectedKeyFilter.TrimEnd('K'), out var k)
            ? k
            : (int?)null;

        var importedPaths = _importedMaps.Select(map => map.Path).ToHashSet(StringComparer.OrdinalIgnoreCase);
        IEnumerable<BeatmapInfo> imports = _importedMaps;
        IEnumerable<BeatmapInfo> src = _allMaps.Where(m => !m.Generated && !importedPaths.Contains(m.Path));
        if (keyTarget is { } kt)
        {
            src = src.Where(m => m.Keys == kt);
            imports = imports.Where(m => m.Keys == kt);
        }

        if (!string.IsNullOrEmpty(query))
        {
            var terms = query.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            src = src.Where(m => terms.All(t => m.SearchHaystack.Contains(t, StringComparison.OrdinalIgnoreCase)));
            imports = imports.Where(m => terms.All(t => m.SearchHaystack.Contains(t, StringComparison.OrdinalIgnoreCase)));
        }

        if (SelectedSortOption != ChartLibrarySorter.Options[0])
            src = ChartLibrarySorter.Apply(src, SelectedSortOption);

        FilteredLibrary.Clear();
        foreach (var map in imports.Concat(src.Take(250)))
            FilteredLibrary.Add(map);
    }

    private void NotifyQueueSummary()
    {
        OnPropertyChanged(nameof(BuildButtonLabel));
        OnPropertyChanged(nameof(HasEntries));
        OnPropertyChanged(nameof(IsQueueEmpty));
        OnPropertyChanged(nameof(TotalDifficulties));
        OnPropertyChanged(nameof(SummaryLine));
        OnPropertyChanged(nameof(PitchAllLabel));
        if (!IsBusy)
            ProgressLabel = Entries.Count == 0 ? "Add charts on the left to build a pack" : $"Ready · {SummaryLine}";
    }

    private void OnEntryEdited()
    {
        if (_addingImports) return;
        NotifyQueueSummary();
        SaveDraftNow();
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

    private PackEntryItem CreateEntry(BeatmapInfo map) =>
        new(map, MoveUp, MoveDown, RemoveItem, OnEntryEdited, LaneStore) { Pitch = DefaultPitch };

    private bool CanImportOsz() => !IsBusy;

    [RelayCommand(CanExecute = nameof(CanImportOsz))]
    private async Task ImportOszAsync()
    {
        if (ImportOszHandler is null) return;

        _isImporting = true;
        IsBusy = true;
        try
        {
            if (await ImportOszHandler() is not { } imported) return;

            var paths = imported.Maps.Select(map => map.Path).ToHashSet(StringComparer.OrdinalIgnoreCase);
            _importedMaps.RemoveAll(map => paths.Contains(map.Path));
            _importedMaps.InsertRange(0, imported.Maps);

            var queued = Entries.Select(item => item.Info.Path).ToHashSet(StringComparer.OrdinalIgnoreCase);
            foreach (var item in Entries.Where(item => paths.Contains(item.Info.Path)))
                item.IsRecentImport = true;
            _addingImports = true;
            try
            {
                var index = 0;
                foreach (var map in imported.Maps.Where(map => queued.Add(map.Path)))
                    Entries.Insert(index++, CreateEntry(map));
            }
            finally { _addingImports = false; }

            if (string.IsNullOrWhiteSpace(Creator) && imported.Maps.FirstOrDefault(map => map.Creator != "?") is { } first)
                Creator = first.Creator;
            LibrarySearchText = "";
            SelectedKeyFilter = "All keys";
            RefreshLibraryFilter();
            RenumberEntries();
            NotifyQueueSummary();
            StatusText = imported.Errors.Count == 0
                ? $"Imported {imported.Maps.Count} difficulties."
                : $"Imported {imported.Maps.Count} difficulties. {string.Join(" ", imported.Errors)}";
            SaveDraftNow();
        }
        catch (Exception ex)
        {
            StatusText = $"Import failed: {ex.Message}";
        }
        finally
        {
            _isImporting = false;
            IsBusy = false;
            NotifyQueueSummary();
        }
    }

    public void AddMap(BeatmapInfo map)
    {
        Entries.Add(CreateEntry(map));
        if (string.IsNullOrWhiteSpace(Creator) && !string.IsNullOrWhiteSpace(map.Creator) && map.Creator != "?")
            Creator = map.Creator;
        StatusText = $"Added {map.Artist} - {map.Title} [{map.Version}].";
        SaveDraftNow();
    }

    private void MoveUp(PackEntryItem item)
    {
        var idx = Entries.IndexOf(item);
        if (idx > 0)
        {
            Entries.Move(idx, idx - 1);
            SaveDraftNow();
        }
    }

    private void MoveDown(PackEntryItem item)
    {
        var idx = Entries.IndexOf(item);
        if (idx >= 0 && idx < Entries.Count - 1)
        {
            Entries.Move(idx, idx + 1);
            SaveDraftNow();
        }
    }

    /// <summary>A queue card dragged to another position (the rest shift along).</summary>
    public void MoveEntry(int from, int to)
    {
        if (from == to || from < 0 || to < 0 || from >= Entries.Count || to >= Entries.Count)
            return;
        Entries.Move(from, to);
        SaveDraftNow();
    }

    // Same rates for every chart instead of typing them into each card.
    [RelayCommand]
    private void ApplyRatesToAll()
    {
        var text = (BulkRatesText ?? "").Trim();
        try
        {
            if (PackBuilder.ParsePackRates(text).Count == 0)
                throw new ArgumentException("Type the rates first, e.g. 1, 1.1, 1.2.");
        }
        catch (ArgumentException ex)
        {
            StatusText = ex.Message;
            return;
        }
        foreach (var e in Entries)
            e.RatesText = text;
        StatusText = $"Set rates {text} on all {Entries.Count} charts.";
    }

    [RelayCommand]
    private void TogglePitchAll()
    {
        var on = !Entries.All(e => e.Pitch);
        foreach (var e in Entries)
            e.Pitch = on;
    }

    private void RemoveItem(PackEntryItem item)
    {
        if (Entries.Remove(item))
        {
            item.Lanes.Detach();
            SaveDraftNow();
        }
    }

    [RelayCommand]
    private void ClearQueue()
    {
        foreach (var e in Entries) e.Lanes.Detach();
        Entries.Clear();
        DraftStore.ClearDraft(_draftPath);
        StatusText = "Cleared pack queue.";
    }

    private void RenumberEntries()
    {
        for (var i = 0; i < Entries.Count; i++)
            Entries[i].Index = i + 1;
    }

    [RelayCommand]
    private void ResumeDraft()
    {
        if (_pendingDraft is null)
            return;

        _suppressDraft = true;
        try
        {
            var d = _pendingDraft;
            PackName = d.Name;
            Creator = d.Creator;
            OdText = d.Od;
            HpText = d.Hp;
            if (AudioQualityOptions.Contains(d.AudioQuality))
                SelectedAudioQuality = d.AudioQuality;
            VariousArtists = d.VariousArtists;
            IncludeArtistInDiffname = d.IncludeArtistInDiffname;
            Backgrounds8Bit = d.Backgrounds8Bit;
            DefaultPitch = d.Pitch;

            Entries.Clear();
            var byPath = _allMaps.ToDictionary(m => m.Path, StringComparer.OrdinalIgnoreCase);
            foreach (var e in d.Entries)
            {
                if (!byPath.TryGetValue(e.Path, out var info))
                {
                    if (!File.Exists(e.Path))
                        continue;
                    info = Core.Osu.OsuFile.ReadHeaderInfo(e.Path);
                    if (info is null)
                        continue;
                }
                var item = new PackEntryItem(info, MoveUp, MoveDown, RemoveItem, SaveDraftNow, LaneStore)
                {
                    RatesText = string.IsNullOrWhiteSpace(e.Rates) ? "1" : e.Rates,
                    Diffname = string.IsNullOrWhiteSpace(e.Diffname) ? $"{info.Title} [{info.Creator}]" : e.Diffname,
                    ArtistOverride = string.IsNullOrWhiteSpace(e.Artist) ? info.Artist : e.Artist,
                    Pitch = e.Pitch,
                };
                // Older drafts only have the Mirror switch.
                item.Lanes.Load(e.Lanes ?? (e.Mirror && info.Keys >= 2 ? LaneOrder.Mirror(info.Keys).Pattern : ""));
                Entries.Add(item);
            }
            HasPendingDraft = false;
            _pendingDraft = null;
            StatusText = $"Restored pack draft ({Entries.Count} charts).";
        }
        finally
        {
            _suppressDraft = false;
        }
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
        if (_suppressDraft)
            return;

        if (Entries.Count == 0)
        {
            DraftStore.ClearDraft(_draftPath);
            return;
        }

        var draft = new PackDraft
        {
            Name = PackName,
            Creator = Creator,
            Od = OdText,
            Hp = HpText,
            AudioQuality = SelectedAudioQuality,
            VariousArtists = VariousArtists,
            IncludeArtistInDiffname = IncludeArtistInDiffname,
            Backgrounds8Bit = Backgrounds8Bit,
            Pitch = DefaultPitch,
            Entries = Entries.Select(e => new PackDraftEntry
            {
                Path = e.Info.Path,
                Rates = e.RatesText,
                Diffname = e.Diffname,
                Artist = e.ArtistOverride,
                Pitch = e.Pitch,
                Mirror = e.Lanes.Order?.IsMirror == true,
                Lanes = e.Lanes.DraftText
            }).ToList()
        };
        DraftStore.SaveDraft(_draftPath, draft);
    }

    private bool CanBuild() => !IsBusy && Entries.Count > 0;

    [RelayCommand(CanExecute = nameof(CanBuild))]
    private async Task BuildPackAsync()
    {
        if (string.IsNullOrWhiteSpace(_songsDir) || !Directory.Exists(_songsDir))
        {
            StatusText = "Choose your osu! Songs folder first.";
            return;
        }

        if (LanesProblem() is { } lanesProblem)
        {
            StatusText = lanesProblem;
            return;
        }

        IsBusy = true;
        ShowResultCard = false;
        ProgressValue = 0;
        ProgressLabel = "Validating pack settings…";
        StatusText = "Building pack…";

        try
        {
            var charts = Entries.Select(e =>
            {
                var rates = PackBuilder.ParsePackRates(e.RatesText);
                return new PackChartEntry
                {
                    OsuPath = e.Info.Path,
                    Title = e.Info.Title,
                    Artist = e.Info.Artist,
                    Creator = e.Info.Creator,
                    Rates = rates,
                    Diffname = e.Diffname.Trim(),
                    ArtistOverride = e.ArtistOverride.Trim(),
                    PitchOverride = e.Pitch,
                    Lanes = e.Lanes.Order
                };
            }).ToList();

            var req = new PackBuildRequest
            {
                SongsDir = _songsDir,
                PackName = PackName,
                Creator = Creator,
                OdText = OdText,
                HpText = HpText,
                Charts = charts,
                FfmpegPath = _ffmpegPath,
                DefaultPitch = DefaultPitch,
                VariousArtists = VariousArtists,
                AudioQuality = SelectedAudioQuality,
                Backgrounds8Bit = Backgrounds8Bit,
                IncludeArtistInDiffname = IncludeArtistInDiffname
            };

            var progress = new Progress<(double Fraction, string Message)>(p =>
            {
                ProgressValue = p.Fraction;
                ProgressLabel = $"{p.Message} · {(int)Math.Round(p.Fraction * 100)}%";
            });

            var result = await Task.Run(() => PackBuilder.BuildPackAsync(req, progress));

            _lastOutputFolder = result.DestinationFolder;
            DraftStore.ClearDraft(_draftPath);
            HasPendingDraft = false;
            ProgressValue = 1.0;
            ProgressLabel = "Pack complete · 100%";
            ResultTitle = $"Created pack with {result.ChartsCreated} difficulty file{(result.ChartsCreated == 1 ? "" : "s")}";
            var send = SendToOsu
                ? await Task.Run(() => OsuImport.SendFolder(result.DestinationFolder, _songsDir))
                : OsuSendResult.Unavailable;
            var where = OsuImport.Describe(send);
            ResultSubtitle = $"{Path.GetFileName(result.DestinationFolder)} · {where}";
            ShowResultCard = true;
            StatusText = $"Pack created at {result.DestinationFolder}. {where}.";
            OnBuildCompleted?.Invoke();
        }
        catch (Exception ex)
        {
            ProgressLabel = "Pack build failed";
            StatusText = $"Pack failed: {ex.Message}";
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
