using System;
using System.Collections.Generic;
using System.Linq;
using FModel.Viewers.Core;
using FModel.Viewers.Tables;
using SkiaSharp;
using UEBlueprintGraphViewer.Nodes;
using static UEBlueprintGraphViewer.Engine.EngineBPData;
using static UEBlueprintGraphViewer.Engine.EngineEnums;

namespace FModel.Viewers.BlueprintGraph;

/// <summary>Hover text for Blueprint graph nodes and pins, worded like the Unreal Editor's own tooltips.</summary>
public static class BlueprintGraphTooltips
{
    public const int MaxValueLineLength = 90;
    public const int MaxValueLines = 8;
    public const int MaxConnections = 6;

    /// <param name="verboseFlags">List every function/property flag by its engine name instead of the readable short list.</param>
    /// <param name="document">The graph's Blueprint, if known: its own members are then told from inherited ones.</param>
    public static IReadOnlyList<TooltipLine> ForNode(BPNode node, bool verboseFlags = false, BlueprintDocument document = null)
    {
        var lines = new List<TooltipLine>();
        var property = VariableOf(node);
        var title = property != null ? $"{(node is K2Node_VariableSet ? "Set" : "Get")} {TableFormat.MemberName(property.Name)}"
            : string.IsNullOrWhiteSpace(node.Name) ? BlueprintGraphColors.ClassName(node) : node.Name;
        lines.Add(new TooltipLine(title, TooltipLineKind.Title, BlueprintGraphColors.TitleColor(node)));
        lines.Add(new TooltipLine($"Class: {node.NodeType ?? node.GetType().Name}", TooltipLineKind.Dim));

        if (property != null) lines.Add(new TooltipLine($"Type: {VariableType(node, property)}"));
        AddOwner(lines, node, document);

        var assumed = node.IsPurityAssumed ? ", going by its name (no .jmap)" : "";
        if (node.Pure) lines.Add(new TooltipLine($"Pure (no execution pins){assumed}"));
        else if (node.ExecPin != null || node.ExecOutPin != null) lines.Add(new TooltipLine($"Impure{assumed}"));

        if (node.FunctionFlags is { } functionFlags) AddFlags(lines, functionFlags, verboseFlags);
        else if (property != null) AddFlags(lines, property.Flags, verboseFlags);
        if (document != null && BlueprintNavigation.LinkOf(node, document) is { IsBlueprint: true } link)
            lines.Add(new TooltipLine(node is K2Node_FunctionEntry && !document.OverriddenFunctions.ContainsKey(link.Function) ? $"Double-click: other Blueprints that implement {link.Function}"
                : $"Double-click: go to {(node is K2Node_FunctionEntry ? "the parent's " : "")}{link.Function}", TooltipLineKind.Dim));
        return lines;
    }

    private const string UnknownOwner = "Declared in: unknown (not in the loaded archives or mappings)";

    /// <summary>What the node uses and which class it comes from.</summary>
    private static void AddOwner(List<TooltipLine> lines, BPNode node, BlueprintDocument document)
    {
        switch (node)
        {
            case K2Node_VariableGet or K2Node_VariableSet when VariableOf(node)?.IsUnresolved == true:
                lines.Add(new TooltipLine(UnknownOwner, TooltipLineKind.Dim));
                break;
            case K2Node_VariableGet or K2Node_VariableSet:
                Add("Declared in", VariableOf(node)?.Owner);
                if (VariableOf(node)?.RepNotifyFunction is { } notify)
                    lines.Add(new TooltipLine(node is K2Node_VariableSet ? $"Also calls: {notify}" : $"RepNotify function: {notify}"));
                break;
            case K2Node_CallFunction call:
                if (call is K2Node_ConvertAsset convert) lines.Add(new TooltipLine(convert.Title));
                lines.Add(new TooltipLine($"Function: {call.FunctionName}"));
                if (call.OuterName is { Length: > 1 } && call.OuterName != call.DeclaringClass) Add("Target", call.OuterName);
                if (call.DeclaringClass != null) Add("Declared in", call.DeclaringClass);
                else lines.Add(new TooltipLine(UnknownOwner, TooltipLineKind.Dim));
                if (call is K2Node_AddComponent && call.Input.Find(p => p.PinName == "TemplateName")?.Value is { Length: > 0 } template)
                    lines.Add(new TooltipLine($"Settings: {template} in this asset's JSON", TooltipLineKind.Dim));
                if (call is K2Node_Message) lines.Add(new TooltipLine("Does nothing if the target doesn't implement the interface", TooltipLineKind.Dim));
                break;
            case K2Node_PromotableOperator op:
                lines.Add(new TooltipLine($"Function: {op.FunctionName}"));
                Add("Declared in", op.DeclaringClass);
                break;
            case K2Node_AsyncTask task:
                lines.Add(new TooltipLine($"Function: {task.FactoryFunction}"));
                Add("Declared in", task.DeclaringClass);
                break;
            case K2Node_ComponentBoundEvent bound:
                lines.Add(new TooltipLine($"Dispatcher: {bound.DelegateName}"));
                lines.Add(new TooltipLine($"Component: {bound.ComponentName}"));
                Add("Component class", bound.ComponentClass);
                Add("Declared in", bound.DeclaringClass);
                break;
            case K2Node_EnhancedInputAction input:
                Add("Input action", input.InputActionPath);
                break;
            case K2Node_InputAction or K2Node_InputAxisEvent or K2Node_InputAxisKey or K2Node_InputKey or K2Node_WidgetAnimationEvent:
                break; // the title says it all
            case K2Node_FunctionEntry entry when document != null:
                if (document.OverriddenFunctions.TryGetValue(entry.FunctionName, out var parent))
                {
                    Add("Overrides", ClassOf(parent));
                    if (document.OriginalFunctions.TryGetValue(entry.FunctionName, out var original)) Add("First declared in", ClassOf(original));
                }
                else if (document.ImplementedFunctions.TryGetValue(entry.FunctionName, out var ofInterface)) Add("Implements", ofInterface);
                else lines.Add(new TooltipLine("Declared in: this Blueprint"));
                break;
            default:
                Add("Declared in", node.DeclaringClass);
                break;
        }

        void Add(string label, string path)
        {
            if (Owner(path, document) is { } owner) lines.Add(new TooltipLine($"{label}: {owner}"));
        }

        static string ClassOf(string function) => function[..(function.LastIndexOf(':') is > 0 and var end ? end : function.Length)];
    }

    /// <summary>
    /// A class as hover text names it: "Actor  (Engine module)" for C++, "BP_Hero  (/Game/Characters/BP_Hero)" for assets, "this Blueprint", or the
    /// function a local variable belongs to. Null if there's nothing to name.
    /// </summary>
    internal static string Owner(string path, BlueprintDocument document)
    {
        if (string.IsNullOrEmpty(path) || path is None or "?") return null;
        if (path.LastIndexOf(':') is > 0 and var function) return $"{path[(function + 1)..]}  (local variable)";
        if (path == document?.ClassPath) return "this Blueprint";
        path = BlueprintClipboardExporter.NormalizePath(path);
        var (name, package) = SplitObjectPath(path);
        if (path.StartsWith(ScriptPrefix, StringComparison.Ordinal))
            return package.Length > 0 ? $"{name}  ({Module(package)})" : Module(path);
        if (name.EndsWith("_C", StringComparison.Ordinal)) name = name[..^2];
        return package.Length > 0 ? $"{name}  ({package})" : name;

        static string Module(string path) => path[ScriptPrefix.Length..] is var module && module.EndsWith("Module", StringComparison.Ordinal) ? module : module + " module";
    }

    private const string ScriptPrefix = "/Script/";

    /// <summary>Hover text for a Graph dropdown entry: the function's flags. Null for the Event Graph.</summary>
    public static string ForPage(BlueprintPage page, bool verboseFlags = false)
    {
        if (page?.Function == null || page.Kind == BlueprintPageKind.EventGraph) return null;
        var lines = new List<TooltipLine> { new(page.Name, TooltipLineKind.Title) };
        AddFlags(lines, page.Function.FunctionFlags, verboseFlags);
        if (lines.Count == 1) lines.Add(new TooltipLine("No notable flags"));
        return string.Join("\n", lines.Select(l => l.Text));
    }

    /// <summary>A variable whose class isn't loaded has at most the type of what it's connected to.</summary>
    private static string VariableType(BPNode node, UEBlueprintGraphViewer.Engine.PropertyData property)
    {
        if (!property.IsUnresolved) return TypeName(property.PinType);
        var type = (node as K2Node_VariableGet)?.VarPin.PinType ?? (node as K2Node_VariableSet)?.ValuePin.PinType ?? property.PinType;
        return type.PinCategory == PinType.Wildcard ? "unknown" : $"{TypeName(type)} (from the connection)";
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
    /// <param name="document">See <see cref="ForNode"/>.</param>
    public static IReadOnlyList<TooltipLine> ForPin(GraphPin pin, bool verboseFlags = false, BlueprintDocument document = null)
    {
        var lines = new List<TooltipLine>();
        lines.Add(new TooltipLine(PinName(pin) is { Length: > 0 } name ? name : pin.PinType.PinCategory == PinType.exec ? "Exec" : "(unnamed)",
            TooltipLineKind.Title, BlueprintGraphColors.PinColor(pin.PinType)));

        lines.Add(new TooltipLine($"{(pin.IsInput ? "Input" : "Output")}  ·  {TypeName(pin.PinType)}"));
        // The variable's own pin takes up most of its node.
        if ((pin.ParentNode as K2Node_VariableGet)?.VarPin == pin || (pin.ParentNode as K2Node_VariableSet)?.ValuePin == pin && pin.ParentNode != null)
            AddOwner(lines, pin.ParentNode, document);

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
                var linkName = PinName(link);
                var nodeName = link.ParentNode is { } n ? (string.IsNullOrWhiteSpace(n.Name) ? BlueprintGraphColors.ClassName(n) : n.Name) : "?";
                lines.Add(new TooltipLine(string.IsNullOrWhiteSpace(linkName) ? $"  {nodeName}" : $"  {nodeName}  ·  {linkName}"));
            }
            if (links.Count > MaxConnections) lines.Add(new TooltipLine($"  +{links.Count - MaxConnections} more", TooltipLineKind.Dim));
        }

        if (verboseFlags && pin.Property != null) AddFlags(lines, pin.Property.Flags, true);
        return lines;
    }

    /// <summary>What the editor calls the pin. Some are drawn without a name here: the struct a member is read from (Break's pin has the struct's name), and Get on an array.</summary>
    private static string PinName(GraphPin pin)
    {
        var name = !string.IsNullOrEmpty(pin.PinFriendlyName) ? pin.PinFriendlyName : pin.PinName;
        if (!string.IsNullOrWhiteSpace(name)) return name;
        return pin.ParentNode switch
        {
            K2Node_GetArrayItem get => pin == get.ArrayPin ? "Array" : pin == get.IndexPin ? "Index" : "Element",
            K2Node_VariableGet or K2Node_VariableSet when pin.PinType.PinCategory == PinType.Struct =>
                ShortName(pin.PinType.PinSubCategoryObject) is { Length: > 0 } type ? type : ShortName(VariableOf(pin.ParentNode).Owner),
            _ => "",
        };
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
            PinType.Struct => obj is "Vector" or "Rotator" or "Transform" ? obj : obj.Length > 0 ? $"{obj} (Structure)" : "Structure",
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
