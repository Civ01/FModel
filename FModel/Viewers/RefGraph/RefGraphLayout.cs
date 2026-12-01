using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;

namespace FModel.Viewers.RefGraph;

/// <summary>
/// Layered layout, left → right along import edges. Columns come straight from the traversal
/// (<see cref="RefNode.Layer"/>: referencers left of the root, dependencies right of it), so only the order
/// inside each column has to be computed: barycenter sweeps, then vertical placement close to each node's
/// neighbours. Roughly O(sweeps × edges): milliseconds for thousands of nodes and tens of thousands of edges.
/// (MSAGL's Sugiyama took 3–15 s for 300–1100 nodes on real game data.)
/// </summary>
public static class RefGraphLayout
{
    public const float NodeHeight = 46f;
    public const float NodeSeparation = 16f;
    public const float LayerSeparation = 110f;
    /// <summary>Layers with more nodes than this wrap into several sub-columns (a 900-node column would be ~55,000 px tall).</summary>
    public const int WrapThreshold = 24;
    public const float SubColumnSeparation = 28f;
    private const int OrderingSweeps = 4;
    private const int PlacementSweeps = 3;

    public static void Apply(RefGraphModel graph, Func<RefNode, float> measureWidth, CancellationToken cancellationToken = default)
    {
        graph.LayoutKind = RefGraphLayoutKind.Layered;
        foreach (var node in graph.Nodes)
        {
            node.Width = measureWidth(node);
            node.Height = NodeHeight;
        }

        var layers = graph.Nodes.GroupBy(n => n.Layer).ToDictionary(g => g.Key, g => g.ToList());
        var minLayer = layers.Keys.Min();
        var maxLayer = layers.Keys.Max();
        for (var l = minLayer; l <= maxLayer; l++)
            if (!layers.ContainsKey(l)) layers[l] = [];

        var neighbours = new Dictionary<RefNode, List<RefNode>>(graph.Nodes.Count);
        foreach (var node in graph.Nodes) neighbours[node] = [];
        foreach (var edge in graph.Edges)
        {
            neighbours[edge.From].Add(edge.To);
            neighbours[edge.To].Add(edge.From);
        }

        var index = new Dictionary<RefNode, double>(graph.Nodes.Count);
        foreach (var layer in layers.Values)
            for (var i = 0; i < layer.Count; i++)
                index[layer[i]] = i;

        // --- Ordering: barycenter sweeps away from the root, then back towards it.
        for (var sweep = 0; sweep < OrderingSweeps; sweep++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            for (var l = 1; l <= maxLayer; l++) Reorder(layers[l], l - 1);
            for (var l = -1; l >= minLayer; l--) Reorder(layers[l], l + 1);
            for (var l = maxLayer - 1; l >= 1; l--) Reorder(layers[l], l + 1);
            for (var l = minLayer + 1; l <= -1; l++) Reorder(layers[l], l - 1);
        }

        void Reorder(List<RefNode> layer, int adjacentLayer)
        {
            if (layer.Count < 2) return;
            var keys = new Dictionary<RefNode, double>(layer.Count);
            foreach (var node in layer)
            {
                double sum = 0;
                var count = 0;
                foreach (var other in neighbours[node])
                {
                    if (other.Layer != adjacentLayer) continue;
                    sum += index[other];
                    count++;
                }
                keys[node] = count > 0 ? sum / count : index[node]; // no neighbour there: keep its place
            }

            layer.Sort((a, b) =>
            {
                var c = keys[a].CompareTo(keys[b]);
                return c != 0 ? c : index[a].CompareTo(index[b]);
            });
            for (var i = 0; i < layer.Count; i++) index[layer[i]] = i;
        }

        // --- Big layers wrap into sub-columns, filled column by column in barycenter order, aiming for a roughly
        // square block. Sub-column 0 is the one nearest the root.
        const float pitch = NodeHeight + NodeSeparation;
        var subColumns = new Dictionary<int, int>();
        foreach (var (l, layer) in layers)
        {
            var count = layer.Count;
            if (count <= WrapThreshold) { subColumns[l] = 1; continue; }
            var cardWidth = layer.Max(n => n.Width) + SubColumnSeparation;
            subColumns[l] = Math.Max(2, (int) Math.Ceiling(Math.Sqrt(count * pitch / cardWidth)));
        }

        // --- Columns: x from the widest card in each layer. Referencer columns are right-aligned and
        // dependency columns left-aligned, so edges meet the cards evenly.
        var cardWidths = layers.ToDictionary(kv => kv.Key, kv => kv.Value.Count > 0 ? kv.Value.Max(n => n.Width) : 0f);
        var columnWidth = layers.ToDictionary(kv => kv.Key, kv => subColumns[kv.Key] * cardWidths[kv.Key] + (subColumns[kv.Key] - 1) * SubColumnSeparation);
        var columnX = new Dictionary<int, float> { [0] = -columnWidth[0] / 2 };
        for (var l = 1; l <= maxLayer; l++)
            columnX[l] = columnX[l - 1] + columnWidth[l - 1] + LayerSeparation;
        for (var l = -1; l >= minLayer; l--)
            columnX[l] = columnX[l + 1] - LayerSeparation - columnWidth[l];

        foreach (var (l, layer) in layers)
        {
            var subs = subColumns[l];
            var rows = (int) Math.Ceiling(layer.Count / (double) subs);
            for (var i = 0; i < layer.Count; i++)
            {
                var node = layer[i];
                var sub = subs == 1 ? 0 : i / rows;
                // Sub-column 0 sits next to the root: rightmost on the referencer side, leftmost on the dependency side.
                var slot = l < 0 ? subs - 1 - sub : sub;
                var slotX = columnX[l] + slot * (cardWidths[l] + SubColumnSeparation);
                node.X = l < 0 ? slotX + cardWidths[l] - node.Width : l == 0 ? slotX + (cardWidths[l] - node.Width) / 2 : slotX;
            }
        }

        // --- Vertical placement: start stacked and centered, then pull single columns towards neighbours in the
        // inner column. Wrapped layers stay a centered grid.
        foreach (var (l, layer) in layers)
        {
            var subs = subColumns[l];
            var rows = (int) Math.Ceiling(layer.Count / (double) subs);
            var top = -(rows * pitch - NodeSeparation) / 2;
            for (var i = 0; i < layer.Count; i++)
                layer[i].Y = top + (subs == 1 ? i : i % rows) * pitch;
        }

        for (var sweep = 0; sweep < PlacementSweeps; sweep++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            for (var l = 1; l <= maxLayer; l++) if (subColumns[l] == 1) Place(layers[l], l - 1);
            for (var l = -1; l >= minLayer; l--) if (subColumns[l] == 1) Place(layers[l], l + 1);
        }

        void Place(List<RefNode> layer, int adjacentLayer)
        {
            if (layer.Count == 0) return;
            var desired = new float[layer.Count];
            for (var i = 0; i < layer.Count; i++)
            {
                var node = layer[i];
                float sum = 0;
                var count = 0;
                foreach (var other in neighbours[node])
                {
                    if (other.Layer != adjacentLayer) continue;
                    sum += other.Y;
                    count++;
                }
                desired[i] = count > 0 ? sum / count : node.Y;
            }

            // Keep order and spacing, as close as possible to the desired positions.
            var y = new float[layer.Count];
            y[0] = desired[0];
            for (var i = 1; i < layer.Count; i++) y[i] = Math.Max(desired[i], y[i - 1] + pitch);

            // Pushing down drifts the column; shift it back so it's centered on what it wants overall.
            float drift = 0;
            for (var i = 0; i < layer.Count; i++) drift += y[i] - desired[i];
            drift /= layer.Count;
            for (var i = 0; i < layer.Count; i++) layer[i].Y = y[i] - drift;
        }

        // Root vertically centered at 0.
        var rootCenter = graph.Root.Y + graph.Root.Height / 2;
        foreach (var node in graph.Nodes) node.Y -= rootCenter;
    }
}
