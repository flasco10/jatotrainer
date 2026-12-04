using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;

namespace Jatotrainer.App.Controls;

/// <summary>
/// Drag a queue card by its grip (any element with the <c>draghandle</c> class) to a new position in an ItemsControl.
/// While dragging, the card under the pointer gets the <c>droptarget</c> class (styled in the view); releasing calls
/// <paramref name="move"/> with the from / to indexes. The move happens on release only: moving items mid-drag would
/// recreate the containers and drop the pointer capture.
/// </summary>
public sealed class QueueDragReorder
{
    private readonly ItemsControl _list;
    private readonly Action<int, int> _move;
    private int _from = -1;
    private Control? _target;

    public QueueDragReorder(ItemsControl list, Action<int, int> move)
    {
        _list = list;
        _move = move;
        list.AddHandler(InputElement.PointerPressedEvent, OnPressed, RoutingStrategies.Tunnel);
        list.AddHandler(InputElement.PointerMovedEvent, OnMoved, RoutingStrategies.Tunnel | RoutingStrategies.Bubble, handledEventsToo: true);
        list.AddHandler(InputElement.PointerReleasedEvent, OnReleased, RoutingStrategies.Tunnel | RoutingStrategies.Bubble, handledEventsToo: true);
        list.AddHandler(InputElement.PointerCaptureLostEvent, (_, _) => Reset(), RoutingStrategies.Bubble, handledEventsToo: true);
    }

    public bool IsDragging => _from >= 0;

    private void OnPressed(object? sender, PointerPressedEventArgs e)
    {
        if (!e.GetCurrentPoint(_list).Properties.IsLeftButtonPressed || !IsOnHandle(e.Source as Visual))
            return;
        var index = IndexAt(e.GetPosition(_list));
        if (index < 0)
            return;
        _from = index;
        e.Pointer.Capture(_list);
        e.Handled = true;
    }

    private void OnMoved(object? sender, PointerEventArgs e)
    {
        if (_from < 0)
            return;
        var index = IndexAt(e.GetPosition(_list));
        var container = index >= 0 && index != _from ? _list.ContainerFromIndex(index) : null;
        if (!ReferenceEquals(container, _target))
        {
            _target?.Classes.Remove("droptarget");
            _target = container;
            _target?.Classes.Add("droptarget");
        }
    }

    private void OnReleased(object? sender, PointerReleasedEventArgs e)
    {
        if (_from < 0)
            return;
        var from = _from;
        var to = IndexAt(e.GetPosition(_list));
        e.Pointer.Capture(null);
        Reset();
        e.Handled = true;
        if (to >= 0 && to != from)
            _move(from, to);
    }

    private void Reset()
    {
        _from = -1;
        _target?.Classes.Remove("droptarget");
        _target = null;
    }

    private static bool IsOnHandle(Visual? visual)
    {
        for (var v = visual; v is not null; v = v.GetVisualParent())
        {
            if (v is StyledElement el && el.Classes.Contains("draghandle"))
                return true;
            if (v is ItemsControl)
                return false;
        }
        return false;
    }

    /// <summary>The item whose container spans this y (above the first = 0, below the last = last).</summary>
    private int IndexAt(Point point)
    {
        var count = _list.ItemCount;
        for (var i = 0; i < count; i++)
        {
            if (_list.ContainerFromIndex(i) is not { } c || c.TranslatePoint(new Point(0, 0), _list) is not { } top)
                continue;
            if (point.Y < top.Y + c.Bounds.Height)
                return i;
        }
        return count - 1;
    }
}
