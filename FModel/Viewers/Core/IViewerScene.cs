using System;
using SkiaSharp;

namespace FModel.Viewers.Core;

/// <summary>
/// Something a <c>SkiaCanvasView</c> can draw, pan, zoom and hit-test.
/// Implementations must not depend on WPF so they can be rendered headless (PNG export, tests).
/// </summary>
public interface IViewerScene
{
    /// <summary>Raised when the scene needs a redraw (data or hover changed).</summary>
    event Action Changed;

    /// <summary>World Y grows upward.</summary>
    bool FlipY { get; }

    /// <summary>Keep X and Y scale equal (graphs) or independent (curves).</summary>
    bool UniformScale { get; }

    /// <summary>Left-button drag pans the view (no selection in this scene).</summary>
    bool PanWithLeftButton { get; }

    /// <summary>Zoom limits relative to the fit scale.</summary>
    double MinZoom { get; }
    double MaxZoom { get; }

    /// <summary>Largest absolute scale (screen px per world unit) for zooming and fitting; infinity for none.</summary>
    double MaxScale { get; }

    /// <summary>Screen rectangle (DIPs) for world content; the rest is chrome such as axis labels.</summary>
    SKRect GetPlotRect(SKSize viewport);

    /// <summary>Bounds that "Fit to view" frames, or null when there is nothing to show.</summary>
    WorldBounds? GetContentBounds();

    void Render(SKCanvas canvas, SKSize viewport, ViewTransform view, ViewerTheme theme);

    /// <summary>Updates hover state for a pointer position (DIPs) or null when the pointer left. Returns true if a redraw is needed.</summary>
    bool UpdateHover(SKPoint? pointer, ViewTransform view);
}

/// <summary>A scene with clickable items (graph nodes): double-click activates, right-click gets an item menu.</summary>
public interface IInteractiveScene
{
    /// <summary>Item under a screen point (DIPs), or null for empty space.</summary>
    object HitTest(SKPoint pointer, ViewTransform view);
}

/// <summary>A scene that shows a card about the hovered item once the pointer has rested on it for a moment. The view does the waiting.</summary>
public interface IDelayedHoverScene
{
    /// <summary>Something is hovered and its card isn't open yet.</summary>
    bool WantsHoverCard { get; }

    /// <summary>Opens the card at a screen point (DIPs). It stays there until another item is hovered. Returns true if a redraw is needed.</summary>
    bool ShowHoverCard(SKPoint pointer);

    /// <summary>Returns true if a redraw is needed.</summary>
    bool HideHoverCard();
}

/// <summary>A scene whose items can be moved with a left-drag. Screen coordinates are DIPs.</summary>
public interface IDraggableScene
{
    /// <summary>Picks up the item under the pointer (with the rest of the selection if it's selected). False over empty space.</summary>
    bool BeginDrag(SKPoint pointer, ViewTransform view);

    /// <summary>Moves the picked-up items by a screen distance since the last call. Returns true if a redraw is needed.</summary>
    bool DragBy(double dx, double dy, ViewTransform view);

    void EndDrag();
}

/// <summary>
/// A scene whose items can be selected: Ctrl+left-drag draws a marquee, Ctrl+click toggles one item, Esc clears.
/// Screen coordinates are DIPs.
/// </summary>
public interface ISelectableScene
{
    /// <summary>Marquee rectangle being dragged (null when the drag ends). Returns true if a redraw is needed.</summary>
    bool SetMarquee(SKRect? screenRect);

    /// <summary>Selects the items inside <paramref name="screenRect"/>; replaces the selection unless <paramref name="additive"/>.</summary>
    bool SelectInRect(SKRect screenRect, ViewTransform view, bool additive);

    /// <summary>Adds or removes the item under the pointer; clicking empty space does nothing.</summary>
    bool ToggleAt(SKPoint pointer, ViewTransform view);

    bool ClearSelection();
}

