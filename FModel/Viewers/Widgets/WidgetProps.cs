using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using CUE4Parse.UE4;
using CUE4Parse.UE4.Assets.Exports;
using CUE4Parse.UE4.Assets.Objects;
using CUE4Parse.UE4.Assets.Objects.Properties;
using CUE4Parse.UE4.Objects.Core.i18N;
using CUE4Parse.UE4.Objects.UObject;
using SkiaSharp;

namespace FModel.Viewers.Widgets;

/// <summary>
/// Properties of a widget, slot or struct in one simple form, no matter whether they come from a cooked asset or a .jmap: numbers
/// are doubles, enums their entry's name, structs again <see cref="WidgetProps"/>, arrays lists. Object references stay
/// <see cref="FPackageIndex"/> (cooked) or a path (.jmap).
/// </summary>
public sealed class WidgetProps : Dictionary<string, object>
{
    public WidgetProps() : base(StringComparer.OrdinalIgnoreCase) { }

    public static WidgetProps From(UObject export) => From(export.Properties);

    public static WidgetProps From(List<FPropertyTag> tags)
    {
        var props = new WidgetProps();
        foreach (var tag in tags)
            if (tag.ArrayIndex == 0) props[tag.Name.Text] = Convert(tag.Tag?.GenericValue);
        return props;
    }

    private static object Convert(object value) => value switch
    {
        null => null,
        bool or string or double or FText or FPackageIndex or FSoftObjectPath => value,
        FName name => name.Text,
        FScriptStruct type => Convert(type.StructType),
        FStructFallback type => From(type.Properties),
        UScriptArray array => array.Properties.Select(p => Convert(p.GenericValue)).ToList(),
        FPropertyTagType tag => Convert(tag.GenericValue),
        Enum e => e.ToString(),
        IConvertible number => System.Convert.ToDouble(number),
        IUStruct type => FromFields(type),
        _ => value,
    };

    /// <summary>Structs CUE4Parse has a type of its own for: vectors, colors, …</summary>
    private static WidgetProps FromFields(object value)
    {
        var props = new WidgetProps();
        foreach (var field in value.GetType().GetFields(BindingFlags.Public | BindingFlags.Instance))
            if (field.GetValue(value) is { } member && member is IConvertible or IUStruct or FName or FPackageIndex) props[field.Name] = Convert(member);
        return props;
    }

    /// <summary>These properties with <paramref name="over"/> on top. Structs are merged member by member, as they're saved.</summary>
    public WidgetProps With(WidgetProps over)
    {
        var result = new WidgetProps();
        foreach (var (key, value) in this) result[key] = value;
        if (over == null) return result;
        foreach (var (key, value) in over)
            result[key] = value is WidgetProps changed && result.GetValueOrDefault(key) is WidgetProps basis ? basis.With(changed) : value;
        return result;
    }

    /// <summary>These properties with one of them, or a member of a struct ("RenderTransform.Angle"), changed.</summary>
    public WidgetProps With(string path, object value)
    {
        var result = With(null);
        var dot = path.IndexOf('.');
        if (dot < 0) result[path] = value;
        else result[path[..dot]] = Struct(path[..dot]).With(path[(dot + 1)..], value);
        return result;
    }

    // ---- reading, never throws ----

    /// <summary>A property or a member of a struct.</summary>
    public object At(string path)
    {
        var dot = path.IndexOf('.');
        return dot < 0 ? Object(path) : Struct(path[..dot]).At(path[(dot + 1)..]);
    }

    public WidgetProps Struct(string name) => GetValueOrDefault(name) as WidgetProps ?? Empty;
    public List<object> List(string name) => GetValueOrDefault(name) as List<object> ?? [];
    public float Number(string name, float fallback = 0) => GetValueOrDefault(name) is double number && double.IsFinite(number) ? (float) number : fallback;
    public bool Bool(string name, bool fallback = false) => GetValueOrDefault(name) switch { bool value => value, double number => number != 0, _ => fallback };
    public object Object(string name) => GetValueOrDefault(name);

    /// <summary>Entry of an enum without its type: "HAlign_Fill".</summary>
    public string Enum(string name, string fallback = "")
    {
        if (GetValueOrDefault(name) is not string value) return fallback;
        var colon = value.LastIndexOf("::", StringComparison.Ordinal);
        return colon < 0 ? value : value[(colon + 2)..];
    }

    public string Text(string name) => GetValueOrDefault(name) switch { FText text => text.Text, string text => text, WidgetProps text => text.Text("SourceString"), _ => null };

    public SKPoint Vector(string name, float x = 0, float y = 0) => GetValueOrDefault(name) is WidgetProps v ? new SKPoint(v.Number("X", x), v.Number("Y", y)) : new SKPoint(x, y);

    /// <summary>A margin as a rectangle of its four values.</summary>
    public SKRect Margin(string name) => GetValueOrDefault(name) is WidgetProps m ? new SKRect(m.Number("Left"), m.Number("Top"), m.Number("Right"), m.Number("Bottom")) : default;

    public SKColorF Color(string name) => GetValueOrDefault(name) is WidgetProps c ? c.AsColor() : new SKColorF(1, 1, 1);

    public SKColorF AsColor() => new(Number("R", 1), Number("G", 1), Number("B", 1), Number("A", 1));

    /// <summary>A slate color; those that follow the foreground use <paramref name="foreground"/>.</summary>
    public SKColorF SlateColor(string name, SKColorF foreground)
    {
        if (GetValueOrDefault(name) is not WidgetProps color) return foreground;
        return color.Enum("ColorUseRule", "UseColor_Specified") is "UseColor_Specified" or "UseColor_ColorTable" ? color.Color("SpecifiedColor") : foreground;
    }

    private new object GetValueOrDefault(string name) => TryGetValue(name, out var value) ? value : null;

    private static readonly WidgetProps Empty = new();
}

internal static class WidgetPropsExtensions
{
    public static object GetValueOrDefault(this WidgetProps props, string name) => props.TryGetValue(name, out var value) ? value : null;
}
