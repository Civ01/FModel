using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;

namespace FModel.Viewers.RefGraph;

/// <summary>
/// Radial layout for single-direction graphs (only referencers or only dependencies): the root in the middle, one ring
/// per traversal depth around it, so the graph spreads in all directions instead of leaving one side empty.
/// <para>
/// Works in "cell" coordinates where a card plus its gaps is a 1 × 1 square (x in card widths, y in card heights), so
/// rings are circles there and ellipses on screen, matching the wide, flat card shape. Each node gets a wedge of the
/// circle proportional to the leaves under it (children stay next to their parent, grouped by kind), and is placed as
/// close to its wedge center as spacing allows. Rings that can't hold their nodes split into several staggered
/// sub-rings, which fills a disc instead of one huge circle.
/// </para>
/// </summary>
public static class RefGraphRadialLayout
{
    public const float GapX = 28f;
    public const float GapY = 18f;
    /// <summary>Radius of the first ring, in cells.</summary>
    public const double FirstRing = 1.6;
    /// <summary>Distance between sub-rings of one depth, in cells (≥ 1 on the axes; diagonals rely on <see cref="GapY"/>).</summary>
    public const double SubRingSpacing = 1.25;
    /// <summary>Extra distance between depths, so each depth reads as its own band.</summary>
    public const double BandGap = 0.6;
    /// <summary>Average spacing two unit squares need along a circle (mean of 1 / max(|sin|, |cos|)), plus slack.</summary>
    private const double CapacityPitch = 1.122 * 1.15;

    public static void Apply(RefGraphModel graph, Func<RefNode, float> measureWidth, CancellationToken cancellationToken = default)
    {
        graph.LayoutKind = RefGraphLayoutKind.Radial;
        foreach (var node in graph.Nodes)
        {
            node.Width = measureWidth(node);
            node.Height = RefGraphLayout.NodeHeight;
        }

        var cellW = graph.Nodes.Max(n => n.Width) + GapX;
        var cellH = RefGraphLayout.NodeHeight + GapY;
        var root = graph.Root;
        root.X = -root.Width / 2;
        root.Y = -root.Height / 2;
        if (graph.Nodes.Count == 1) return;

        var children = BuildTree(graph);
        cancellationToken.ThrowIfCancellationRequested();

        // --- Wedges: leaf count per subtree, then each child takes its share of the parent's wedge.
        var leaves = new Dictionary<RefNode, int>(graph.Nodes.Count);
        int CountLeaves(RefNode node)
        {
            var sum = 0;
            foreach (var child in children[node]) sum += CountLeaves(child);
            leaves[node] = Math.Max(1, sum);
            return leaves[node];
        }
        CountLeaves(root);

        var target = new Dictionary<RefNode, double>(graph.Nodes.Count);
        void AssignWedge(RefNode node, double from, double to)
        {
            target[node] = Normalize((from + to) / 2);
            var a = from;
            foreach (var child in children[node])
            {
                var span = (to - from) * leaves[child] / leaves[node];
                AssignWedge(child, a, a + span);
                a += span;
            }
        }
        AssignWedge(root, -Math.PI / 2, 3 * Math.PI / 2);

        // --- Rings, one band of sub-rings per depth.
        var rings = graph.Nodes.Where(n => !n.IsRoot).GroupBy(n => n.Depth).OrderBy(g => g.Key);
        var radius = 0.0;
        foreach (var ring in rings)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var nodes = ring.OrderBy(n => target[n]).ToList();
            var start = radius == 0 ? FirstRing : radius + SubRingSpacing + BandGap;

            var radii = new List<double>();
            var capacity = new List<int>();
            var total = 0;
            while (total < nodes.Count)
            {
                var r = start + radii.Count * SubRingSpacing;
                var cap = Math.Max(1, (int) Math.Floor(2 * Math.PI * r / CapacityPitch));
                radii.Add(r);
                capacity.Add(cap);
                total += cap;
            }

            // Share the nodes out in proportion to each sub-ring's capacity, then interleave them in angular order so
            // neighbours alternate between sub-rings (staggered, like bricks).
            var quota = Apportion(nodes.Count, capacity);
            var members = radii.Select(_ => new List<RefNode>()).ToList();
            foreach (var node in nodes)
            {
                var best = -1;
                var bestFill = double.MaxValue;
                for (var j = 0; j < radii.Count; j++)
                {
                    if (members[j].Count >= quota[j]) continue;
                    var fill = (members[j].Count + 0.5) / quota[j];
                    if (fill < bestFill) { bestFill = fill; best = j; }
                }
                members[best].Add(node);
            }

            for (var j = 0; j < radii.Count; j++)
            {
                if (members[j].Count == 0) continue;
                var r = radii[j];
                var targets = members[j].Select(n => target[n]).ToArray();
                // Spacing depends on where a card ends up (wide cards need more room at the top than at the sides),
                // so place once with the target angles, then again with the placed ones.
                var angles = targets;
                for (var pass = 0; pass < 2; pass++)
                    angles = PlaceOnCircle(targets, Separations(angles, r));

                for (var i = 0; i < members[j].Count; i++)
                {
                    var node = members[j][i];
                    var cx = (float) (r * Math.Cos(angles[i]) * cellW);
                    var cy = (float) (r * Math.Sin(angles[i]) * cellH);
                    node.X = cx - node.Width / 2;
                    node.Y = cy - node.Height / 2;
                }
                radius = Math.Max(radius, r);
            }
        }
    }

    /// <summary>
    /// Spanning tree from the discovery (primary) edges: each node's parent is the node one level closer to the root
    /// that brought it into the graph. Children are sorted by kind, then name, so kinds form sectors.
    /// </summary>
    private static Dictionary<RefNode, List<RefNode>> BuildTree(RefGraphModel graph)
    {
        var parent = new Dictionary<RefNode, RefNode>(graph.Nodes.Count);
        void Link(RefEdge edge, bool primaryOnly)
        {
            if (primaryOnly && !edge.IsPrimary) return;
            var (child, other) = edge.From.Depth > edge.To.Depth ? (edge.From, edge.To) : (edge.To, edge.From);
            if (child.IsRoot || child.Depth != other.Depth + 1 || parent.ContainsKey(child)) return;
            parent[child] = other;
        }
        foreach (var edge in graph.Edges) Link(edge, primaryOnly: true);
        foreach (var edge in graph.Edges) Link(edge, primaryOnly: false);

        var children = graph.Nodes.ToDictionary(n => n, _ => new List<RefNode>());
        foreach (var node in graph.Nodes)
        {
            if (node.IsRoot) continue;
            children[parent.GetValueOrDefault(node, graph.Root)].Add(node);
        }
        foreach (var list in children.Values)
            list.Sort((a, b) =>
            {
                var c = a.Kind.CompareTo(b.Kind);
                return c != 0 ? c : string.CompareOrdinal(a.Name, b.Name);
            });
        return children;
    }

    /// <summary>
    /// Angle needed between each node and the next one on a circle of radius <paramref name="r"/> cells, for unit
    /// squares that stay axis-aligned: along direction u they need 1 / max(|ux|, |uy|) (1 on the axes, √2 diagonally).
    /// </summary>
    private static double[] Separations(double[] angles, double r)
    {
        var n = angles.Length;
        var sep = new double[n];
        for (var i = 0; i < n; i++)
        {
            var a = Pitch(angles[i]);
            var b = Pitch(angles[(i + 1) % n]);
            sep[i] = (a + b) / 2 / r;
        }
        return sep;

        static double Pitch(double angle) => 1 / Math.Max(Math.Abs(Math.Sin(angle)), Math.Abs(Math.Cos(angle)));
    }

    /// <summary>
    /// Positions on a circle as close as possible (least squares) to <paramref name="targets"/> (sorted, in [0, 2π)),
    /// keeping order and at least <paramref name="sep"/>[i] between node i and i + 1 (the last one wraps to the first).
    /// </summary>
    internal static double[] PlaceOnCircle(double[] targets, double[] sep)
    {
        var n = targets.Length;
        if (n == 1) return [targets[0]];

        // Cut the circle where there's the most room, then solve on a line.
        var cut = 0;
        var bestSlack = double.MinValue;
        for (var i = 0; i < n; i++)
        {
            var gap = i == n - 1 ? targets[0] + 2 * Math.PI - targets[i] : targets[i + 1] - targets[i];
            if (gap - sep[i] > bestSlack) { bestSlack = gap - sep[i]; cut = i; }
        }

        var first = (cut + 1) % n;
        var t = new double[n];
        var s = new double[n - 1];
        for (var j = 0; j < n; j++)
        {
            var k = (first + j) % n;
            t[j] = targets[k] + (k < first ? 2 * Math.PI : 0);
            if (j < n - 1) s[j] = sep[k];
        }
        var wrap = sep[cut];

        var needed = s.Sum() + wrap;
        if (needed > 2 * Math.PI)
        {
            // Over capacity (shouldn't happen with the ring sizing): squeeze evenly.
            var f = 2 * Math.PI / needed;
            for (var j = 0; j < s.Length; j++) s[j] *= f;
            wrap *= f;
        }

        var p = PlaceOnLine(t, s);
        if (p[n - 1] - p[0] + wrap > 2 * Math.PI + 1e-9)
        {
            // Spread past the cut: fall back to one evenly spaced block around the mean.
            var off = 0.0;
            var sum = 0.0;
            for (var j = 0; j < n; j++)
            {
                if (j > 0) off += s[j - 1];
                p[j] = off;
                sum += t[j] - off;
            }
            var shift = sum / n;
            for (var j = 0; j < n; j++) p[j] += shift;
        }

        var result = new double[n];
        for (var j = 0; j < n; j++) result[(first + j) % n] = Normalize(p[j]);
        return result;
    }

    /// <summary>Order-preserving least-squares placement with minimum gaps (block merging).</summary>
    private static double[] PlaceOnLine(double[] t, double[] s)
    {
        var n = t.Length;
        var off = new double[n];
        var blocks = new List<(int First, int Last, double Sum, double Start)>();
        for (var j = 0; j < n; j++)
        {
            blocks.Add((j, j, t[j], t[j]));
            while (blocks.Count > 1)
            {
                var prev = blocks[^2];
                var cur = blocks[^1];
                if (prev.Start + off[prev.Last] + s[prev.Last] <= cur.Start + 1e-12) break;

                var shift = off[prev.Last] + s[prev.Last];
                for (var k = cur.First; k <= cur.Last; k++) off[k] += shift;
                var count = cur.Last - prev.First + 1;
                var sum = prev.Sum + cur.Sum - shift * (cur.Last - cur.First + 1);
                blocks.RemoveAt(blocks.Count - 1);
                blocks[^1] = (prev.First, cur.Last, sum, sum / count);
            }
        }

        var p = new double[n];
        foreach (var block in blocks)
            for (var k = block.First; k <= block.Last; k++)
                p[k] = block.Start + off[k];
        return p;
    }

    /// <summary>Splits <paramref name="count"/> in proportion to <paramref name="weights"/> (largest remainder).</summary>
    private static int[] Apportion(int count, List<int> weights)
    {
        double total = weights.Sum();
        var exact = weights.Select(w => count * w / total).ToArray();
        var result = exact.Select(e => (int) Math.Floor(e)).ToArray();
        var left = count - result.Sum();
        foreach (var j in Enumerable.Range(0, weights.Count).OrderByDescending(j => exact[j] - result[j]).Take(left))
            result[j]++;
        return result;
    }

    private static double Normalize(double angle)
    {
        angle %= 2 * Math.PI;
        return angle < 0 ? angle + 2 * Math.PI : angle;
    }
}
