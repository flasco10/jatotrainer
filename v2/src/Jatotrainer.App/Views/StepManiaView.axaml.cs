using System.ComponentModel;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Media.Transformation;
using Jatotrainer.App.ViewModels;

namespace Jatotrainer.App.Views;

public sealed partial class StepManiaView : UserControl
{
    private StepManiaViewModel? _model;

    public StepManiaView()
    {
        InitializeComponent();
        DataContextChanged += (_, _) => BindModel();
        AttachedToVisualTree += (_, _) => BindModel();
        DetachedFromVisualTree += (_, _) =>
        {
            if (_model is not null) _model.PropertyChanged -= ModelChanged;
            _model = null;
        };
        FollowCard.RenderTransform = TransformOperations.Parse("translate(0px, 24px)");
    }

    private void ExportButton_Click(object? sender, RoutedEventArgs e) => ExportArrowOverlay.Play();

    private void BindModel()
    {
        if (_model is not null) _model.PropertyChanged -= ModelChanged;
        _model = DataContext as StepManiaViewModel;
        if (_model is not null) _model.PropertyChanged += ModelChanged;
        UpdateCard();
    }

    private void ModelChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(StepManiaViewModel.IsOsuToSm)) UpdateCard();
    }

    private void UpdateCard()
    {
        var visible = _model?.IsOsuToSm == true;
        FollowCardSlot.Height = visible ? 150 : 0;
        FollowCard.Opacity = visible ? 1 : 0;
        FollowCard.RenderTransform = TransformOperations.Parse(visible ? "translate(0px, 0px)" : "translate(0px, 24px)");
        FollowCard.IsHitTestVisible = visible;
    }
}
