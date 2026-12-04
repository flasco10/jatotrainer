using Avalonia.Controls;

namespace Jatotrainer.App.Views;

/// <summary>The lane order picker (dropdown, typed order, click-to-swap lanes, save). DataContext: LanesViewModel.</summary>
public sealed partial class LanesEditor : UserControl
{
    public LanesEditor() => InitializeComponent();
}
