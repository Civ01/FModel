using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using CUE4Parse.FileProvider.Objects;
using CUE4Parse.FileProvider.Vfs;
using CUE4Parse.MappingsProvider;
using CUE4Parse.UE4.Assets;
using CUE4Parse.UE4.IO.Objects;
using CUE4Parse.UE4.Objects.UObject;

namespace FModel.Viewers.RefGraph;

/// <summary>
/// Main export class of a package, read from its header (exports are not deserialized).
/// Cached per package id until the provider or its mappings change: without the right ones nearly every package fails.
/// </summary>
public static class AssetClassResolver
{
    /// <summary><paramref name="Error"/>: why there's no class name, else null.</summary>
    public readonly record struct Result(string ClassName, AssetKind Kind, string Error = null);

    private static readonly ConcurrentDictionary<FPackageId, Result> _cache = new();
    private static WeakReference<AbstractVfsFileProvider> _provider = new(null);
    private static WeakReference<ITypeMappingsProvider> _mappings = new(null);

    public static bool TryGetCached(AbstractVfsFileProvider provider, FPackageId id, out Result result)
    {
        EnsureProvider(provider);
        return _cache.TryGetValue(id, out result);
    }

    /// <summary>Reads the package header. A failure has an <see cref="Result.Error"/>.</summary>
    public static Result Resolve(AbstractVfsFileProvider provider, FPackageId id, GameFile file)
    {
        EnsureProvider(provider);
        if (_cache.TryGetValue(id, out var cached))
            return cached;

        Result result;
        try
        {
            var package = provider.LoadPackage(file);
            var resolved = new FPackageIndex(package, FindMainExport(package, file) + 1).ResolvedObject;
            var className = resolved?.Class?.Name.Text;
            var kind = AssetKinds.FromClass(className);
            if (kind == AssetKind.Other && resolved?.GetObjectType() is { } type)
                kind = AssetKinds.FromClass(type.Name.StartsWith('U') ? type.Name[1..] : type.Name);

            result = string.IsNullOrEmpty(className) ? new Result(string.Empty, AssetKind.Other, "it has no main asset") : new Result(className, kind);
        }
        catch (Exception e)
        {
            result = new Result(string.Empty, AssetKind.Other, e.GetBaseException().Message.Split('\n')[0].Trim());
        }

        _cache[id] = result;
        return result;
    }

    /// <summary>What the log says about assets whose class can't be read: the most frequent reasons, with an example each.</summary>
    public static IEnumerable<string> DescribeFailures(IReadOnlyCollection<(string Path, string Reason)> failures, int maxReasons = 5)
    {
        yield return $"Ref-graph: the type of {DependencyChain.Number(failures.Count)} asset{(failures.Count == 1 ? "" : "s")} can't be read, so the Type filter doesn't find {(failures.Count == 1 ? "it" : "them")}";
        var reasons = failures.GroupBy(f => f.Reason).OrderByDescending(g => g.Count()).ToList();
        foreach (var reason in reasons.Take(maxReasons))
            yield return $"    {reason.First().Path}{(reason.Count() == 1 ? "" : $" and {DependencyChain.Number(reason.Count() - 1)} more")}: {reason.Key}";
        if (reasons.Count > maxReasons) yield return $"    … and {reasons.Count - maxReasons} other reasons";
    }

    /// <summary>Index of the export a package stands for: the one named like its file, else the first top-level one.</summary>
    public static int FindMainExport(IPackage package, GameFile file)
    {
        var index = package.GetExportIndex(file.NameWithoutExtension, StringComparison.OrdinalIgnoreCase);
        if (index < 0) index = package.GetExportIndex($"{file.NameWithoutExtension}_C", StringComparison.OrdinalIgnoreCase);
        return index < 0 ? FirstTopLevel(package) : index;
    }

    /// <summary>
    /// For assets whose file has another name: the first export that isn't inside another one. A static mesh's first export
    /// can be its BodySetup, for example.
    /// </summary>
    private static int FirstTopLevel(IPackage package)
    {
        for (var i = 0; i < package.ExportMapLength; i++)
            if (new FPackageIndex(package, i + 1).ResolvedObject?.Outer is null or ResolvedPackageObject) return i;
        return 0;
    }

    private static void EnsureProvider(AbstractVfsFileProvider provider)
    {
        if (IsCurrent()) return;
        lock (_cache)
        {
            if (IsCurrent()) return;
            _cache.Clear();
            _provider = new WeakReference<AbstractVfsFileProvider>(provider);
            _mappings = new WeakReference<ITypeMappingsProvider>(provider.MappingsContainer);
        }

        bool IsCurrent()
        {
            _mappings.TryGetTarget(out var mappings);
            return _provider.TryGetTarget(out var current) && ReferenceEquals(current, provider) && ReferenceEquals(mappings, provider.MappingsContainer);
        }
    }
}
