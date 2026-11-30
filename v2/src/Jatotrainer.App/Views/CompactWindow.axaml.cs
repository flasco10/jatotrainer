using Avalonia.Controls;
using Jatotrainer.App.ViewModels;

namespace Jatotrainer.App.Views;

public sealed partial class CompactWindow : Window
{
    public CompactWindow() : this(new MainViewModel())
    {
    }

    public CompactWindow(MainViewModel vm)
    {
        DataContext = vm;
        InitializeComponent();
    }
}
