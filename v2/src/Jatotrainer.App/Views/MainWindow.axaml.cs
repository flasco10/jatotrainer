using Avalonia;
using Avalonia.Controls;
using Avalonia.Platform.Storage;
using Jatotrainer.App.ViewModels;
using Jatotrainer.Core.Osu;
using Jatotrainer.Core.Models;

namespace Jatotrainer.App.Views;

public sealed partial class MainWindow : Window
{
    private async Task<(List<BeatmapInfo> Maps, List<string> Errors)?> ImportOszAsync()
    {
        var picked = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "Import osu! beatmap packages",
            AllowMultiple = true,
            FileTypeFilter = [new FilePickerFileType("osu! beatmap packages") { Patterns = ["*.osz"] }]
        });
        var paths = picked.Select(file => file.TryGetLocalPath()).OfType<string>().ToList();
        if (paths.Count == 0) return null;

        var cache = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "jatotrainer", "imports");
        return await Task.Run(() => OszImporter.Import(paths, cache));
    }

    private void MsdLayout_SizeChanged(object? sender, SizeChangedEventArgs e)
    {
        // Keep the options readable when the library leaves a narrow settings column.
        var narrow = e.NewSize.Width < 780;
        Grid.SetRow(RateMsdControls, narrow ? 1 : 0);
        Grid.SetColumn(RateMsdControls, narrow ? 0 : 1);
        Grid.SetColumnSpan(RateMsdControls, narrow ? 2 : 1);
        Grid.SetColumnSpan(DifficultyAudioOptions, narrow ? 2 : 1);
        RateMsdControls.Width = narrow ? double.NaN : 310;
        RateMsdControls.Margin = narrow ? new Thickness(0, 10, 0, 0) : new Thickness(0);
    }

    // Two settings columns need ~860 px; below that, stack them with Difficulty & Audio last (rates/LN/mirror stay on top).
    internal const double RatesTwoColumnMinWidth = 860;

    private void RatesSettings_SizeChanged(object? sender, SizeChangedEventArgs e)
    {
        var twoColumns = e.NewSize.Width >= RatesTwoColumnMinWidth;
        Grid.SetColumnSpan(RatesSettingsMain, twoColumns ? 1 : 2);
        RatesSettingsMain.Margin = twoColumns ? new Thickness(0, 0, 5, 0) : new Thickness(0);
        Grid.SetRow(DifficultySection, twoColumns ? 0 : 1);
        Grid.SetColumn(DifficultySection, twoColumns ? 1 : 0);
        Grid.SetColumnSpan(DifficultySection, twoColumns ? 1 : 2);
        DifficultySection.Margin = twoColumns ? new Thickness(5, 0, 0, 0) : new Thickness(0, 10, 0, 0);
    }

    private void BaseMsdPreset_SelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (sender is ListBox list && list.SelectedItem is string format && DataContext is MainViewModel vm)
        {
            vm.BaseMsdFormat = format;
            list.SelectedItem = null;
            BaseMsdPresetButton.Flyout?.Hide();
        }
    }

    private readonly MainViewModel _vm;
    private CompactWindow? _compactWindow;

    public MainWindow() : this(new MainViewModel())
    {
    }

    // Open roomier than the 1240x880 fallback in the XAML: up to 1560x1000, but at most 92% of the screen's
    // work area (taskbar excluded) and never below the minimum size, centred.
    private void FitToScreen()
    {
        var screen = Screens.Primary;
        if (screen is null)
            return;
        var area = screen.WorkingArea;
        var scale = screen.Scaling;
        Width = Math.Max(MinWidth, Math.Min(1560, area.Width / scale * 0.92));
        Height = Math.Max(MinHeight, Math.Min(1000, area.Height / scale * 0.92));
        Position = new PixelPoint(area.X + (int)((area.Width - Width * scale) / 2),
                                  area.Y + (int)((area.Height - Height * scale) / 2));
    }

    private PreviewWindow? _cardPreviewWindow;

    // One preview window for Pack / Marathon cards; previewing another card reuses it. Closing hands the preview back to Rates.
    private void OpenCardPreviewWindow()
    {
        if (_cardPreviewWindow is null)
        {
            _cardPreviewWindow = new PreviewWindow { DataContext = _vm };
            _cardPreviewWindow.Closed += (_, _) =>
            {
                _cardPreviewWindow = null;
                _vm.EndCardPreview();
            };
            _cardPreviewWindow.Show(this);
        }
        else
        {
            _cardPreviewWindow.Activate();
        }
    }

    // Reopen where it was left, but only if the title bar would land on a screen (monitors get unplugged or moved).
    private void RestoreWindow()
    {
        if (_vm.SavedWindow is not { } saved)
            return;
        var titleBar = new PixelRect(saved.X, saved.Y, 160, 40);
        if (!Screens.All.Any(s => s.WorkingArea.Intersects(titleBar)))
            return;
        Width = Math.Max(MinWidth, saved.Width);
        Height = Math.Max(MinHeight, saved.Height);
        Position = new PixelPoint(saved.X, saved.Y);
        if (saved.Maximized)
            WindowState = WindowState.Maximized;
    }

    public MainWindow(MainViewModel vm)
    {
        _vm = vm;
        DataContext = vm;
        InitializeComponent();
        FitToScreen();
        RestoreWindow();
        vm.OpenCardPreviewWindow = OpenCardPreviewWindow;
        vm.ExitForUpdate = Close;  // the installer waits for the app to close (CloseApplications), then reopens it
        SizeChanged += (_, e) => _vm.UpdateWindowWidth(e.NewSize.Width);
        Closing += (_, _) =>
        {
            if (WindowState == WindowState.Normal)
                _vm.SaveWindow(Position.X, Position.Y, (int)Width, (int)Height);
            else
                _vm.SaveWindowMaximized(WindowState == WindowState.Maximized);
        };

        vm.BrowseFolderHandler = async () =>
        {
            var picked = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions
            {
                Title = "Choose your osu!stable Songs folder",
                AllowMultiple = false
            });
            return picked.Count > 0 ? picked[0].TryGetLocalPath() : null;
        };

        vm.Marathon.BrowseImageHandler = async () =>
        {
            var picked = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
            {
                Title = "Choose a background image",
                AllowMultiple = false,
                FileTypeFilter =
                [
                    new FilePickerFileType("Images") { Patterns = ["*.png", "*.jpg", "*.jpeg", "*.bmp", "*.webp"] }
                ]
            });
            return picked.Count > 0 ? picked[0].TryGetLocalPath() : null;
        };

        vm.Pack.ImportOszHandler = vm.StepMania.ImportOszHandler = ImportOszAsync;

        vm.StepMania.BrowseFolderHandler = async () =>
        {
            var picked = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions
            {
                Title = "Choose a folder",
                AllowMultiple = false
            });
            return picked.Count > 0 ? picked[0].TryGetLocalPath() : null;
        };

        vm.StepMania.ConfirmBpmNormalizationHandler = entries =>
            IsVisible ? new BpmNormalizationWindow(entries).ShowDialog<bool>(this) : Task.FromResult(false);

        vm.StepMania.BrowseFileHandler = async isSmToOsu =>
        {
            var patterns = isSmToOsu ? new[] { "*.ssc", "*.sm" } : new[] { "*.osu" };
            var picked = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
            {
                Title = isSmToOsu ? "Choose a StepMania .sm or .ssc file" : "Choose an osu! .osu file",
                AllowMultiple = false,
                FileTypeFilter = [new FilePickerFileType("Chart files") { Patterns = patterns }]
            });
            return picked.Count > 0 ? picked[0].TryGetLocalPath() : null;
        };

        vm.EnterCompactRequested = OpenCompactWindow;
        vm.ExitCompactRequested = CloseCompactWindow;

        KeyDown += (_, e) =>
        {
            if (e.Handled || !_vm.IsRatesTab)
                return;

            // Review screen: Enter creates, Esc goes back (a focused button handles its own Enter first).
            if (_vm.IsReviewOpen)
            {
                if (e.Key == Avalonia.Input.Key.Escape)
                {
                    _vm.CancelReviewCommand.Execute(null);
                    e.Handled = true;
                    return;
                }
                if (e.Key == Avalonia.Input.Key.Enter && e.Source is not TextBox && _vm.ConfirmReviewCommand.CanExecute(null))
                {
                    _ = _vm.ConfirmReviewCommand.ExecuteAsync(null);
                    e.Handled = true;
                    return;
                }
            }

            if (!_vm.IsInlinePreviewOpen)
                return;

            if (e.Key == Avalonia.Input.Key.Space && e.Source is not TextBox and not Button)
            {
                _vm.Preview.TogglePlay();
                e.Handled = true;
            }
            else if (e.Key == Avalonia.Input.Key.F3 && e.Source is not TextBox)
            {
                _vm.Preview.AdjustNoteSpeed(-1);
                e.Handled = true;
            }
            else if (e.Key == Avalonia.Input.Key.F4 && e.Source is not TextBox)
            {
                _vm.Preview.AdjustNoteSpeed(1);
                e.Handled = true;
            }
            else if (e.Key is Avalonia.Input.Key.Left or Avalonia.Input.Key.Right && e.Source is not TextBox and not Slider)
            {
                var step = e.KeyModifiers.HasFlag(Avalonia.Input.KeyModifiers.Shift) ? 10000.0 : 2000.0;
                var delta = e.Key == Avalonia.Input.Key.Right ? step : -step;
                _vm.Preview.Seek(_vm.Preview.CurrentTimeMs + delta);
                e.Handled = true;
            }
            else if (e.Key is Avalonia.Input.Key.OemOpenBrackets or Avalonia.Input.Key.OemCloseBrackets && e.Source is not TextBox)
            {
                // [ and ] mark the section at the current position, so it can be set while the preview plays.
                if (e.Key == Avalonia.Input.Key.OemOpenBrackets)
                    _vm.Preview.SetSectionStartCommand.Execute(null);
                else
                    _vm.Preview.SetSectionEndCommand.Execute(null);
                e.Handled = true;
            }
            else if (e.Key == Avalonia.Input.Key.Home && e.Source is not TextBox and not Slider)
            {
                _vm.Preview.Restart();
                e.Handled = true;
            }
        };
    }

    private void PresetBox_SelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (sender is ListBox box && box.SelectedItem is string preset)
        {
            _vm.ApplyPresetCommand.Execute(preset);
            box.SelectedIndex = -1;  // it's a menu, so nothing stays selected
            PresetButton.Flyout?.Hide();
        }
    }

    private void OpenCompactWindow()
    {
        if (_compactWindow is not null)
            return;

        Hide();
        _compactWindow = new CompactWindow(_vm);
        _compactWindow.Closed += (_, _) =>
        {
            _compactWindow = null;
            _vm.IsCompactActive = false;
            Show();
            Activate();
        };
        _compactWindow.Show();
    }

    private void CloseCompactWindow()
    {
        _compactWindow?.Close();
    }
}
