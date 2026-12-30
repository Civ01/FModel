using System;
using System.Collections;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Text.RegularExpressions;
using CUE4Parse.UE4;
using CUE4Parse.UE4.Assets.Objects;
using CUE4Parse.UE4.Assets.Objects.Properties;
using CUE4Parse.UE4.Objects.Core.i18N;
using CUE4Parse.UE4.Objects.Core.Misc;
using CUE4Parse.UE4.Objects.UObject;
using CUE4Parse.UE4.Versions;
using FModel.Viewers.BlueprintGraph;

namespace FModel.Viewers.Tables;

/// <summary>
/// Property values as text, the way the Unreal Editor writes them when it exports a data table to CSV
/// (FProperty::ExportText with PPF_ExternalEditor). The editor can read that text back.
/// </summary>
public sealed partial class TableFormat(EGame game)
{
    private const int MaxDepth = 32;

    /// <summary>Display names of Blueprint enums: enum name → entry → name typed in the editor.</summary>
    public Dictionary<string, Dictionary<string, string>> EnumDisplayNames { get; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Whether a package (e.g. "/Game/UI/T_Icon") is in the loaded archives.</summary>
    public Func<string, bool> PackageExists { get; init; } = _ => false;

    // 5.1+: "/Script/Engine.Texture2D'/Game/T.T'", quoted as a whole inside structs. Before: Texture2D'/Game/T.T', with only the path quoted.
    private bool HasClassPaths => game >= EGame.GAME_UE5_1;
    // 4.27 doesn't quote soft references inside structs.
    private bool QuotesSoftReferences => game >= EGame.GAME_UE5_0;

    /// <summary>Properties were objects of their own then, which CUE4Parse keeps elsewhere.</summary>
    internal bool IsBeforeFieldProperties => game < EGame.GAME_UE4_25;

    /// <summary>Text of a whole table cell in the editor's CSV (before CSV quoting).</summary>
    public string Export(object value)
    {
        var sb = new StringBuilder();
        Write(sb, value, false, 0, 0);
        return sb.ToString();
    }

    /// <summary>
    /// What a cell shows. Easier to read than <see cref="Export"/>: no trailing zeros, texts without their localization keys, the
    /// editor's names for enum entries, and just the path for references. Never throws. Stops soon after <paramref name="limit"/>
    /// characters: a cell can hold thousands of nested values, of which a line shows a few.
    /// </summary>
    public string Display(object value, int limit = int.MaxValue)
    {
        try
        {
            var sb = new StringBuilder();
            Write(sb, value, false, limit, 0);
            return sb.ToString();
        }
        catch (Exception e)
        {
            // Once per reason: a cell is written again whenever it comes into view.
            if (_logged.TryAdd(e.Message, true)) Serilog.Log.Warning(e, "Table: a value can't be read");
            return $"(can't be read: {e.Message})";
        }
    }

    private readonly ConcurrentDictionary<string, bool> _logged = new();

    /// <summary>The name typed in the editor for a Blueprint enum's entry, or its internal name if there's none.</summary>
    public string EnumDisplayName(EnumValue value) =>
        value.Enum != null && EnumDisplayNames.TryGetValue(value.Enum, out var names) && names.TryGetValue(value.Entry, out var name) && name.Length > 0 ? name : value.Entry;

    // limit: 0 writes the editor's CSV text, anything else what cells show, up to about that length.
    private void Write(StringBuilder sb, object value, bool nested, int limit, int depth)
    {
        var display = limit > 0;
        value = Unwrap(value);
        if (depth > MaxDepth)
        {
            sb.Append('…');
            return;
        }
        switch (value)
        {
            case null: break;
            case bool b: sb.Append(b ? "True" : "False"); break;
            case float or double or Half: sb.Append(Number(value, display)); break;
            case string s: Quote(sb, s, nested); break;
            case FName name: Quote(sb, name.IsNone && nested ? "" : name.Text, nested); break;
            case EnumValue entry: sb.Append(display ? EnumDisplayName(entry) : entry.Entry); break;
            // Its table isn't loaded, or has no such key.
            case FText { TextHistory: FTextHistory.StringTableEntry, Text: null or "" } text: WriteText(sb, text, nested); break;
            case FText text when display: Quote(sb, text.Text ?? "", nested); break;
            case FText text: WriteText(sb, text, nested); break;
            case FGuid guid: sb.Append(guid.ToString(EGuidFormats.Digits)); break;
            case FDateTime date: sb.Append(Date(date)); break;
            case TableReference reference when display: sb.Append(reference.IsNone ? "None" : reference.Path); break;
            case TableReference reference: WriteReference(sb, reference, nested); break;
            case StaticArray array: WriteList(sb, array.Values, limit, depth, array.IsComplete ? null : array.Indices); break;
            case UScriptArray array: WriteList(sb, array.Properties, limit, depth); break;
            case UScriptSet { Properties.Count: 0 } or UScriptMap { Properties.Count: 0 }: sb.Append("()"); break;
            case ValueSet { Items.Length: 0 }: sb.Append("()"); break;
            case UScriptSet set: WriteList(sb, set.Properties, limit, depth); break;
            case ValueSet set: WriteList(sb, set.Items, limit, depth); break;
            case UScriptMap map: WriteMap(sb, map.Properties.Select(p => ((object) p.Key, (object) p.Value)), limit, depth); break;
            case JmapMap map: WriteMap(sb, map.Pairs, limit, depth); break;
            case IUStruct:
                sb.Append('(');
                var any = false;
                foreach (var (name, member) in Members(value).SelectMany(Elements))
                {
                    if (display && sb.Length > limit) break;
                    if (any) sb.Append(',');
                    any = true;
                    sb.Append(name).Append('=');
                    Write(sb, member, true, limit, depth + 1);
                }
                sb.Append(')');
                break;
            case FMulticastScriptDelegate events: WriteList(sb, events.InvocationList ?? [], limit, depth); break;
            case FScriptDelegate { FunctionName.IsNone: true }: sb.Append(display ? "None" : "(null).None"); break;
            case FScriptDelegate bound: sb.Append(TableReference.To(bound.Object).ObjectName).Append('.').Append(bound.FunctionName.Text); break;
            case FFieldPath field: sb.Append(FieldPath(field)); break;
            case PartialValue part:
                sb.Append("(C++ default) + ");
                Write(sb, part.Stored, nested, limit, depth);
                break;
            case UnreadValue unread: sb.Append("(can't be read: ").Append(unread.Type).Append(')'); break;
            case Array list: WriteList(sb, list, limit, depth); break;
            case IFormattable number: sb.Append(number.ToString(null, CultureInfo.InvariantCulture)); break;
            default: Quote(sb, value.ToString() ?? "", nested); break;
        }
    }

    // An empty array is no text at all in the editor; empty sets and maps are "()".
    private void WriteList(StringBuilder sb, IEnumerable values, int limit, int depth, int[] indices = null)
    {
        var count = 0;
        foreach (var item in values)
        {
            if (limit > 0 && sb.Length > limit) break;
            sb.Append(count > 0 ? ',' : '(');
            if (indices != null) sb.Append('[').Append(indices[count]).Append("]=");
            count++;
            Write(sb, item, true, limit, depth + 1);
        }
        if (count > 0) sb.Append(')');
    }

    // Inside a struct every element of a static array is a member of its own: "A[0]=7,A[1]=8".
    private static IEnumerable<(string Name, object Value)> Elements((string Name, object Value) member) =>
        member.Value is StaticArray array ? array.Values.Select((v, i) => ($"{member.Name}[{array.Indices[i]}]", v)) : [member];

    // FFieldPath::ToString: the names are stored from the inside out.
    private static string FieldPath(FFieldPath field)
    {
        if (field.Path is not { Length: > 0 } names) return "";
        var path = names[^1].Text + string.Concat(names.Reverse().Skip(1).Select((name, i) => (i == 0 && names[^1].Text.StartsWith('/') ? "." : ":") + name.Text));
        return TableReference.To(field.ResolvedOwner) is { IsNone: false } owner ? $"{owner.Path}:{path}" : path;
    }

    private void WriteMap(StringBuilder sb, IEnumerable<(object Key, object Value)> pairs, int limit, int depth)
    {
        sb.Append('(');
        var first = true;
        foreach (var (key, item) in pairs)
        {
            if (limit > 0 && sb.Length > limit) break;
            if (!first) sb.Append(',');
            first = false;
            sb.Append('(');
            Write(sb, key, true, limit, depth + 1);
            sb.Append(", ");
            Write(sb, item, true, limit, depth + 1);
            sb.Append(')');
        }
        sb.Append(')');
    }

    private static void WriteText(StringBuilder sb, FText text, bool nested)
    {
        switch (text.TextHistory)
        {
            case FTextHistory.Base { Key.Length: > 0 } history:
                sb.Append("NSLOCTEXT(\"").Append(Escape(history.Namespace)).Append("\", \"").Append(Escape(history.Key)).Append("\", \"").Append(Escape(history.SourceString)).Append("\")");
                break;
            case FTextHistory.StringTableEntry entry:
                sb.Append("LOCTABLE(\"").Append(Escape(entry.TableId.Text)).Append("\", \"").Append(Escape(entry.Key)).Append("\")");
                break;
            case var _ when !string.IsNullOrEmpty(text.Text) && text.Flags.HasFlag(ETextFlag.CultureInvariant):
                sb.Append("INVTEXT(\"").Append(Escape(text.Text)).Append("\")");
                break;
            default:
                Quote(sb, text.Text ?? "", nested);
                break;
        }
    }

    private void WriteReference(StringBuilder sb, TableReference reference, bool nested)
    {
        if (reference.IsNone) sb.Append("None");
        else if (reference.IsSoft) sb.Append(nested && QuotesSoftReferences ? $"\"{reference.Path}\"" : reference.Path);
        else if (HasClassPaths) sb.Append(nested ? $"\"{reference.ClassPath}'{reference.Path}'\"" : $"{reference.ClassPath}'{reference.Path}'");
        else sb.Append(nested ? $"{reference.ClassName}'\"{reference.Path}\"'" : $"{reference.ClassName}'{reference.Path}'");
    }

    private static string Number(object value, bool display)
    {
        if (!display) return Convert.ToDouble(value).ToString("F6", CultureInfo.InvariantCulture);
        var number = Convert.ToDouble(value);
        if (number == 0) return "0.0";
        if (!double.IsFinite(number) || Math.Abs(number) is >= 1e15 or < 1e-6) return ((IFormattable) value).ToString(null, CultureInfo.InvariantCulture);
        // As a decimal: a number format would cut a float to 7 digits (16777216 → 16777220).
        return decimal.Parse(((IFormattable) value).ToString("R", CultureInfo.InvariantCulture), NumberStyles.Float, CultureInfo.InvariantCulture).ToString("0.0#####", CultureInfo.InvariantCulture);
    }

    private static void Quote(StringBuilder sb, string text, bool quoted)
    {
        if (quoted) sb.Append('"').Append(Escape(text)).Append('"');
        else sb.Append(text);
    }

    /// <summary>FString::ReplaceCharWithEscapedChar.</summary>
    internal static string Escape(string text)
    {
        if (string.IsNullOrEmpty(text) || text.AsSpan().IndexOfAny("\n\r\t'\\\"") < 0) return text ?? "";
        return text.Replace("\\", "\\\\").Replace("\n", "\\n").Replace("\r", "\\r").Replace("\t", "\\t").Replace("'", "\\'").Replace("\"", "\\\"");
    }

    private static string Date(FDateTime date)
    {
        var ticks = date.Ticks;
        return ticks < 0 || ticks > DateTime.MaxValue.Ticks ? ticks.ToString(CultureInfo.InvariantCulture)
            : new DateTime(ticks).ToString("yyyy.MM.dd-HH.mm.ss", CultureInfo.InvariantCulture);
    }

    // ---- values ----

    /// <summary>A property's value without CUE4Parse's wrappers: enum entries, references and structs in one form each.</summary>
    internal static object Unwrap(object value)
    {
        for (var i = 0; i < MaxDepth; i++)
        {
            switch (value)
            {
                case EnumProperty property: return EnumValue.Parse(property.Value.Text);
                case AssetObjectProperty property: return TableReference.Soft(property.Value);
                case FPropertyTagType tag: value = tag.GenericValue; continue;
                case FScriptStruct script: value = script.StructType; continue;
                case FPackageIndex index: return TableReference.To(index);
                case FScriptInterface target: return TableReference.To(target.Object);
                case FUniqueObjectGuid lazy: return lazy.Guid;
                case FSoftObjectPath path: return TableReference.Soft(path.AssetPathName.Text, path.SubPathString);
                case Enum entry: return new EnumValue(null, entry.ToString());
                default: return value;
            }
        }
        return value;
    }

    /// <summary>Members of a struct in order. Structs that CUE4Parse reads into its own types are taken from their fields.</summary>
    internal static IEnumerable<(string Name, object Value)> Members(object value)
    {
        if (value is FStructFallback fallback)
            return Group(fallback.Properties).Select(p => (MemberName(p.Name), p.Value));
        if (value is JmapStruct native) return native.Members;
        return Fields.GetOrAdd(value.GetType(), t => t.GetFields(BindingFlags.Public | BindingFlags.Instance)).Select(f => (f.Name, f.GetValue(value)));
    }

    private static readonly ConcurrentDictionary<Type, FieldInfo[]> Fields = new();

    /// <summary>One entry per property: the elements of a static array are separate tags with the same name.</summary>
    internal static IEnumerable<(string Name, object Value)> Group(List<FPropertyTag> properties)
    {
        for (var i = 0; i < properties.Count;)
        {
            var name = properties[i].Name.Text;
            yield return (name, ValueAt(properties, ref i));
        }
    }

    /// <summary>The property at a position, with the elements that follow if it's a static array. Moves on to the next one.</summary>
    internal static object ValueAt(List<FPropertyTag> properties, ref int at)
    {
        var (start, name) = (at++, properties[at - 1].Name.Text);
        while (at < properties.Count && properties[at].ArrayIndex > 0 && properties[at].Name.Text == name) at++;
        // Only those that differ from the parent's may be stored, so also a single one can have an index.
        return at == start + 1 && properties[start].ArrayIndex <= 0 ? Value(properties[start])
            : new StaticArray(properties.GetRange(start, at - start).Select(Value).ToArray(), properties.GetRange(start, at - start).Select(p => p.ArrayIndex).ToArray());

        // Without a value CUE4Parse couldn't read it.
        static object Value(FPropertyTag property) => (object) property.Tag ?? new UnreadValue(property.PropertyType.Text ?? "unknown type");
    }

    /// <summary>
    /// Members of Blueprint structs are called "Damage_12_1B798FB04B4171F6E1871FBB1224DC14"; the editor shows "Damage". A member
    /// that was never renamed is "MemberVar_3" in the editor too, number included.
    /// </summary>
    public static string MemberName(string name) =>
        GuidSuffix().Match(name) is not { Success: true } match ? name : match.Groups[1].Value == "MemberVar" ? $"MemberVar_{match.Groups[2].Value}" : match.Groups[1].Value;

    [GeneratedRegex("^(.+)_([0-9]+)_[0-9A-Fa-f]{32}$")]
    private static partial Regex GuidSuffix();
}

/// <summary>An enum entry: "BP_Enum::NewEnumerator1" → enum BP_Enum, entry NewEnumerator1.</summary>
public sealed record EnumValue(string Enum, string Entry)
{
    public static EnumValue Parse(string text)
    {
        var split = (text ?? "").LastIndexOf("::", StringComparison.Ordinal);
        return split < 0 ? new EnumValue(null, text ?? "") : new EnumValue(text[..split], text[(split + 2)..]);
    }
}

/// <summary>Elements of a C++ array member (<c>int32 Values[4]</c>), and which ones they are.</summary>
public sealed record StaticArray(object[] Values, int[] Indices)
{
    public StaticArray(object[] values) : this(values, Enumerable.Range(0, values.Length).ToArray()) { }

    public bool IsComplete => Indices.Select((index, i) => index == i).All(same => same);
}

/// <summary>A property CUE4Parse couldn't read.</summary>
public sealed record UnreadValue(string Type);

/// <summary>A set put together from what several classes store.</summary>
public sealed record ValueSet(object[] Items);

/// <summary>What a class stores of a struct, set or map, where the rest is a C++ default that isn't known.</summary>
public sealed record PartialValue(object Stored);

/// <summary>A reference to an asset or class.</summary>
public sealed record TableReference(string ClassPath, string Path, bool IsSoft)
{
    public static readonly TableReference None = new(null, null, false);

    public bool IsNone => string.IsNullOrEmpty(Path);
    /// <summary>"Texture2D"; null for soft references, which don't say.</summary>
    public string ClassName => ClassPath?[(ClassPath.LastIndexOf('.') + 1)..];
    /// <summary>"/Game/UI/T_Icon.T_Icon" → "/Game/UI/T_Icon".</summary>
    public string PackagePath => IsNone || !Path.Contains('.') ? Path : Path[..Path.IndexOf('.')];
    /// <summary>"/Game/UI/T_Icon.T_Icon" → "T_Icon".</summary>
    public string ObjectName => IsNone ? "None" : Path[(Path.LastIndexOfAny(['.', ':', '/']) + 1)..];
    public bool IsScript => !IsNone && Path.StartsWith("/Script/", StringComparison.Ordinal);

    public static TableReference Soft(string path, string subPath = null) =>
        string.IsNullOrEmpty(path) || path == "None" ? None with { IsSoft = true }
            : new TableReference(null, BlueprintClipboardExporter.NormalizePath(path) + (string.IsNullOrEmpty(subPath) ? "" : ":" + subPath), true);

    public static TableReference To(FPackageIndex index)
    {
        if (index == null || index.IsNull || index.ResolvedObject is not { } target) return None;
        var path = BlueprintClipboardExporter.NormalizePath(target.GetPathName());
        var type = target.Class?.GetPathName();
        // Native classes and some imports come without the class's own package.
        if (string.IsNullOrEmpty(type) || type == "None") type = BlueprintClipboardExporter.ClassOfClass(path);
        else if (!type.Contains('.')) type = type is "Class" or "ScriptStruct" or "Enum" ? $"/Script/CoreUObject.{type}" : $"/Script/Engine.{type}";
        return new TableReference(type, path, false);
    }
}
