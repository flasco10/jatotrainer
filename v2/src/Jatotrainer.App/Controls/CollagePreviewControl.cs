using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Jatotrainer.Core.Builders;

namespace Jatotrainer.App.Controls;

public sealed class CollagePreviewControl : Control
{
    public static readonly StyledProperty<IReadOnlyList<string?>?> TilePathsProperty =
        AvaloniaProperty.Register<CollagePreviewControl, IReadOnlyList<string?>?>(nameof(TilePaths));

    public static readonly StyledProperty<IReadOnlyList<CollageRect>?> RectsProperty =
        AvaloniaProperty.Register<CollagePreviewControl, IReadOnlyList<CollageRect>?>(nameof(Rects));

    public static readonly StyledProperty<IReadOnlyList<CropFocus>?> FocusesProperty =
        AvaloniaProperty.Register<CollagePreviewControl, IReadOnlyList<CropFocus>?>(nameof(Focuses));

    public static readonly StyledProperty<int> SelectedIndexProperty =
        AvaloniaProperty.Register<CollagePreviewControl, int>(nameof(SelectedIndex), -1);

    public static readonly StyledProperty<IReadOnlyList<string>?> TileLabelsProperty =
        AvaloniaProperty.Register<CollagePreviewControl, IReadOnlyList<string>?>(nameof(TileLabels));

    private readonly Dictionary<string, Bitmap?> _bitmaps = new(StringComparer.OrdinalIgnoreCase);
    private int _dragTileIndex = -1;
    private Point _dragStartPoint;
    private CropFocus _dragStartFocus;
    // Grabbing a tile by its title bar moves the song; grabbing the picture pans the crop.
    private int _moveFromIndex = -1;
    private int _moveTargetIndex = -1;
    private const double BarHeight = 22;

    public IReadOnlyList<string?>? TilePaths
    {
        get => GetValue(TilePathsProperty);
        set => SetValue(TilePathsProperty, value);
    }

    public IReadOnlyList<CollageRect>? Rects
    {
        get => GetValue(RectsProperty);
        set => SetValue(RectsProperty, value);
    }

    public IReadOnlyList<CropFocus>? Focuses
    {
        get => GetValue(FocusesProperty);
        set => SetValue(FocusesProperty, value);
    }

    public int SelectedIndex
    {
        get => GetValue(SelectedIndexProperty);
        set => SetValue(SelectedIndexProperty, value);
    }

    public IReadOnlyList<string>? TileLabels
    {
        get => GetValue(TileLabelsProperty);
        set => SetValue(TileLabelsProperty, value);
    }

    public event Action<int>? TileSelected;
    public event Action<int, double, double>? TileFocusDragged;
    /// <summary>A tile dragged by its title bar and dropped on another: (from, to) song positions.</summary>
    public event Action<int, int>? TileMoveRequested;

    static CollagePreviewControl()
    {
        AffectsRender<CollagePreviewControl>(
            TilePathsProperty,
            RectsProperty,
            FocusesProperty,
            SelectedIndexProperty,
            TileLabelsProperty);
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == TilePathsProperty)
            SyncBitmapCache(TilePaths);
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        ClearBitmaps();
    }

    private (double Left, double Top, double Scale) ComputeViewport(Size bounds)
    {
        var scale = Math.Max(0.05, Math.Min(bounds.Width / MarathonBuilder.CollageWidth, bounds.Height / MarathonBuilder.CollageHeight));
        var w = MarathonBuilder.CollageWidth * scale;
        var h = MarathonBuilder.CollageHeight * scale;
        return ((bounds.Width - w) * 0.5, (bounds.Height - h) * 0.5, scale);
    }

    private (int Index, bool OnBar) HitTile(Point pos)
    {
        var rects = Rects;
        if (rects is null)
            return (-1, false);
        var (left, top, scale) = ComputeViewport(Bounds.Size);
        for (var i = 0; i < rects.Count; i++)
        {
            var r = rects[i];
            var tileRect = new Rect(left + r.X * scale, top + r.Y * scale, r.Width * scale, r.Height * scale);
            if (tileRect.Contains(pos))
                return (i, pos.Y - tileRect.Y <= Math.Min(BarHeight, tileRect.Height / 2));
        }
        return (-1, false);
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
            return;

        var pos = e.GetPosition(this);
        var (i, onBar) = HitTile(pos);
        if (i < 0)
            return;

        TileSelected?.Invoke(i);
        if (onBar)
        {
            _moveFromIndex = _moveTargetIndex = i;
        }
        else
        {
            _dragTileIndex = i;
            _dragStartPoint = pos;
            var focuses = Focuses;
            _dragStartFocus = focuses is not null && i < focuses.Count ? focuses[i] : new CropFocus();
        }
        e.Pointer.Capture(this);
        e.Handled = true;
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        if (_moveFromIndex >= 0)
        {
            var target = HitTile(e.GetPosition(this)).Index;
            if (target != _moveTargetIndex)
            {
                _moveTargetIndex = target;
                InvalidateVisual();
            }
            e.Handled = true;
            return;
        }
        if (_dragTileIndex < 0)
        {
            // Show what a press would do here: move (title bar) or pan (picture).
            var (hover, onBar) = HitTile(e.GetPosition(this));
            Cursor = hover < 0 ? Cursor.Default : onBar ? MoveCursor : PanCursor;
            return;
        }

        var rects = Rects;
        if (rects is null || _dragTileIndex >= rects.Count)
            return;

        var (_, _, scale) = ComputeViewport(Bounds.Size);
        var r = rects[_dragTileIndex];
        var tileW = Math.Max(16.0, r.Width * scale);
        var tileH = Math.Max(16.0, r.Height * scale);

        var pos = e.GetPosition(this);
        var dx = pos.X - _dragStartPoint.X;
        var dy = pos.Y - _dragStartPoint.Y;

        var sensitivity = 1.0 / Math.Max(1.0, _dragStartFocus.Zoom);
        var fx = Math.Clamp(_dragStartFocus.Fx - (dx / tileW) * sensitivity, 0.0, 1.0);
        var fy = Math.Clamp(_dragStartFocus.Fy - (dy / tileH) * sensitivity, 0.0, 1.0);
        TileFocusDragged?.Invoke(_dragTileIndex, fx, fy);
        e.Handled = true;
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        if (_moveFromIndex >= 0)
        {
            var (from, to) = (_moveFromIndex, _moveTargetIndex);
            _moveFromIndex = _moveTargetIndex = -1;
            e.Pointer.Capture(null);
            e.Handled = true;
            InvalidateVisual();
            if (to >= 0 && to != from)
                TileMoveRequested?.Invoke(from, to);
            return;
        }
        if (_dragTileIndex >= 0)
        {
            _dragTileIndex = -1;
            e.Pointer.Capture(null);
            e.Handled = true;
        }
    }

    public override void Render(DrawingContext context)
    {
        var bounds = Bounds;
        if (bounds.Width <= 2 || bounds.Height <= 2)
            return;

        context.FillRectangle(OuterBgBrush, new Rect(0, 0, bounds.Width, bounds.Height));

        var (left, top, scale) = ComputeViewport(bounds.Size);
        var canvasRect = new Rect(
            left,
            top,
            MarathonBuilder.CollageWidth * scale,
            MarathonBuilder.CollageHeight * scale);
        context.FillRectangle(Brushes.Black, canvasRect);

        var rects = Rects;
        if (rects is null || rects.Count == 0)
        {
            var prompt = new FormattedText(
                "Add 2+ charts to preview the 1920×1080 collage",
                CultureInfo.InvariantCulture,
                FlowDirection.LeftToRight,
                new Typeface("Poppins", FontStyle.Normal, FontWeight.Medium),
                12.5,
                MutedBrush);
            context.DrawText(prompt, new Point((bounds.Width - prompt.Width) * 0.5, (bounds.Height - prompt.Height) * 0.5));
            return;
        }

        var paths = TilePaths;
        var focuses = Focuses;
        var labels = TileLabels;

        using (context.PushClip(canvasRect))
        {
            for (var i = 0; i < rects.Count; i++)
            {
                var r = rects[i];
                var dest = new Rect(left + r.X * scale, top + r.Y * scale, Math.Max(1, r.Width * scale), Math.Max(1, r.Height * scale));
                var path = paths is not null && i < paths.Count ? paths[i] : null;
                var focus = focuses is not null && i < focuses.Count ? focuses[i] : new CropFocus();

                if (!string.IsNullOrWhiteSpace(path) &&
                    _bitmaps.TryGetValue(path, out var bmp) &&
                    bmp is not null &&
                    bmp.PixelSize.Width > 0 && bmp.PixelSize.Height > 0)
                {
                    var (cl, ct, cw, ch) = MarathonBuilder.ComputeCropBox(
                        bmp.PixelSize.Width, bmp.PixelSize.Height, r.Width, r.Height, focus);
                    var src = new Rect(cl, ct, cw, ch);
                    using (context.PushClip(dest))
                    {
                        context.DrawImage(bmp, src, dest);
                    }
                }
                else
                {
                    context.FillRectangle(MissingTileBrush, dest);
                }

                var labelText = labels is not null && i < labels.Count ? labels[i] : $"{i + 1}";
                var ft = new FormattedText(
                    labelText,
                    CultureInfo.InvariantCulture,
                    FlowDirection.LeftToRight,
                    new Typeface("Poppins", FontStyle.Normal, FontWeight.SemiBold),
                    10.5,
                    Brushes.White);
                // Full-width title bar = the move handle (drag it onto another tile to reorder).
                var bar = new Rect(dest.X, dest.Y, dest.Width, Math.Min(BarHeight, dest.Height / 2));
                context.FillRectangle(BadgeBgBrush, bar);
                using (context.PushClip(bar))
                    context.DrawText(ft, new Point(bar.X + 6, bar.Y + (bar.Height - ft.Height) / 2));

                if (i == _moveFromIndex)
                    context.FillRectangle(MovingTileBrush, dest);  // the tile being moved, dimmed
                if (_moveFromIndex >= 0 && i == _moveTargetIndex && i != _moveFromIndex)
                    context.DrawRectangle(null, MoveTargetPen, dest.Deflate(1.5));
                else if (i == SelectedIndex)
                    context.DrawRectangle(null, SelectedTilePen, dest.Deflate(1.0));
            }
        }
    }

    private void SyncBitmapCache(IReadOnlyList<string?>? paths)
    {
        var active = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (paths is not null)
        {
            foreach (var p in paths)
            {
                if (!string.IsNullOrWhiteSpace(p))
                    active.Add(p);
            }
        }

        foreach (var stale in _bitmaps.Keys.Where(k => !active.Contains(k)).ToList())
        {
            _bitmaps[stale]?.Dispose();
            _bitmaps.Remove(stale);
        }

        foreach (var path in active)
        {
            if (_bitmaps.ContainsKey(path))
                continue;
            try
            {
                if (File.Exists(path))
                {
                    _bitmaps[path] = new Bitmap(path);
                    continue;
                }
            }
            catch
            {
            }
            _bitmaps[path] = null;
        }
    }

    private void ClearBitmaps()
    {
        foreach (var bmp in _bitmaps.Values)
            bmp?.Dispose();
        _bitmaps.Clear();
    }

    private static readonly IBrush OuterBgBrush = new SolidColorBrush(Color.FromRgb(11, 16, 27));
    private static readonly IBrush MissingTileBrush = new SolidColorBrush(Color.FromRgb(42, 47, 61));
    private static readonly IBrush BadgeBgBrush = new SolidColorBrush(Color.FromArgb(180, 15, 23, 42));
    private static readonly IBrush MutedBrush = new SolidColorBrush(Color.FromRgb(148, 163, 184));
    private static readonly Pen SelectedTilePen = new(new SolidColorBrush(Color.FromRgb(245, 165, 36)), 2.0);
    private static readonly Pen MoveTargetPen = new(new SolidColorBrush(Color.FromRgb(67, 135, 255)), 3.0);
    private static readonly IBrush MovingTileBrush = new SolidColorBrush(Color.FromArgb(140, 8, 10, 18));
    private static readonly Cursor MoveCursor = new(StandardCursorType.Hand);
    private static readonly Cursor PanCursor = new(StandardCursorType.SizeAll);
}
