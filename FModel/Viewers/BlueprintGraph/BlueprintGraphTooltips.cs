using System;
using System.Collections.Generic;
using System.Linq;
using SkiaSharp;
using UEBlueprintGraphViewer.Nodes;
using static UEBlueprintGraphViewer.Engine.EngineBPData;
using static UEBlueprintGraphViewer.Engine.EngineEnums;

namespace FModel.Viewers.BlueprintGraph;

/// <summary>One tooltip line. <see cref="Swatch"/> draws a small color dot before the text (pin/node color).</summary>
public readonly record struct TooltipLine(string Text, TooltipLineKind Kind = TooltipLineKind.Normal, SKColor? Swatch = null);

public enum TooltipLineKind { Title, Normal, Dim }

/// <summary>Hover text for Blueprint graph nodes and pins, worded like the Unreal Editor's own tooltips.</summary>
public static class BlueprintGraphTooltips
{
    public const int MaxValueLineLength = 90;
    public const int MaxValueLines = 8;
    public const int MaxConnections = 6;

    /// <param name="verboseFlags">List every function/property flag by its engine name instead of the readable short list.</param>
    public static IReadOnlyList<TooltipLine> ForNode(BPNode node, bool verboseFlags = false)
    {
        var lines = new List<TooltipLine>();
        var title = string.IsNullOrWhiteSpace(node.Name) ? BlueprintGraphColors.ClassName(node) : node.Name;
        lines.Add(new TooltipLine(title, TooltipLineKind.Title, BlueprintGraphColors.TitleColor(node)));
        lines.Add(new TooltipLine($"Class: {node.NodeType ?? node.GetType().Name}", TooltipLineKind.Dim));

        if (node is K2Node_CallFunction call)
        {
            lines.Add(new TooltipLine($"Function: {call.FunctionName}"));
            if (!string.IsNullOrEmpty(call.OuterName))
            {
                var (name, package) = SplitObjectPath(call.OuterName);
                lines.Add(new TooltipLine(package.Length > 0 ? $"Owner: {name}  ({package})" : $"Owner: {name}"));
            }
        }

        if (node.Pure) lines.Add(new TooltipLine("Pure (no execution pins)"));
        else if (node.ExecPin != null || node.ExecOutPin != null) lines.Add(new TooltipLine("Impure"));

        if (node.FunctionFlags is { } functionFlags) AddFlags(lines, functionFlags, verboseFlags);
        else if (VariableOf(node) is { } variable) AddFlags(lines, variable.Flags, verboseFlags);
        return lines;
    }

    /// <summary>Hover text for a Graph dropdown entry: the function's flags. Null for the Event Graph.</summary>
    public static string ForPage(BlueprintPage page, bool verboseFlags = false)
    {
        if (page?.Function == null || page.Kind == BlueprintPageKind.EventGraph) return null;
        var lines = new List<TooltipLine> { new(page.Name, TooltipLineKind.Title) };
        AddFlags(lines, page.Function.FunctionFlags, verboseFlags);
        if (lines.Count == 1) lines.Add(new TooltipLine("No notable flags"));
        return string.Join("\n", lines.Select(l => l.Text));
    }

    private static UEBlueprintGraphViewer.Engine.PropertyData VariableOf(BPNode node) => node switch
    {
        K2Node_VariableGet get => get.Property,
        K2Node_VariableSet set => set.Property,
        _ => null,
    };

    public static void AddFlags(List<TooltipLine> lines, CUE4Parse.UE4.Objects.UObject.EFunctionFlags flags, bool verbose)
    {
        if (verbose) AddNames(lines, "Function flags", BlueprintGraphFlags.Hex(flags), BlueprintGraphFlags.Names(flags));
        else AddWords(lines, BlueprintGraphFlags.Describe(flags));
    }

    public static void AddFlags(List<TooltipLine> lines, CUE4Parse.UE4.Objects.UObject.EPropertyFlags flags, bool verbose)
    {
        if (verbose) AddNames(lines, "Property flags", BlueprintGraphFlags.Hex(flags), BlueprintGraphFlags.Names(flags));
        else AddWords(lines, BlueprintGraphFlags.Describe(flags));
    }

    private static void AddWords(List<TooltipLine> lines, IReadOnlyList<string> words)
    {
        if (words.Count > 0) lines.Add(new TooltipLine("Flags: " + string.Join("  ·  ", words)));
    }

    private static void AddNames(List<TooltipLine> lines, string label, string hex, IReadOnlyList<string> names)
    {
        lines.Add(new TooltipLine($"{label} ({hex}):", TooltipLineKind.Dim));
        if (names.Count == 0) lines.Add(new TooltipLine("  none"));
        foreach (var line in BlueprintGraphFlags.NameLines(names)) lines.Add(new TooltipLine("  " + line));
    }

    /// <param name="verboseFlags">Also list the pin's parameter/property flags by their engine names.</param>
    public static IReadOnlyList<TooltipLine> ForPin(GraphPin pin, bool verboseFlags = false)
    {
        var lines = new List<TooltipLine>();
        var name = !string.IsNullOrEmpty(pin.PinFriendlyName) ? pin.PinFriendlyName : pin.PinName;
        if (string.IsNullOrWhiteSpace(name)) name = pin.PinType.PinCategory == PinType.exec ? "Exec" : "(unnamed)";
        lines.Add(new TooltipLine(name, TooltipLineKind.Title, BlueprintGraphColors.PinColor(pin.PinType)));

        lines.Add(new TooltipLine($"{(pin.IsInput ? "Input" : "Output")}  ·  {TypeName(pin.PinType)}"));

        if (pin.PinType.PinCategory != PinType.exec && !string.IsNullOrEmpty(pin.Value))
        {
            var value = pin.Value.Replace("\r\n", "\n").Replace('\r', '\n');
            var valueLines = Wrap(value, MaxValueLineLength).ToList();
            lines.Add(new TooltipLine(pin.IsInput ? "Default value:" : "Value:", TooltipLineKind.Dim));
            foreach (var line in valueLines.Take(MaxValueLines)) lines.Add(new TooltipLine("  " + line));
            if (valueLines.Count > MaxValueLines) lines.Add(new TooltipLine($"  … ({value.Length} characters)", TooltipLineKind.Dim));
        }

        var links = pin.LinkedTo.Where(l => l != null).ToList();
        if (links.Count == 0)
        {
            lines.Add(new TooltipLine("Not connected", TooltipLineKind.Dim));
        }
        else
        {
            lines.Add(new TooltipLine(pin.IsInput ? "Connected from:" : "Connected to:", TooltipLineKind.Dim));
            foreach (var link in links.Take(MaxConnections))
            {
                var linkName = !string.IsNullOrEmpty(link.PinFriendlyName) ? link.PinFriendlyName : link.PinName;
                var nodeName = link.ParentNode is { } n ? (string.IsNullOrWhiteSpace(n.Name) ? BlueprintGraphColors.ClassName(n) : n.Name) : "?";
                lines.Add(new TooltipLine(string.IsNullOrWhiteSpace(linkName) ? $"  {nodeName}" : $"  {nodeName}  ·  {linkName}"));
            }
            if (links.Count > MaxConnections) lines.Add(new TooltipLine($"  +{links.Count - MaxConnections} more", TooltipLineKind.Dim));
        }

        if (verboseFlags && pin.Property != null) AddFlags(lines, pin.Property.Flags, true);
        return lines;
    }

    /// <summary>
    /// Pin type in the editor's wording: "Boolean", "Actor Object Reference", "Array of Name",
    /// "Map of Name to Integer", with ", by ref" for reference parameters.
    /// </summary>
    public static string TypeName(GraphPinType type)
    {
        var element = BaseTypeName(type.PinCategory, type.PinSubCategoryObject);
        var text = type.ContainerType switch
        {
            EPinContainerType.Array => $"Array of {element}",
            EPinContainerType.Set => $"Set of {element}",
            EPinContainerType.Map => $"Map of {element} to {BaseTypeName(type.PinSubCategory, null)}",
            _ => element,
        };
        return type.IsReference ? text + ", by ref" : text;
    }

    private static string BaseTypeName(PinType category, string subCategoryObject)
    {
        var obj = ShortName(subCategoryObject);
        string Named(string suffix) => obj.Length > 0 ? $"{obj} {suffix}" : suffix;
        return category switch
        {
            PinType.exec => "Exec",
            PinType.Bool => "Boolean",
            PinType.Byte => obj.Length > 0 ? $"{obj} (Enum, Byte)" : "Byte",
            PinType.Enum => obj.Length > 0 ? $"{obj} (Enum)" : "Enum",
            PinType.Int => "Integer",
            PinType.Int64 => "Integer64",
            PinType.Float => "Float (single-precision)",
            PinType.Double => "Float (double-precision)",
            PinType.Name => "Name",
            PinType.String => "String",
            PinType.Text => "Text",
            PinType.Vector => "Vector",
            PinType.Rotator => "Rotator",
            PinType.Transform => "Transform",
            PinType.Interface => Named("Interface"),
            PinType.Object => Named("Object Reference"),
            PinType.SoftObject => Named("Soft Object Reference"),
            PinType.Class => Named("Class Reference"),
            PinType.SoftClass => Named("Soft Class Reference"),
            PinType.Delegate => "Delegate",
            PinType.Struct => obj.Length > 0 ? $"{obj} (Structure)" : "Structure",
            PinType.Wildcard => "Wildcard",
            _ => "Unknown type",
        };
    }

    /// <summary>"/Script/Engine.Actor" → "Actor"; "None"/empty → "".</summary>
    private static string ShortName(string path)
    {
        if (string.IsNullOrEmpty(path) || path == None) return string.Empty;
        var dot = path.LastIndexOf('.');
        var slash = path.LastIndexOf('/');
        var start = Math.Max(dot, slash) + 1;
        return start >= path.Length ? path : path[start..];
    }

    /// <summary>"/Script/Engine.KismetSystemLibrary" → ("KismetSystemLibrary", "/Script/Engine").</summary>
    private static (string Name, string Package) SplitObjectPath(string path)
    {
        var dot = path.LastIndexOf('.');
        return dot < 0 ? (path, string.Empty) : (path[(dot + 1)..], path[..dot]);
    }

    private static IEnumerable<string> Wrap(string text, int width)
    {
        foreach (var raw in text.Split('\n'))
        {
            if (raw.Length == 0) { yield return string.Empty; continue; }
            for (var i = 0; i < raw.Length; i += width)
                yield return raw.Substring(i, Math.Min(width, raw.Length - i));
        }
    }
}
