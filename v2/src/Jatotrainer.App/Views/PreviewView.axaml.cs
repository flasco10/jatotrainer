using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Jatotrainer.App.ViewModels;

namespace Jatotrainer.App.Views;

public sealed partial class PreviewView : UserControl
{
    private PreviewViewModel? _vm;
    private bool _attached;
    private bool _loopActive;

    public PreviewView()
    {
        InitializeComponent();

        Playfield.SeekRequested += ms => _vm?.Seek(ms);
        Playfield.TogglePlayRequested += () => _vm?.TogglePlay();
        NpsTimeline.SeekRequested += ms => _vm?.Seek(ms);
        // The playfield draws its own background; clip it to the frame's rounded corners (14 minus the 1 px border).
        Playfield.SizeChanged += (_, e) => Playfield.Clip = new RectangleGeometry(new Rect(e.NewSize), 13, 13);

        DataContextChanged += (_, _) => AttachViewModel(DataContext as PreviewViewModel);
        AttachedToVisualTree += OnAttached;
        DetachedFromVisualTree += OnDetached;
    }

    private void AttachViewModel(PreviewViewModel? next)
    {
        if (ReferenceEquals(_vm, next))
            return;

        if (_vm is not null)
        {
            _vm.PropertyChanged -= OnVmPropertyChanged;
            _vm.UsesExternalAnimationLoop = false;
        }

        _vm = next;
        if (_vm is not null)
        {
            _vm.PropertyChanged += OnVmPropertyChanged;
            SyncAnimationLoop();
        }
    }

    private void OnAttached(object? sender, VisualTreeAttachmentEventArgs e)
    {
        _attached = true;
        SyncAnimationLoop();
    }

    private void OnDetached(object? sender, VisualTreeAttachmentEventArgs e)
    {
        _attached = false;
        _loopActive = false;
        if (_vm is not null)
            _vm.UsesExternalAnimationLoop = false;
    }

    private void OnVmPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(PreviewViewModel.IsPlaying))
            SyncAnimationLoop();
    }

    private void SyncAnimationLoop()
    {
        if (!_attached || _vm is null)
            return;

        var top = TopLevel.GetTopLevel(this);
        if (top is null)
            return;

        _vm.UsesExternalAnimationLoop = true;
        if (_vm.IsPlaying && !_loopActive)
        {
            _loopActive = true;
            top.RequestAnimationFrame(OnAnimationFrame);
        }
    }

    private void OnAnimationFrame(TimeSpan _)
    {
        if (!_attached || _vm is null || !_vm.IsPlaying)
        {
            _loopActive = false;
            return;
        }

        _vm.TickFrame();

        if (_vm.IsPlaying && TopLevel.GetTopLevel(this) is { } top)
            top.RequestAnimationFrame(OnAnimationFrame);
        else
            _loopActive = false;
    }
}
