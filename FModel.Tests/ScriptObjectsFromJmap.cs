using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using CUE4Parse.FileProvider.Vfs;
using CUE4Parse.UE4.IO;
using CUE4Parse.UE4.IO.Objects;
using CUE4Parse.UE4.Objects.UObject;
using CUE4Parse.Utils;

namespace FModel.Tests;

/// <summary>
/// IoStore packages refer to engine classes by a hash of their path; the names are in the game's global.utoc. For sample cooks
/// that come without it, rebuilds that table from the jmap's /Script objects (same hash as the engine's
/// FPackageObjectIndex::GenerateImportHashFromObjectPath).
/// </summary>
internal static class ScriptObjectsFromJmap
{
    private const ulong Null = ~0UL;

    public static bool AddIfMissing(AbstractVfsFileProvider provider, string jmapPath)
    {
        if (provider.GlobalData != null || provider.Files.Values.All(f => f is not FIoStoreEntry)) return false;

        using var stream = File.OpenRead(jmapPath);
        using var json = JsonDocument.Parse(stream);
        var names = new List<FNameEntrySerialized>();
        var entries = new Dictionary<FPackageObjectIndex, FScriptObjectEntry>();
        foreach (var obj in json.RootElement.GetProperty("objects").EnumerateObject())
        {
            if (!obj.Name.StartsWith("/Script/", StringComparison.Ordinal)) continue;
            var outer = obj.Value.TryGetProperty("outer", out var o) && o.ValueKind == JsonValueKind.String ? o.GetString() : null;
            var name = outer == null ? obj.Name : obj.Name[(outer.Length + 1)..];
            var isDefault = name.StartsWith("Default__", StringComparison.Ordinal);
            var index = Hash(obj.Name);
            ulong[] raw = [(uint) names.Count | 2u << 30, index, outer == null ? Null : Hash(outer), isDefault ? Hash(obj.Value.GetProperty("class").GetString()) : Null];
            names.Add(new FNameEntrySerialized(name));
            entries[new FPackageObjectIndex(index)] = MemoryMarshal.Read<FScriptObjectEntry>(MemoryMarshal.AsBytes(raw.AsSpan()));
        }

        var data = (IoGlobalData) RuntimeHelpers.GetUninitializedObject(typeof(IoGlobalData));
        typeof(IoGlobalData).GetField(nameof(IoGlobalData.GlobalNameMap)).SetValue(data, names.ToArray());
        typeof(IoGlobalData).GetField(nameof(IoGlobalData.ScriptObjectEntriesMap)).SetValue(data, entries);
        typeof(AbstractVfsFileProvider).GetProperty(nameof(AbstractVfsFileProvider.GlobalData)).SetValue(provider, data);
        return true;
    }

    private static ulong Hash(string path)
    {
        var chars = path.ToCharArray();
        for (var i = 0; i < chars.Length; i++)
            chars[i] = chars[i] is '.' or ':' ? '/' : FPackageId.ToLower(chars[i]);
        return CityHash.CityHash64(Encoding.Unicode.GetBytes(chars)) & ~(3UL << 62) | 1UL << 62; // type: script import
    }
}
