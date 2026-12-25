using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text.Json;

namespace FModel.Viewers.Widgets;

/// <summary>
/// Default values of native widget and slot classes, from the class default objects in a .jmap. Cooked widgets only store what
/// differs from them, so without these most of the layout would be missing.
/// </summary>
public sealed class WidgetDefaults
{
    private static readonly ConcurrentDictionary<(string Path, long Size, DateTime Time), Lazy<WidgetDefaults>> _cache = new();

    private readonly Dictionary<string, byte[]> _json = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, WidgetProps> _parsed = new(StringComparer.OrdinalIgnoreCase);

    public int Count => _json.Count;

    /// <summary>Reads the file once (a second or so for 100 MB) and keeps only the defaults of UI classes.</summary>
    public static WidgetDefaults Load(string path)
    {
        var file = new FileInfo(path);
        var key = (path, file.Length, file.LastWriteTimeUtc);
        try
        {
            var defaults = _cache.GetOrAdd(key, _ => new Lazy<WidgetDefaults>(() => new WidgetDefaults(Read(path)))).Value;
            // Only the current game's are worth keeping.
            foreach (var other in _cache.Keys.Where(k => k != key)) _cache.TryRemove(other, out _);
            return defaults;
        }
        catch
        {
            _cache.TryRemove(key, out _); // so that it can be tried again
            throw;
        }
    }

    private static byte[] Read(string path)
    {
        if (!path.EndsWith(".gz", StringComparison.OrdinalIgnoreCase)) return File.ReadAllBytes(path);
        using var gzip = new GZipStream(File.OpenRead(path), CompressionMode.Decompress);
        using var data = new MemoryStream();
        gzip.CopyTo(data);
        return data.ToArray();
    }

    public WidgetDefaults(byte[] jmap)
    {
        var reader = new Utf8JsonReader(jmap);
        while (reader.Read())
        {
            if (reader.TokenType != JsonTokenType.PropertyName || reader.CurrentDepth != 1) continue;
            var isObjects = reader.ValueTextEquals("objects");
            reader.Read();
            if (!isObjects)
            {
                reader.Skip();
                continue;
            }
            while (reader.Read() && reader.TokenType == JsonTokenType.PropertyName)
            {
                var name = reader.GetString();
                reader.Read();
                var start = (int) reader.TokenStartIndex;
                reader.Skip();
                var at = name.IndexOf(".Default__", StringComparison.Ordinal);
                if (at < 0) continue;
                var json = jmap.AsSpan(start, (int) reader.BytesConsumed - start);
                // Widgets have a render transform, slots their content.
                if (json.IndexOf("\"RenderTransformPivot\""u8) < 0 && json.IndexOf("\"Content\""u8) < 0) continue;
                _json[name[(at + ".Default__".Length)..]] = json.ToArray();
            }
        }
        if (_json.Count == 0) throw new InvalidDataException("This .jmap has no default values of widget classes.");
    }

    /// <summary>Defaults of a native class, or null if the dump doesn't have it.</summary>
    public WidgetProps Get(string className) => className == null ? null : _parsed.GetOrAdd(className, name =>
    {
        if (!_json.TryGetValue(name, out var json)) return null;
        using var document = JsonDocument.Parse(json);
        if (!document.RootElement.TryGetProperty("property_values", out var values) || values.ValueKind != JsonValueKind.Object) return null;
        var props = (WidgetProps) Convert(values);
        // Links to other widgets mean nothing here.
        foreach (var link in new[] { "Slot", "Slots", "Content", "Parent", "Navigation", "WidgetTree", "NamedSlotBindings" }) props.Remove(link);
        return props;
    });

    private static object Convert(JsonElement value)
    {
        switch (value.ValueKind)
        {
            case JsonValueKind.Object:
                var props = new WidgetProps();
                foreach (var member in value.EnumerateObject()) props[member.Name] = Convert(member.Value);
                return props;
            case JsonValueKind.Array:
                var list = new List<object>(value.GetArrayLength());
                foreach (var item in value.EnumerateArray()) list.Add(Convert(item));
                return list;
            case JsonValueKind.Number: return value.GetDouble();
            case JsonValueKind.True: return true;
            case JsonValueKind.False: return false;
            case JsonValueKind.String: return value.GetString();
            default: return null;
        }
    }
}
