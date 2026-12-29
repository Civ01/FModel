using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using FModel.Services;
using FModel.Viewers.Core;
using SkiaSharp;
using SkiaSharp.Views.Desktop;
using SkiaSharp.Views.WPF;

namespace FModel.Views.Resources.Controls.Viewers;

/// <summary>
/// Skia surface hosting an <see cref="IViewerScene"/> with pan/zoom/fit, hover and PNG export.
/// Mouse: wheel zooms (Ctrl = X only, Shift = Y only for non-uniform scenes), middle/right drag pans
/// (left drag too when the scene allows it), double-click or F fits. Right-click without dragging opens the context menu.
/// Draggable scenes: left-drag on an item moves it (with the selection, if it's selected); on empty space it pans.
/// Selectable scenes: Ctrl+left-drag selects inside a marquee (Ctrl+Shift adds), Ctrl+click toggles, Esc clears.
/// </summary>
public class SkiaCanvasView : SKElement
{
    private const double WheelZoomStep = 1.15;
    private const double DragThreshold = 3;

    public static readonly DependencyProperty SceneProperty = DependencyProperty.Register(
        nameof(Scene), typeof(IViewerScene), typeof(SkiaCanvasView), new PropertyMetadata(null, OnSceneChanged));

    public static readonly DependencyProperty ViewProperty = DependencyProperty.Register(
        nameof(View), typeof(ViewTransform), typeof(SkiaCanvasView), new PropertyMetadata(null, (d, _) => ((SkiaCanvasView) d).InvalidateVisual()));

    public IViewerScene Scene
    {
        get => (IViewerScene) GetValue(SceneProperty);
        set => SetValue(SceneProperty, value);
    }

    /// <summary>
    /// Camera state. Owned by the view model so it survives moving the viewer to another tab.
    /// </summary>
    public ViewTransform View
    {
        get => (ViewTransform) GetValue(ViewProperty) ?? _fallbackView;
        set => SetValue(ViewProperty, value);
    }

    private readonly ViewTransform _fallbackView = new();
    private bool _fitRequested;
    private MouseButton? _panButton;
    private Point _panLast;
    private Point _pressPoint;
    private bool _dragged;
    private bool _suppressContextMenu;
    private bool _movingItem;
    private bool _selecting;
    private bool _selectAdditive;
    private readonly DispatcherTimer _hoverTimer = new() { Interval = TimeSpan.FromMilliseconds(500) };

    public SKSize ViewportSize => new((float) ActualWidth, (float) ActualHeight);

    /// <summary>Raised when an item of an <see cref="IInteractiveScene"/> is double-clicked.</summary>
    public event EventHandler<object> ItemActivated;

    /// <summary>Item under the pointer when the context menu opened (null = empty space).</summary>
    public object ContextItem { get; private set; }

    public SkiaCanvasView()
    {
        Focusable = true;
        FocusVisualStyle = null;
        ClipToBounds = true;
        SizeChanged += (_, _) => InvalidateVisual();
        Unloaded += (_, _) => HideHoverCard();
        _hoverTimer.Tick += OnHoverTimer;
    }

    public void FitToView()
    {
        _fitRequested = true;
        InvalidateVisual();
    }

    /// <summary>Renders the current scene to PNG bytes at 2× the on-screen resolution.</summary>
    public byte[] ExportPng(SceneImageExporter.Area area)
    {
        if (Scene is null || ActualWidth < 1 || ActualHeight < 1) return null;
        var bytes = SceneImageExporter.RenderPng(Scene, View, ViewportSize, ViewerThemeProvider.FromResources(this), area);
        InvalidateVisual();
        return bytes;
    }

    private static void OnSceneChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        var view = (SkiaCanvasView) d;
        view._hoverTimer.Stop();
        (e.OldValue as IDelayedHoverScene)?.HideHoverCard();
        if (e.OldValue is IViewerScene oldScene) oldScene.Changed -= view.OnSceneContentChanged;
        if (e.NewValue is IViewerScene newScene) newScene.Changed += view.OnSceneContentChanged;
        view.InvalidateVisual();
    }

    private void OnSceneContentChanged()
    {
        if (Dispatcher.CheckAccess()) InvalidateVisual();
        else Dispatcher.BeginInvoke(InvalidateVisual);
    }

    protected override void OnPaintSurface(SKPaintSurfaceEventArgs e)
    {
        base.OnPaintSurface(e);
        var canvas = e.Surface.Canvas;
        var theme = ViewerThemeProvider.FromResources(this);

        if (Scene is null || ActualWidth < 1 || ActualHeight < 1)
        {
            canvas.Clear(theme.Background);
            return;
        }

        // Draw in DIPs; the surface is in device pixels.
        canvas.Scale((float) (e.Info.Width / ActualWidth));
        var saved = canvas.Save();
        try
        {
            Paint(canvas, theme, e.Info);
        }
        catch (Exception exception)
        {
            // Left alone, this would end up in FModel's Fatal Error box with every repaint.
            canvas.RestoreToCount(saved);
            canvas.Clear(theme.Background);
            using var paint = new SKPaint { IsAntialias = true, Color = theme.Text, TextSize = theme.FontSize + 2, Typeface = Typefaces.Get(theme.FontFamily) };
            var message = exception.GetBaseException().Message.Split('\n')[0];
            canvas.DrawText($"This can't be drawn: {message}", 12, 24, paint);
            if (_failedScene == Scene) return;
            _failedScene = Scene;
            Serilog.Log.Error(exception, "Viewer: {Scene} can't be drawn", Scene.GetType().Name);
            FLogger.Append(ELog.Error, () => FLogger.Text($"The viewer can't draw this: {message}", Constants.WHITE, true));
        }
    }

    private IViewerScene _failedScene;

    private void Paint(SKCanvas canvas, ViewerTheme theme, SKImageInfo info)
    {
        var size = ViewportSize;
        var view = View;
        view.FlipY = Scene.FlipY;
        var plot = Scene.GetPlotRect(size);
        var resized = plot.Size != view.Plot.Size;
        view.Plot = plot;

        if ((_fitRequested || !view.HasBeenFitted || resized && view.FollowsFit) && Scene.GetContentBounds() is { } bounds)
        {
            view.Fit(bounds, Scene.UniformScale, Scene.MaxScale);
            _fitRequested = false;
        }

        var frame = System.Diagnostics.Stopwatch.StartNew();
        Scene.Render(canvas, size, view, theme);
        frame.Stop();

        // Slow frames make panning/zooming laggy; log them (rate limited) so user logs show it.
        if (frame.ElapsedMilliseconds >= SlowFrameMs && Environment.TickCount64 - _lastSlowFrameLog > 5000)
        {
            _lastSlowFrameLog = Environment.TickCount64;
            Serilog.Log.Information("Viewer: slow frame {Elapsed} ms ({Scene}, {Width}x{Height} px, scale {Scale:F3})",
                frame.ElapsedMilliseconds, Scene.GetType().Name, info.Width, info.Height, view.ScaleX);
        }
    }

    private const int SlowFrameMs = 100;
    private long _lastSlowFrameLog;

    /// <summary>Waits anew, so a card only opens once the pointer rests. Does nothing for an item whose card is open already.</summary>
    private void WaitForHoverCard()
    {
        _hoverTimer.Stop();
        if (Scene is IDelayedHoverScene { WantsHoverCard: true }) _hoverTimer.Start();
    }

    private void HideHoverCard()
    {
        _hoverTimer.Stop();
        if ((Scene as IDelayedHoverScene)?.HideHoverCard() == true) InvalidateVisual();
    }

    private void OnHoverTimer(object sender, EventArgs e)
    {
        _hoverTimer.Stop();
        if (IsMouseOver && _panButton == null && (Scene as IDelayedHoverScene)?.ShowHoverCard(ToSk(Mouse.GetPosition(this))) == true)
            InvalidateVisual();
    }

    protected override void OnMouseWheel(MouseWheelEventArgs e)
    {
        base.OnMouseWheel(e);
        if (Scene is null) return;

        var factor = e.Delta > 0 ? WheelZoomStep : 1 / WheelZoomStep;
        var fx = factor;
        var fy = factor;
        if (!Scene.UniformScale)
        {
            if (Keyboard.Modifiers.HasFlag(ModifierKeys.Control)) fy = 1;
            else if (Keyboard.Modifiers.HasFlag(ModifierKeys.Shift)) fx = 1;
        }

        var p = e.GetPosition(this);
        View.ZoomAt(p.X, p.Y, fx, fy, Scene.MinZoom, Scene.MaxZoom, Scene.MaxScale);
        Scene.UpdateHover(ToSk(p), View);
        HideHoverCard();
        WaitForHoverCard();
        InvalidateVisual();
        e.Handled = true;
    }

    protected override void OnMouseDown(MouseButtonEventArgs e)
    {
        base.OnMouseDown(e);
        Focus();
        if (Scene is null) return;
        HideHoverCard();

        if (e.ChangedButton == MouseButton.Left && e.ClickCount == 2)
        {
            var item = HitTest(e.GetPosition(this));
            if (item != null) ItemActivated?.Invoke(this, item);
            else FitToView();
            e.Handled = true;
            return;
        }

        // Ctrl+left: marquee selection (drag) or toggle one item (click), for scenes that support it.
        if (e.ChangedButton == MouseButton.Left && Scene is ISelectableScene && Keyboard.Modifiers.HasFlag(ModifierKeys.Control) && _panButton == null)
        {
            _selecting = true;
            _selectAdditive = Keyboard.Modifiers.HasFlag(ModifierKeys.Shift);
            _pressPoint = e.GetPosition(this);
            _dragged = false;
            CaptureMouse();
            e.Handled = true;
            return;
        }

        var canPan = e.ChangedButton is MouseButton.Middle or MouseButton.Right ||
                     (e.ChangedButton == MouseButton.Left && Scene.PanWithLeftButton);
        if (!canPan || _panButton != null) return;

        _panButton = e.ChangedButton;
        _panLast = _pressPoint = e.GetPosition(this);
        _dragged = false;
        _movingItem = false;
        CaptureMouse();
        if (e.ChangedButton != MouseButton.Right) e.Handled = true;
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        if (Scene is null) return;
        var p = e.GetPosition(this);

        if (_selecting && Scene is ISelectableScene selectable)
        {
            if (!_dragged && (Math.Abs(p.X - _pressPoint.X) > DragThreshold || Math.Abs(p.Y - _pressPoint.Y) > DragThreshold))
            {
                _dragged = true;
                Cursor = Cursors.Cross;
            }
            if (_dragged && selectable.SetMarquee(MarqueeRect(p)))
                InvalidateVisual();
            return;
        }

        if (_panButton != null)
        {
            if (!_dragged && (Math.Abs(p.X - _pressPoint.X) > DragThreshold || Math.Abs(p.Y - _pressPoint.Y) > DragThreshold))
            {
                _dragged = true;
                Cursor = Cursors.SizeAll;
                // Pick up what was under the press, not under the pointer now.
                _movingItem = _panButton == MouseButton.Left && Scene is IDraggableScene pickup && pickup.BeginDrag(ToSk(_pressPoint), View);
            }

            if (_movingItem && Scene is IDraggableScene draggable)
            {
                if (draggable.DragBy(p.X - _panLast.X, p.Y - _panLast.Y, View)) InvalidateVisual();
                _panLast = p;
            }
            else if (_dragged)
            {
                View.PanByScreen(p.X - _panLast.X, p.Y - _panLast.Y);
                _panLast = p;
                Scene.UpdateHover(ToSk(p), View);
                InvalidateVisual();
            }
            return;
        }

        if (Scene.UpdateHover(ToSk(p), View))
            InvalidateVisual();
        WaitForHoverCard();
    }

    protected override void OnMouseUp(MouseButtonEventArgs e)
    {
        base.OnMouseUp(e);
        if (_selecting && e.ChangedButton == MouseButton.Left)
        {
            _selecting = false;
            Cursor = null;
            ReleaseMouseCapture();
            if (Scene is ISelectableScene selectable)
            {
                var p = e.GetPosition(this);
                selectable.SetMarquee(null);
                if (_dragged) selectable.SelectInRect(MarqueeRect(p), View, _selectAdditive);
                // Ctrl+click on empty space clears; with Shift nothing is lost by a click that missed.
                else if (!selectable.ToggleAt(ToSk(p), View) && !_selectAdditive) selectable.ClearSelection();
                InvalidateVisual();
            }
            _dragged = false;
            e.Handled = true;
            return;
        }

        if (_panButton != e.ChangedButton) return;

        EndItemDrag();

        // A right-drag pans; only a right-click without movement opens the context menu.
        _suppressContextMenu = e.ChangedButton == MouseButton.Right && _dragged;
        _panButton = null;
        _dragged = false;
        Cursor = null;
        ReleaseMouseCapture();
    }

    protected override void OnLostMouseCapture(MouseEventArgs e)
    {
        base.OnLostMouseCapture(e);
        // Capture taken away mid-drag (e.g. Alt+Tab): drop the item where it is instead of leaving it on the pointer.
        if (!_movingItem) return;
        EndItemDrag();
        _panButton = null;
        _dragged = false;
        Cursor = null;
    }

    private void EndItemDrag()
    {
        if (!_movingItem) return;
        _movingItem = false;
        (Scene as IDraggableScene)?.EndDrag();
        Scene?.UpdateHover(ToSk(Mouse.GetPosition(this)), View);
        InvalidateVisual();
    }

    protected override void OnContextMenuOpening(ContextMenuEventArgs e)
    {
        if (_suppressContextMenu)
        {
            _suppressContextMenu = false;
            e.Handled = true;
            return;
        }

        // Runs before instance handlers, so they can pick a menu for ContextItem.
        ContextItem = HitTest(Mouse.GetPosition(this));
        base.OnContextMenuOpening(e);
    }

    /// <summary>Item at a point (DIPs) when the scene is interactive.</summary>
    public object HitTest(Point p) => Scene is IInteractiveScene interactive ? interactive.HitTest(ToSk(p), View) : null;

    protected override void OnMouseLeave(MouseEventArgs e)
    {
        base.OnMouseLeave(e);
        HideHoverCard();
        if (_panButton == null && Scene?.UpdateHover(null, View) == true)
            InvalidateVisual();
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (e.Key == Key.F && Keyboard.Modifiers == ModifierKeys.None)
        {
            FitToView();
            e.Handled = true;
        }
        // While FModel is working, Esc stops that (handled by the main window).
        else if (e.Key == Key.Escape && !ApplicationService.ThreadWorkerView.CanBeCanceled && Scene is ISelectableScene selectable && selectable.ClearSelection())
        {
            InvalidateVisual();
            e.Handled = true;
        }
    }

    private static SKPoint ToSk(Point p) => new((float) p.X, (float) p.Y);

    private SKRect MarqueeRect(Point p) => new((float) Math.Min(p.X, _pressPoint.X), (float) Math.Min(p.Y, _pressPoint.Y),
        (float) Math.Max(p.X, _pressPoint.X), (float) Math.Max(p.Y, _pressPoint.Y));
}

/// <summary>Builds a <see cref="ViewerTheme"/> from the current AdonisUI brushes.</summary>
public static class ViewerThemeProvider
{
    public static ViewerTheme FromResources(FrameworkElement element)
    {
        var dark = ViewerTheme.Dark;
        return dark with
        {
            Background = Color(element, AdonisUI.Brushes.Layer0BackgroundBrush, dark.Background),
            PlotBackground = Color(element, AdonisUI.Brushes.Layer1BackgroundBrush, dark.PlotBackground),
            Border = Color(element, AdonisUI.Brushes.Layer1BorderBrush, dark.Border),
            Text = Color(element, AdonisUI.Brushes.ForegroundBrush, dark.Text),
            TextDim = Color(element, AdonisUI.Brushes.DisabledForegroundBrush, dark.TextDim),
            CardBackground = Color(element, AdonisUI.Brushes.Layer2BackgroundBrush, dark.CardBackground).WithAlpha(0xF2),
            CardBorder = Color(element, AdonisUI.Brushes.Layer2BorderBrush, dark.CardBorder),
            Accent = Color(element, AdonisUI.Brushes.AccentBrush, dark.Accent),
            FontFamily = element is Control c ? c.FontFamily.Source : SystemFonts.MessageFontFamily.Source,
        };
    }

    private static SKColor Color(FrameworkElement element, object key, SKColor fallback) =>
        element.TryFindResource(key) is SolidColorBrush brush ? brush.Color.ToSKColor() : fallback;
}
