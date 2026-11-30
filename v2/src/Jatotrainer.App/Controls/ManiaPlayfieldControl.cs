using System.Globalization;
using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Jatotrainer.Core.Preview;
using Jatotrainer.Core.Imaging;
using SkiaSharp;

namespace Jatotrainer.App.Controls;

public sealed class ManiaPlayfieldControl : Control
{
    public static readonly StyledProperty<ChartPreviewData?> ChartProperty =
        AvaloniaProperty.Register<ManiaPlayfieldControl, ChartPreviewData?>(nameof(Chart));

    public static readonly StyledProperty<ManiaSkinConfig?> SkinProperty =
        AvaloniaProperty.Register<ManiaPlayfieldControl, ManiaSkinConfig?>(nameof(Skin));

    public static readonly StyledProperty<double> CurrentTimeMsProperty =
        AvaloniaProperty.Register<ManiaPlayfieldControl, double>(nameof(CurrentTimeMs));

    public static readonly StyledProperty<int> NoteSpeedProperty =
        AvaloniaProperty.Register<ManiaPlayfieldControl, int>(nameof(NoteSpeed), 26);

    public static readonly StyledProperty<bool> UpscrollProperty =
        AvaloniaProperty.Register<ManiaPlayfieldControl, bool>(nameof(Upscroll));

    public static readonly StyledProperty<double> DimOpacityProperty =
        AvaloniaProperty.Register<ManiaPlayfieldControl, double>(nameof(DimOpacity), 0.78);

    private readonly Dictionary<string, SkinSprite?> _skinBitmaps = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<PreviewNote> _visibleNotesBuffer = new(256);
    private readonly List<PreviewMeasureLine> _visibleLinesBuffer = new(64);
    private bool[] _activeColsBuffer = new bool[18];
    private double[] _colLeftsBuffer = new double[18];
    private double[] _colWidthsBuffer = new double[18];
    private int _cachedDimByte = -1;
    private IBrush? _cachedDimBrush;
    private double _cachedLanePenWidth = -1;
    private Pen? _cachedLanePen;
    private string? _loadedBackgroundPath;
    private Bitmap? _backgroundBitmap;

    public ChartPreviewData? Chart
    {
        get => GetValue(ChartProperty);
        set => SetValue(ChartProperty, value);
    }

    public ManiaSkinConfig? Skin
    {
        get => GetValue(SkinProperty);
        set => SetValue(SkinProperty, value);
    }

    public double CurrentTimeMs
    {
        get => GetValue(CurrentTimeMsProperty);
        set => SetValue(CurrentTimeMsProperty, value);
    }

    public int NoteSpeed
    {
        get => GetValue(NoteSpeedProperty);
        set => SetValue(NoteSpeedProperty, value);
    }

    public bool Upscroll
    {
        get => GetValue(UpscrollProperty);
        set => SetValue(UpscrollProperty, value);
    }

    public double DimOpacity
    {
        get => GetValue(DimOpacityProperty);
        set => SetValue(DimOpacityProperty, value);
    }

    public event Action<double>? SeekRequested;
    public event Action? TogglePlayRequested;

    static ManiaPlayfieldControl()
    {
        ClipToBoundsProperty.OverrideDefaultValue<ManiaPlayfieldControl>(true);
        AffectsRender<ManiaPlayfieldControl>(
            ChartProperty,
            SkinProperty,
            CurrentTimeMsProperty,
            NoteSpeedProperty,
            UpscrollProperty,
            DimOpacityProperty);
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);

        if (change.Property == SkinProperty)
        {
            ClearSkinBitmaps();
            LoadSkinBitmaps(Skin);
        }
        else if (change.Property == ChartProperty)
        {
            UpdateBackgroundBitmap(Chart?.BackgroundPath);
        }
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        ClearSkinBitmaps();
        DisposeBackgroundBitmap();
    }

    protected override void OnPointerWheelChanged(PointerWheelEventArgs e)
    {
        base.OnPointerWheelChanged(e);
        var chart = Chart;
        if (chart is null)
            return;

        var step = e.KeyModifiers.HasFlag(KeyModifiers.Shift) ? 1500.0 : 450.0;
        var next = Math.Clamp(CurrentTimeMs - e.Delta.Y * step, 0.0, chart.TotalDurationMs);
        SeekRequested?.Invoke(next);
        e.Handled = true;
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        if (e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
        {
            TogglePlayRequested?.Invoke();
            e.Handled = true;
        }
    }

    public override void Render(DrawingContext context)
    {
        var bounds = Bounds;
        if (bounds.Width <= 1 || bounds.Height <= 1)
            return;

        using var controlClip = context.PushClip(new Rect(0, 0, bounds.Width, bounds.Height));
        context.FillRectangle(Brushes.Black, new Rect(-1, -1, bounds.Width + 2, bounds.Height + 2));
        RenderBackground(context, bounds);

        var chart = Chart;
        var skin = Skin ?? OsuSkinLoader.LoadManiaSkin(OsuSkinLoader.BuiltInBars, chart?.Keys ?? 4);
        var keys = Math.Max(1, chart?.Keys ?? skin.Keys);
        if (skin.Keys != keys)
            skin = OsuSkinLoader.LoadManiaSkin(new SkinEntry(skin.Name, null, skin.BuiltInStyle), keys);

        var colCount = skin.Columns.Count;
        var rawTotalWidth = Math.Max(1.0, skin.Columns.Sum(c => c.Width));
        var unit = Math.Max(0.25, Math.Min(bounds.Height / 480.0, (bounds.Width - 24.0) / rawTotalWidth));

        var playfieldH = 480.0 * unit;
        var playfieldTop = (bounds.Height - playfieldH) * 0.5;
        var playfieldBottom = playfieldTop + playfieldH;
        var stageWidth = rawTotalWidth * unit;
        var stageLeft = (bounds.Width - stageWidth) * 0.5;
        var stageRect = new Rect(stageLeft, playfieldTop, stageWidth, playfieldH);

        if (_colLeftsBuffer.Length < colCount)
        {
            _colLeftsBuffer = new double[colCount];
            _colWidthsBuffer = new double[colCount];
            _activeColsBuffer = new bool[colCount];
        }

        var colLefts = _colLeftsBuffer;
        var colWidths = _colWidthsBuffer;
        var cursorX = stageLeft;
        for (var i = 0; i < colCount; i++)
        {
            var w = skin.Columns[i].Width * unit;
            colLefts[i] = cursorX;
            colWidths[i] = w;
            cursorX += w;
        }

        var upscroll = Upscroll;
        var hitY = upscroll
            ? playfieldTop + (480.0 - skin.HitPosition) * unit
            : playfieldTop + skin.HitPosition * unit;

        var unitsPerMs = ChartPreviewData.ComputeUnitsPerMs(NoteSpeed);
        var pxPerMs = unitsPerMs * unit;
        var visibleAheadMs = (480.0 / unitsPerMs) * 1.15;
        var minVisibleMs = CurrentTimeMs - 10.0;
        var maxVisibleMs = CurrentTimeMs + visibleAheadMs;

        double TimeToY(double timeMs)
        {
            var dt = timeMs - CurrentTimeMs;
            var offsetPx = dt * pxPerMs;
            return upscroll ? hitY + offsetPx : hitY - offsetPx;
        }

        using (context.PushClip(stageRect))
        {
            context.FillRectangle(StageBrush, stageRect);

            if (skin.ColumnLineWidth > 0.01)
            {
                var penWidth = Math.Clamp(skin.ColumnLineWidth * unit, 0.5, 3.0);
                if (_cachedLanePen is null || Math.Abs(_cachedLanePenWidth - penWidth) > 0.01)
                {
                    _cachedLanePenWidth = penWidth;
                    _cachedLanePen = new Pen(LaneDividerBrush, penWidth);
                }
                for (var i = 1; i < colCount; i++)
                    context.DrawLine(_cachedLanePen, new Point(colLefts[i], playfieldTop), new Point(colLefts[i], playfieldBottom));
            }

            if (chart is not null)
            {
                chart.FillVisibleMeasureLines(CurrentTimeMs - 100.0, maxVisibleMs, _visibleLinesBuffer);
                foreach (var ml in _visibleLinesBuffer)
                {
                    var y = TimeToY(ml.TimeMs);
                    if (y < playfieldTop - 2 || y > playfieldBottom + 2)
                        continue;
                    context.DrawLine(MeasureLinePen, new Point(stageLeft, y), new Point(stageLeft + stageWidth, y));
                }
            }

            var activeCols = _activeColsBuffer;
            Array.Clear(activeCols, 0, colCount);
            if (chart is not null)
                chart.FillVisibleNotes(minVisibleMs, maxVisibleMs, _visibleNotesBuffer);
            else
                _visibleNotesBuffer.Clear();

            foreach (var n in _visibleNotesBuffer)
            {
                if (n.Column < 0 || n.Column >= colCount)
                    continue;
                var pressedWindowEnd = n.IsHold ? n.EndMs : n.StartMs + 45.0;
                if (CurrentTimeMs >= n.StartMs - 16.0 && CurrentTimeMs <= pressedWindowEnd)
                    activeCols[n.Column] = true;
            }

            if (skin.KeysUnderNotes || skin.BuiltInStyle != BuiltInSkinStyle.None)
            {
                RenderReceptors(context, skin, colCount, stageLeft, stageWidth, colLefts, colWidths, playfieldTop, playfieldBottom, hitY, unit, upscroll, activeCols);
                RenderNotes(context, skin, colCount, _visibleNotesBuffer, colLefts, colWidths, playfieldTop, playfieldBottom, hitY, unit, upscroll, TimeToY);
            }
            else
            {
                RenderNotes(context, skin, colCount, _visibleNotesBuffer, colLefts, colWidths, playfieldTop, playfieldBottom, hitY, unit, upscroll, TimeToY);
                RenderReceptors(context, skin, colCount, stageLeft, stageWidth, colLefts, colWidths, playfieldTop, playfieldBottom, hitY, unit, upscroll, activeCols);
            }
        }

        context.DrawLine(StageBorderPen, new Point(stageLeft, playfieldTop), new Point(stageLeft, playfieldBottom));
        context.DrawLine(StageBorderPen, new Point(stageLeft + stageWidth, playfieldTop), new Point(stageLeft + stageWidth, playfieldBottom));

        if (chart is null || chart.Notes.Count == 0)
        {
            var text = new FormattedText(
                chart is null ? "Pick a chart in the library to preview it" : "Beatmap has no hit objects",
                CultureInfo.InvariantCulture,
                FlowDirection.LeftToRight,
                new Typeface("Poppins", FontStyle.Normal, FontWeight.Medium),
                14,
                MutedPromptBrush);
            context.DrawText(text, new Point((bounds.Width - text.Width) * 0.5, (bounds.Height - text.Height) * 0.5));
        }
    }

    private void RenderBackground(DrawingContext context, Rect bounds)
    {
        if (_backgroundBitmap is not null)
        {
            var px = _backgroundBitmap.PixelSize;
            if (px.Width > 0 && px.Height > 0)
            {
                var coverScale = Math.Max(bounds.Width / px.Width, bounds.Height / px.Height);
                var drawW = px.Width * coverScale;
                var drawH = px.Height * coverScale;
                var dest = new Rect((bounds.Width - drawW) * 0.5, (bounds.Height - drawH) * 0.5, drawW, drawH);
                context.DrawImage(_backgroundBitmap, new Rect(0, 0, px.Width, px.Height), dest);
            }
        }

        var dim = (byte)Math.Round(Math.Clamp(DimOpacity, 0.0, 0.98) * 255.0);
        if (_cachedDimBrush is null || _cachedDimByte != dim)
        {
            _cachedDimByte = dim;
            _cachedDimBrush = new SolidColorBrush(Color.FromArgb(dim, 8, 12, 20));
        }
        context.FillRectangle(_cachedDimBrush, new Rect(-1, -1, bounds.Width + 2, bounds.Height + 2));
    }

    private void RenderReceptors(
        DrawingContext context,
        ManiaSkinConfig skin,
        int colCount,
        double stageLeft,
        double stageWidth,
        double[] colLefts,
        double[] colWidths,
        double playfieldTop,
        double playfieldBottom,
        double hitY,
        double unit,
        bool upscroll,
        bool[] activeCols)
    {
        if (skin.BuiltInStyle == BuiltInSkinStyle.None)
        {
            if (GetCachedSprite(skin.StageHintPath) is { } hintSprite &&
                hintSprite.PixelWidth > 0 && hintSprite.PixelHeight > 0)
            {
                var hintM = OsuSkinLoader.Is2xImage(skin.StageHintPath) ? 3.2 : 1.6;
                var hintH = (hintSprite.PixelHeight / hintM) * unit;
                var hintDest = new Rect(stageLeft, hitY - hintH * 0.5, stageWidth, hintH);
                DrawSprite(context, hintSprite, hintDest, flipVertical: false);
            }

            for (var i = 0; i < colCount; i++)
            {
                var col = skin.Columns[i];
                var colX = colLefts[i];
                var colW = colWidths[i];
                var pressed = activeCols[i];

                var keyPath = pressed ? (col.KeyImageDownPath ?? col.KeyImagePath) : col.KeyImagePath;
                if (GetCachedSprite(keyPath) is { } keySprite &&
                    keySprite.PixelWidth > 0 && keySprite.PixelHeight > 0)
                {
                    var m = OsuSkinLoader.Is2xImage(keyPath) ? 3.2 : 1.6;
                    var keyH = (keySprite.PixelHeight / m) * unit;
                    var dest = upscroll
                        ? new Rect(colX, playfieldTop, colW, keyH)
                        : new Rect(colX, playfieldBottom - keyH, colW, keyH);
                    DrawSprite(context, keySprite, dest, flipVertical: upscroll && col.KeyFlipWhenUpsideDown);
                }
                else
                {
                    RenderBuiltInColumnReceptor(context, BuiltInSkinStyle.Bars, skin.Keys, i, colX, colW, hitY, playfieldTop, playfieldBottom, upscroll, pressed);
                }
            }
            return;
        }

        context.DrawLine(JudgmentLinePen,
            new Point(stageLeft, hitY),
            new Point(stageLeft + stageWidth, hitY));

        for (var i = 0; i < colCount; i++)
        {
            RenderBuiltInColumnReceptor(
                context,
                skin.BuiltInStyle,
                skin.Keys,
                i,
                colLefts[i],
                colWidths[i],
                hitY,
                playfieldTop,
                playfieldBottom,
                upscroll,
                activeCols[i]);
        }
    }

    private static void RenderBuiltInColumnReceptor(
        DrawingContext context,
        BuiltInSkinStyle style,
        int keys,
        int colIndex,
        double colX,
        double colW,
        double hitY,
        double playfieldTop,
        double playfieldBottom,
        bool upscroll,
        bool pressed)
    {
        if (pressed)
        {
            var laneFlashRect = upscroll
                ? new Rect(colX + 1, playfieldTop, Math.Max(1, colW - 2), Math.Max(1, hitY - playfieldTop))
                : new Rect(colX + 1, hitY, Math.Max(1, colW - 2), Math.Max(1, playfieldBottom - hitY));
            context.FillRectangle(KeyFlashBrush, laneFlashRect);
        }

        var accent = GetColumnColor(keys, colIndex);
        if (style == BuiltInSkinStyle.Circles)
        {
            var r = Math.Max(6.0, (colW - 8.0) * 0.5);
            var center = new Point(colX + colW * 0.5, hitY);
            var fill = pressed ? new SolidColorBrush(Color.FromArgb(100, accent.R, accent.G, accent.B)) : ReceptorFillBrush;
            var stroke = new Pen(new SolidColorBrush(pressed ? accent : Color.FromArgb(200, 148, 163, 184)), 2.2);
            context.DrawEllipse(fill, stroke, center, r, r);
        }
        else
        {
            var pad = 2.0;
            var recH = Math.Clamp(colW * 0.34, 11.0, 20.0);
            var recTop = upscroll ? hitY : hitY - recH;
            var rect = new Rect(colX + pad, recTop, Math.Max(4, colW - pad * 2), recH);
            var fill = pressed ? new SolidColorBrush(Color.FromArgb(145, accent.R, accent.G, accent.B)) : ReceptorFillBrush;
            var pen = new Pen(new SolidColorBrush(pressed ? accent : Color.FromArgb(200, 148, 163, 184)), 1.4);
            context.DrawRectangle(fill, pen, rect, 3, 3);
        }
    }

    private void RenderNotes(
        DrawingContext context,
        ManiaSkinConfig skin,
        int colCount,
        List<PreviewNote> visibleNotes,
        double[] colLefts,
        double[] colWidths,
        double playfieldTop,
        double playfieldBottom,
        double hitY,
        double unit,
        bool upscroll,
        Func<double, double> timeToY)
    {
        foreach (var note in visibleNotes)
        {
            if (note.Column < 0 || note.Column >= colCount)
                continue;

            RenderNote(context, skin, note, colLefts[note.Column], colWidths[note.Column], playfieldTop, playfieldBottom, hitY, unit, upscroll, timeToY);
        }
    }

    private void RenderNote(
        DrawingContext context,
        ManiaSkinConfig skin,
        PreviewNote note,
        double colX,
        double colW,
        double playfieldTop,
        double playfieldBottom,
        double hitY,
        double unit,
        bool upscroll,
        Func<double, double> timeToY)
    {
        if (!note.IsHold)
        {
            if (CurrentTimeMs > note.StartMs)
                return;
        }
        else if (CurrentTimeMs >= note.EndMs)
        {
            return;
        }

        var colSkin = skin.Columns[note.Column];

        if (skin.BuiltInStyle == BuiltInSkinStyle.None)
        {
            if (!note.IsHold)
            {
                if (GetCachedSprite(colSkin.NoteImagePath) is { } noteSprite &&
                    noteSprite.PixelWidth > 0 && noteSprite.PixelHeight > 0)
                {
                    var y = timeToY(note.StartMs);
                    var noteH = ComputeNoteSpriteHeight(noteSprite, colW, skin, unit);
                    var dest = upscroll
                        ? new Rect(colX, y, colW, noteH)
                        : new Rect(colX, y - noteH, colW, noteH);
                    DrawSprite(context, noteSprite, dest, flipVertical: upscroll && colSkin.NoteFlipWhenUpsideDown);
                    return;
                }
            }
            else
            {
                var headSprite = GetCachedSprite(colSkin.NoteHeadPath) ?? GetCachedSprite(colSkin.NoteImagePath);
                var bodyPath = GetCachedSprite(colSkin.NoteBodyPath) is not null
                    ? colSkin.NoteBodyPath
                    : colSkin.NoteImagePath;
                var bodySprite = GetCachedSprite(bodyPath);
                var is2xBody = OsuSkinLoader.Is2xImage(bodyPath);
                var tailSprite = GetCachedSprite(colSkin.NoteTailPath) ?? headSprite;

                if (headSprite is not null || bodySprite is not null)
                {
                    var headH = headSprite is not null && headSprite.PixelWidth > 0
                        ? ComputeNoteSpriteHeight(headSprite, colW, skin, unit)
                        : Math.Clamp(colW * 0.34, 11.0, 20.0);
                    var tailH = tailSprite is not null && tailSprite.PixelWidth > 0
                        ? ComputeNoteSpriteHeight(tailSprite, colW, skin, unit)
                        : headH;

                    var isHeld = CurrentTimeMs >= note.StartMs && CurrentTimeMs < note.EndMs;
                    var headEdgeY = isHeld ? hitY : timeToY(note.StartMs);
                    var tailEdgeY = timeToY(note.EndMs);

                    if (!upscroll)
                    {
                        var headRect = new Rect(colX, headEdgeY - headH, colW, headH);
                        var headMidY = headEdgeY - headH * 0.5;
                        var tailRect = new Rect(colX, tailEdgeY - tailH, colW, tailH);

                        var maskH = Math.Max(0.0, headMidY - playfieldTop);
                        if (maskH > 0.5)
                        {
                            using (context.PushClip(new Rect(colX, playfieldTop, colW, maskH)))
                            {
                                if (bodySprite is not null && headMidY > tailRect.Top + 0.5)
                                {
                                    var bodyRect = new Rect(colX, tailRect.Top, colW, headMidY - tailRect.Top);
                                    DrawHoldBody(context, bodySprite, is2xBody, bodyRect, unit, colSkin.NoteBodyStyle, upscroll: false, flipVertical: false, playfieldTop, playfieldBottom);
                                }
                                if (tailSprite is not null)
                                    DrawSprite(context, tailSprite, tailRect, flipVertical: true);
                            }
                        }

                        if (headSprite is not null)
                            DrawSprite(context, headSprite, headRect, flipVertical: false);
                    }
                    else
                    {
                        var headRect = new Rect(colX, headEdgeY, colW, headH);
                        var headMidY = headEdgeY + headH * 0.5;
                        var tailRect = new Rect(colX, tailEdgeY, colW, tailH);

                        var maskH = Math.Max(0.0, playfieldBottom - headMidY);
                        if (maskH > 0.5)
                        {
                            using (context.PushClip(new Rect(colX, headMidY, colW, maskH)))
                            {
                                if (bodySprite is not null && tailRect.Bottom > headMidY + 0.5)
                                {
                                    var bodyRect = new Rect(colX, headMidY, colW, tailRect.Bottom - headMidY);
                                    DrawHoldBody(context, bodySprite, is2xBody, bodyRect, unit, colSkin.NoteBodyStyle, upscroll: true, flipVertical: colSkin.NoteBodyFlipWhenUpsideDown, playfieldTop, playfieldBottom);
                                }
                                if (tailSprite is not null)
                                    DrawSprite(context, tailSprite, tailRect, flipVertical: !colSkin.NoteTailFlipWhenUpsideDown);
                            }
                        }

                        if (headSprite is not null)
                            DrawSprite(context, headSprite, headRect, flipVertical: colSkin.NoteHeadFlipWhenUpsideDown);
                    }
                    return;
                }
            }
        }

        // Built-in fallback rendering (Bars or Circles)
        var color = GetColumnColor(skin.Keys, note.Column);
        var noteBrush = new SolidColorBrush(color);

        if (!note.IsHold)
        {
            var y = timeToY(note.StartMs);
            DrawBuiltInHead(context, skin.BuiltInStyle, noteBrush, colX, colW, y, upscroll);
            return;
        }

        var builtInIsHeld = CurrentTimeMs >= note.StartMs && CurrentTimeMs < note.EndMs;
        var builtInHeadEdgeY = builtInIsHeld ? hitY : timeToY(note.StartMs);
        var builtInTailEdgeY = timeToY(note.EndMs);
        var barH = skin.BuiltInStyle == BuiltInSkinStyle.Circles
            ? 0.0
            : Math.Clamp(colW * 0.34, 11.0, 20.0);

        var builtInHeadMidY = skin.BuiltInStyle == BuiltInSkinStyle.Circles
            ? builtInHeadEdgeY
            : (upscroll ? builtInHeadEdgeY + barH * 0.5 : builtInHeadEdgeY - barH * 0.5);
        var builtInTailMidY = skin.BuiltInStyle == BuiltInSkinStyle.Circles
            ? builtInTailEdgeY
            : (upscroll ? builtInTailEdgeY + barH * 0.5 : builtInTailEdgeY - barH * 0.5);

        var builtInMaskRect = !upscroll
            ? new Rect(colX, playfieldTop, colW, Math.Max(0.0, builtInHeadMidY - playfieldTop))
            : new Rect(colX, builtInHeadMidY, colW, Math.Max(0.0, playfieldBottom - builtInHeadMidY));

        if (builtInMaskRect.Height > 0.5)
        {
            using (context.PushClip(builtInMaskRect))
            {
                var bodyTop = Math.Min(builtInHeadMidY, builtInTailMidY);
                var bodyBottom = Math.Max(builtInHeadMidY, builtInTailMidY);
                var bodyH = bodyBottom - bodyTop;
                if (bodyH > 0.5)
                {
                    var bodyInset = skin.BuiltInStyle == BuiltInSkinStyle.Circles ? colW * 0.16 : 4.0;
                    var bodyRect = new Rect(colX + bodyInset, bodyTop, Math.Max(4.0, colW - bodyInset * 2), bodyH);
                    var bodyBrush = new SolidColorBrush(Color.FromArgb(145, color.R, color.G, color.B));
                    context.DrawRectangle(bodyBrush, null, bodyRect, 3, 3);

                    var tailCapRect = new Rect(bodyRect.X, builtInTailMidY - 3, bodyRect.Width, 6);
                    context.DrawRectangle(noteBrush, null, tailCapRect, 2, 2);
                }
            }
        }

        DrawBuiltInHead(context, skin.BuiltInStyle, noteBrush, colX, colW, builtInHeadEdgeY, upscroll);
    }

    private static void DrawBuiltInHead(
        DrawingContext context,
        BuiltInSkinStyle style,
        IBrush noteBrush,
        double colX,
        double colW,
        double edgeY,
        bool upscroll)
    {
        if (style == BuiltInSkinStyle.Circles)
        {
            var r = Math.Max(6.0, (colW - 8.0) * 0.5);
            var center = new Point(colX + colW * 0.5, edgeY);
            context.DrawEllipse(noteBrush, CircleRimPen, center, r, r);
            context.DrawEllipse(null, CircleInnerPen, center, Math.Max(2.0, r * 0.58), Math.Max(2.0, r * 0.58));
        }
        else
        {
            var noteH = Math.Clamp(colW * 0.34, 11.0, 20.0);
            var top = upscroll ? edgeY : edgeY - noteH;
            var rect = new Rect(colX + 2.0, top, Math.Max(4.0, colW - 4.0), noteH);
            context.DrawRectangle(noteBrush, NoteOutlinePen, rect, 3.5, 3.5);
            var highlight = new Rect(rect.X + 2, rect.Y + 1.5, Math.Max(2, rect.Width - 4), 2.5);
            context.FillRectangle(BarHighlightBrush, highlight);
        }
    }

    private static double ComputeNoteSpriteHeight(SkinSprite sprite, double colW, ManiaSkinConfig skin, double unit)
    {
        var refW = (skin.WidthForNoteHeightScale is > 0
            ? skin.WidthForNoteHeightScale.Value
            : skin.MinimumColumnWidth) * unit;
        return Math.Max(1.0, refW * (sprite.PixelHeight / (double)Math.Max(1, sprite.PixelWidth)));
    }

    private static void DrawSprite(DrawingContext context, SkinSprite sprite, Rect dest, bool flipVertical)
    {
        DrawSpriteSlice(context, sprite, 0.0, sprite.PixelHeight, dest, flipVertical);
    }

    private static void DrawBitmapWithFlip(DrawingContext context, Bitmap bmp, Rect src, Rect dest, bool flipVertical)
    {
        if (src.Width <= 0 || src.Height <= 0 || dest.Width <= 0 || dest.Height <= 0)
            return;

        if (!flipVertical)
        {
            context.DrawImage(bmp, src, dest);
            return;
        }

        var cy = dest.Center.Y;
        var flip = new Matrix(1, 0, 0, -1, 0, 2.0 * cy);
        using (context.PushTransform(flip))
        {
            context.DrawImage(bmp, src, dest);
        }
    }

    private static void DrawSpriteSlice(
        DrawingContext context,
        SkinSprite sprite,
        double srcY0,
        double srcY1,
        Rect dest,
        bool flipVertical)
    {
        if (sprite.PixelWidth <= 0 || sprite.PixelHeight <= 0 || dest.Width <= 0.1 || dest.Height <= 0.1)
            return;

        srcY0 = Math.Clamp(srcY0, 0.0, sprite.PixelHeight);
        srcY1 = Math.Clamp(srcY1, 0.0, sprite.PixelHeight);
        var span = srcY1 - srcY0;
        if (span <= 0.001)
            return;

        if (sprite.Chunks.Count == 1 && !sprite.HasRepeatingTail)
        {
            DrawBitmapWithFlip(context, sprite.Chunks[0].Bitmap, new Rect(0, srcY0, sprite.PixelWidth, span), dest, flipVertical);
            return;
        }

        foreach (var chunk in sprite.Chunks)
        {
            double chunkEnd = chunk.IsRepeatingTail ? sprite.PixelHeight : chunk.StartY + chunk.Height;
            var segA = Math.Max(srcY0, chunk.StartY);
            var segB = Math.Min(srcY1, chunkEnd);
            if (segB <= segA + 0.001)
                continue;

            var f0 = (segA - srcY0) / span;
            var f1 = (segB - srcY0) / span;
            var subTop = flipVertical ? dest.Bottom - f1 * dest.Height : dest.Top + f0 * dest.Height;
            var subBottom = flipVertical ? dest.Bottom - f0 * dest.Height : dest.Top + f1 * dest.Height;
            var subDest = new Rect(dest.X, subTop, dest.Width, subBottom - subTop);

            if (!chunk.IsRepeatingTail)
            {
                var srcRect = new Rect(0, segA - chunk.StartY, sprite.PixelWidth, segB - segA);
                DrawBitmapWithFlip(context, chunk.Bitmap, srcRect, subDest, flipVertical);
            }
            else
            {
                // Uniform row tail: draw from row 0..min(height) tiled or stretched safely since all rows are identical
                var srcRect = new Rect(0, 0, sprite.PixelWidth, Math.Min(chunk.Height, Math.Max(1.0, segB - segA)));
                DrawBitmapWithFlip(context, chunk.Bitmap, srcRect, subDest, flipVertical);
            }
        }
    }

    private static void DrawHoldBody(
        DrawingContext context,
        SkinSprite bodySprite,
        bool is2xBody,
        Rect bodyRect,
        double unit,
        NoteBodyStyle style,
        bool upscroll,
        bool flipVertical,
        double playfieldTop,
        double playfieldBottom)
    {
        if (bodySprite.PixelWidth <= 0 || bodySprite.PixelHeight <= 0 || bodyRect.Height <= 0.5 || bodyRect.Width <= 0.5)
            return;

        if (style == NoteBodyStyle.Stretch || bodySprite.PixelHeight <= 2)
        {
            DrawSpriteSlice(context, bodySprite, 0.0, bodySprite.PixelHeight, bodyRect, flipVertical);
            return;
        }

        var pxH = (double)bodySprite.PixelHeight;
        var m = is2xBody ? 3.2 : 1.6;
        var tileH = Math.Max(1.0, (pxH / m) * unit);
        var visTop = Math.Max(bodyRect.Top, playfieldTop);
        var visBottom = Math.Min(bodyRect.Bottom, playfieldBottom);
        if (visBottom <= visTop + 0.1)
            return;

        // In downscroll, CascadeTop anchors at the tail (bodyRect.Top) downward; in upscroll, at the tail (bodyRect.Bottom) upward.
        var tileFromBottom = upscroll
            ? style != NoteBodyStyle.CascadeBottom
            : style == NoteBodyStyle.CascadeBottom;

        if (tileFromBottom)
        {
            var startIdx = Math.Max(0, (int)Math.Floor((bodyRect.Bottom - visBottom) / tileH));
            for (var tileBottom = bodyRect.Bottom - startIdx * tileH; tileBottom > visTop; tileBottom -= tileH)
            {
                var tileTop = tileBottom - tileH;
                var segTop = Math.Max(tileTop, visTop);
                var segBottom = Math.Min(tileBottom, visBottom);
                if (segBottom <= segTop + 0.05)
                    continue;

                var srcY0 = (flipVertical ? (tileBottom - segBottom) : (segTop - tileTop)) / tileH * pxH;
                var srcY1 = (flipVertical ? (tileBottom - segTop) : (segBottom - tileTop)) / tileH * pxH;
                DrawSpriteSlice(context, bodySprite, srcY0, srcY1, new Rect(bodyRect.X, segTop, bodyRect.Width, segBottom - segTop), flipVertical);
            }
        }
        else
        {
            var startIdx = Math.Max(0, (int)Math.Floor((visTop - bodyRect.Top) / tileH));
            for (var tileTop = bodyRect.Top + startIdx * tileH; tileTop < visBottom; tileTop += tileH)
            {
                var tileBottom = tileTop + tileH;
                var segTop = Math.Max(tileTop, visTop);
                var segBottom = Math.Min(tileBottom, visBottom);
                if (segBottom <= segTop + 0.05)
                    continue;

                var srcY0 = (flipVertical ? (tileBottom - segBottom) : (segTop - tileTop)) / tileH * pxH;
                var srcY1 = (flipVertical ? (tileBottom - segTop) : (segBottom - tileTop)) / tileH * pxH;
                DrawSpriteSlice(context, bodySprite, srcY0, srcY1, new Rect(bodyRect.X, segTop, bodyRect.Width, segBottom - segTop), flipVertical);
            }
        }
    }

    private static Color GetColumnColor(int keys, int col)
    {
        if (keys % 2 == 1 && col == keys / 2)
            return Color.FromRgb(245, 158, 11);

        var distFromEdge = Math.Min(col, keys - 1 - col);
        return distFromEdge % 2 == 0
            ? Color.FromRgb(56, 189, 248)
            : Color.FromRgb(241, 245, 249);
    }

    private SkinSprite? GetCachedSprite(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
            return null;
        return _skinBitmaps.GetValueOrDefault(path);
    }

    private void LoadSkinBitmaps(ManiaSkinConfig? skin)
    {
        if (skin is null || skin.BuiltInStyle != BuiltInSkinStyle.None)
            return;

        TryCacheSprite(skin.StageHintPath);
        foreach (var col in skin.Columns)
        {
            TryCacheSprite(col.NoteImagePath);
            TryCacheSprite(col.NoteHeadPath);
            TryCacheSprite(col.NoteBodyPath);
            TryCacheSprite(col.NoteTailPath);
            TryCacheSprite(col.KeyImagePath);
            TryCacheSprite(col.KeyImageDownPath);
        }
    }

    private void TryCacheSprite(string? path)
    {
        if (string.IsNullOrWhiteSpace(path) || _skinBitmaps.ContainsKey(path))
            return;

        try
        {
            if (File.Exists(path))
            {
                _skinBitmaps[path] = SkinSprite.Load(path);
                return;
            }
        }
        catch
        {
        }
        _skinBitmaps[path] = null;
    }

    private void ClearSkinBitmaps()
    {
        foreach (var sprite in _skinBitmaps.Values.Distinct())
            sprite?.Dispose();
        _skinBitmaps.Clear();
    }

    private readonly record struct SpriteChunk(int StartY, int Height, Bitmap Bitmap, bool IsRepeatingTail);

    private sealed class SkinSprite : IDisposable
    {
        private const int MaxChunkHeight = 4096;

        public int PixelWidth { get; }
        public int PixelHeight { get; }
        public List<SpriteChunk> Chunks { get; }
        public bool HasRepeatingTail { get; }

        private SkinSprite(int width, int height, List<SpriteChunk> chunks, bool hasRepeatingTail)
        {
            PixelWidth = width;
            PixelHeight = height;
            Chunks = chunks;
            HasRepeatingTail = hasRepeatingTail;
        }

        public static SkinSprite? Load(string path)
        {
            if (ImageFiles.Size(path) is not { } size || size.Width <= 0 || size.Height <= 0)
                return null;

            if (size.Height <= MaxChunkHeight)
            {
                var bmp = new Bitmap(path);
                return new SkinSprite(
                    bmp.PixelSize.Width,
                    bmp.PixelSize.Height,
                    [new SpriteChunk(0, bmp.PixelSize.Height, bmp, false)],
                    false);
            }

            // Slice tall Percy LN textures (> 4096px) into GPU-safe chunks so Skia/D3D never downscales/squishes them.
            using var img = LoadRgba(path);
            var w = img.Width;
            var h = img.Height;
            var rowByteLen = w * 4;
            var chunks = new List<SpriteChunk>();
            var hasRepeatingTail = false;

            for (var startY = 0; startY < h; startY += MaxChunkHeight)
            {
                if (startY >= MaxChunkHeight && RowsUniformFrom(img, startY))
                {
                    var tailSliceH = Math.Min(64, h - startY);
                    var tailBmp = CreateUniformChunk(img, startY, tailSliceH, w, rowByteLen);
                    chunks.Add(new SpriteChunk(startY, tailSliceH, tailBmp, true));
                    hasRepeatingTail = true;
                    break;
                }

                var chunkH = Math.Min(MaxChunkHeight, h - startY);
                var chunkBmp = CreateSliceChunk(img, startY, chunkH, w, rowByteLen);
                chunks.Add(new SpriteChunk(startY, chunkH, chunkBmp, false));
            }

            return new SkinSprite(w, h, chunks, hasRepeatingTail);
        }

        // Straight (unpremultiplied) RGBA rows, the layout the WriteableBitmaps below expect.
        private static SKBitmap LoadRgba(string path)
        {
            using var codec = SKCodec.Create(path) ?? throw new InvalidDataException($"Can't read {Path.GetFileName(path)}.");
            var info = new SKImageInfo(codec.Info.Width, codec.Info.Height, SKColorType.Rgba8888, SKAlphaType.Unpremul);
            var bmp = new SKBitmap(info);
            var result = codec.GetPixels(info, bmp.GetPixels());
            if (result is not (SKCodecResult.Success or SKCodecResult.IncompleteInput))
            {
                bmp.Dispose();
                throw new InvalidDataException($"Can't read {Path.GetFileName(path)} ({result}).");
            }
            return bmp;
        }

        private static ReadOnlySpan<byte> Row(SKBitmap img, int y) => img.GetPixelSpan().Slice(y * img.RowBytes, img.Width * 4);

        private static bool RowsUniformFrom(SKBitmap img, int startY)
        {
            var refRow = Row(img, startY);
            for (var y = startY + 1; y < img.Height; y++)
            {
                if (!Row(img, y).SequenceEqual(refRow))
                    return false;
            }
            return true;
        }

        private static WriteableBitmap CreateUniformChunk(
            SKBitmap img,
            int srcY,
            int height,
            int width,
            int rowByteLen)
        {
            var wb = new WriteableBitmap(new PixelSize(width, height), new Vector(96, 96), PixelFormat.Rgba8888, AlphaFormat.Unpremul);
            var rowBuf = Row(img, srcY).ToArray();

            using var fb = wb.Lock();
            for (var y = 0; y < height; y++)
                Marshal.Copy(rowBuf, 0, fb.Address + y * fb.RowBytes, rowByteLen);
            return wb;
        }

        private static WriteableBitmap CreateSliceChunk(
            SKBitmap img,
            int startY,
            int height,
            int width,
            int rowByteLen)
        {
            var wb = new WriteableBitmap(new PixelSize(width, height), new Vector(96, 96), PixelFormat.Rgba8888, AlphaFormat.Unpremul);
            var rowBuf = new byte[rowByteLen];

            using var fb = wb.Lock();
            for (var y = 0; y < height; y++)
            {
                Row(img, startY + y).CopyTo(rowBuf);
                Marshal.Copy(rowBuf, 0, fb.Address + y * fb.RowBytes, rowByteLen);
            }
            return wb;
        }

        public void Dispose()
        {
            foreach (var chunk in Chunks)
                chunk.Bitmap.Dispose();
            Chunks.Clear();
        }
    }

    private void UpdateBackgroundBitmap(string? path)
    {
        if (string.Equals(_loadedBackgroundPath, path, StringComparison.OrdinalIgnoreCase))
            return;

        DisposeBackgroundBitmap();
        _loadedBackgroundPath = path;
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
            return;

        try
        {
            _backgroundBitmap = new Bitmap(path);
        }
        catch
        {
            _backgroundBitmap = null;
        }
    }

    private void DisposeBackgroundBitmap()
    {
        _backgroundBitmap?.Dispose();
        _backgroundBitmap = null;
        _loadedBackgroundPath = null;
    }

    private static readonly IBrush StageBrush = new SolidColorBrush(Color.FromArgb(228, 10, 14, 24));
    private static readonly IBrush LaneDividerBrush = new SolidColorBrush(Color.FromArgb(110, 51, 65, 85));
    private static readonly IBrush ReceptorFillBrush = new SolidColorBrush(Color.FromArgb(145, 15, 23, 42));
    private static readonly IBrush KeyFlashBrush = new SolidColorBrush(Color.FromArgb(42, 56, 189, 248));
    private static readonly IBrush BarHighlightBrush = new SolidColorBrush(Color.FromArgb(115, 255, 255, 255));
    private static readonly IBrush MutedPromptBrush = new SolidColorBrush(Color.FromRgb(148, 163, 184));

    private static readonly Pen StageBorderPen = new(new SolidColorBrush(Color.FromRgb(71, 85, 105)), 1.5);
    private static readonly Pen MeasureLinePen = new(new SolidColorBrush(Color.FromArgb(110, 148, 163, 184)), 1.0);
    private static readonly Pen JudgmentLinePen = new(new SolidColorBrush(Color.FromArgb(200, 226, 232, 240)), 2.0);
    private static readonly Pen NoteOutlinePen = new(new SolidColorBrush(Color.FromArgb(200, 15, 23, 42)), 1.0);
    private static readonly Pen CircleRimPen = new(new SolidColorBrush(Color.FromRgb(15, 23, 42)), 1.5);
    private static readonly Pen CircleInnerPen = new(new SolidColorBrush(Color.FromArgb(110, 15, 23, 42)), 1.5);
}
