using System;
using System.Collections.Generic;
using System.Linq;
using FModel.Viewers.Core;
using SkiaSharp;

namespace FModel.Viewers.Widgets;

/// <summary>A laid out and recorded preview.</summary>
/// <param name="Scale">Pixels per unit.</param>
/// <param name="FillsScreen">Whether it was laid out for the whole screen.</param>
/// <param name="Skipped">What of the animation isn't shown.</param>
public sealed record WidgetRecording(SKPicture Picture, WidgetLayout Layout, float Scale, bool FillsScreen, IReadOnlyList<string> Skipped);

/// <summary>
/// Shows a widget Blueprint. One world unit is one pixel of the previewed screen. The widgets are recorded once and played back
/// for each frame; only the outline and the text of the widget under the pointer are drawn anew.
/// </summary>
public sealed class WidgetScene : IViewerScene, IInteractiveScene, IDisposable
{
    /// <summary>What's behind the widgets: neither black nor white text gets lost on it.</summary>
    private static readonly SKColor Backdrop = new(0x40, 0x48, 0x50);
    private static readonly SKColor PanelOutline = new(0x6C, 0xB6, 0xFF, 0x60);
    private static readonly SKColor WidgetOutline = new(0xFF, 0xC8, 0x57, 0xA0);
    private const int MaxExport = 8192;

    /// <summary>Widgets that only place others: nothing of their own to see or point at.</summary>
    private static readonly HashSet<string> Panels = new(StringComparer.Ordinal)
    {
        "CanvasPanel", "HorizontalBox", "VerticalBox", "StackBox", "Overlay", "GridPanel", "UniformGridPanel", "WrapBox", "ScrollBox", "WidgetSwitcher",
        "SizeBox", "ScaleBox", "NamedSlot", "InvalidationBox", "RetainerBox", "SafeZone", "MenuAnchor", "PanelWidget", "ContentWidget", "UserWidget", "BackgroundBlur",
    };

    private readonly record struct Item(WidgetNode Node, SKMatrix Matrix, SKMatrix Inverse, SKRect Clip);

    private SKPicture _picture;
    private List<Item> _items = []; // in the order they're drawn
    private float _scale = 1;
    private SKSize _size;
    private Item? _hovered;
    private SKPoint _pointer;
    private bool _showOutlines;
    private bool _atScreen;

    public event Action Changed;
    public bool FlipY => false;
    public bool UniformScale => true;
    public bool PanWithLeftButton => true;
    public double MinZoom => 0.1;
    public double MaxZoom => 100;
    public double MaxScale => 16;

    /// <summary>Boxes around all widgets.</summary>
    public bool ShowOutlines
    {
        get => _showOutlines;
        set
        {
            _showOutlines = value;
            Changed?.Invoke();
        }
    }

    public bool HasContent => _picture != null;
    /// <summary>Size in pixels of the previewed screen.</summary>
    public SKSize Size => _size;

    /// <summary>Lays out and records a preview; can run on any thread. <see cref="Show"/> then puts it on screen.</summary>
    public static WidgetRecording Record(WidgetPreview preview, WidgetView view)
    {
        IReadOnlyList<string> skipped = [];
        if (view.Animation != null) skipped = view.Animation.Apply(preview.Root, view.AtEnd);
        else WidgetAnimation.Reset(preview.Root);
        var scale = preview.ScaleOn(view.Screen);
        var fillScreen = view.FillScreen ?? preview.FillsScreen;
        var layout = new WidgetLayout(preview.Resources, view.ShowHidden);
        if (!fillScreen) layout.Run(preview.Root, null);
        // Some widgets have no size of their own: all they contain adapts to what's around.
        if (fillScreen |= preview.Root.Size.Width < 1 || preview.Root.Size.Height < 1)
            layout.Run(preview.Root, new SKSize(view.Screen.Width / scale, view.Screen.Height / scale));
        using var recorder = new SKPictureRecorder();
        var canvas = recorder.BeginRecording(new SKRect(-20_000, -20_000, 40_000, 40_000));
        canvas.Scale(scale);
        new WidgetPainter(preview.Resources, layout).Draw(canvas, preview.Root);
        return new WidgetRecording(recorder.EndRecording(), layout, scale, fillScreen, skipped);
    }

    public void Show(WidgetPreview preview, WidgetRecording recording)
    {
        Clear(false);
        (_picture, _scale) = (recording.Picture, recording.Scale);
        _size = new SKSize(preview.Root.Size.Width * _scale, preview.Root.Size.Height * _scale);
        // Nothing shows outside of a screen. A widget of its own size may stick out of its box.
        _atScreen = recording.FillsScreen;
        Collect(preview.Root, recording.Layout, _atScreen ? SKRect.Create(preview.Root.Size) : new SKRect(float.MinValue, float.MinValue, float.MaxValue, float.MaxValue));
        Changed?.Invoke();
    }

    /// <summary>Keeps the picture but forgets the widgets, before they're laid out again on another thread.</summary>
    public void Suspend()
    {
        _items = [];
        _hovered = null;
        Changed?.Invoke();
    }

    /// <summary>Forgets what's shown. The canvas stays empty until the next <see cref="Show"/>.</summary>
    public void Clear() => Clear(true);

    private void Clear(bool notify)
    {
        _picture?.Dispose();
        _picture = null;
        _items = [];
        _hovered = null;
        _size = default;
        if (notify) Changed?.Invoke();
    }

    public void Dispose() => Clear(false);

    private void Collect(WidgetNode node, WidgetLayout layout, SKRect clip)
    {
        if (!node.Arranged || layout.Hidden(node)) return;
        if (node.Matrix.TryInvert(out var inverse)) _items.Add(new Item(node, node.Matrix, inverse, clip));
        if (WidgetPainter.Clips(node)) clip = Intersect(clip, node.Matrix.MapRect(SKRect.Create(node.Size)));
        foreach (var child in WidgetPainter.Ordered(node)) Collect(child, layout, clip);
    }

    private static SKRect Intersect(SKRect a, SKRect b) => new(Math.Max(a.Left, b.Left), Math.Max(a.Top, b.Top), Math.Min(a.Right, b.Right), Math.Min(a.Bottom, b.Bottom));

    public SKRect GetPlotRect(SKSize viewport) => SKRect.Create(viewport);

    /// <summary>The screen or widget with a little space around it. A small widget isn't blown up to the whole view.</summary>
    public WorldBounds? GetContentBounds() => HasContent ? new WorldBounds(0, 0, _size.Width, _size.Height).Inflate(0.02, 0.02).EnsureSize(480, 270) : null;

    public void Render(SKCanvas canvas, SKSize viewport, ViewTransform view, ViewerTheme theme)
    {
        canvas.Clear(theme.Background);
        if (_picture == null) return;

        var screen = new SKRect(view.ToScreenX(0), view.ToScreenY(0), view.ToScreenX(_size.Width), view.ToScreenY(_size.Height));
        using var paint = new SKPaint { Color = Backdrop };
        canvas.DrawRect(screen, paint);

        var toView = SKMatrix.CreateScaleTranslation((float) view.ScaleX, (float) view.ScaleY, screen.Left, screen.Top);
        canvas.Save();
        if (_atScreen) canvas.ClipRect(screen);
        canvas.DrawPicture(_picture, ref toView);
        canvas.Restore();

        paint.IsStroke = true;
        paint.StrokeWidth = 1;
        paint.Color = theme.CardBorder;
        canvas.DrawRect(SKRect.Inflate(screen, 0.5f, 0.5f), paint);

        paint.IsAntialias = true;
        var fromUnits = toView.PreConcat(SKMatrix.CreateScale(_scale, _scale));
        if (_showOutlines)
        {
            foreach (var item in _items.Skip(1))
            {
                paint.Color = Panels.Contains(item.Node.Kind) ? PanelOutline : WidgetOutline;
                Outline(canvas, item, fromUnits, paint);
            }
        }

        if (_hovered is not { } hovered) return;
        paint.Color = theme.Accent;
        paint.StrokeWidth = 2;
        Outline(canvas, hovered, fromUnits, paint);
        Card(canvas, viewport, theme, WidgetDescription.Lines(hovered.Node, _scale));
    }

    /// <summary>The widget's box with lines of the same width at every zoom.</summary>
    private static void Outline(SKCanvas canvas, Item item, SKMatrix view, SKPaint paint)
    {
        var matrix = view.PreConcat(item.Matrix);
        var (w, h) = (item.Node.Size.Width, item.Node.Size.Height);
        var clipped = item.Clip.Left > float.MinValue; // inside a scroll box, say
        if (clipped)
        {
            canvas.Save();
            canvas.ClipRect(SKRect.Inflate(view.MapRect(item.Clip), 1, 1));
        }
        canvas.DrawPoints(SKPointMode.Polygon, matrix.MapPoints([new(0, 0), new(w, 0), new(w, h), new(0, h), new(0, 0)]), paint);
        if (clipped) canvas.Restore();
    }

    private void Card(SKCanvas canvas, SKSize viewport, ViewerTheme theme, IReadOnlyList<(string Text, WidgetDescription.Tone Tone)> lines)
    {
        using var text = new SKPaint { IsAntialias = true, TextSize = theme.FontSize, Typeface = Typefaces.Get(theme.FontFamily) };
        var metrics = text.FontMetrics;
        var lineHeight = metrics.Descent - metrics.Ascent + 2;
        const float pad = 7;
        var width = lines.Max(l => text.MeasureText(l.Text)) + pad * 2;
        var height = lineHeight * lines.Count + pad * 2 - 2;

        // Below right of the pointer, or on the other side where there's no room.
        var x = _pointer.X + 16 + width > viewport.Width - 4 ? _pointer.X - 12 - width : _pointer.X + 16;
        var y = _pointer.Y + 16 + height > viewport.Height - 4 ? _pointer.Y - 12 - height : _pointer.Y + 16;
        var card = SKRect.Create(Math.Max(4, x), Math.Max(4, y), width, height);
        using var paint = new SKPaint { IsAntialias = true, Color = theme.CardBackground };
        canvas.DrawRoundRect(card, 4, 4, paint);
        paint.IsStroke = true;
        paint.Color = theme.CardBorder;
        canvas.DrawRoundRect(card, 4, 4, paint);

        var baseline = card.Top + pad - metrics.Ascent;
        foreach (var (line, tone) in lines)
        {
            text.Color = tone switch { WidgetDescription.Tone.Title => theme.Accent, WidgetDescription.Tone.Dim => theme.TextDim, _ => theme.Text };
            canvas.DrawText(line, card.Left + pad, baseline, text);
            baseline += lineHeight;
        }
    }

    public bool UpdateHover(SKPoint? pointer, ViewTransform view)
    {
        var had = _hovered != null;
        _hovered = pointer is { } p ? Find(p, view) : null;
        if (pointer is { } at) _pointer = at;
        return had || _hovered != null;
    }

    /// <summary>The <see cref="WidgetNode"/> under the pointer.</summary>
    public object HitTest(SKPoint pointer, ViewTransform view) => Find(pointer, view)?.Node;

    /// <summary>The topmost widget with something to see, or else the innermost panel or something that lies over everything.</summary>
    private Item? Find(SKPoint pointer, ViewTransform view)
    {
        var at = new SKPoint((float) view.ToWorldX(pointer.X) / _scale, (float) view.ToWorldY(pointer.Y) / _scale);
        Item? panel = null;
        for (var i = _items.Count - 1; i > 0; i--)
        {
            var item = _items[i];
            var inside = item.Inverse.MapPoint(at);
            if (inside.X < 0 || inside.Y < 0 || inside.X >= item.Node.Size.Width || inside.Y >= item.Node.Size.Height || !item.Clip.Contains(at)) continue;
            if (!Panels.Contains(item.Node.Kind) && !item.Node.Faint && !item.Node.IsCurtain && !item.Node.IsOverContent) return item;
            if (panel is not { } best || Area(item.Node) < Area(best.Node)) panel = item;
        }
        return panel;
    }

    private static double Area(WidgetNode node) => (double) node.Size.Width * node.Size.Height;

    /// <summary>Only the widgets, at the size they have on the previewed screen and with nothing behind them.</summary>
    public byte[] ExportWidget()
    {
        if (_picture == null) return null;
        using var surface = SKSurface.Create(new SKImageInfo(Math.Clamp((int) MathF.Ceiling(_size.Width), 1, MaxExport), Math.Clamp((int) MathF.Ceiling(_size.Height), 1, MaxExport), SKColorType.Rgba8888, SKAlphaType.Premul));
        surface.Canvas.Clear(SKColors.Transparent);
        surface.Canvas.DrawPicture(_picture);
        using var image = surface.Snapshot();
        using var data = image.Encode(SKEncodedImageFormat.Png, 100);
        return data.ToArray();
    }
}
