using System;
using System.Collections.Generic;
using System.Linq;
using CUE4Parse.MappingsProvider;
using CUE4Parse.UE4.Assets.Exports;
using CUE4Parse.UE4.Objects.Core.i18N;
using CUE4Parse.UE4.Objects.Engine;
using CUE4Parse.UE4.Objects.UObject;
using CUE4Parse.UE4.Versions;

namespace FModel.Viewers.Tables;

/// <summary>A type named in a cell. Blueprint structs and enums can be looked into, which loads them.</summary>
public sealed record TableLink(string Text, TableReference Target, Func<TableModel> Load)
{
    public override string ToString() => Text;
}

/// <summary>
/// Blueprint structs and enums as tables: name, type and default of each member, or name, value and internal name of each entry.
/// </summary>
public static class TypeLayout
{
    /// <summary>The layout of a Blueprint struct or enum, or null for anything else.</summary>
    public static TableModel TryCreate(UObject export, EGame game, Func<string, bool> packageExists) => export switch
    {
        UUserDefinedStruct type => FromStruct(type, new TableFormat(game) { PackageExists = packageExists }),
        UUserDefinedEnum { Names: not null } type => FromEnum(type, new TableFormat(game) { PackageExists = packageExists }),
        _ => null,
    };

    private static TableModel FromStruct(UUserDefinedStruct type, TableFormat format)
    {
        TableModel.ReadEnumNames(type, format);
        var defaults = TableFormat.Group(type.DefaultProperties ?? []).ToList();
        // Before 4.25 members are objects of their own: only names and defaults then.
        var members = type.ChildProperties is { Length: > 0 } properties
            ? properties.Select(p => (Name: p.Name.Text, Type: (object) (p is FProperty property ? Link(property, format) : null))).ToList()
            : defaults.Select(d => (d.Name, Type: (object) null)).ToList();
        var values = defaults.ToLookup(d => d.Name, d => d.Value);
        var rows = members.Select(m => new TableRow(TableFormat.MemberName(m.Name),
            [m.Type == null ? default : new TableValue(m.Type, format), values[m.Name].FirstOrDefault() is { } value ? new TableValue(value, format) : default])).ToList();
        return new TableModel(type.Name, $"Blueprint struct · {Count(rows.Count, "member", "members")}", "Name", ["Type", "Default"], rows, format) { Problem = Problem(type) };
    }

    private static TableModel FromEnum(UUserDefinedEnum type, TableFormat format)
    {
        TableModel.ReadEnumNames(type, format);
        var entries = type.Names.Select(n => (Entry: EnumValue.Parse(n.Item1.Text).Entry, Value: n.Item2)).ToList();
        // The compiler's own last entry, which the editor doesn't show either.
        if (entries.Count > 0 && entries[^1].Entry.EndsWith("MAX", StringComparison.Ordinal)) entries.RemoveAt(entries.Count - 1);
        var rows = entries.Select(e => new TableRow(format.EnumDisplayName(new EnumValue(type.Name, e.Entry)),
            [new TableValue(e.Value, format), new TableValue(e.Entry, format)])).ToList();
        return new TableModel(type.Name, $"Blueprint enum · {Count(rows.Count, "entry", "entries")}", "Name", ["Value", "Internal Name"], rows, format) { Problem = Problem(type) };
    }

    private static string Problem(UObject type) => type.ReadError is { } error ? $"could only be read in part: {error.GetBaseException().Message.Split('\n')[0].Trim()}" : null;

    private static string Count(int count, string one, string many) => $"{count} {(count == 1 ? one : many)}";

    internal static TableLink Link(FProperty property, TableFormat format)
    {
        var (text, index) = Describe(property);
        if (property.ArrayDim > 1) text += $" [{property.ArrayDim}]";
        var target = TableReference.To(index);
        // Loaded when opened: a struct can contain many others.
        var hasLayout = target is { IsNone: false, IsScript: false, ClassName: "UserDefinedStruct" or "UserDefinedEnum" } && format.PackageExists(target.PackagePath);
        return new TableLink(text, target, !hasLayout ? null : () => index.TryLoad(out var type) && type switch
        {
            UUserDefinedStruct inner => FromStruct(inner, format),
            UUserDefinedEnum inner => FromEnum(inner, format),
            _ => null,
        } is { } layout ? layout : throw new InvalidOperationException($"{target.ObjectName} can't be read"));
    }

    /// <summary>The same for a C++ member. Mapping files don't say which class an object is of.</summary>
    internal static string Describe(PropertyType type) => type?.Type switch
    {
        "ArrayProperty" => $"Array of {Describe(type.InnerType)}",
        "SetProperty" => $"Set of {Describe(type.InnerType)}",
        "OptionalProperty" => $"Optional {Describe(type.InnerType)}",
        "MapProperty" => $"Map of {Describe(type.InnerType)} to {Describe(type.ValueType)}",
        "StructProperty" => type.StructType ?? "Struct",
        "EnumProperty" or "ByteProperty" when !string.IsNullOrEmpty(type.EnumName) && type.EnumName != "None" => type.EnumName,
        "BoolProperty" => "Boolean",
        "IntProperty" => "Integer",
        "Int64Property" => "Integer64",
        "FloatProperty" or "DoubleProperty" => "Float",
        "StrProperty" => "String",
        "ObjectProperty" => "Object Reference",
        "ClassProperty" => "Class Reference",
        "SoftObjectProperty" => "Soft Object Reference",
        "SoftClassProperty" => "Soft Class Reference",
        "WeakObjectProperty" => "Weak Object Reference",
        "DelegateProperty" => "Event",
        "MulticastDelegateProperty" or "MulticastInlineDelegateProperty" or "MulticastSparseDelegateProperty" => "Event Dispatcher",
        { } name => name.EndsWith("Property", StringComparison.Ordinal) ? name[..^"Property".Length] : name,
        null => "Unknown",
    };

    /// <summary>A member's type in the editor's words, and the struct, enum or class in it.</summary>
    internal static (string Text, FPackageIndex Type) Describe(FProperty property)
    {
        switch (property)
        {
            case FArrayProperty { Inner: { } inner }: return With("Array of ", inner);
            case FSetProperty { ElementProp: { } inner }: return With("Set of ", inner);
            case FOptionalProperty { ValueProperty: { } inner }: return With("Optional ", inner);
            case FMapProperty { KeyProp: { } keyProperty, ValueProp: { } valueProperty }:
                var (key, value) = (Describe(keyProperty), Describe(valueProperty));
                return ($"Map of {key.Text} to {value.Text}", value.Type is { IsNull: false } ? value.Type : key.Type);
            case FStructProperty type: return (Name(type.Struct), type.Struct);
            case FEnumProperty type: return (Name(type.Enum), type.Enum);
            case FByteProperty { Enum.IsNull: false } type: return (Name(type.Enum), type.Enum);
            case FSoftClassProperty type: return (Class(type.MetaClass) + "Soft Class Reference", type.MetaClass);
            case FClassProperty type: return (Class(type.MetaClass) + "Class Reference", type.MetaClass);
            case FSoftObjectProperty type: return (Class(type.PropertyClass) + "Soft Object Reference", type.PropertyClass);
            case FWeakObjectProperty type: return (Class(type.PropertyClass) + "Weak Object Reference", type.PropertyClass);
            case FObjectProperty type: return (Class(type.PropertyClass) + "Object Reference", type.PropertyClass);
            case FInterfaceProperty type: return ($"{Name(type.InterfaceClass)} Interface", type.InterfaceClass);
            case FBoolProperty: return ("Boolean", null);
            case FIntProperty: return ("Integer", null);
            case FInt64Property: return ("Integer64", null);
            case FFloatProperty or FDoubleProperty: return ("Float", null); // one type in Blueprints
            case FStrProperty: return ("String", null);
            case FDelegateProperty: return ("Event", null);
            case FMulticastDelegateProperty or FMulticastInlineDelegateProperty: return ("Event Dispatcher", null);
            default:
                var name = property.GetType().Name;
                return (name.StartsWith('F') && name.EndsWith("Property", StringComparison.Ordinal) ? name[1..^"Property".Length] : name, null);
        }

        static (string, FPackageIndex) With(string prefix, FProperty inner)
        {
            var (text, type) = Describe(inner);
            return (prefix + text, type);
        }

        // "Actor Object Reference", but just "Object Reference" for any object.
        static string Class(FPackageIndex type) => Name(type) is var name && name == "Object" ? "" : name + " ";

        static string Name(FPackageIndex type)
        {
            var name = type is { IsNull: false } ? type.Name : "Unknown";
            return name.EndsWith("_C", StringComparison.Ordinal) ? name[..^2] : name;
        }
    }
}
