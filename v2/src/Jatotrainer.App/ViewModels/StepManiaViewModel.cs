using System.Collections.ObjectModel;
using System.Diagnostics;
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

    public ObservableCollection<ConversionCatalogItem> VisibleItems { get; } = new();

    [ObservableProperty] private ConversionDirection _direction = ConversionDirection.SmToOsu;
    [ObservableProperty] private string _sourcePath = "";
    [ObservableProperty] private string _outputPath = "";
    [ObservableProperty] private string _filterText = "";

    [ObservableProperty] private string _rateText = "1";
    [ObservableProperty] private bool _pitch = true;
    [ObservableProperty] private string _odText = "8";
    [ObservableProperty] private string _hpText = "5";
    [ObservableProperty] private string _meterText = "12";
    [ObservableProperty] private bool _strictSync = true;
    [ObservableProperty] private bool _approximate;
    [ObservableProperty] private bool _includeExternalAssets;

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
    public int SelectedCount => _allItems.Count(i => i.IsSelected);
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
        if (string.IsNullOrWhiteSpace(OutputPath) && !string.IsNullOrWhiteSpace(songsDir) && Directory.Exists(songsDir))
            OutputPath = songsDir;
    }

    partial void OnDirectionChanged(ConversionDirection value)
    {
        OnPropertyChanged(nameof(IsSmToOsu));
        OnPropertyChanged(nameof(IsOsuToSm));
        OnPropertyChanged(nameof(ConvertButtonLabel));
        _allItems.Clear();
        VisibleItems.Clear();
        OnPropertyChanged(nameof(IsCatalogEmpty));
        OnSelectionCountChanged();
        if (value == ConversionDirection.OsuToSm && string.IsNullOrWhiteSpace(SourcePath) && !string.IsNullOrWhiteSpace(_songsDir))
            SourcePath = _songsDir;
    }

    partial void OnFilterTextChanged(string value) => ApplyFilter();

    partial void OnIsBusyChanged(bool value)
    {
        OnPropertyChanged(nameof(ConvertButtonLabel));
        ConvertSelectedCommand.NotifyCanExecuteChanged();
        ScanSourceCommand.NotifyCanExecuteChanged();
    }

    private void OnSelectionCountChanged()
    {
        OnPropertyChanged(nameof(SelectedCount));
        OnPropertyChanged(nameof(ConvertButtonLabel));
        ConvertSelectedCommand.NotifyCanExecuteChanged();
    }

    [RelayCommand]
    private void SetDirectionSmToOsu() => Direction = ConversionDirection.SmToOsu;

    [RelayCommand]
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
        foreach (var item in _allItems)
            item.IsSelected = false;
        OnSelectionCountChanged();
    }

    private bool CanConvert() => !IsBusy && SelectedCount > 0;

    [RelayCommand(CanExecute = nameof(CanConvert))]
    private async Task ConvertSelectedAsync()
    {
        var selected = _allItems.Where(i => i.IsSelected).Select(i => i.Entry).ToList();
        if (selected.Count == 0)
            return;

        if (!double.TryParse(RateText.Trim().TrimEnd('x', 'X'), NumberStyles.Float, CultureInfo.InvariantCulture, out var rate))
        {
            StatusText = "Enter a valid numeric rate (e.g. 1, 1.15, 0.9).";
            return;
        }
        if (!double.TryParse(OdText.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var od) ||
            !double.TryParse(HpText.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var hp))
        {
            StatusText = "OD and HP must be numbers between 0 and 10.";
            return;
        }
        if (!int.TryParse(MeterText.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var meter))
        {
            StatusText = "StepMania meter must be an integer between 1 and 99.";
            return;
        }

        IsBusy = true;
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
                Rate = Math.Abs(rate - 1.0) <= 1e-9 ? 1.0 : rate,
                Pitch = Pitch,
                Od = od,
                Hp = hp,
                Meter = meter,
                StrictSync = StrictSync,
                Approximate = Approximate,
                IncludeExternalAssets = IncludeExternalAssets,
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

            _lastOutputFolder = OutputPath;
            ProgressValue = 1.0;
            ProgressLabel = "Conversion finished · 100%";

            if (result.OutputPaths.Count > 0)
            {
                ResultTitle = $"Exported {result.ConvertedCharts} chart{(result.ConvertedCharts == 1 ? "" : "s")} ({result.OutputPaths.Count} package{(result.OutputPaths.Count == 1 ? "" : "s")})";
                ResultSubtitle = result.Failures.Count > 0
                    ? $"{result.Failures.Count} rejected · see log above"
                    : OutputPath;
                // Exported .osz packages go straight to a running osu!stable (it imports each one at once).
                if (IsSmToOsu && SendToOsu && result.Failures.Count == 0 && OsuImport.IsStableRunning(_songsDir))
                {
                    var sent = result.OutputPaths.Count(p => p.EndsWith(".osz", StringComparison.OrdinalIgnoreCase)
                                                             && OsuImport.Send(p, _songsDir));
                    if (sent > 0)
                        ResultSubtitle = $"Sent {sent} package{(sent == 1 ? "" : "s")} to osu!";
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
