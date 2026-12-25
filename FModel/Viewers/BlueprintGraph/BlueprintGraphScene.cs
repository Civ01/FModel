using System;
using System.Collections.Generic;
using System.Linq;
using FModel.Viewers.Core;
using SkiaSharp;
using UEBlueprintGraphViewer;
using UEBlueprintGraphViewer.Nodes;
using static UEBlueprintGraphViewer.Engine.EngineBPData;
using static UEBlueprintGraphViewer.Engine.EngineEnums;

namespace FModel.Viewers.BlueprintGraph;

/// <summary>
/// Draws a decompiled, laid-out <see cref="BPGraph"/> the way the Unreal Editor does: node title colors by node class
/// (blue impure calls, green pure calls, red events…), pin and wire colors by pin type (red bool, blue object, purple
/// class…), exec wires white and thicker, Hermite splines with UE's tangent rules.
/// <para>
/// Geometry (node size, pin anchors) comes from the decompiler (<see cref="BPNode.CalculateSize"/> and the layout), so
/// this class only paints: 34 px header area, 32 px pin rows, connectors 20 px inside the node edges.
/// </para>
/// </summary>
public sealed class BlueprintGraphScene : IViewerScene, IInteractiveScene, ISelectableScene, IDraggableScene
{
    // Graph panel and node body, close to the editor's default dark look.
    public static readonly SKColor Background = new(38, 38, 38);
    private static readonly SKColor GridMinor = new(46, 46, 46);
    private static readonly SKColor GridMajor = new(24, 24, 24);
    private static readonly SKColor NodeBody = new(18, 18, 18, 232);
    private static readonly SKColor NodeBorder = new(0, 0, 0, 255);
    private static readonly SKColor HoverBorder = new(255, 255, 255, 150);
    // The editor's selection outline (orange) and marquee.
    private static readonly SKColor SelectionBorder = new(241, 176, 0);
    // Search matches (cyan, so they don't look selected); the current one is brighter and thicker.
    private static readonly SKColor MatchBorder = new(0, 160, 200);
    private static readonly SKColor CurrentMatchBorder = new(90, 235, 255);
    private static readonly SKColor MarqueeFill = new(255, 255, 255, 24);
    private static readonly SKColor MarqueeBorder = new(255, 255, 255, 150);
    private static readonly SKColor PinText = new(235, 235, 235);
    private static readonly SKColor TitleShadow = new(0, 0, 0, 220);
    private static readonly SKColor CompactText = new(255, 255, 255, 140);
    private static readonly SKColor ValueBox = new(30, 30, 30);
    private static readonly SKColor ValueBorder = new(110, 110, 110);

    private const float CornerRadius = 6f;
    private const float HeaderHeight = 25f;
    private const float TextSize = 12.5f;          // matches the decompiler's 7 px/char size estimate
    private const float BodyTextSize = 28f;        // operator nodes ("+", "==") show their name as the body
    private const float TextLodScale = 0.35f;      // below this, no text
    private const double FocusScale = 0.9;         // zoom at which a found node is easy to read
    private const float DetailLodScale = 0.15f;    // below this, nodes are plain blocks

    // Pin connector shapes (14×14 box, drawn at x-6, y-7), from UEBlueprintGraphViewer's PinConnectorRenderer.
    private static readonly SKPath ExecConnector = SKPath.ParseSvgPathData("M1,1 L1,13 L4,13 L13,7 L4,1 Z");
    private static readonly SKPath DelegateConnector = SKPath.ParseSvgPathData("M4,2 L2,4 L2,10 L4,12 L10,12 L12,10 L12,4 L10,2 Z");
    private static readonly SKPath ArrayConnector = SKPath.ParseSvgPathData("M0,4H4V0H0Z M0,9H4V5H0Z M0,14H4V10H0Z M5,4H9V0H5Z M5,9H9V5H5Z M5,14H9V10H5Z M10,14H14V10H10Z M10,9H14V5H10Z M10,0V4H14V0Z");
    private static readonly SKPath MapKeyConnector = SKPath.ParseSvgPathData("M0,4H4V0H0Z M0,9H4V5H0Z M0,14H4V10H0Z");
    private static readonly SKPath MapValueConnector = SKPath.ParseSvgPathData("M5,4H14V0H5Z M5,9H14V5H5Z M5,14H14V10H5Z");
    private static readonly SKPath SetConnector = SKPath.ParseSvgPathData("M8 1c2.6 0 1 5 3 6-2 1-.4 6-3 6v1c2 0 3 0 3.5-5 0-1 1.5-1 2.5-1V6c-1 0-2.5 0-2.5-1C11 0 10 0 8 0ZM6 1C3.4 1 5 6 3 7c2 1 .4 6 3 6v1c-2 0-3 0-3.5-5C2.5 8 0 8 0 8V6S2.5 6 2.5 5C3 0 4 0 6 0Z");

    private sealed class Wire(GraphPin from, GraphPin to, SKColor color, float thickness)
    {
        public readonly SKColor Color = color;
        public readonly float Thickness = thickness;
        public SKPath Path { get; private set; }
        public SKRect Bounds { get; private set; }

        /// <summary>(Re)builds the curve from the pins' current positions.</summary>
        public void Update()
        {
            Path?.Dispose();
            Path = WirePath(from.X, from.Y, to.X, to.Y);
            Bounds = Path.Bounds;
        }
    }

    /// <summary>Position of a node and its pins (pins store absolute positions).</summary>
    private sealed class Placement(BPNode node)
    {
        private readonly float _x = node.X, _y = node.Y;
        private readonly (GraphPin Pin, float X, float Y)[] _pins = node.Input.Concat(node.Output).Select(p => (p, p.X, p.Y)).ToArray();

        /// <summary>Puts the node at this placement plus an offset.</summary>
        public void Apply(float dx = 0, float dy = 0)
        {
            node.X = _x + dx;
            node.Y = _y + dy;
            foreach (var (pin, x, y) in _pins)
            {
                pin.X = x + dx;
                pin.Y = y + dy;
            }
        }
    }

    private BPGraph _graph;
    private List<BPNode> _nodes = [];
    private List<Wire> _wires = [];
    private Dictionary<BPNode, List<Wire>> _wiresOf = new();
    private WorldBounds? _bounds;
    private BPNode _hovered;
    private GraphPin _hoveredPin;
    private SKPoint? _pointer;
    private readonly HashSet<BPNode> _selected = [];
    private SKRect? _marquee;
    private readonly HashSet<BPNode> _matches = [];
    private BPNode _currentMatch;

    // Where moved nodes were laid out. The view model caches graphs, so they're put back when another graph is shown.
    private readonly Dictionary<BPNode, Placement> _home = new();
    // Nodes being dragged, from where the drag started: applying the total offset avoids accumulating rounding errors.
    private Dictionary<BPNode, Placement> _drag;
    private List<Wire> _dragWires;
    private double _dragX, _dragY;

    public event Action Changed;

    /// <summary>Raised when the set of selected nodes changes.</summary>
    public event Action SelectionChanged;

    /// <summary>Selected nodes in graph order.</summary>
    public IReadOnlyList<BPNode> SelectedNodes => _graph?.Nodes.Where(n => n != null && _selected.Contains(n)).ToList() ?? [];
    public int SelectedCount => _selected.Count;

    public BPGraph Graph => _graph;
    public BPNode HoveredNode => _hovered;
    public GraphPin HoveredPin => _hoveredPin;

    /// <summary>Draw the hover tooltip card (off for PNG export).</summary>
    public bool ShowTooltips { get; set; } = true;
    /// <summary>Hover text lists every function/property flag by its engine name (the toolbar's "Verbose flags").</summary>
    public bool VerboseFlags { get; set; }
    public int NodeCount => _nodes.Count;
    public int WireCount => _wires.Count;

    public bool FlipY => false;
    public bool UniformScale => true;
    public bool PanWithLeftButton => true;
    public double MinZoom => 0.25;
    public double MaxZoom => 1e4;
    public double MaxScale => 2.5;

    public void SetGraph(BPGraph graph)
    {
        foreach (var wire in _wires) wire.Path.Dispose();
        _drag = null;
        _dragWires = null;
        foreach (var placement in _home.Values) placement.Apply();
        _home.Clear();
        _graph = graph;
        _hovered = null;
        _hoveredPin = null;
        var hadSelection = _selected.Count > 0;
        _selected.Clear();
        _marquee = null;
        _matches.Clear();
        _currentMatch = null;
        _nodes = graph?.Nodes.Where(n => n != null).ToList() ?? [];
        _wires = [];
        _wiresOf = new Dictionary<BPNode, List<Wire>>();

        UpdateBounds();
        BuildWires();

        Changed?.Invoke();
        if (hadSelection) SelectionChanged?.Invoke();
    }

    /// <summary>Outlines search matches; the current one stands out. Empty removes the outlines.</summary>
    public void SetMatches(IEnumerable<BPNode> matches, BPNode current)
    {
        _matches.Clear();
        _matches.UnionWith(matches);
        _currentMatch = current;
        Changed?.Invoke();
    }

    /// <summary>Moves the view to a node, zoomed in enough to read it.</summary>
    public void Focus(BPNode node, ViewTransform view)
    {
        // Before the first paint of a new graph the pending fit would undo this, so do that first.
        if (!view.HasBeenFitted && _bounds is { } bounds) view.Fit(bounds, UniformScale, MaxScale);
        view.Focus(new WorldBounds(node.X, node.Y, node.Right, node.Bottom).Inflate(0.05, 0.1), FocusScale);
        Changed?.Invoke();
    }

    private void UpdateBounds() => _bounds = _nodes.Count == 0
        ? null
        : new WorldBounds(_nodes.Min(n => n.X), _nodes.Min(n => n.Y), _nodes.Max(n => n.Right), _nodes.Max(n => n.Bottom))
            .EnsureSize(200, 120).Inflate(0.03, 0.05);

    public bool BeginDrag(SKPoint pointer, ViewTransform view)
    {
        if (NodeAt(pointer, view) is not { } node) return false;
        var moving = _selected.Contains(node) ? _selected : [node];
        _drag = moving.ToDictionary(n => n, n => new Placement(n));
        _dragWires = moving.SelectMany(n => _wiresOf.GetValueOrDefault(n) ?? []).Distinct().ToList();
        _dragX = _dragY = 0;
        foreach (var (moved, placement) in _drag) _home.TryAdd(moved, placement);
        // Draw (and hit-test) the moved nodes on top, so they don't slide under the ones they're pulled away from.
        _nodes = _nodes.Where(n => !_drag.ContainsKey(n)).Concat(_nodes.Where(_drag.ContainsKey)).ToList();
        return true;
    }

    public bool DragBy(double dx, double dy, ViewTransform view)
    {
        if (_drag == null || (dx == 0 && dy == 0)) return false;
        _dragX += dx / view.ScaleX;
        _dragY += dy / view.ScaleY;
        foreach (var placement in _drag.Values) placement.Apply((float) _dragX, (float) _dragY);
        foreach (var wire in _dragWires) wire.Update();
        return true;
    }

    public void EndDrag()
    {
        if (_drag == null) return;
        _drag = null;
        _dragWires = null;
        UpdateBounds();
    }

    public bool SetMarquee(SKRect? screenRect)
    {
        if (_marquee == screenRect) return false;
        _marquee = screenRect;
        return true;
    }

    public bool SelectInRect(SKRect screenRect, ViewTransform view, bool additive)
    {
        var world = new SKRect((float) view.ToWorldX(screenRect.Left), (float) view.ToWorldY(screenRect.Top),
            (float) view.ToWorldX(screenRect.Right), (float) view.ToWorldY(screenRect.Bottom));
        world = SKRect.Create(Math.Min(world.Left, world.Right), Math.Min(world.Top, world.Bottom), Math.Abs(world.Width), Math.Abs(world.Height));
        var hits = _nodes.Where(n => SKRect.Create(n.X, n.Y, n.NodeWidth, n.NodeHeight).IntersectsWith(world)).ToList();
        if (!additive && _selected.SetEquals(hits)) return false;
        if (!additive) _selected.Clear();
        var before = _selected.Count;
        _selected.UnionWith(hits);
        if (additive && _selected.Count == before) return false;
        SelectionChanged?.Invoke();
        return true;
    }

    public bool ToggleAt(SKPoint pointer, ViewTransform view)
    {
        if (NodeAt(pointer, view) is not { } node) return false;
        if (!_selected.Remove(node)) _selected.Add(node);
        SelectionChanged?.Invoke();
        return true;
    }

    public bool ClearSelection()
    {
        if (_selected.Count == 0) return false;
        _selected.Clear();
        SelectionChanged?.Invoke();
        return true;
    }

    /// <summary>Selects every node (headless use and tests).</summary>
    public void SelectAll()
    {
        _selected.UnionWith(_nodes);
        SelectionChanged?.Invoke();
    }

    private void BuildWires()
    {
        var nodeSet = _nodes.ToHashSet();
        foreach (var node in _nodes)
        {
            foreach (var from in node.Output)
            {
                if (from.IsHidden) continue;
                foreach (var to in from.LinkedTo)
                {
                    if (to == null || to.IsHidden || !nodeSet.Contains(to.ParentNode)) continue;
                    var isExec = from.PinType.PinCategory == PinType.exec;
                    var wire = new Wire(from, to, BlueprintGraphColors.PinColor(from.PinType),
                        isExec ? BlueprintGraphColors.ExecWireThickness : BlueprintGraphColors.DataWireThickness);
                    wire.Update();
                    _wires.Add(wire);
                    Add(node, wire);
                    Add(to.ParentNode, wire);
                }
            }
        }

        void Add(BPNode node, Wire wire)
        {
            if (!_wiresOf.TryGetValue(node, out var list)) _wiresOf[node] = list = [];
            list.Add(wire);
        }
    }

    /// <summary>
    /// UE's connection spline: a Hermite curve whose tangent grows with the pin distance
    /// (<c>UGraphEditorSettings::ComputeSplineTangent</c>), drawn here as the equivalent cubic Bézier (control = P ± T/3).
    /// Backward wires (target left of source) get stronger tangents so they loop around.
    /// </summary>
    public static SKPath WirePath(float x0, float y0, float x1, float y1)
    {
        var dx = x1 - x0;
        var dy = Math.Abs(y1 - y0);
        float tangent;
        if (dx >= 0)
            tangent = Math.Min(dx, BlueprintGraphColors.ForwardSplineDeltaRange) + Math.Min(dy, BlueprintGraphColors.ForwardSplineDeltaRange);
        else
            tangent = Math.Min(-dx, BlueprintGraphColors.BackwardSplineHorizontalDeltaRange) * BlueprintGraphColors.BackwardSplineTangentFromHorizontalDelta +
                      Math.Min(dy, BlueprintGraphColors.BackwardSplineVerticalDeltaRange) * BlueprintGraphColors.BackwardSplineTangentFromVerticalDelta;

        var path = new SKPath();
        path.MoveTo(x0, y0);
        path.CubicTo(x0 + tangent / 3f, y0, x1 - tangent / 3f, y1, x1, y1);
        return path;
    }

    public SKRect GetPlotRect(SKSize viewport) => new(0, 0, Math.Max(1, viewport.Width), Math.Max(1, viewport.Height));

    public WorldBounds? GetContentBounds() => _bounds;

    public object HitTest(SKPoint pointer, ViewTransform view) => NodeAt(pointer, view);

    public BPNode NodeAt(SKPoint pointer, ViewTransform view)
    {
        var wx = (float) view.ToWorldX(pointer.X);
        var wy = (float) view.ToWorldY(pointer.Y);
        // Topmost first: nodes are drawn in list order.
        for (var i = _nodes.Count - 1; i >= 0; i--)
        {
            var n = _nodes[i];
            if (wx >= n.X && wx <= n.Right && wy >= n.Y && wy <= n.Bottom) return n;
        }
        return null;
    }

    /// <summary>
    /// Pin under the pointer: the nearest visible pin row (within half a 32 px row) on the pointer's side of the node,
    /// inputs on the left half and outputs on the right. Null over the title or between rows.
    /// </summary>
    public static GraphPin PinAt(BPNode node, float wx, float wy)
    {
        if (node == null || !node.HeaderHidden && wy < node.Y + HeaderHeight) return null;
        var pins = wx < node.X + node.NodeWidth / 2f ? node.Input : node.Output;
        GraphPin best = null;
        var bestDistance = 16f;
        foreach (var pin in pins)
        {
            if (pin.IsHidden) continue;
            var distance = Math.Abs(pin.Y - wy);
            if (distance < bestDistance)
            {
                bestDistance = distance;
                best = pin;
            }
        }
        return best;
    }

    public bool UpdateHover(SKPoint? pointer, ViewTransform view)
    {
        var node = pointer is { } p ? NodeAt(p, view) : null;
        var pin = pointer is { } q && node != null ? PinAt(node, (float) view.ToWorldX(q.X), (float) view.ToWorldY(q.Y)) : null;
        var moved = _pointer != pointer;
        _pointer = node != null ? pointer : null;
        var changed = node != _hovered || pin != _hoveredPin;
        _hovered = node;
        _hoveredPin = pin;
        // The card follows the pointer, so redraw on every move while something is hovered.
        return changed || (moved && node != null && ShowTooltips);
    }

    public void Render(SKCanvas canvas, SKSize viewport, ViewTransform view, ViewerTheme theme)
    {
        canvas.Clear(Background);
        var scale = (float) view.ScaleX;
        DrawGrid(canvas, view, scale);
        if (_graph == null) return;

        var typeface = Typefaces.Get(theme.FontFamily);
        var visible = new SKRect((float) view.VisibleMinX, (float) view.VisibleMinY, (float) view.VisibleMaxX, (float) view.VisibleMaxY);

        canvas.Save();
        canvas.Translate((float) (view.Plot.Left - view.OriginX * view.ScaleX), (float) (view.Plot.Top - view.OriginY * view.ScaleY));
        canvas.Scale(scale);

        DrawWires(canvas, visible, scale);

        using var text = new SKPaint { IsAntialias = true, TextSize = TextSize, Typeface = typeface, Color = PinText };
        using var fill = new SKPaint { IsAntialias = scale > DetailLodScale, Style = SKPaintStyle.Fill };
        using var stroke = new SKPaint { IsAntialias = true, Style = SKPaintStyle.Stroke, StrokeWidth = 1f };
        foreach (var node in _nodes)
        {
            var rect = SKRect.Create(node.X, node.Y, node.NodeWidth, node.NodeHeight);
            if (!rect.IntersectsWith(visible)) continue;
            DrawNode(canvas, node, rect, scale, text, fill, stroke);
            if (_matches.Contains(node)) DrawOutline(canvas, rect, scale, stroke, node == _currentMatch ? CurrentMatchBorder : MatchBorder, node == _currentMatch ? 4f : 2f);
        }

        canvas.Restore();

        if (_marquee is { } marquee)
        {
            using var mf = new SKPaint { Color = MarqueeFill, Style = SKPaintStyle.Fill };
            using var mb = new SKPaint { Color = MarqueeBorder, Style = SKPaintStyle.Stroke, StrokeWidth = 1, PathEffect = SKPathEffect.CreateDash([4, 3], 0) };
            canvas.DrawRect(marquee, mf);
            canvas.DrawRect(marquee, mb);
        }

        if (ShowTooltips && _drag == null) DrawTooltip(canvas, viewport, theme, typeface);
    }

    private void DrawTooltip(SKCanvas canvas, SKSize viewport, ViewerTheme theme, SKTypeface typeface)
    {
        if (_pointer is not { } p || _hovered == null) return;
        var lines = _hoveredPin != null ? BlueprintGraphTooltips.ForPin(_hoveredPin, VerboseFlags) : BlueprintGraphTooltips.ForNode(_hovered, VerboseFlags);
        if (lines.Count == 0) return;

        using var paint = new SKPaint { IsAntialias = true, TextSize = theme.FontSize, Typeface = typeface };
        var metrics = paint.FontMetrics;
        var lineHeight = metrics.Descent - metrics.Ascent + 2;
        const float pad = 7f, swatch = 10f;

        float LineWidth(TooltipLine line)
        {
            paint.FakeBoldText = line.Kind == TooltipLineKind.Title;
            return paint.MeasureText(line.Text) + (line.Swatch != null ? swatch + 6 : 0);
        }

        var width = Math.Min(lines.Max(LineWidth) + pad * 2, Math.Max(120, viewport.Width - 8));
        var height = lineHeight * lines.Count + pad * 2 - 2;

        var x = p.X + 16;
        var y = p.Y + 18;
        if (x + width > viewport.Width - 4) x = p.X - 12 - width;
        if (y + height > viewport.Height - 4) y = p.Y - 12 - height;
        x = Math.Max(4, x);
        y = Math.Max(4, y);

        var rect = SKRect.Create(x, y, width, height);
        using (var bg = new SKPaint { IsAntialias = true, Color = theme.CardBackground })
            canvas.DrawRoundRect(rect, 4, 4, bg);
        using (var border = new SKPaint { IsAntialias = true, Style = SKPaintStyle.Stroke, StrokeWidth = 1, Color = theme.CardBorder })
            canvas.DrawRoundRect(rect, 4, 4, border);

        canvas.Save();
        canvas.ClipRect(SKRect.Inflate(rect, -2, -2));
        using var dot = new SKPaint { IsAntialias = true };
        var baseline = y + pad - metrics.Ascent;
        foreach (var line in lines)
        {
            var tx = x + pad;
            if (line.Swatch is { } color)
            {
                dot.Color = color;
                canvas.DrawCircle(tx + swatch / 2, baseline - (metrics.CapHeight > 0 ? metrics.CapHeight : -metrics.Ascent * 0.7f) / 2, swatch / 2, dot);
                tx += swatch + 6;
            }
            paint.FakeBoldText = line.Kind == TooltipLineKind.Title;
            paint.Color = line.Kind == TooltipLineKind.Dim ? theme.TextDim : theme.Text;
            canvas.DrawText(line.Text, tx, baseline, paint);
            baseline += lineHeight;
        }
        canvas.Restore();
    }

    private void DrawGrid(SKCanvas canvas, ViewTransform view, float scale)
    {
        using var paint = new SKPaint { Style = SKPaintStyle.Stroke, StrokeWidth = 1f };
        if (scale > 0.4f) Lines(16, GridMinor);
        if (scale > 0.12f) Lines(128, GridMajor);
        return;

        void Lines(double cell, SKColor color)
        {
            paint.Color = color;
            var step = cell * scale;
            var startX = Math.Floor(view.VisibleMinX / cell) * cell;
            var startY = Math.Floor(view.VisibleMinY / cell) * cell;
            for (var x = startX; x <= view.VisibleMaxX; x += cell)
            {
                var sx = view.ToScreenX(x);
                canvas.DrawLine(sx, view.Plot.Top, sx, view.Plot.Bottom, paint);
            }
            for (var y = startY; y <= view.VisibleMaxY; y += cell)
            {
                var sy = view.ToScreenY(y);
                canvas.DrawLine(view.Plot.Left, sy, view.Plot.Right, sy, paint);
            }
            _ = step;
        }
    }

    private void DrawWires(SKCanvas canvas, SKRect visible, float scale)
    {
        using var paint = new SKPaint { IsAntialias = true, Style = SKPaintStyle.Stroke, StrokeCap = SKStrokeCap.Round };
        HashSet<Wire> highlighted = null;
        if (_hovered != null && _wiresOf.TryGetValue(_hovered, out var hoveredWires)) highlighted = hoveredWires.ToHashSet();

        foreach (var wire in _wires)
        {
            if (!wire.Bounds.IntersectsWith(visible)) continue;
            var lit = highlighted?.Contains(wire) == true;
            paint.Color = highlighted == null || lit ? wire.Color : wire.Color.WithAlpha(110);
            // Keep wires visible when zoomed out: at least ~1 screen pixel.
            paint.StrokeWidth = Math.Max(wire.Thickness * (lit ? 1.8f : 1f), 1f / scale);
            canvas.DrawPath(wire.Path, paint);
        }
    }

    private void DrawNode(SKCanvas canvas, BPNode node, SKRect rect, float scale, SKPaint text, SKPaint fill, SKPaint stroke)
    {
        var title = BlueprintGraphColors.TitleColor(node);

        if (scale < DetailLodScale)
        {
            fill.Color = node.HeaderHidden ? NodeBody : title.WithAlpha(200);
            canvas.DrawRect(rect, fill);
            if (_selected.Contains(node)) DrawSelection(canvas, rect, scale, stroke);
            return;
        }

        // Body.
        fill.Shader = null;
        fill.Color = NodeBody;
        canvas.DrawRoundRect(rect, CornerRadius, CornerRadius, fill);

        // Variable / compact nodes: body tinted with the variable's type color (UE's colored "Get" pills).
        if (node.TintPin != null)
        {
            var tint = BlueprintGraphColors.PinColor(node.TintPin.PinType);
            var tintRect = node.TintHeaderOnly ? SKRect.Create(rect.Left, rect.Top, rect.Width, Math.Min(34f, rect.Height)) : rect;
            using var shader = SKShader.CreateLinearGradient(new SKPoint(tintRect.Left, 0), new SKPoint(tintRect.Right, 0),
                [NodeBody, tint.WithAlpha(120), NodeBody], [0f, 0.5f, 1f], SKShaderTileMode.Clamp);
            fill.Shader = shader;
            DrawTopRounded(canvas, tintRect, node.TintHeaderOnly, fill);
            fill.Shader = null;
        }

        // Title bar: the class color fading out to the right, like the editor's color spill.
        if (!node.HeaderHidden)
        {
            var header = SKRect.Create(rect.Left, rect.Top, rect.Width, Math.Min(HeaderHeight, rect.Height));
            using var shader = SKShader.CreateLinearGradient(new SKPoint(header.Left, 0), new SKPoint(header.Right, 0),
                [Shade(title, 0.85f).WithAlpha(235), Shade(title, 0.45f).WithAlpha(150), Shade(title, 0.3f).WithAlpha(60)],
                [0f, 0.55f, 1f], SKShaderTileMode.Clamp);
            fill.Shader = shader;
            DrawTopRounded(canvas, header, true, fill);
            fill.Shader = null;
        }

        // Border (white-ish when hovered); selected nodes get the editor's orange outline just outside it.
        stroke.StrokeWidth = node == _hovered ? Math.Max(1.5f, 1.5f / scale) : 1f;
        stroke.Color = node == _hovered ? HoverBorder : NodeBorder;
        canvas.DrawRoundRect(rect, CornerRadius, CornerRadius, stroke);
        if (_selected.Contains(node)) DrawSelection(canvas, rect, scale, stroke);

        var showText = scale >= TextLodScale;
        if (showText)
        {
            if (!node.HeaderHidden)
            {
                text.Color = PinText;
                text.FakeBoldText = true;
                text.TextAlign = node.HeaderCenter ? SKTextAlign.Center : SKTextAlign.Left;
                var titleText = Clip(node.Name, rect.Width - 14, text);
                var tx = node.HeaderCenter ? rect.MidX : rect.Left + 7;
                text.Color = TitleShadow; // UE draws titles with a drop shadow so they read on white/yellow headers
                canvas.DrawText(titleText, tx + 1, rect.Top + 18, text);
                text.Color = PinText;
                canvas.DrawText(titleText, tx, rect.Top + 17, text);
                text.FakeBoldText = false;
            }
            if (node.CompactTitle)
            {
                text.Color = CompactText;
                text.TextAlign = SKTextAlign.Center;
                text.FakeBoldText = true;
                canvas.DrawText(node.Name, rect.MidX, rect.Top + 22, text);
                text.FakeBoldText = false;
            }
            if (node.ShowNameAsBody)
            {
                var size = text.TextSize;
                text.TextSize = BodyTextSize;
                text.Color = CompactText;
                text.TextAlign = SKTextAlign.Center;
                canvas.DrawText(node.Name, rect.MidX, rect.MidY + 10, text);
                text.TextSize = size;
            }
            text.TextAlign = SKTextAlign.Left;
            text.Color = PinText;
        }

        foreach (var pin in node.Input) DrawPin(canvas, node, pin, showText, text, fill, stroke);
        foreach (var pin in node.Output) DrawPin(canvas, node, pin, showText, text, fill, stroke);
    }

    private static void DrawSelection(SKCanvas canvas, SKRect rect, float scale, SKPaint stroke) => DrawOutline(canvas, rect, scale, stroke, SelectionBorder, 2f);

    private static void DrawOutline(SKCanvas canvas, SKRect rect, float scale, SKPaint stroke, SKColor color, float thickness)
    {
        var width = Math.Max(thickness, thickness / scale); // at least that many screen px when zoomed out
        stroke.Color = color;
        stroke.StrokeWidth = width;
        var outer = SKRect.Inflate(rect, width, width);
        canvas.DrawRoundRect(outer, CornerRadius + width, CornerRadius + width, stroke);
        stroke.StrokeWidth = 1f;
    }

    private static void DrawTopRounded(SKCanvas canvas, SKRect rect, bool squareBottom, SKPaint paint)
    {
        if (!squareBottom)
        {
            canvas.DrawRoundRect(rect, CornerRadius, CornerRadius, paint);
            return;
        }
        using var rr = new SKRoundRect();
        rr.SetRectRadii(rect, [new SKPoint(CornerRadius, CornerRadius), new SKPoint(CornerRadius, CornerRadius), SKPoint.Empty, SKPoint.Empty]);
        canvas.DrawRoundRect(rr, paint);
    }

    private static void DrawPin(SKCanvas canvas, BPNode node, GraphPin pin, bool showText, SKPaint text, SKPaint fill, SKPaint stroke)
    {
        if (pin.IsHidden) return;
        var x = pin.IsOutput ? node.Right - 20 : node.X + 20;
        var y = pin.Y;
        var type = pin.PinType;
        var color = BlueprintGraphColors.PinColor(type);
        var connected = pin.IsConnected || pin.LinkedTo.Count > 0;

        SKPath shape = null, second = null;
        var forceFill = false;
        if (type.PinCategory == PinType.exec) shape = ExecConnector;
        else if (type.PinCategory == PinType.Delegate) shape = DelegateConnector;
        else
        {
            shape = type.ContainerType switch
            {
                EPinContainerType.Array => ArrayConnector,
                EPinContainerType.Set => SetConnector,
                EPinContainerType.Map => MapKeyConnector,
                _ => null,
            };
            forceFill = shape != null;
            if (type.ContainerType == EPinContainerType.Map) second = MapValueConnector;
        }

        fill.Shader = null;
        if (shape != null)
        {
            canvas.Save();
            canvas.Translate(x - 6, y - 7);
            if (connected || forceFill)
            {
                fill.Color = color;
                canvas.DrawPath(shape, fill);
            }
            else
            {
                stroke.Color = color;
                stroke.StrokeWidth = 1.5f;
                canvas.DrawPath(shape, stroke);
            }
            if (second != null)
            {
                fill.Color = BlueprintGraphColors.PinColor(type.PinSubCategory);
                canvas.DrawPath(second, fill);
            }
            canvas.Restore();
        }
        else if (type.IsReference)
        {
            // By-reference pins are diamonds in the editor.
            using var diamond = new SKPath();
            diamond.MoveTo(x, y - 6); diamond.LineTo(x + 6, y); diamond.LineTo(x, y + 6); diamond.LineTo(x - 6, y); diamond.Close();
            if (connected) { fill.Color = color; canvas.DrawPath(diamond, fill); }
            else { stroke.Color = color; stroke.StrokeWidth = 1.5f; canvas.DrawPath(diamond, stroke); }
        }
        else if (connected)
        {
            fill.Color = color;
            canvas.DrawCircle(x, y, 6f, fill);
        }
        else
        {
            stroke.Color = color;
            stroke.StrokeWidth = 1.5f;
            canvas.DrawCircle(x, y, 5.25f, stroke);
        }

        if (!showText) return;

        var nameRight = pin.IsOutput ? node.Right - 35 : node.X + 35;
        var nameWidth = 0f;
        if (!pin.IsNameHidden && !string.IsNullOrEmpty(pin.PinFriendlyName))
        {
            text.TextAlign = pin.IsOutput ? SKTextAlign.Right : SKTextAlign.Left;
            canvas.DrawText(pin.PinFriendlyName, nameRight, y + 4f, text);
            nameWidth = text.MeasureText(pin.PinFriendlyName);
            text.TextAlign = SKTextAlign.Left;
        }

        // Default value box for unconnected data inputs.
        if (pin.IsInput && !connected && type.PinCategory != PinType.exec && !string.IsNullOrEmpty(pin.Value))
        {
            var value = Display(pin.Value);
            var left = node.X + 35 + nameWidth + 5;
            var width = Math.Clamp(text.MeasureText(value), 30f, 400f) + 10f;
            var box = SKRect.Create(left, y - 10, Math.Min(width, Math.Max(20f, node.Right - 8 - left)), 20);
            fill.Color = ValueBox;
            canvas.DrawRoundRect(box, 4, 4, fill);
            stroke.Color = ValueBorder;
            stroke.StrokeWidth = 1f;
            canvas.DrawRoundRect(box, 4, 4, stroke);
            canvas.DrawText(Clip(value, box.Width - 10, text), box.Left + 5, y + 4f, text);
        }
    }

    /// <summary>One-line, escaped, at most 55 characters (longer values get "...").</summary>
    private static string Display(string value)
    {
        var s = value.Replace("\r", "\\r").Replace("\n", "\\n").Replace("\t", "\\t");
        return s.Length > 55 ? s[..55] + "..." : s;
    }

    private static string Clip(string s, float maxWidth, SKPaint paint)
    {
        if (string.IsNullOrEmpty(s) || maxWidth <= 0 || paint.MeasureText(s) <= maxWidth) return s ?? string.Empty;
        var lo = 0;
        var hi = s.Length;
        while (lo < hi)
        {
            var mid = (lo + hi + 1) / 2;
            if (paint.MeasureText(s.AsSpan(0, mid)) + paint.MeasureText("…") <= maxWidth) lo = mid; else hi = mid - 1;
        }
        return s[..lo] + "…";
    }

    private static SKColor Shade(SKColor c, float f) => new((byte) (c.Red * f), (byte) (c.Green * f), (byte) (c.Blue * f), c.Alpha);
}
