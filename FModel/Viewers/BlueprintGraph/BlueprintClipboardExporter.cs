using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using CUE4Parse.UE4.Versions;
using UEBlueprintGraphViewer.Nodes;
using UEBlueprintGraphViewer.Engine;
using static UEBlueprintGraphViewer.Engine.EngineBPData;
using static UEBlueprintGraphViewer.Engine.EngineEnums;

namespace FModel.Viewers.BlueprintGraph;

/// <summary>
/// Text differences between engine versions in what the editor puts on the clipboard (Ctrl+C on graph nodes).
/// <para>
/// The switch-over versions are from engine history, not yet checked against real clipboard samples of each version:
/// treat them as best guesses until a sample confirms them (see specs/viewer-features-v1.md §11).
/// </para>
/// </summary>
public sealed record BlueprintClipboardFormat(EGame Game)
{
    /// <summary>UE5 float/double pins are category "real" with sub-category "float"/"double"; UE4 has "float".</summary>
    public bool RealPinCategory => Game >= EGame.GAME_UE5_0;

    /// <summary><c>PinType.bSerializeAsSinglePrecisionFloat</c> exists (UE 5.0+).</summary>
    public bool SinglePrecisionFlag => Game >= EGame.GAME_UE5_0;

    /// <summary>Objects are written as <c>"/Script/CoreUObject.Class'/Script/Engine.Actor'"</c> (5.1+) instead of <c>Class'"/Script/Engine.Actor"'</c>.</summary>
    public bool TopLevelAssetPaths => Game >= EGame.GAME_UE5_1;

    /// <summary><c>Begin Object … ExportPath="…"</c> (5.1+).</summary>
    public bool ExportPath => Game >= EGame.GAME_UE5_1;

    /// <summary>Math operators are <c>K2Node_PromotableOperator</c> (5.0+); before that, plain function calls.</summary>
    public bool PromotableOperator => Game >= EGame.GAME_UE5_0;

    public static BlueprintClipboardFormat Default { get; } = new(EGame.GAME_UE5_6);
}

/// <summary>Where the exported nodes came from: used for object paths and self references.</summary>
public sealed record BlueprintClipboardContext
{
    /// <summary>Package of the Blueprint, e.g. <c>/Game/Characters/BP_Hero</c>.</summary>
    public required string PackagePath { get; init; }

    /// <summary>Graph the nodes live in: <c>EventGraph</c> or a function name.</summary>
    public required string GraphName { get; init; }

    public BlueprintClipboardFormat Format { get; init; } = BlueprintClipboardFormat.Default;

    /// <summary>
    /// For an event's function name, the function it overrides (<c>/Script/Engine.Actor:ReceiveBeginPlay</c>), or null
    /// for a custom event. Cooked Blueprints keep this as the function's super struct.
    /// </summary>
    public Func<string, string> OverriddenFunction { get; init; } = _ => null;

    public string AssetName => PackagePath[(PackagePath.LastIndexOf('/') + 1)..];
    public string ObjectPath => $"{PackagePath}.{AssetName}";
    public string GeneratedClassPath => $"{ObjectPath}_C";
}

public sealed class BlueprintClipboardResult
{
    public required string Text { get; init; }
    public int NodeCount { get; init; }
    public int LinkCount { get; init; }

    /// <summary>Nodes left out (no clipboard form yet), as "K2Node_X (title)".</summary>
    public IReadOnlyList<string> Skipped { get; init; } = [];
}

/// <summary>
/// Writes decompiled Blueprint nodes in the Unreal Editor's clipboard format (<c>Begin Object … End Object</c> blocks with
/// <c>CustomProperties Pin (…)</c> lines, as <c>FEdGraphUtilities::ExportNodesToText</c> produces), so they can be pasted
/// into a Blueprint graph. The editor resolves functions, variables and types on paste and flags what it can't find.
/// Links to nodes outside the exported set are dropped, like the editor does.
/// </summary>
public static class BlueprintClipboardExporter
{
    private const string Indent = "   ";

    public static BlueprintClipboardResult Export(IEnumerable<BPNode> nodes, BlueprintClipboardContext context)
    {
        var format = context.Format;
        var all = nodes.Where(n => n != null).Distinct().ToList();

        // Pick a writer per node; the rest are reported.
        var writers = new Dictionary<BPNode, NodeWriter>();
        var skipped = new List<string>();
        foreach (var node in all)
        {
            var writer = NodeWriter.For(node, context);
            if (writer == null) skipped.Add($"{node.NodeType ?? node.GetType().Name} ({node.Name})");
            else writers[node] = writer;
        }

        // Names and ids first, so links can point forward.
        var exported = all.Where(writers.ContainsKey).ToList();
        var names = new Dictionary<BPNode, string>();
        var counters = new Dictionary<string, int>();
        var pinIds = new Dictionary<GraphPin, string>();
        for (var i = 0; i < exported.Count; i++)
        {
            var node = exported[i];
            var cls = writers[node].ClassName;
            var n = counters.GetValueOrDefault(cls);
            counters[cls] = n + 1;
            names[node] = $"{cls}_{n}";
            var p = 0;
            foreach (var pin in Pins(node))
                pinIds[pin] = Guid(context, $"pin/{i}/{p++}/{pin.PinName}");
        }

        // Links both ways: the editor drops a link that isn't listed on both of its pins.
        var linkMap = new Dictionary<GraphPin, List<GraphPin>>();
        void AddLink(GraphPin a, GraphPin b)
        {
            if (!linkMap.TryGetValue(a, out var list)) linkMap[a] = list = [];
            if (!list.Contains(b)) list.Add(b);
        }
        foreach (var pin in pinIds.Keys)
        foreach (var other in pin.LinkedTo)
        {
            if (other?.ParentNode == null || !pinIds.ContainsKey(other) || !names.ContainsKey(other.ParentNode)) continue;
            AddLink(pin, other);
            AddLink(other, pin);
        }

        var sb = new StringBuilder();
        var links = 0;
        for (var i = 0; i < exported.Count; i++)
        {
            var node = exported[i];
            var writer = writers[node];
            var name = names[node];

            sb.Append($"Begin Object Class=/Script/BlueprintGraph.{writer.ClassName} Name=\"{name}\"");
            if (format.ExportPath)
                sb.Append($" ExportPath=\"/Script/BlueprintGraph.{writer.ClassName}'{context.ObjectPath}:{context.GraphName}.{name}'\"");
            sb.Append("\r\n");

            foreach (var line in writer.Properties())
                sb.Append(Indent).Append(line).Append("\r\n");

            sb.Append(Indent).Append("NodePosX=").Append(Snap(node.X)).Append("\r\n");
            sb.Append(Indent).Append("NodePosY=").Append(Snap(node.Y)).Append("\r\n");
            sb.Append(Indent).Append("NodeGuid=").Append(Guid(context, $"node/{i}/{node.NodeType}/{node.Name}")).Append("\r\n");

            foreach (var pin in Pins(node))
            {
                var linked = linkMap.GetValueOrDefault(pin) ?? [];
                links += linked.Count;
                sb.Append(Indent).Append("CustomProperties Pin ")
                    .Append(PinText(pin, writer.PinName(pin), pinIds[pin], linked.Select(l => $"{names[l.ParentNode]} {pinIds[l]}"), format, writer.SelfClass))
                    .Append("\r\n");
            }

            sb.Append("End Object\r\n");
        }

        return new BlueprintClipboardResult
        {
            Text = sb.ToString(),
            NodeCount = exported.Count,
            LinkCount = links / 2, // each link is written on both of its pins
            Skipped = skipped,
        };
    }

    private static IEnumerable<GraphPin> Pins(BPNode node) => node.Input.Concat(node.Output).Where(p => p != null);

    /// <summary>UE snaps node positions to its 16 px grid.</summary>
    private static int Snap(float v) => (int) Math.Round(v / 16f) * 16;

    /// <summary>Deterministic GUIDs (same graph → same text); the editor makes fresh ones on paste.</summary>
    private static string Guid(BlueprintClipboardContext context, string key)
    {
        var hash = MD5.HashData(Encoding.UTF8.GetBytes($"{context.ObjectPath}:{context.GraphName}/{key}"));
        return Convert.ToHexString(hash);
    }

    private static string PinText(GraphPin pin, string name, string id, IEnumerable<string> links, BlueprintClipboardFormat format, string selfClass)
    {
        var t = pin.PinType;
        var sb = new StringBuilder("(");
        void Prop(string key, string value) => sb.Append(key).Append('=').Append(value).Append(',');

        Prop("PinId", id);
        Prop("PinName", Quote(name));
        if (pin.IsOutput) Prop("Direction", Quote("EGPD_Output"));

        var (category, subCategory, subObject) = Category(t.PinCategory, t.PinSubCategoryObject, format);
        var self = IsSelfPin(pin, name);
        if (self)
        {
            // The target ("self") pin is typed as the class that owns the function/variable; for static library
            // calls it is hidden and defaults to the library's class default object.
            (category, subCategory, subObject) = string.IsNullOrEmpty(selfClass) ? ("object", "self", null) : ("object", "", selfClass);
        }
        Prop("PinType.PinCategory", Quote(category));
        Prop("PinType.PinSubCategory", Quote(subCategory));
        Prop("PinType.PinSubCategoryObject", subObject == null ? "None" : ObjectRef(TypeClassOf(category, subObject), subObject, format));
        Prop("PinType.PinSubCategoryMemberReference", "()");
        Prop("PinType.PinValueType", t.ContainerType == EPinContainerType.Map ? TerminalType(t.PinSubCategory, format) : "()");
        Prop("PinType.ContainerType", t.ContainerType switch
        {
            EPinContainerType.Array => "Array",
            EPinContainerType.Set => "Set",
            EPinContainerType.Map => "Map",
            _ => "None",
        });
        Prop("PinType.bIsReference", Bool(t.IsReference));
        Prop("PinType.bIsConst", "False");
        Prop("PinType.bIsWeakPointer", "False");
        Prop("PinType.bIsUObjectWrapper", "False");
        if (format.SinglePrecisionFlag) Prop("PinType.bSerializeAsSinglePrecisionFloat", "False");

        if (self)
        {
            if (pin.Value?.StartsWith("Default__", StringComparison.Ordinal) == true && !string.IsNullOrEmpty(selfClass))
                Prop("DefaultObject", Quote($"{selfClass[..selfClass.LastIndexOf('.')]}.{pin.Value}"));
        }
        else if (!pin.IsOutput && t.PinCategory != PinType.exec && !string.IsNullOrEmpty(pin.Value))
        {
            switch (category)
            {
                case "object" or "class" or "softobject" or "softclass" or "interface":
                    if (pin.Value != None) Prop("DefaultObject", Quote(pin.Value));
                    break;
                case "text":
                    Prop("DefaultTextValue", $"INVTEXT({Quote(pin.Value)})");
                    break;
                default:
                    Prop("DefaultValue", Quote(pin.Value));
                    break;
            }
        }

        var linkList = links.ToList();
        if (linkList.Count > 0) Prop("LinkedTo", "(" + string.Concat(linkList.Select(l => l + ",")) + ")");

        Prop("PersistentGuid", "00000000000000000000000000000000");
        Prop("bHidden", Bool(pin.IsHidden));
        Prop("bNotConnectable", "False");
        Prop("bDefaultValueIsReadOnly", "False");
        Prop("bDefaultValueIsIgnored", "False");
        Prop("bAdvancedView", "False");
        Prop("bOrphanedPin", "False");
        return sb.Append(')').ToString();
    }

    private static bool IsSelfPin(GraphPin pin, string name) => !pin.IsOutput && name == "self";

    /// <summary>K2 pin category, sub-category and sub-category object (path) for a decompiler pin type.</summary>
    internal static (string Category, string SubCategory, string SubObject) Category(PinType type, string subObject, BlueprintClipboardFormat format)
    {
        var obj = string.IsNullOrEmpty(subObject) || subObject == None ? null : subObject;
        return type switch
        {
            PinType.exec => ("exec", "", null),
            PinType.Bool => ("bool", "", null),
            PinType.Byte or PinType.Enum => ("byte", "", obj), // K2 enums are byte pins with the enum as object
            PinType.Int => ("int", "", null),
            PinType.Int64 => ("int64", "", null),
            PinType.Float => format.RealPinCategory ? ("real", "float", null) : ("float", "", null),
            PinType.Double => format.RealPinCategory ? ("real", "double", null) : ("float", "", null),
            PinType.Name => ("name", "", null),
            PinType.String => ("string", "", null),
            PinType.Text => ("text", "", null),
            PinType.Vector => ("struct", "", "/Script/CoreUObject.Vector"),
            PinType.Rotator => ("struct", "", "/Script/CoreUObject.Rotator"),
            PinType.Transform => ("struct", "", "/Script/CoreUObject.Transform"),
            PinType.Struct => ("struct", "", obj),
            PinType.Object => ("object", "", obj),
            PinType.Class => ("class", "", obj),
            PinType.SoftObject => ("softobject", "", obj),
            PinType.SoftClass => ("softclass", "", obj),
            PinType.Interface => ("interface", "", obj),
            PinType.Delegate => ("delegate", "", null),
            PinType.Wildcard => ("wildcard", "", null),
            _ => ("wildcard", "", null),
        };
    }

    private static string TerminalType(PinType value, BlueprintClipboardFormat format)
    {
        var (category, subCategory, _) = Category(value, null, format);
        var sb = new StringBuilder($"(TerminalCategory={Quote(category)},TerminalSubCategory={Quote(subCategory)},TerminalSubCategoryObject=None,");
        sb.Append("bTerminalIsConst=False,bTerminalIsWeakPointer=False,bTerminalIsUObjectWrapper=False");
        return sb.Append(')').ToString();
    }

    /// <summary>Class of the object a pin type points at, from where its path lives.</summary>
    private static string TypeClassOf(string category, string path)
    {
        var isAsset = !path.StartsWith("/Script/", StringComparison.Ordinal);
        return category switch
        {
            "struct" => isAsset ? "/Script/Engine.UserDefinedStruct" : "/Script/CoreUObject.ScriptStruct",
            "byte" => isAsset ? "/Script/Engine.UserDefinedEnum" : "/Script/CoreUObject.Enum",
            _ => ClassOfClass(path),
        };
    }

    internal static string ClassOfClass(string path) => path.EndsWith("_C", StringComparison.Ordinal)
        ? "/Script/Engine.BlueprintGeneratedClass"
        : "/Script/CoreUObject.Class";

    /// <summary>An object reference: <c>"/Script/CoreUObject.Class'/Script/Engine.Actor'"</c> (5.1+) or <c>Class'"/Script/Engine.Actor"'</c>.</summary>
    internal static string ObjectRef(string classPath, string objectPath, BlueprintClipboardFormat format) => format.TopLevelAssetPaths
        ? Quote($"{classPath}'{objectPath}'")
        : $"{classPath[(classPath.LastIndexOf('.') + 1)..]}'{Quote(objectPath)}'";

    internal static string Quote(string s)
    {
        var sb = new StringBuilder("\"");
        foreach (var c in s ?? string.Empty)
        {
            sb.Append(c switch
            {
                '\\' => "\\\\",
                '"' => "\\\"",
                '\n' => "\\n",
                '\r' => "\\r",
                '\t' => "\\t",
                _ => c.ToString(CultureInfo.InvariantCulture),
            });
        }
        return sb.Append('"').ToString();
    }

    private static string Bool(bool b) => b ? "True" : "False";

    /// <summary>Per node type: editor class, its own properties, and pin names as the editor knows them.</summary>
    private sealed class NodeWriter
    {
        public required string ClassName { get; init; }
        public Func<IEnumerable<string>> Properties { get; init; } = () => [];
        public Func<GraphPin, string> PinName { get; init; } = DefaultPinName;

        /// <summary>Class the target ("self") pin is typed as: the function's or variable's owner.</summary>
        public string SelfClass { get; init; }

        private static string DefaultPinName(GraphPin pin) => pin.PinName switch
        {
            "Target" when !pin.IsOutput && pin.PinType.PinCategory is PinType.Object or PinType.Interface or PinType.Class => "self",
            _ => pin.PinName,
        };

        public static NodeWriter For(BPNode node, BlueprintClipboardContext context)
        {
            var format = context.Format;
            switch (node)
            {
                case K2Node_PromotableOperator op:
                    // The node title is the operator symbol; the math function (e.g. Add_VectorVector) is kept separately.
                    if (string.IsNullOrEmpty(op.FunctionName)) return null;
                    var opOwner = string.IsNullOrEmpty(op.OuterName) ? "/Script/Engine.KismetMathLibrary" : op.OuterName;
                    return new NodeWriter
                    {
                        ClassName = format.PromotableOperator ? "K2Node_PromotableOperator" : "K2Node_CallFunction",
                        Properties = () => [$"FunctionReference=(MemberParent={ObjectRef(ClassOfClass(opOwner), opOwner, format)},MemberName={Quote(op.FunctionName)})"],
                    };

                case K2Node_CallFunction call:
                    return new NodeWriter
                    {
                        ClassName = node is K2Node_CallArrayFunction ? "K2Node_CallArrayFunction" : "K2Node_CallFunction",
                        Properties = () => [$"FunctionReference={MemberReference(call.OuterName, call.FunctionName, context)}"],
                        SelfClass = string.IsNullOrEmpty(call.OuterName) ? null : call.OuterName,
                    };

                case K2Node_VariableGet get:
                    return new NodeWriter
                    {
                        ClassName = "K2Node_VariableGet",
                        Properties = () => [$"VariableReference={VariableReference(get.Property, get.TargetPin == null, context)}"],
                        SelfClass = get.Property.Owner,
                    };

                case K2Node_VariableSet set:
                    return new NodeWriter
                    {
                        ClassName = "K2Node_VariableSet",
                        Properties = () => [$"VariableReference={VariableReference(set.Property, !HasTarget(set), context)}"],
                        SelfClass = set.Property.Owner,
                    };

                case K2Node_ComponentBoundEvent or K2Node_InputAction or K2Node_EnhancedInputAction or K2Node_InputAxisEvent
                    or K2Node_InputAxisKey or K2Node_WidgetAnimationEvent:
                    return null; // need their delegate/input bindings; waiting for samples

                case K2Node_Event evt:
                    var overridden = context.OverriddenFunction(evt.FunctionName);
                    if (overridden == null)
                    {
                        return new NodeWriter
                        {
                            ClassName = "K2Node_CustomEvent",
                            Properties = () => [$"CustomFunctionName={Quote(evt.FunctionName)}"],
                            PinName = EventPinName,
                        };
                    }
                    var ownerClass = OwnerOf(overridden);
                    var member = MemberOf(overridden, evt.FunctionName);
                    return new NodeWriter
                    {
                        ClassName = "K2Node_Event",
                        Properties = () =>
                        [
                            $"EventReference=(MemberParent={ObjectRef(ClassOfClass(ownerClass), ownerClass, format)},MemberName={Quote(member)})",
                            "bOverrideFunction=True",
                        ],
                        PinName = EventPinName,
                    };

                case K2Node_FunctionEntry entry:
                    var parentFunction = context.OverriddenFunction(entry.FunctionName);
                    return new NodeWriter
                    {
                        ClassName = "K2Node_FunctionEntry",
                        Properties = () =>
                        [
                            parentFunction == null
                                ? $"FunctionReference=(MemberName={Quote(entry.FunctionName)})"
                                : $"FunctionReference=(MemberParent={ObjectRef(ClassOfClass(OwnerOf(parentFunction)), OwnerOf(parentFunction), format)},MemberName={Quote(entry.FunctionName)})",
                        ],
                        PinName = EventPinName,
                    };

                case K2Node_FunctionResult:
                    return new NodeWriter
                    {
                        ClassName = "K2Node_FunctionResult",
                        Properties = () => [$"FunctionReference=(MemberName={Quote(context.GraphName)})"],
                    };

                case K2Node_IfThenElse:
                    return new NodeWriter { ClassName = "K2Node_IfThenElse" };

                case K2Node_ExecutionSequence:
                    return new NodeWriter { ClassName = "K2Node_ExecutionSequence" };

                case K2Node_ClassDynamicCast classCast:
                    return Cast("K2Node_ClassDynamicCast", classCast, classCast.ExecPin == null);

                case K2Node_DynamicCast cast:
                    return Cast("K2Node_DynamicCast", cast, cast.ExecPin == null);

                case K2Node_MacroInstance macro:
                    var graph = StandardMacroGraph(macro.Name);
                    if (graph == null) return null;
                    const string macros = "/Engine/EditorBlueprintResources/StandardMacros.StandardMacros";
                    return new NodeWriter
                    {
                        ClassName = "K2Node_MacroInstance",
                        Properties = () =>
                        [
                            $"MacroGraphReference=(MacroGraph={ObjectRef("/Script/Engine.EdGraph", $"{macros}:{graph}", format)},GraphBlueprint={ObjectRef("/Script/Engine.Blueprint", macros, format)})",
                        ],
                    };

                default:
                    return null;
            }

            NodeWriter Cast(string cls, K2Node_DynamicCast cast, bool pure)
            {
                var path = cast.ClassPath;
                if (string.IsNullOrEmpty(path)) return null;
                var shortName = path[(Math.Max(path.LastIndexOf('.'), path.LastIndexOf('/')) + 1)..];
                var display = shortName.EndsWith("_C", StringComparison.Ordinal) ? shortName[..^2] : shortName;
                return new NodeWriter
                {
                    ClassName = cls,
                    Properties = () => pure
                        ? [$"TargetType={ObjectRef(ClassOfClass(path), path, format)}", "bIsPureCast=True"]
                        : [$"TargetType={ObjectRef(ClassOfClass(path), path, format)}"],
                    // Output is "As <Class>" in the editor (UEdGraphSchema_K2::PN_CastedValuePrefix + display name).
                    PinName = pin => pin == cast.AsObjectPin ? $"As {display}" : pin == cast.ObjectPin ? "Object" : DefaultPinName(pin),
                };
            }
        }

        /// <summary>"/Script/Engine.Actor:ReceiveBeginPlay" → "/Script/Engine.Actor" (also accepts '.' as the last separator).</summary>
        private static string OwnerOf(string functionPath)
        {
            var i = Math.Max(functionPath.LastIndexOf(':'), functionPath.LastIndexOf('.'));
            return i > 0 && functionPath.LastIndexOf(':') > 0 ? functionPath[..functionPath.LastIndexOf(':')] : i > 0 ? functionPath[..i] : functionPath;
        }

        private static string MemberOf(string functionPath, string fallback)
        {
            var i = Math.Max(functionPath.LastIndexOf(':'), functionPath.LastIndexOf('.'));
            return i > 0 && i < functionPath.Length - 1 ? functionPath[(i + 1)..] : fallback;
        }

        private static bool HasTarget(K2Node_VariableSet set) =>
            set.Input.Any(p => p != set.ValuePin && p.PinType.PinCategory != PinType.exec);

        /// <summary>Event/entry exec output is "then"; parameters keep their names.</summary>
        private static string EventPinName(GraphPin pin) => pin.PinType.PinCategory == PinType.exec && pin.IsOutput ? "then" : DefaultPinName(pin);

        private static string MemberReference(string outer, string member, BlueprintClipboardContext context)
        {
            if (string.IsNullOrEmpty(outer) || outer == context.GeneratedClassPath)
                return $"(MemberName={Quote(member)},bSelfContext=True)";
            return $"(MemberParent={ObjectRef(ClassOfClass(outer), outer, context.Format)},MemberName={Quote(member)})";
        }

        private static string VariableReference(PropertyData property, bool self, BlueprintClipboardContext context)
        {
            var owner = property.Owner;
            if (self && (string.IsNullOrEmpty(owner) || owner == context.GeneratedClassPath))
                return $"(MemberName={Quote(property.Name)},bSelfContext=True)";
            var parent = $"MemberParent={ObjectRef(ClassOfClass(owner), owner, context.Format)}";
            return self
                ? $"({parent},MemberName={Quote(property.Name)},bSelfContext=True)"
                : $"({parent},MemberName={Quote(property.Name)})";
        }
    }

    /// <summary>
    /// Graph name in <c>/Engine/EditorBlueprintResources/StandardMacros</c> for a decompiler macro title, or null if the
    /// macro isn't one of the engine's standard macros.
    /// </summary>
    internal static string StandardMacroGraph(string title) => title switch
    {
        "For Each Loop" => "ForEachLoop",
        "For Each Loop with Break" => "ForEachLoopWithBreak",
        "Reverse for Each Loop" => "ReverseForEachLoop",
        "For Loop" => "ForLoop",
        "For Loop with Break" => "ForLoopWithBreak",
        "While Loop" => "WhileLoop",
        "Do Once" => "DoOnce",
        "DoOnce MultiInput" => "DoOnce MultiInput",
        "Do N" => "DoN",
        "Flip Flop" => "FlipFlop",
        "Is Valid" => "IsValid",
        _ => null,
    };
}
