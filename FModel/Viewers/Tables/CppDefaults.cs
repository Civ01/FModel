using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text.Json;
using CUE4Parse.MappingsProvider;
using CUE4Parse.UE4;
using CUE4Parse.UE4.Objects.Core.Misc;
using CUE4Parse.UE4.Objects.UObject;

namespace FModel.Viewers.Tables;

/// <summary>A C++ struct from a .jmap, or one put together from what several classes store: its members in order.</summary>
public sealed record JmapStruct((string Name, object Value)[] Members) : IUStruct;

/// <summary>A C++ map from a .jmap, or one put together from what several classes store.</summary>
public sealed record JmapMap((object Key, object Value)[] Pairs);

/// <summary>
/// The default values of C++ classes, from the class default objects in a .jmap. Keeps only where in the file each one is, and reads
/// those that are asked for.
/// </summary>
public sealed class CppDefaults
{
    private const int MaxDepth = 32;

    private static readonly object _lock = new();
    private static CppDefaults _current;

    private readonly (string Path, long Size, DateTime Time) _file;
    private readonly Dictionary<string, (long Start, int Length)> _objects;

    public int Count => _objects.Count;

    /// <summary>Goes through the file the first time (a second or so for 100 MB); only the last one used is kept.</summary>
    public static CppDefaults Load(string path)
    {
        var info = new FileInfo(path);
        var file = (path, info.Length, info.LastWriteTimeUtc);
        lock (_lock)
        {
            if (_current?._file == file) return _current;
            using var stream = Open(path);
            return _current = new CppDefaults(file, Index(stream));
        }
    }

    private CppDefaults((string, long, DateTime) file, Dictionary<string, (long, int)> objects) => (_file, _objects) = (file, objects);

    private static Stream Open(string path)
    {
        var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        return path.EndsWith(".gz", StringComparison.OrdinalIgnoreCase) ? new GZipStream(file, CompressionMode.Decompress) : file;
    }

    /// <summary>Where the default objects of C++ classes are: "/Script/Engine.Default__Actor" → start and length in the (unpacked) file.</summary>
    internal static Dictionary<string, (long Start, int Length)> Index(Stream stream, int bufferSize = 1 << 20)
    {
        var result = new Dictionary<string, (long, int)>(StringComparer.OrdinalIgnoreCase);
        var buffer = new byte[bufferSize];
        var state = new JsonReaderState(new JsonReaderOptions { MaxDepth = 512 });
        var (filled, offset, end) = (0, 0L, false); // offset: of the buffer's start in the file
        var inObjects = false;
        string name = null;
        var start = 0L;
        while (true)
        {
            var read = stream.ReadAtLeast(buffer.AsSpan(filled), buffer.Length - filled, false);
            end = filled + read < buffer.Length;
            filled += read;
            var skip = offset == 0 && buffer.AsSpan(0, filled).StartsWith((ReadOnlySpan<byte>) [0xEF, 0xBB, 0xBF]) ? 3 : 0;
            var reader = new Utf8JsonReader(buffer.AsSpan(skip, filled - skip), end, state);
            while (reader.Read())
            {
                // Depths: 1 = the file's sections, 2 = objects by name.
                if (reader.CurrentDepth > 2) continue;
                switch (reader.TokenType)
                {
                    case JsonTokenType.PropertyName when reader.CurrentDepth == 1:
                        inObjects = reader.ValueTextEquals("objects"u8);
                        break;
                    case JsonTokenType.PropertyName when inObjects:
                        // Not the objects inside of one ("…Default__Character:CharacterMesh0").
                        name = reader.GetString();
                        if (!name.StartsWith("/Script/", StringComparison.Ordinal) || !name.Contains(".Default__", StringComparison.Ordinal) || name.Contains(':')) name = null;
                        break;
                    case JsonTokenType.StartObject when name != null:
                        start = offset + skip + reader.TokenStartIndex;
                        break;
                    case JsonTokenType.EndObject when name != null:
                        result[name] = (start, (int) (offset + skip + reader.BytesConsumed - start));
                        name = null;
                        break;
                }
            }
            if (end) return result;
            state = reader.CurrentState;
            var consumed = skip + (int) reader.BytesConsumed;
            buffer.AsSpan(consumed, filled - consumed).CopyTo(buffer);
            filled -= consumed;
            offset += consumed;
            if (filled == buffer.Length) Array.Resize(ref buffer, buffer.Length * 2); // one token that's longer
        }
    }

    /// <summary>
    /// A class's default values by property, those of its parents included, or null if the file doesn't have the class. Texts, soft and weak
    /// references aren't in a .jmap. <paramref name="types"/>: the properties wanted.
    /// </summary>
    /// <param name="classPath">"/Script/Engine.Character"</param>
    public Dictionary<string, object> Read(string classPath, IReadOnlyDictionary<string, PropertyType> types, TypeMappings mappings)
    {
        var dot = classPath.LastIndexOf('.');
        if (dot < 0 || !_objects.TryGetValue($"{classPath[..dot]}.Default__{classPath[(dot + 1)..]}", out var place)) return null;
        var json = new byte[place.Length];
        using (var stream = Open(_file.Path))
        {
            if (stream.CanSeek) stream.Position = place.Start;
            else Skip(stream, place.Start);
            stream.ReadExactly(json);
        }
        using var document = JsonDocument.Parse(json, new JsonDocumentOptions { MaxDepth = 512 });
        var result = new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase);
        if (!document.RootElement.TryGetProperty("property_values", out var values) || values.ValueKind != JsonValueKind.Object) return result;
        foreach (var value in values.EnumerateObject())
            if (types.TryGetValue(value.Name, out var type)) result[value.Name] = Convert(value.Value, type, mappings, 0);
        return result;
    }

    private static void Skip(Stream stream, long count)
    {
        var buffer = new byte[1 << 16];
        while (count > 0) count -= stream.Read(buffer, 0, (int) Math.Min(buffer.Length, count)) is > 0 and var read ? read : throw new EndOfStreamException();
    }

    /// <summary>
    /// In the forms <see cref="TableFormat"/> knows from packages. The type decides where JSON is ambiguous; without one, the JSON has to do.
    /// </summary>
    internal static object Convert(JsonElement value, PropertyType type, TypeMappings mappings, int depth)
    {
        var name = type?.Type;
        if (depth > MaxDepth) return "…";
        switch (value.ValueKind)
        {
            case JsonValueKind.True: return true;
            case JsonValueKind.False: return false;
            case JsonValueKind.Null: return IsReference(name) ? TableReference.None : null;
            case JsonValueKind.Number when name == "FloatProperty": return value.GetSingle();
            case JsonValueKind.Number when name == "DoubleProperty": return value.GetDouble();
            case JsonValueKind.Number: return value.TryGetInt64(out var whole) ? whole : value.TryGetUInt64(out var big) ? big : (object) value.GetDouble();
            case JsonValueKind.String:
                var text = value.GetString() ?? "";
                return name switch
                {
                    "EnumProperty" or "ByteProperty" => EnumValue.Parse(text),
                    "NameProperty" => new FName(text),
                    // "NaN", "Infinity": numbers JSON has no form for.
                    "FloatProperty" or "DoubleProperty" when double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var number) => number,
                    _ when IsReference(name) => TableReference.Soft(text),
                    _ => text,
                };
            case JsonValueKind.Array when name is "ArrayProperty" or "SetProperty":
                return value.EnumerateArray().Select(v => Convert(v, type.InnerType, mappings, depth + 1)).ToArray();
            case JsonValueKind.Array when name == "MapProperty":
                return new JmapMap(value.EnumerateArray().Where(p => p.ValueKind == JsonValueKind.Array && p.GetArrayLength() == 2)
                    .Select(p => (Convert(p[0], type.InnerType, mappings, depth + 1), Convert(p[1], type.ValueType, mappings, depth + 1))).ToArray());
            case JsonValueKind.Array: // int32 Values[4]
                return new StaticArray(value.EnumerateArray().Select(v => Convert(v, type, mappings, depth + 1)).ToArray());
            case JsonValueKind.Object:
                if (type?.StructType == "Guid" && value.TryGetProperty("A", out var a) && value.TryGetProperty("B", out var b) && value.TryGetProperty("C", out var c) && value.TryGetProperty("D", out var d))
                    return new FGuid((uint) a.GetInt64(), (uint) b.GetInt64(), (uint) c.GetInt64(), (uint) d.GetInt64());
                var types = new Dictionary<string, PropertyType>(StringComparer.OrdinalIgnoreCase);
                var layout = type?.StructType is { } structName ? mappings?.Types.GetValueOrDefault(structName) : null;
                for (var i = 0; layout != null && i < MaxDepth; layout = layout.Super?.Value, i++)
                    foreach (var member in layout.Properties.Values) types.TryAdd(member.Name, member.MappingType);
                return new JmapStruct(value.EnumerateObject().Select(m => (m.Name, Convert(m.Value, types.GetValueOrDefault(m.Name), mappings, depth + 1))).ToArray());
            default: return null;
        }
    }

    private static bool IsReference(string type) => type is "ObjectProperty" or "ClassProperty" or "SoftObjectProperty" or "SoftClassProperty" or "WeakObjectProperty" or "LazyObjectProperty" or "InterfaceProperty";
}
