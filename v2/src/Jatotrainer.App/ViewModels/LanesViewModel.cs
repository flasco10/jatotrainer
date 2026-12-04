using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Jatotrainer.Core.Config;
using Jatotrainer.Core.Transform;

namespace Jatotrainer.App.ViewModels;

/// <summary>The player's saved lane orders, kept in the config and shared by the Rates tab and every queue card.</summary>
public sealed class LaneOrderStore
{
    private readonly List<SavedLaneOrder> _items;
    private readonly Action _save;

    public LaneOrderStore(List<SavedLaneOrder>? items = null, Action? save = null)
    {
        _items = items ?? new List<SavedLaneOrder>();
        _save = save ?? (() => { });
    }

    public event Action? Changed;
    public IReadOnlyList<SavedLaneOrder> Items => _items;
    public IEnumerable<SavedLaneOrder> ForKeys(int keys) => _items.Where(o => o.Keys == keys);
    public SavedLaneOrder? Find(int keys, string pattern) => _items.FirstOrDefault(o => o.Keys == keys && o.Pattern == pattern);

    private SavedLaneOrder? Named(int keys, string name, SavedLaneOrder? except = null) => _items.FirstOrDefault(o =>
        o != except && o.Keys == keys && string.Equals(o.Name, name, StringComparison.OrdinalIgnoreCase));

    /// <summary>Saves an order. Returns an error to show, or null when it was saved.</summary>
    public string? Add(string name, LaneOrder order)
    {
        name = name.Trim();
        if (name.Length == 0) return "Give the order a name.";
        if (Find(order.Keys, order.Pattern) is { } same) return $"Already saved as {same.Name}.";
        if (Named(order.Keys, name) is not null) return $"There's already a {order.Keys}K order named {name}.";
        _items.Add(new SavedLaneOrder { Name = name, Keys = order.Keys, Pattern = order.Pattern });
        Commit();
        return null;
    }

    public string? Rename(SavedLaneOrder item, string name)
    {
        name = name.Trim();
        if (name.Length == 0) return "Give the order a name.";
        if (Named(item.Keys, name, item) is not null) return $"There's already a {item.Keys}K order named {name}.";
        item.Name = name;
        Commit();
        return null;
    }

    public void Delete(SavedLaneOrder item)
    {
        if (_items.Remove(item)) Commit();
    }

    private void Commit()
    {
        _save();
        Changed?.Invoke();
    }
}

public enum LaneChoiceKind { Off, Preset, Saved, Custom }

/// <summary>One entry of the lanes dropdown.</summary>
public sealed record LaneChoice(string Label, LaneChoiceKind Kind, LanePreset? Preset = null, SavedLaneOrder? Saved = null)
{
    public override string ToString() => Label;
}

/// <summary>One lane in the click-to-swap diagram: shows which original column it plays.</summary>
public sealed partial class LaneCell : ObservableObject
{
    private readonly Action<LaneCell> _click;

    public LaneCell(int lane, int source, bool kept, Action<LaneCell> click)
    {
        Lane = lane;
        Source = source;
        IsKept = kept;
        _click = click;
    }

    public int Lane { get; }
    public int Source { get; }
    public string Text => (Source + 1).ToString();
    public bool IsMoved => Source != Lane;
    public bool IsKept { get; }
    public string Tip => IsKept ? "The scratch column stays in place" : $"Lane {Lane + 1} plays column {Source + 1}. Click two lanes to swap them.";
    [ObservableProperty] private bool _isPicked;

    [RelayCommand]
    private void Click() => _click(this);
}

/// <summary>
/// A lane order picker: the pattern text box is the source of truth; presets and saved orders fill it, typing makes it
/// Custom (or picks the preset / saved order it matches). Used by the Rates tab and by each Pack / Marathon card.
/// </summary>
public sealed partial class LanesViewModel : ObservableObject
{
    private readonly LaneOrderStore _store;
    private readonly Random _random;
    private bool _syncing;
    private LaneCell? _picked;

    public static readonly LaneChoice OffChoice = new("Off", LaneChoiceKind.Off);
    public static readonly LaneChoice CustomChoice = new("Custom…", LaneChoiceKind.Custom);

    public LanesViewModel(LaneOrderStore store, int keys = 4, int? specialColumn = null, Random? random = null)
    {
        _store = store;
        _random = random ?? Random.Shared;
        _keys = keys;
        _specialColumn = specialColumn;
        _selectedChoice = OffChoice;
        store.Changed += RebuildChoices;
        RebuildChoices();
        Revalidate();
    }

    /// <summary>Stops following the saved list (a queue card that was removed).</summary>
    public void Detach() => _store.Changed -= RebuildChoices;

    private string PresetPattern(LanePreset preset) => LaneOrder.Preset(preset, _keys, _random, KeepColumn).Pattern;

    private void ReselectPreset(LanePreset preset)
    {
        var choice = Choices.FirstOrDefault(c => c.Preset == preset);
        if (choice is null) Select(OffChoice, "");
        else Select(choice, PresetPattern(preset));
    }

    /// <summary>Raised whenever the order that would be applied (or its validity) may have changed.</summary>
    public event Action? Changed;

    private int _keys;
    private int? _specialColumn;
    public int Keys => _keys;
    public bool HasSpecialColumn => _specialColumn is not null;

    [ObservableProperty] private bool _keepScratch = true;
    [ObservableProperty] private LaneChoice _selectedChoice;
    [ObservableProperty] private string _patternText = "";
    [ObservableProperty] private bool _randomPerRate;
    [ObservableProperty] private string _saveName = "";
    [ObservableProperty] private string _saveMessage = "";
    [ObservableProperty] private string _renameText = "";

    public ObservableCollection<LaneChoice> Choices { get; } = new();
    public ObservableCollection<LaneCell> Cells { get; } = new();

    /// <summary>Lanes need two movable columns: off on 1K (and on 2K special style with the scratch kept).</summary>
    public bool IsAvailable => _keys - (KeepColumn is not null ? 1 : 0) >= 2;
    public string UnavailableText => $"Lane orders need at least two columns to move ({_keys}K).";
    private int? KeepColumn => KeepScratch ? _specialColumn : null;

    public bool IsOff => SelectedChoice.Kind == LaneChoiceKind.Off;
    public bool IsActive => !IsOff && !IsIdentityText;
    public bool IsRandomChoice => SelectedChoice.Preset is { } p && LaneOrder.IsRandom(p);
    public bool IsSavedChoice => SelectedChoice.Kind == LaneChoiceKind.Saved;
    public bool ShowPattern => !IsOff && IsAvailable;

    /// <summary>The order to apply: null when off, unchanged (1234) or not valid for this chart.</summary>
    public LaneOrder? Order { get; private set; }
    private bool IsIdentityText { get; set; }

    /// <summary>Nothing blocks a build: off, unchanged, or a valid order for this chart's key count.</summary>
    public bool IsValid => !IsActive || Order is not null;
    [ObservableProperty] private string _error = "";
    [ObservableProperty] private string _note = "";
    public bool HasError => Error.Length > 0;
    public bool HasNote => Note.Length > 0;

    /// <summary>The pattern a draft stores; "" when off.</summary>
    public string DraftText => IsActive ? PatternText.Trim() : "";

    /// <summary>Short text for a card button: "Off", "Mirror", "Lanes 2143".</summary>
    public string Summary => !IsActive ? "Lanes: off"
        : Order is null ? "Lanes: fix order"
        : Order.IsMirror ? "Mirror"
        : SelectedChoice.Kind is LaneChoiceKind.Preset or LaneChoiceKind.Saved ? $"{SelectedChoice.Label} ({Order.Pattern})"
        : $"Lanes {Order.Pattern}";

    /// <summary>The chart changed: built-in presets are worked out again for its key count; a typed or saved order is
    /// kept (and marked when it's for another key count).</summary>
    public void SetChart(int keys, int? specialColumn)
    {
        if (keys == _keys && specialColumn == _specialColumn) return;
        _keys = keys;
        _specialColumn = specialColumn;
        OnPropertyChanged(nameof(Keys));
        OnPropertyChanged(nameof(HasSpecialColumn));
        var preset = SelectedChoice.Preset;
        var saved = SelectedChoice.Saved;
        RebuildChoices();
        if (!IsAvailable)
            Select(OffChoice, "");
        else if (preset is { } p)
            ReselectPreset(p);
        else if (saved is not null && saved.Keys == keys)
            Select(Choices.First(c => c.Saved == saved), saved.Pattern);
        else
            Revalidate();
    }

    /// <summary>Sets the order from a draft or a bulk action: "" is off, a mirror pattern picks Mirror, and so on.</summary>
    public void Load(string? pattern)
    {
        pattern = (pattern ?? "").Trim();
        if (pattern.Length == 0) { Select(OffChoice, ""); return; }
        PatternText = pattern;
        if (SelectedChoice.Kind == LaneChoiceKind.Off)  // the text matched nothing and the choice didn't move
            Select(CustomChoice, null);
    }

    /// <summary>Picks a built-in by its rule for this chart's key count. False when it does nothing on this chart.</summary>
    public bool ApplyPreset(LanePreset preset)
    {
        var choice = Choices.FirstOrDefault(c => c.Preset == preset);
        if (choice is null) return false;
        SelectedChoice = choice;
        return true;
    }

    public void TurnOff() => SelectedChoice = OffChoice;

    partial void OnKeepScratchChanged(bool value)
    {
        var preset = SelectedChoice.Preset;
        RebuildChoices();
        if (preset is { } p)
            ReselectPreset(p);
        else
            Revalidate();
    }

    partial void OnSelectedChoiceChanged(LaneChoice value)
    {
        if (_syncing || value is null) return;  // null: the dropdown's list is being rebuilt
        Select(value, value.Kind switch
        {
            LaneChoiceKind.Off => "",
            LaneChoiceKind.Saved => value.Saved!.Pattern,
            LaneChoiceKind.Preset => PresetPattern(value.Preset!.Value),
            _ => PatternText.Trim().Length > 0 ? null : LaneOrder.Identity(Math.Max(_keys, 1)).Pattern,
        });
    }

    partial void OnPatternTextChanged(string value)
    {
        if (_syncing) return;
        Revalidate();
        // Typing: pick the preset or saved order the text now matches, or Custom.
        // Parsed here too: from Off, Revalidate hasn't read the text yet.
        var typed = LaneOrder.TryParse(value, _keys, out var parsed, out _) ? parsed : null;
        var target = (typed is null ? null : Matching(typed)) ?? (IsAvailable ? CustomChoice : OffChoice);
        if (target != SelectedChoice)
        {
            _syncing = true;
            try { SelectedChoice = target; }
            finally { _syncing = false; }
            NotifyChoice();
            Revalidate();
        }
    }

    partial void OnRandomPerRateChanged(bool value) => Changed?.Invoke();

    private void Select(LaneChoice choice, string? text)
    {
        _syncing = true;
        try
        {
            if (!Choices.Contains(choice) && choice != OffChoice && choice != CustomChoice) choice = OffChoice;
            SelectedChoice = choice;
            if (text is not null) PatternText = text;
        }
        finally { _syncing = false; }
        SaveMessage = "";
        RenameText = SelectedChoice.Saved?.Name ?? "";
        NotifyChoice();
        Revalidate();
    }

    private void NotifyChoice()
    {
        OnPropertyChanged(nameof(IsOff));
        OnPropertyChanged(nameof(IsRandomChoice));
        OnPropertyChanged(nameof(IsSavedChoice));
        OnPropertyChanged(nameof(ShowPattern));
    }

    private LaneChoice? Matching(LaneOrder order)
    {
        foreach (var c in Choices)
        {
            if (c.Kind == LaneChoiceKind.Preset && !LaneOrder.IsRandom(c.Preset!.Value)
                && LaneOrder.Preset(c.Preset.Value, _keys, keepColumn: KeepColumn).Equals(order))
                return c;
            if (c.Kind == LaneChoiceKind.Saved && c.Saved!.Pattern == order.Pattern)
                return c;
        }
        return null;
    }

    private void Revalidate()
    {
        var text = PatternText;
        Order = null;
        IsIdentityText = false;
        var error = "";
        var note = "";
        if (!IsAvailable)
        {
            note = UnavailableText;
        }
        else if (!IsOff)
        {
            if (LaneOrder.TryParse(text, _keys, out var order, out var parseError))
            {
                if (order!.IsIdentity)
                {
                    IsIdentityText = true;
                    note = "This is the normal order, so lanes stay off.";
                }
                else if (KeepColumn is { } keep && order.LaneFor(keep) != keep)
                {
                    error = $"Column {keep + 1} is the scratch column: keep it in lane {keep + 1}, or untick Keep scratch column.";
                }
                else
                {
                    Order = order;
                }
            }
            else
            {
                var other = Enumerable.Range(1, LaneOrder.MaxKeys).FirstOrDefault(k => k != _keys && LaneOrder.TryParse(text, k, out _, out _));
                error = other > 0 ? $"This order is for {other}K; this chart is {_keys}K." : parseError;
            }
        }
        Error = error;
        Note = note;
        OnPropertyChanged(nameof(Order));
        OnPropertyChanged(nameof(IsActive));
        OnPropertyChanged(nameof(IsValid));
        OnPropertyChanged(nameof(HasError));
        OnPropertyChanged(nameof(HasNote));
        OnPropertyChanged(nameof(Summary));
        OnPropertyChanged(nameof(DraftText));
        OnPropertyChanged(nameof(IsAvailable));
        RebuildCells();
        SaveCommand.NotifyCanExecuteChanged();
        Changed?.Invoke();
    }

    private void RebuildChoices()
    {
        var current = SelectedChoice;
        var list = new List<LaneChoice> { OffChoice };
        if (IsAvailable)
        {
            var seen = new List<LaneOrder>();
            var movable = _keys - (KeepColumn is not null ? 1 : 0);
            foreach (var preset in Enum.GetValues<LanePreset>())
            {
                if (!LaneOrder.IsAvailable(preset, _keys, KeepColumn)) continue;
                if (LaneOrder.IsRandom(preset))
                {
                    // With two movable columns the only change is the swap, which Mirror already is.
                    if (movable <= 2) continue;
                    list.Add(new LaneChoice(LaneOrder.Label(preset), LaneChoiceKind.Preset, preset));
                    continue;
                }
                var order = LaneOrder.Preset(preset, _keys, keepColumn: KeepColumn);
                if (order.IsIdentity || seen.Contains(order)) continue;  // same pattern on this key count: shown once
                seen.Add(order);
                list.Add(new LaneChoice(LaneOrder.Label(preset), LaneChoiceKind.Preset, preset));
            }
            list.AddRange(_store.ForKeys(_keys).Select(s => new LaneChoice($"★ {s.Name}", LaneChoiceKind.Saved, Saved: s)));
            list.Add(CustomChoice);
        }

        _syncing = true;
        try
        {
            Choices.Clear();
            foreach (var c in list) Choices.Add(c);
            // Keep the same entry selected (records compare by value, so a renamed saved order needs its reference).
            SelectedChoice = list.FirstOrDefault(c => c == current)
                ?? list.FirstOrDefault(c => c.Saved is not null && c.Saved == current.Saved)
                ?? list.FirstOrDefault(c => c.Preset is not null && c.Preset == current.Preset)
                ?? (current.Kind == LaneChoiceKind.Off || !IsAvailable ? OffChoice : CustomChoice);
        }
        finally { _syncing = false; }
        RenameText = SelectedChoice.Saved?.Name ?? "";
        NotifyChoice();
    }

    private void RebuildCells()
    {
        _picked = null;
        Cells.Clear();
        if (!IsAvailable || IsOff) return;
        var order = Order ?? LaneOrder.Identity(_keys);
        for (var lane = 0; lane < order.Keys; lane++)
            Cells.Add(new LaneCell(lane, order.Sources[lane], lane == KeepColumn, OnCellClicked));
    }

    private void OnCellClicked(LaneCell cell)
    {
        if (cell.IsKept) return;
        if (_picked is null)
        {
            _picked = cell;
            cell.IsPicked = true;
            return;
        }
        if (_picked == cell)
        {
            cell.IsPicked = false;
            _picked = null;
            return;
        }
        var sources = Cells.Select(c => c.Source).ToArray();
        (sources[_picked.Lane], sources[cell.Lane]) = (sources[cell.Lane], sources[_picked.Lane]);
        PatternText = LaneOrder.FromSources(sources).Pattern;  // goes through the same path as typing
    }

    [RelayCommand]
    private void Reroll()
    {
        if (SelectedChoice.Preset is { } p && LaneOrder.IsRandom(p))
        {
            Select(SelectedChoice, PresetPattern(p));
            if (RandomPerRate) Changed?.Invoke();
        }
    }

    /// <summary>A fresh order from the selected random preset (for "Different random per rate"); else the current one.</summary>
    public LaneOrder? NextRandom()
        => SelectedChoice.Preset is { } p && LaneOrder.IsRandom(p) && IsAvailable ? LaneOrder.Preset(p, _keys, _random, KeepColumn) : Order;

    private bool CanSave() => Order is not null;

    [RelayCommand(CanExecute = nameof(CanSave))]
    private void Save()
    {
        if (Order is not { } order) return;
        var preset = Choices.FirstOrDefault(c => c.Kind == LaneChoiceKind.Preset && !LaneOrder.IsRandom(c.Preset!.Value)
            && LaneOrder.Preset(c.Preset.Value, _keys, keepColumn: KeepColumn).Equals(order));
        if (preset is not null)
        {
            SaveMessage = $"Same as {preset.Label}.";
            return;
        }
        var error = _store.Add(SaveName, order);
        if (error is not null)
        {
            SaveMessage = error;
            return;
        }
        var saved = _store.Find(order.Keys, order.Pattern)!;
        SaveName = "";
        Select(Choices.First(c => c.Saved == saved), saved.Pattern);
        SaveMessage = $"Saved as {saved.Name}.";
    }

    [RelayCommand]
    private void Rename()
    {
        if (SelectedChoice.Saved is not { } saved) return;
        SaveMessage = _store.Rename(saved, RenameText) ?? "";
    }

    [RelayCommand]
    private void Delete()
    {
        if (SelectedChoice.Saved is not { } saved) return;
        _store.Delete(saved);  // the choice list rebuilds and the order stays as Custom
        SaveMessage = $"Deleted {saved.Name}; the order stays as Custom.";
    }
}

/// <summary>"Lanes for all" on the Pack / Marathon bulk bars.</summary>
public static class LaneBulk
{
    public const string Off = "Off";
    public const string Custom = "Custom…";

    /// <summary>Off, the built-ins (each worked out per card's key count), saved orders with their key count, Custom.</summary>
    public static IReadOnlyList<string> Options(LaneOrderStore store)
        => [Off, .. Enum.GetValues<LanePreset>().Select(LaneOrder.Label), .. store.Items.Select(SavedLabel), Custom];

    private static string SavedLabel(SavedLaneOrder s) => $"★ {s.Name} ({s.Keys}K)";

    /// <summary>Sets every card it fits and says how many were skipped and why.</summary>
    public static string Apply(IReadOnlyList<LanesViewModel> cards, string? option, string? customText, LaneOrderStore store)
    {
        if (cards.Count == 0) return "Add charts first.";
        option ??= Off;
        var skipped = new List<LanesViewModel>();
        string what;
        if (option == Off)
        {
            foreach (var c in cards) c.TurnOff();
            return $"Lanes off for all {cards.Count} chart{(cards.Count == 1 ? "" : "s")}.";
        }
        if (Enum.GetValues<LanePreset>().Where(p => LaneOrder.Label(p) == option).Cast<LanePreset?>().FirstOrDefault() is { } preset)
        {
            what = option;
            foreach (var c in cards)
                if (!c.ApplyPreset(preset)) skipped.Add(c);
        }
        else if (store.Items.FirstOrDefault(s => SavedLabel(s) == option) is { } saved)
        {
            what = saved.Name;
            foreach (var c in cards)
                if (c.Keys == saved.Keys) c.Load(saved.Pattern);
                else skipped.Add(c);
        }
        else
        {
            var text = (customText ?? "").Trim();
            if (!cards.Any(c => LaneOrder.TryParse(text, c.Keys, out _, out _)))
            {
                LaneOrder.TryParse(text, cards[0].Keys, out _, out var error);
                return $"Lanes: {error}";
            }
            what = text;
            foreach (var c in cards)
                if (LaneOrder.TryParse(text, c.Keys, out _, out _)) c.Load(text);
                else skipped.Add(c);
        }

        var set = cards.Count - skipped.Count;
        if (skipped.Count == 0)
            return $"{what} set on all {cards.Count} chart{(cards.Count == 1 ? "" : "s")}.";
        var why = string.Join(", ", skipped.GroupBy(c => c.Keys).OrderBy(g => g.Key)
            .Select(g => $"{g.Count()} {(g.Count() == 1 ? "is" : "are")} {g.Key}K"));
        return $"{what} set on {set} of {cards.Count} charts; {why} and {(skipped.Count == 1 ? "was" : "were")} skipped.";
    }
}
