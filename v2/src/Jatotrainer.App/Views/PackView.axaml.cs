using Avalonia.Controls;
using Avalonia.Input;
using Jatotrainer.App.Controls;
using Jatotrainer.App.ViewModels;
using Jatotrainer.Core.Models;

namespace Jatotrainer.App.Views;

public sealed partial class PackView : UserControl
{
    internal QueueDragReorder QueueDrag { get; }

    public PackView()
    {
        InitializeComponent();

        // Drag a card by its grip to move it; the move happens on release.
        QueueDrag = new QueueDragReorder(PackQueue, (from, to) =>
        {
            if (DataContext is PackViewModel vm)
                vm.MoveEntry(from, to);
        });
    }

    private void LibraryList_DoubleTapped(object? sender, TappedEventArgs e)
    {
        if (DataContext is PackViewModel vm && LibraryList.SelectedItem is BeatmapInfo map)
            vm.AddMap(map);
    }
}
