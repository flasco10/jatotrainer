using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Jatotrainer.App.ViewModels;
using Jatotrainer.App.Views;

namespace Jatotrainer.App;

public sealed class App : Application
{
    public override void Initialize()
    {
        AvaloniaXamlLoader.Load(this);
    }

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            var vm = new MainViewModel();
            var mainWindow = new MainWindow(vm);
            desktop.MainWindow = mainWindow;
            desktop.Exit += (_, _) => vm.Dispose();
            vm.Initialize();
        }

        base.OnFrameworkInitializationCompleted();
    }
}
