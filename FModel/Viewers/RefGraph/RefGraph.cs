using System.Collections.Generic;
using CUE4Parse.FileProvider.Vfs;
using CUE4Parse.UE4.IO.Objects;

namespace FModel.Viewers.RefGraph;

public enum RefDirection
{
    /// <summary>Packages that import the root ("who uses this").</summary>
    Referencers,
    /// <summary>Packages the root imports ("what this uses").</summary>
    Dependencies,
    Both
}

/// <summary>Package import data the graph is built from. Implemented over CUE4Parse's <see cref="PackageRefIndex"/>.</summary>
public interface IPackageRefSource
{
    IReadOnlyList<FPackageId> GetDependencies(FPackageId id);
    IReadOnlyList<FPackageId> GetReferencers(FPackageId id);

    /// <summary>Path of the mounted package file, e.g. <c>Game/Content/Maps/Map.uasset</c>. False when the id isn't mounted.</summary>
    bool TryGetPath(FPackageId id, out string path);

    /// <summary>In how many archives the package is stored.</summary>
    int GetCopyCount(FPackageId id) => 1;
}

public sealed class PackageRefIndexSource(PackageRefIndex index) : IPackageRefSource
{
    public PackageRefIndex Index { get; } = index;

    public IReadOnlyList<FPackageId> GetDependencies(FPackageId id) => Index.GetDependencies(id);
    public IReadOnlyList<FPackageId> GetReferencers(FPackageId id) => Index.GetReferencers(id);
    public int GetCopyCount(FPackageId id) => System.Math.Max(1, Index.GetCopies(id).Count);

    public bool TryGetPath(FPackageId id, out string path)
    {
        if (Index.TryGetFile(id, out var file))
        {
            path = file.Path;
            return true;
        }

        path = null;
        return false;
    }
}

public sealed class RefNode
{
    public FPackageId Id { get; }
    public string Path { get; }
    public string Name { get; }
    public string Directory { get; }
    public bool IsRoot { get; }

    /// <summary>
    /// Layout column: 0 for the root, +n for dependencies n levels away, -n for referencers n levels away.
    /// Set from the node that discovered this one.
    /// </summary>
    public int Layer { get; internal set; }

    /// <summary>Traversal distance from the root.</summary>
    public int Depth => System.Math.Abs(Layer);

    /// <summary>Imports that don't map to a mounted package (e.g. a container that isn't loaded).</summary>
    public int UnresolvedCount { get; internal set; }

    /// <summary>
    /// In how many archives the package is stored. References are by package, not by copy, so all copies are one node.
    /// </summary>
    public int Copies { get; internal set; } = 1;

    /// <summary>Dependencies / referencers that exist but aren't drawn (beyond the depth limit or the node cap).</summary>
    public int HiddenDependencies { get; internal set; }
    public int HiddenReferencers { get; internal set; }

    internal bool DependenciesExpanded { get; set; }
    internal bool ReferencersExpanded { get; set; }

    public AssetKind Kind { get; set; }
    /// <summary>Main export class once resolved from the package header; null until then.</summary>
    public string ClassName { get; set; }
    /// <summary>Why the class couldn't be read; null if it was, or hasn't been tried.</summary>
    public string ClassError { get; set; }

    /// <summary>Circular with the root under the graph's <see cref="RefGraphModel.CircularMode"/>; drawn with a red outline.</summary>
    public bool IsCircular { get; set; }

    // Layout output (world units, top-left origin; Y grows down).
    public float X { get; set; }
    public float Y { get; set; }
    public float Width { get; set; }
    public float Height { get; set; }

    public RefNode(FPackageId id, string path, bool isRoot)
    {
        Id = id;
        Path = path;
        IsRoot = isRoot;
        var slash = path.LastIndexOf('/');
        Directory = slash >= 0 ? path[..slash] : string.Empty;
        var file = slash >= 0 ? path[(slash + 1)..] : path;
        var dot = file.LastIndexOf('.');
        Name = dot > 0 ? file[..dot] : file;
        Kind = AssetKinds.FromName(Name, Directory);
    }

    /// <summary>For a graph with fewer nodes, which places them elsewhere.</summary>
    internal RefNode Copy() => (RefNode) MemberwiseClone();

    public override string ToString() => Path;
}

/// <summary>
/// Edge from an importing package to the package it imports. <see cref="IsPrimary"/> marks the edge through which the
/// traversal discovered a node (one per node, a spanning tree); dense graphs draw only those by default.
/// </summary>
public sealed record RefEdge(RefNode From, RefNode To, bool IsPrimary);

/// <summary>Which layout produced the node positions; the scene draws edges to match.</summary>
public enum RefGraphLayoutKind
{
    /// <summary>Columns left → right (<see cref="RefGraphLayout"/>).</summary>
    Layered,
    /// <summary>Rings around the root (<see cref="RefGraphRadialLayout"/>), single direction only.</summary>
    Radial
}

public sealed class RefGraphModel
{
    private readonly Dictionary<FPackageId, RefNode> _byId = new();
    private readonly HashSet<(FPackageId, FPackageId)> _edgeKeys = new();

    public RefNode Root { get; internal set; }
    public List<RefNode> Nodes { get; } = new();
    public List<RefEdge> Edges { get; } = new();

    /// <summary>The node cap stopped the traversal.</summary>
    public bool Truncated { get; internal set; }
    public int MaxNodes { get; internal set; }

    /// <summary>Set by the layout that positioned the nodes.</summary>
    public RefGraphLayoutKind LayoutKind { get; internal set; }

    /// <summary>Set by <see cref="CircularReferences.Apply"/>.</summary>
    public CircularMode CircularMode { get; internal set; }
    /// <summary>Packages circular with the root in the whole index, drawn or not.</summary>
    public int CircularTotal { get; internal set; }
    /// <summary>How many of those are nodes in this graph.</summary>
    public int CircularDrawn { get; internal set; }

    public bool TryGetNode(FPackageId id, out RefNode node) => _byId.TryGetValue(id, out node);

    internal RefNode AddNode(RefNode node)
    {
        _byId[node.Id] = node;
        Nodes.Add(node);
        return node;
    }

    public int PrimaryEdgeCount { get; private set; }

    internal bool AddEdge(RefNode from, RefNode to, bool primary)
    {
        if (from == to || !_edgeKeys.Add((from.Id, to.Id)))
            return false;
        Edges.Add(new RefEdge(from, to, primary));
        if (primary) PrimaryEdgeCount++;
        return true;
    }
}
