using Avalonia.Controls;
using Avalonia.Input;
using Jatotrainer.App.Controls;
using Jatotrainer.App.ViewModels;
using Jatotrainer.Core.Models;

namespace Jatotrainer.App.Views;

public sealed partial class MarathonView : UserControl
{
    internal QueueDragReorder QueueDrag { get; }

    public MarathonView()
    {
        InitializeComponent();

        // Drag a card by its grip to move it; the move happens on release.
        QueueDrag = new QueueDragReorder(MarathonQueue, (from, to) =>
        {
            if (DataContext is MarathonViewModel vm)
                vm.MoveEntry(from, to);
        });

        CollagePreview.TileSelected += idx =>
        {
            if (DataContext is MarathonViewModel vm)
                vm.SelectTile(idx);
        };
        CollagePreview.TileMoveRequested += (from, to) =>
        {
            if (DataContext is MarathonViewModel vm)
                vm.MoveEntry(from, to);
        };
        CollagePreview.TileFocusDragged += (idx, fx, fy) =>
        {
            if (DataContext is MarathonViewModel vm)
                vm.UpdateTileFocus(idx, fx, fy);
        };
    }

    private void LibraryList_DoubleTapped(object? sender, TappedEventArgs e)
    {
        if (DataContext is MarathonViewModel vm && LibraryList.SelectedItem is BeatmapInfo map)
            vm.AddMap(map);
    }
}
