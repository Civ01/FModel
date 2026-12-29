using System;
using System.Collections.Generic;
using System.Linq;

namespace FModel.Viewers.RefGraph;

/// <summary>Nodes of one asset class, plus the way to them from the root, for the "Type" dropdown.</summary>
public sealed class RefGraphTypeFilter
{
    public string ClassName { get; }
    public HashSet<RefNode> Matches { get; } = new();

    /// <summary>Nodes between the root and the matches (a texture is often reached through a material). Doesn't contain matches.</summary>
    public HashSet<RefNode> OnTheWay { get; } = new();

    /// <summary>Indexes into <see cref="RefGraphModel.Edges"/> of the edges through which the matches were found.</summary>
    public HashSet<int> Edges { get; } = new();

    public RefGraphTypeFilter(RefGraphModel graph, string className)
    {
        ClassName = className;
        // The edge that discovered each node leads one step back to the root.
        var found = new Dictionary<RefNode, (RefNode Parent, int Edge)>();
        for (var i = 0; i < graph.Edges.Count; i++)
        {
            var edge = graph.Edges[i];
            if (!edge.IsPrimary) continue;
            // In the order they were discovered, so the parent is there already. Its depth doesn't tell: an expanded node can be at any.
            var (parent, child) = edge.From.IsRoot || found.ContainsKey(edge.From) ? (edge.From, edge.To) : (edge.To, edge.From);
            found.TryAdd(child, (parent, i));
        }

        foreach (var node in graph.Nodes)
            if (string.Equals(node.ClassName, className, StringComparison.Ordinal)) Matches.Add(node);
        foreach (var match in Matches)
        {
            // Stops where another match has been already; discovery edges can't form a cycle.
            for (var node = match; found.TryGetValue(node, out var step) && Edges.Add(step.Edge); node = step.Parent)
                if (!Matches.Contains(step.Parent)) OnTheWay.Add(step.Parent);
        }
    }

    /// <summary>
    /// A graph of only the root, the matches and the nodes on the way to them, for "Hide filtered". Its nodes are copies, as they
    /// get other places. What they reference is still counted in full.
    /// </summary>
    public static RefGraphModel Only(RefGraphModel graph, string className)
    {
        var filter = new RefGraphTypeFilter(graph, className);
        var result = new RefGraphModel { MaxNodes = graph.MaxNodes, Truncated = graph.Truncated };
        foreach (var node in graph.Nodes)
            if (node.IsRoot || filter.Matches.Contains(node) || filter.OnTheWay.Contains(node)) result.AddNode(node.Copy());
        result.TryGetNode(graph.Root.Id, out var root);
        result.Root = root;
        foreach (var edge in graph.Edges)
            if (result.TryGetNode(edge.From.Id, out var from) && result.TryGetNode(edge.To.Id, out var to)) result.AddEdge(from, to, edge.IsPrimary);
        return result;
    }

    /// <summary>Classes in the graph with their number of nodes, by name. Nodes whose class isn't known (yet) are left out.</summary>
    public static IReadOnlyList<(string ClassName, int Count)> Classes(RefGraphModel graph) => graph == null ? [] : graph.Nodes
        .Select(n => n.ClassName).Where(c => !string.IsNullOrEmpty(c)).GroupBy(c => c, StringComparer.Ordinal)
        .Select(g => (g.Key, g.Count())).OrderBy(g => g.Key, StringComparer.OrdinalIgnoreCase).ToList();
}
