using System;
using System.Collections.Generic;
using System.Linq;
using FModel.Viewers.Core;
using SkiaSharp;

namespace FModel.Viewers.RefGraph;

/// <summary>
/// Draws a laid-out <see cref="RefGraphModel"/>: kind-colored node cards, import edges with arrows (curves for the
/// layered layout, straight spokes for the radial one),
/// "+N" badges for hidden/unresolved references, hover highlighting and a legend. Pure Skia, no WPF.
/// </summary>
public sealed class RefGraphScene : IViewerScene, IInteractiveScene, IDelayedHoverScene, ISelectableScene
{
    /// <summary>Outline for nodes circular with the root.</summary>
    public static readonly SKColor CircularColor = new(0xE5, 0x48, 0x4D);

    private const float CornerRadius = 6f;
    private const float StripeWidth = 4f;
    private const float Padding = 10f;
    private const float NameSize = 12.5f;
    private const float DetailSize = 10f;
    public const float MinNodeWidth = 150f;
    public const float MaxNodeWidth = 300f;
    private const float MaxCardText = 620f;

    private RefGraphModel _graph;
    private Dictionary<RefNode, HashSet<RefNode>> _neighbours = new();
    private Dictionary<RefNode, List<int>> _edgesOf = new();
    private RefNode _hovered;
    private SKPoint? _card;
    private HashSet<RefNode> _selected = [];
    private SKRect? _marquee;

    // Edge geometry is static per graph: built once, drawn as one path (thousands of edges per frame otherwise).
    private SKPath[] _edgePaths = [];
    private SKPath _allEdges = new();
    private SKPath _primaryEdges = new();

    /// <summary>Above this many edges only the discovery (primary) edges are drawn unless <see cref="ShowAllEdges"/>.</summary>
    public const int DenseEdgeThreshold = 1500;

    private bool _showAllEdges;
    /// <summary>Draw every edge even for dense graphs. Hovering a node always shows all of its edges.</summary>
    public bool ShowAllEdges
    {
        get => _showAllEdges;
        set
        {
            if (_showAllEdges == value) return;
            _showAllEdges = value;
            Changed?.Invoke();
        }
    }

    public bool IsDense => _graph != null && _graph.Edges.Count > DenseEdgeThreshold;
    public bool DrawsAllEdges => !IsDense || _showAllEdges;
    /// <summary>Edges of a dense graph that are drawn without hovering.</summary>
    public int PrimaryEdgeCount => _graph?.Edges.Count(DrawnWhenDense) ?? 0;
    private static bool DrawnWhenDense(RefEdge edge) => edge.IsPrimary || edge.From.IsRoot || edge.To.IsRoot;

    private RefGraphTypeFilter _filter;
    private SKPath _filterEdges = new();
    private string _typeFilter;
    /// <summary>Class whose nodes stand out while all others are dimmed; null for no filter. Positions don't change.</summary>
    public string TypeFilter
    {
        get => _typeFilter;
        set
        {
            _typeFilter = value;
            RefreshFilter();
        }
    }

    /// <summary>Finds the filtered nodes again, after the graph or the nodes' classes changed. Only on the thread that draws.</summary>
    public void RefreshFilter()
    {
        _filter = _graph == null || _typeFilter == null ? null : new RefGraphTypeFilter(_graph, _typeFilter);
        _filterEdges.Dispose();
        _filterEdges = new SKPath();
        if (_filter != null)
            foreach (var i in _filter.Edges) _filterEdges.AddPath(_edgePaths[i]);
        Changed?.Invoke();
    }

    public event Action Changed;

    /// <summary>Raised when the set of selected nodes changes.</summary>
    public event Action SelectionChanged;

    /// <summary>Selected nodes in graph order.</summary>
    public IReadOnlyList<RefNode> SelectedNodes => _graph?.Nodes.Where(_selected.Contains).ToList() ?? [];
    public int SelectedCount => _selected.Count;
    public bool IsSelected(RefNode node) => _selected.Contains(node);

    public RefGraphModel Graph => _graph;
    public RefNode HoveredNode => _hovered;

    /// <summary>The containers a node's package is stored in, the one it's read from first, for its hover card; asked when the card is drawn. May return null.</summary>
    public Func<RefNode, IReadOnlyList<(string Name, long Size)>> ContainersOf { get; set; }

    public bool FlipY => false;
    public bool UniformScale => true;
    public bool PanWithLeftButton => true;
    public double MinZoom => 0.5;
    public double MaxZoom => 1e4;
    public double MaxScale => 3;

    public RefGraphScene(RefGraphModel graph = null)
    {
        SetGraph(graph);
    }

    public void SetGraph(RefGraphModel graph)
    {
        _graph = graph;
        _hovered = null;
        _card = null;
        _marquee = null;
        // Packages that are still drawn stay selected.
        var selected = _selected.Count;
        _selected = graph == null ? [] : _selected.Select(n => graph.TryGetNode(n.Id, out var now) ? now : null).Where(n => n != null).ToHashSet();
        _neighbours = new Dictionary<RefNode, HashSet<RefNode>>();
        _edgesOf = new Dictionary<RefNode, List<int>>();
        BuildEdgeGeometry();
        if (graph != null)
        {
            foreach (var node in graph.Nodes)
            {
                _neighbours[node] = new HashSet<RefNode>();
                _edgesOf[node] = new List<int>();
            }
            for (var i = 0; i < graph.Edges.Count; i++)
            {
                var edge = graph.Edges[i];
                _neighbours[edge.From].Add(edge.To);
                _neighbours[edge.To].Add(edge.From);
                _edgesOf[edge.From].Add(i);
                _edgesOf[edge.To].Add(i);
            }
        }
        RefreshFilter();
        if (_selected.Count != selected) SelectionChanged?.Invoke();
    }

    private void BuildEdgeGeometry()
    {
        foreach (var path in _edgePaths) path.Dispose();
        _allEdges.Dispose();
        _primaryEdges.Dispose();

        _allEdges = new SKPath();
        _primaryEdges = new SKPath();
        if (_graph == null)
        {
            _edgePaths = [];
            return;
        }

        _edgePaths = new SKPath[_graph.Edges.Count];
        for (var i = 0; i < _graph.Edges.Count; i++)
        {
            var edge = _graph.Edges[i];
            SKPath path;
            if (_graph.LayoutKind == RefGraphLayoutKind.Radial)
            {
                path = RadialEdgePath(edge.From, edge.To);
            }
            else
            {
                path = EdgePath(edge.From, edge.To);
                AddArrow(path, edge.To);
            }
            _edgePaths[i] = path;
            _allEdges.AddPath(path);
            if (DrawnWhenDense(edge)) _primaryEdges.AddPath(path);
        }
    }

    /// <summary>Call after node kinds/classes changed (async type resolution).</summary>
    public void NotifyNodesChanged() => Changed?.Invoke();

    /// <summary>Width for a node card that fits its name.</summary>
    public static float MeasureNodeWidth(RefNode node, string fontFamily = "Segoe UI")
    {
        using var paint = new SKPaint { TextSize = NameSize, Typeface = Typefaces.Get(fontFamily) };
        var width = paint.MeasureText(node.Name) + StripeWidth + Padding * 2 + 6;
        return Math.Clamp(width, MinNodeWidth, MaxNodeWidth);
    }

    public SKRect GetPlotRect(SKSize viewport) => new(0, 0, Math.Max(1, viewport.Width), Math.Max(1, viewport.Height));

    public WorldBounds? GetContentBounds()
    {
        if (_graph == null || _graph.Nodes.Count == 0) return null;
        var minX = _graph.Nodes.Min(n => n.X);
        var minY = _graph.Nodes.Min(n => n.Y);
        var maxX = _graph.Nodes.Max(n => n.X + n.Width);
        var maxY = _graph.Nodes.Max(n => n.Y + n.Height);
        const float margin = 40;
        return new WorldBounds(minX - margin, minY - margin, maxX + margin, maxY + margin);
    }

    public object HitTest(SKPoint pointer, ViewTransform view) => NodeAt(pointer, view);

    public RefNode NodeAt(SKPoint pointer, ViewTransform view)
    {
        if (_graph == null) return null;
        var wx = (float) view.ToWorldX(pointer.X);
        var wy = (float) view.ToWorldY(pointer.Y);
        for (var i = _graph.Nodes.Count - 1; i >= 0; i--)
        {
            var n = _graph.Nodes[i];
            if (wx >= n.X && wx <= n.X + n.Width && wy >= n.Y && wy <= n.Y + n.Height)
                return n;
        }
        return null;
    }

    public bool UpdateHover(SKPoint? pointer, ViewTransform view)
    {
        var hovered = pointer is { } p ? NodeAt(p, view) : null;
        if (hovered == _hovered) return false;
        _hovered = hovered;
        _card = null;
        return true;
    }

    public bool SetMarquee(SKRect? screenRect)
    {
        if (_marquee == screenRect) return false;
        _marquee = screenRect;
        return true;
    }

    /// <summary>With a type filter, the box and Select All only take nodes of that class.</summary>
    private IEnumerable<RefNode> Selectable => _graph == null ? [] : _filter == null ? _graph.Nodes : _filter.Matches;

    public bool SelectInRect(SKRect screenRect, ViewTransform view, bool additive)
    {
        var world = SelectionStyle.ToWorld(screenRect, view);
        var hits = Selectable.Where(n => SKRect.Create(n.X, n.Y, n.Width, n.Height).IntersectsWith(world)).ToHashSet();
        if (additive) hits.UnionWith(_selected);
        return Select(hits);
    }

    /// <summary>Any node, also one the type filter dims.</summary>
    public bool ToggleAt(SKPoint pointer, ViewTransform view)
    {
        if (NodeAt(pointer, view) is not { } node) return false;
        if (!_selected.Remove(node)) _selected.Add(node);
        SelectionChanged?.Invoke();
        return true;
    }

    public bool SelectAll() => Select(Selectable.ToHashSet());

    public bool ClearSelection() => Select([]);

    private bool Select(HashSet<RefNode> nodes)
    {
        if (_selected.SetEquals(nodes)) return false;
        _selected = nodes;
        SelectionChanged?.Invoke();
        return true;
    }

    public bool WantsHoverCard => _hovered != null && _card == null;

    public bool ShowHoverCard(SKPoint pointer)
    {
        if (!WantsHoverCard) return false;
        _card = pointer;
        return true;
    }

    public bool HideHoverCard()
    {
        if (_card == null) return false;
        _card = null;
        return true;
    }

    /// <summary>One line per copy, the one the game reads first.</summary>
    public static IEnumerable<TooltipLine> DescribeCopies(IReadOnlyList<(string Name, long Size)> containers)
    {
        yield return new TooltipLine($"Stored in {containers.Count} archives:", TooltipLineKind.Dim);
        for (var i = 0; i < containers.Count; i++)
        {
            var size = containers[i].Size.ToString("N0", System.Globalization.CultureInfo.InvariantCulture);
            yield return new TooltipLine($"  {containers[i].Name}  ·  {size} bytes{(i == 0 ? "  ·  read by the game" : "")}", i == 0 ? TooltipLineKind.Normal : TooltipLineKind.Dim);
        }
    }

    private void DrawHoverCard(SKCanvas canvas, SKSize viewport, ViewerTheme theme, SKTypeface typeface)
    {
        if (_card is not { } at || _hovered == null) return;
        using var text = new SKPaint { TextSize = theme.FontSize, Typeface = typeface };
        var lines = HoverCard.WrapPath(_hovered.Path, Math.Min(MaxCardText, HoverCard.TextWidth(viewport)), line => text.MeasureText(line))
            .Select(line => new TooltipLine(line)).ToList();
        var containers = ContainersOf?.Invoke(_hovered) ?? [];
        if (containers.Count == 1) lines.Add(new TooltipLine($"Container: {containers[0].Name}", TooltipLineKind.Dim));
        else if (containers.Count > 1) lines.AddRange(DescribeCopies(containers));
        HoverCard.Draw(canvas, viewport, theme, typeface, lines, at);
    }

    public void Render(SKCanvas canvas, SKSize viewport, ViewTransform view, ViewerTheme theme)
    {
        canvas.Clear(theme.Background);
        if (_graph == null || _graph.Nodes.Count == 0) return;

        var typeface = Typefaces.Get(theme.FontFamily);
        var scale = (float) view.ScaleX;

        var visible = new SKRect((float) view.VisibleMinX, (float) view.VisibleMinY, (float) view.VisibleMaxX, (float) view.VisibleMaxY);
        visible.Inflate(20, 20);

        canvas.Save();
        canvas.Translate((float) (view.Plot.Left - view.OriginX * view.ScaleX), (float) (view.Plot.Top - view.OriginY * view.ScaleY));
        canvas.Scale(scale);

        var focus = _hovered != null ? _neighbours[_hovered] : null;
        DrawEdges(canvas, theme, visible, focus, scale);
        DrawNodes(canvas, theme, typeface, visible, focus, scale);

        canvas.Restore();
        DrawLegend(canvas, viewport, theme, typeface);
        if (_marquee is { } marquee) SelectionStyle.DrawMarquee(canvas, marquee);
        DrawHoverCard(canvas, viewport, theme, typeface);
    }

    private void DrawEdges(SKCanvas canvas, ViewerTheme theme, SKRect visible, HashSet<RefNode> focus, float scale)
    {
        // Hairlines (StrokeWidth 0): always 1 device pixel and no stroking/tessellation, which matters with
        // thousands of curves. A real width only when zoomed in enough for it to show.
        var width = scale >= 1f ? 1.4f : 0f;
        using var normal = new SKPaint { IsAntialias = true, Style = SKPaintStyle.Stroke, StrokeWidth = width, Color = theme.TextDim.WithAlpha(focus != null ? (byte) 40 : _filter != null ? (byte) 25 : (byte) 150) };
        canvas.DrawPath(DrawsAllEdges ? _allEdges : _primaryEdges, normal);
        if (_filter != null)
        {
            normal.Color = theme.TextDim.WithAlpha(focus != null ? (byte) 40 : (byte) 150);
            canvas.DrawPath(_filterEdges, normal);
        }

        if (_hovered == null || !_edgesOf.TryGetValue(_hovered, out var lit)) return;
        using var highlight = new SKPaint { IsAntialias = true, Style = SKPaintStyle.Stroke, StrokeWidth = 2.2f / Math.Min(scale, 1f), Color = theme.Accent };
        foreach (var i in lit)
            canvas.DrawPath(_edgePaths[i], highlight);
    }

    /// <summary>Cubic curve from the importer's right side to the imported node's left side; loops around for back edges.</summary>
    private static SKPath EdgePath(RefNode from, RefNode to)
    {
        var start = new SKPoint(from.X + from.Width, from.Y + from.Height / 2);
        var end = new SKPoint(to.X - 1, to.Y + to.Height / 2);
        var path = new SKPath();
        path.MoveTo(start);

        var dx = end.X - start.X;
        if (dx >= 20)
        {
            var c = Math.Max(dx * 0.5f, 30f);
            path.CubicTo(start.X + c, start.Y, end.X - c, end.Y, end.X, end.Y);
        }
        else
        {
            // Back edge (cycle or same layer): swing out to the right and come back in from the left.
            var bulge = 60f + Math.Abs(dx) * 0.2f;
            var dy = end.Y - start.Y;
            var midY = Math.Abs(dy) < 10 ? start.Y - from.Height : (start.Y + end.Y) / 2;
            path.CubicTo(start.X + bulge, start.Y, start.X + bulge, midY, (start.X + end.X) / 2, midY);
            path.CubicTo(end.X - bulge, midY, end.X - bulge, end.Y, end.X, end.Y);
        }
        return path;
    }

    /// <summary>
    /// Radial layout: straight line between the two cards along the line joining their centers, from the border of one
    /// to the border of the other, with an open arrowhead at the target.
    /// </summary>
    private static SKPath RadialEdgePath(RefNode from, RefNode to)
    {
        var a = new SKPoint(from.X + from.Width / 2, from.Y + from.Height / 2);
        var b = new SKPoint(to.X + to.Width / 2, to.Y + to.Height / 2);
        var path = new SKPath();
        var dx = b.X - a.X;
        var dy = b.Y - a.Y;
        var length = MathF.Sqrt(dx * dx + dy * dy);
        if (length < 1e-3f) return path;

        var ux = dx / length;
        var uy = dy / length;
        var start = BorderDistance(from, ux, uy);
        var end = length - BorderDistance(to, ux, uy) - 1;
        if (end <= start) return path;

        var tail = new SKPoint(a.X + ux * start, a.Y + uy * start);
        var tip = new SKPoint(a.X + ux * end, a.Y + uy * end);
        path.MoveTo(tail);
        path.LineTo(tip);

        const float size = 7f;
        // Chevron: back along the edge, then out to either side.
        var bx = tip.X - ux * size;
        var by = tip.Y - uy * size;
        path.MoveTo(bx - uy * size * 0.6f, by + ux * size * 0.6f);
        path.LineTo(tip);
        path.LineTo(bx + uy * size * 0.6f, by - ux * size * 0.6f);
        return path;

        // Distance from a card's center to its border along (ux, uy).
        static float BorderDistance(RefNode node, float ux, float uy)
        {
            var tx = MathF.Abs(ux) > 1e-6f ? node.Width / 2 / MathF.Abs(ux) : float.MaxValue;
            var ty = MathF.Abs(uy) > 1e-6f ? node.Height / 2 / MathF.Abs(uy) : float.MaxValue;
            return MathF.Min(tx, ty);
        }
    }

    /// <summary>Open arrowhead at the target, stroked together with the edge.</summary>
    private static void AddArrow(SKPath path, RefNode to)
    {
        const float size = 7f;
        var tip = new SKPoint(to.X - 1, to.Y + to.Height / 2);
        path.MoveTo(tip.X - size, tip.Y - size * 0.6f);
        path.LineTo(tip);
        path.LineTo(tip.X - size, tip.Y + size * 0.6f);
    }

    private void DrawNodes(SKCanvas canvas, ViewerTheme theme, SKTypeface typeface, SKRect visible, HashSet<RefNode> focus, float scale)
    {
        var drawText = scale * NameSize >= 5f;
        using var fill = new SKPaint { IsAntialias = true };
        using var stroke = new SKPaint { IsAntialias = true, Style = SKPaintStyle.Stroke };
        using var stripe = new SKPaint { IsAntialias = true };
        using var name = new SKPaint { IsAntialias = true, TextSize = NameSize, Typeface = typeface, FakeBoldText = true };
        using var detail = new SKPaint { IsAntialias = true, TextSize = DetailSize, Typeface = typeface };

        foreach (var node in _graph.Nodes)
        {
            var rect = SKRect.Create(node.X, node.Y, node.Width, node.Height);
            if (!rect.IntersectsWith(visible)) continue;

            var dimmed = focus != null && node != _hovered && !focus.Contains(node);
            var alpha = dimmed ? (byte) 90 : (byte) 255;
            // Around the pointer everything shows as usual.
            if (_filter != null && !node.IsRoot && (focus == null || dimmed) && !_filter.Matches.Contains(node))
                alpha = Math.Min(alpha, _filter.OnTheWay.Contains(node) ? (byte) 130 : (byte) 45);
            var kindColor = AssetKinds.Color(node.Kind);

            fill.Color = (node == _hovered ? Lighten(theme.PlotBackground, 0.08f) : theme.PlotBackground).WithAlpha(alpha);
            canvas.DrawRoundRect(rect, CornerRadius, CornerRadius, fill);

            // Kind stripe on the left edge.
            canvas.Save();
            canvas.ClipRoundRect(new SKRoundRect(rect, CornerRadius, CornerRadius), antialias: true);
            stripe.Color = kindColor.WithAlpha(alpha);
            canvas.DrawRect(SKRect.Create(rect.Left, rect.Top, StripeWidth, rect.Height), stripe);
            canvas.Restore();

            stroke.StrokeWidth = node.IsRoot ? 2.5f : 1f;
            stroke.Color = (node.IsRoot ? theme.Accent : node == _hovered ? theme.Text.WithAlpha(160) : theme.Border).WithAlpha(node.IsRoot ? (byte) 255 : alpha);
            canvas.DrawRoundRect(rect, CornerRadius, CornerRadius, stroke);
            if (node.IsCircular)
            {
                // Outside the normal border so it stays visible on hover and at low zoom.
                stroke.StrokeWidth = Math.Max(2f, 1.5f / scale);
                stroke.Color = CircularColor.WithAlpha(alpha);
                var ring = rect;
                ring.Inflate(1.5f, 1.5f);
                canvas.DrawRoundRect(ring, CornerRadius + 1.5f, CornerRadius + 1.5f, stroke);
            }

            if (drawText)
            {
                var textLeft = rect.Left + StripeWidth + Padding;
                var textWidth = rect.Right - Padding - textLeft;
                name.Color = theme.Text.WithAlpha(alpha);
                canvas.DrawText(Ellipsize(node.Name, name, textWidth, middle: false), textLeft, rect.Top + 19, name);

                var kindLabel = node.ClassName ?? AssetKinds.Label(node.Kind);
                detail.Color = kindColor.WithAlpha(Math.Min(alpha, (byte) 230));
                var kindText = node.Kind == AssetKind.Other && node.ClassName == null ? "" : kindLabel;
                var kindWidth = kindText.Length > 0 ? detail.MeasureText(kindText + "  ") : 0;
                if (kindText.Length > 0) canvas.DrawText(kindText, textLeft, rect.Top + 35, detail);

                detail.Color = theme.TextDim.WithAlpha(alpha);
                canvas.DrawText(Ellipsize(ShortDirectory(node.Directory), detail, textWidth - kindWidth, middle: true), textLeft + kindWidth, rect.Top + 35, detail);
            }

            // Never dimmed: what's selected has to be seen, with a filter too.
            if (_selected.Contains(node)) SelectionStyle.DrawOutline(canvas, rect, CornerRadius, scale, stroke, SelectionStyle.Border);
            DrawBadges(canvas, theme, typeface, node, rect, alpha);
        }
    }

    private enum PillAnchor { Center, RightEdge, LeftEdge }

    private static readonly SKColor CopiesBackground = new(0x5B, 0x3F, 0x8C), CopiesText = new(0xE9, 0xDD, 0xFF);

    private static void DrawBadges(SKCanvas canvas, ViewerTheme theme, SKTypeface typeface, RefNode node, SKRect rect, byte alpha)
    {
        // Hidden referencers on the bottom-left corner (they'd come in from the left), hidden dependencies bottom-right.
        // Corners, not edge midpoints, so they don't cover where edges attach.
        if (node.HiddenReferencers > 0)
            DrawPill(canvas, typeface, $"+{node.HiddenReferencers}", new SKPoint(rect.Left, rect.Bottom), PillAnchor.Center, theme.Border, theme.Text, alpha);
        if (node.HiddenDependencies > 0)
            DrawPill(canvas, typeface, $"+{node.HiddenDependencies}", new SKPoint(rect.Right, rect.Bottom), PillAnchor.Center, theme.Border, theme.Text, alpha);
        if (node.Copies > 1)
            DrawPill(canvas, typeface, $"×{node.Copies}", new SKPoint(rect.Left + 6, rect.Top), PillAnchor.LeftEdge, CopiesBackground, CopiesText, alpha);
        if (node.UnresolvedCount > 0)
            DrawPill(canvas, typeface, $"{node.UnresolvedCount}?", new SKPoint(rect.Right - 6, rect.Top), PillAnchor.RightEdge,
                new SKColor(0x8A, 0x6A, 0x1E), new SKColor(0xFF, 0xE8, 0xB0), alpha);
    }

    private static void DrawPill(SKCanvas canvas, SKTypeface typeface, string text, SKPoint anchor, PillAnchor mode, SKColor background, SKColor foreground, byte alpha)
    {
        using var paint = new SKPaint { IsAntialias = true, TextSize = 9.5f, Typeface = typeface, FakeBoldText = true };
        var width = paint.MeasureText(text) + 8;
        const float height = 14;
        var left = mode switch { PillAnchor.Center => anchor.X - width / 2, PillAnchor.RightEdge => anchor.X - width, _ => anchor.X };
        var rect = SKRect.Create(left, anchor.Y - height / 2, width, height);
        paint.Color = background.WithAlpha(alpha);
        canvas.DrawRoundRect(rect, height / 2, height / 2, paint);
        paint.Color = foreground.WithAlpha(alpha);
        canvas.DrawText(text, rect.Left + 4, rect.MidY + 3.5f, paint);
    }

    private void DrawLegend(SKCanvas canvas, SKSize viewport, ViewerTheme theme, SKTypeface typeface)
    {
        var kinds = _graph.Nodes.Select(n => n.Kind).Distinct().OrderBy(k => k).ToList();
        if (kinds.Count == 0) return;

        using var text = new SKPaint { IsAntialias = true, TextSize = 10.5f, Typeface = typeface, Color = theme.TextDim };
        using var dot = new SKPaint { IsAntialias = true };
        var x = 10f;
        var y = viewport.Height - 12f;
        foreach (var kind in kinds)
        {
            var label = AssetKinds.Label(kind);
            dot.Color = AssetKinds.Color(kind);
            canvas.DrawCircle(x + 4, y - 4, 4, dot);
            canvas.DrawText(label, x + 12, y, text);
            x += 12 + text.MeasureText(label) + 14;
        }

        if (_graph.CircularDrawn > 0)
        {
            using var ring = new SKPaint { IsAntialias = true, Style = SKPaintStyle.Stroke, StrokeWidth = 2f, Color = CircularColor };
            canvas.DrawRoundRect(SKRect.Create(x, y - 8, 12, 8), 2, 2, ring);
            canvas.DrawText("Circular with root", x + 18, y, text);
            x += 18 + text.MeasureText("Circular with root") + 14;
        }

        if (_graph.Nodes.Any(n => n.Copies > 1))
        {
            DrawPill(canvas, typeface, "×2", new SKPoint(x, y - 4), PillAnchor.LeftEdge, CopiesBackground, CopiesText, 255);
            canvas.DrawText("In several archives", x + 24, y, text);
        }
    }

    private static string ShortDirectory(string directory)
    {
        // "Game/Content/Characters/Hero" → "/Game/Characters/Hero"-ish: drop the Content folder for brevity.
        var idx = directory.IndexOf("/Content/", StringComparison.OrdinalIgnoreCase);
        return idx > 0 ? directory[..idx] + directory[(idx + 8)..] : directory;
    }

    private static string Ellipsize(string text, SKPaint paint, float maxWidth, bool middle)
    {
        if (string.IsNullOrEmpty(text) || maxWidth <= 0) return string.Empty;
        if (paint.MeasureText(text) <= maxWidth) return text;

        const string ellipsis = "…";
        int lo = 0, hi = text.Length;
        while (lo < hi)
        {
            var mid = (lo + hi + 1) / 2;
            var candidate = middle ? text[..(mid / 2)] + ellipsis + text[^(mid - mid / 2)..] : text[..mid] + ellipsis;
            if (paint.MeasureText(candidate) <= maxWidth) lo = mid;
            else hi = mid - 1;
        }
        return middle ? text[..(lo / 2)] + ellipsis + text[^(lo - lo / 2)..] : text[..lo] + ellipsis;
    }

    private static SKColor Lighten(SKColor color, float amount) => new(
        (byte) Math.Min(255, color.Red + 255 * amount),
        (byte) Math.Min(255, color.Green + 255 * amount),
        (byte) Math.Min(255, color.Blue + 255 * amount),
        color.Alpha);
}
