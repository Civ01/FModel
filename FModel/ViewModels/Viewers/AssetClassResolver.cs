using System;
using System.Collections.Concurrent;
using CUE4Parse.FileProvider.Objects;
using CUE4Parse.FileProvider.Vfs;
using CUE4Parse.UE4.Assets;
using CUE4Parse.UE4.IO.Objects;
using CUE4Parse.UE4.Objects.UObject;
using FModel.Viewers.RefGraph;

namespace FModel.ViewModels.Viewers;

/// <summary>
/// Main export class of a package, read from its header (exports are not deserialized).
/// Cached per package id for the lifetime of the provider.
/// </summary>
public static class AssetClassResolver
{
    public readonly record struct Result(string ClassName, AssetKind Kind);

    private static readonly ConcurrentDictionary<FPackageId, Result> _cache = new();
    private static WeakReference<AbstractVfsFileProvider> _provider = new(null);

    public static bool TryGetCached(AbstractVfsFileProvider provider, FPackageId id, out Result result)
    {
        EnsureProvider(provider);
        return _cache.TryGetValue(id, out result);
    }

    /// <summary>Reads the package header. Failures are cached as an empty class name.</summary>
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

            result = new Result(className ?? string.Empty, kind);
        }
        catch
        {
            result = new Result(string.Empty, AssetKind.Other);
        }

        _cache[id] = result;
        return result;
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
        if (_provider.TryGetTarget(out var current) && ReferenceEquals(current, provider))
            return;

        lock (_cache)
        {
            if (_provider.TryGetTarget(out current) && ReferenceEquals(current, provider))
                return;
            _cache.Clear();
            _provider = new WeakReference<AbstractVfsFileProvider>(provider);
        }
    }
}
