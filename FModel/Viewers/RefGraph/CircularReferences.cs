using System;
using System.Collections.Generic;
using CUE4Parse.UE4.IO.Objects;

namespace FModel.Viewers.RefGraph;

/// <summary>How the ref-graph decides which packages are circular with the root.</summary>
public enum CircularMode
{
    None,
    /// <summary>The package imports the root and the root imports it (a two-package cycle).</summary>
    Direct,
    /// <summary>
    /// The root imports the package through any number of others and the package imports the root the same way, i.e.
    /// both are in one strongly connected component. Includes <see cref="Direct"/>.
    /// </summary>
    FullChain
}

/// <summary>
/// Finds packages that are circular with the root. Works on the whole reference index, not only the drawn graph, so
/// the result doesn't depend on direction, depth or the node cap; <see cref="Apply"/> then marks the drawn nodes.
/// </summary>
public static class CircularReferences
{
    /// <summary>Ids of packages circular with <paramref name="root"/> (the root itself excluded).</summary>
    public static HashSet<FPackageId> Find(IPackageRefSource source, FPackageId root, CircularMode mode)
    {
        switch (mode)
        {
            case CircularMode.None:
                return [];
            case CircularMode.Direct:
            {
                // Measured: O(deps + referencers of the root), well under 1 ms even for hubs with 10k+ referencers.
                var imports = new HashSet<FPackageId>(source.GetDependencies(root));
                var result = new HashSet<FPackageId>();
                foreach (var referencer in source.GetReferencers(root))
                    if (!referencer.Equals(root) && imports.Contains(referencer))
                        result.Add(referencer);
                return result;
            }
            case CircularMode.FullChain:
            {
                // Everything the root leads to, then what of that leads back. The way back never leaves the first set.
                // Measured: 0.1 ms median, 6.3 ms worst per root on ARK's 207k packages.
                var reachable = Closure(root, source.GetDependencies, _ => true);
                return Closure(root, source.GetReferencers, reachable.Contains);
            }
            default:
                throw new ArgumentOutOfRangeException(nameof(mode), mode, null);
        }
    }

    /// <summary>All packages found by following <paramref name="next"/> from <paramref name="root"/> (itself excluded) through included ones.</summary>
    private static HashSet<FPackageId> Closure(FPackageId root, Func<FPackageId, IReadOnlyList<FPackageId>> next, Func<FPackageId, bool> include)
    {
        var found = new HashSet<FPackageId> { root };
        var queue = new Queue<FPackageId>([root]);
        while (queue.TryDequeue(out var id))
            foreach (var other in next(id))
                if (include(other) && found.Add(other))
                    queue.Enqueue(other);
        found.Remove(root);
        return found;
    }

    /// <summary>Marks the drawn nodes that are in <paramref name="circular"/> and records the totals on the graph.</summary>
    public static void Apply(RefGraphModel graph, CircularMode mode, IReadOnlySet<FPackageId> circular)
    {
        var drawn = 0;
        foreach (var node in graph.Nodes)
        {
            node.IsCircular = !node.IsRoot && circular.Contains(node.Id);
            if (node.IsCircular) drawn++;
        }
        graph.CircularMode = mode;
        graph.CircularTotal = circular.Count;
        graph.CircularDrawn = drawn;
    }
}
