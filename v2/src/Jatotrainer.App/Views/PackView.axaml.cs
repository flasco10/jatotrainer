using Avalonia.Controls;
using Avalonia.Input;
using Jatotrainer.App.ViewModels;
using Jatotrainer.Core.Models;

namespace Jatotrainer.App.Views;

public sealed partial class PackView : UserControl
{
    public PackView()
    {
        InitializeComponent();
    }

    private void LibraryList_DoubleTapped(object? sender, TappedEventArgs e)
    {
        if (DataContext is PackViewModel vm && LibraryList.SelectedItem is BeatmapInfo map)
            vm.AddMap(map);
    }
}
