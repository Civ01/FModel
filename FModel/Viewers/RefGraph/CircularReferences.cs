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
    /// Planned (spec §10): the root depends on the package through any chain of imports and the package depends on
    /// the root through any chain, i.e. both are in one strongly connected component. Not implemented yet.
    /// </summary>
    FullChain
}

/// <summary>
/// Finds packages that are circular with the root. Works on the whole reference index, not only the drawn graph, so
/// the result doesn't depend on direction, depth or the node cap; <see cref="Apply"/> then marks the drawn nodes.
/// </summary>
public static class CircularReferences
{
    public static bool IsSupported(CircularMode mode) => mode is CircularMode.None or CircularMode.Direct;

    /// <summary>Ids of packages circular with <paramref name="root"/> (the root itself excluded).</summary>
    /// <exception cref="NotSupportedException">For modes that <see cref="IsSupported"/> rejects.</exception>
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
                // To add: forward closure over GetDependencies ∩ backward closure over GetReferencers, both from the
                // root (two BFS passes; measured 0.1 ms median / 6.3 ms worst per root on ARK's 207k packages). Or a
                // Tarjan SCC pass cached with the index (45 ms on ARK) if many roots need it.
            default:
                throw new NotSupportedException($"Circular mode {mode} is not implemented yet.");
        }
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
