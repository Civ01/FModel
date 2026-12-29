using System.Collections.Generic;
using System.Threading;
using CUE4Parse.UE4.IO.Objects;

namespace FModel.Viewers.RefGraph;

/// <summary>Breadth-first traversal of the package import graph around a root package.</summary>
public static class RefGraphBuilder
{
    public const int DefaultMaxNodes = 2000;
    public const int MaxDepth = 5;

    public static RefGraphModel Build(IPackageRefSource source, FPackageId rootId, string rootPath, RefDirection direction, int depth,
        int maxNodes = DefaultMaxNodes, CancellationToken cancellationToken = default)
    {
        depth = System.Math.Clamp(depth, 1, MaxDepth);
        var graph = new RefGraphModel { MaxNodes = maxNodes };
        graph.Root = graph.AddNode(new RefNode(rootId, rootPath, true) { Copies = source.GetCopyCount(rootId) });

        // With both sides, one with thousands of nodes leaves a quarter of the room to the other.
        if (direction == RefDirection.Both)
            graph.MaxNodes -= System.Math.Min(maxNodes / 4, source.GetReferencers(rootId).Count);
        if (direction is RefDirection.Dependencies or RefDirection.Both)
            Traverse(graph, source, graph.Root, depth, dependencies: true, cancellationToken);
        graph.MaxNodes = maxNodes;
        if (direction is RefDirection.Referencers or RefDirection.Both)
            Traverse(graph, source, graph.Root, depth, dependencies: false, cancellationToken);
        if (direction == RefDirection.Both && graph.Truncated && graph.Nodes.Count < maxNodes)
        {
            graph.Truncated = false;
            Traverse(graph, source, graph.Root, depth, dependencies: true, cancellationToken);
        }

        Complete(graph, source);
        return graph;
    }

    /// <summary>Adds one more level of references for <paramref name="node"/>. Returns the number of nodes added.</summary>
    public static int Expand(RefGraphModel graph, IPackageRefSource source, RefNode node, RefDirection direction,
        CancellationToken cancellationToken = default)
    {
        var before = graph.Nodes.Count;
        if (direction is RefDirection.Dependencies or RefDirection.Both)
            Traverse(graph, source, node, 1, dependencies: true, cancellationToken);
        if (direction is RefDirection.Referencers or RefDirection.Both)
            Traverse(graph, source, node, 1, dependencies: false, cancellationToken);

        Complete(graph, source);
        return graph.Nodes.Count - before;
    }

    private static void Traverse(RefGraphModel graph, IPackageRefSource source, RefNode start, int levels, bool dependencies,
        CancellationToken cancellationToken)
    {
        var queue = new Queue<(RefNode Node, int Level)>();
        queue.Enqueue((start, 0));
        var visited = new HashSet<FPackageId> { start.Id };

        while (queue.Count > 0)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var (node, level) = queue.Dequeue();
            if (level >= levels)
                continue;

            if (dependencies) node.DependenciesExpanded = true;
            else node.ReferencersExpanded = true;

            var neighbours = dependencies ? source.GetDependencies(node.Id) : source.GetReferencers(node.Id);
            foreach (var id in neighbours)
            {
                var discovered = false;
                if (!graph.TryGetNode(id, out var other))
                {
                    if (!source.TryGetPath(id, out var path))
                        continue; // counted as unresolved in Complete

                    if (graph.Nodes.Count >= graph.MaxNodes)
                    {
                        graph.Truncated = true;
                        continue;
                    }

                    other = graph.AddNode(new RefNode(id, path, false) { Layer = node.Layer + (dependencies ? 1 : -1), Copies = source.GetCopyCount(id) });
                    discovered = true;
                }

                // Edges always point from the importer to the imported package.
                if (dependencies) graph.AddEdge(node, other, discovered);
                else graph.AddEdge(other, node, discovered);

                if (visited.Add(id))
                    queue.Enqueue((other, level + 1));
            }
        }
    }

    /// <summary>
    /// The traversal only goes away from the root. This adds the other imports between two nodes, and counts those of which one end isn't
    /// drawn: every reference of a node is either an edge or in one of its badges.
    /// </summary>
    private static void Complete(RefGraphModel graph, IPackageRefSource source)
    {
        foreach (var node in graph.Nodes)
        {
            int hiddenDeps = 0, unresolved = 0, hiddenRefs = 0;
            foreach (var id in source.GetDependencies(node.Id))
            {
                if (graph.TryGetNode(id, out var other)) graph.AddEdge(node, other, false);
                else if (source.TryGetPath(id, out _)) hiddenDeps++;
                else unresolved++;
            }
            foreach (var id in source.GetReferencers(node.Id))
                if (!graph.TryGetNode(id, out _)) hiddenRefs++;

            node.HiddenDependencies = hiddenDeps;
            node.HiddenReferencers = hiddenRefs;
            node.UnresolvedCount = unresolved;
        }
    }
}
