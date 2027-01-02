using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using CUE4Parse.UE4.Objects.UObject;
using CUE4Parse.UE4.Versions;
using UEBlueprintGraphViewer.ControlFlow.Statements;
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

    /// <summary>
    /// Whether the editor places a function as <c>K2Node_PromotableOperator</c>, the operator node that takes any type (since 5.0). As in its
    /// <c>FTypePromotion::IsPromotableFunction</c>: by name, unless it takes text; DateTime's opt out. Before 5.0 they're calls or commutative operators, and
    /// stay that in a graph that was upgraded, which can't be told from the game.
    /// </summary>
    public bool IsPromotable(string function, string library, IEnumerable<GraphPin> inputs) =>
        Game >= EGame.GAME_UE5_0 && library.StartsWith("/Script/", StringComparison.Ordinal) && library.EndsWith("Library", StringComparison.Ordinal) &&
        OperationName(function) is { } name && EngineBPData.PromotableOperators.ContainsKey(name) && !function.Contains("_DateTime", StringComparison.Ordinal) &&
        !inputs.Any(p => p.PinType.PinCategory is PinType.String or PinType.Text || p.PinType.PinCategory == PinType.SoftClass && Game < EGame.GAME_UE5_1);

    /// <summary>"Add_VectorVector" → "Add".</summary>
    public static string OperationName(string function) => function.IndexOf('_') is > 0 and var i ? function[..i] : null;

    /// <summary>The operator node stores that name since 5.4; before, it takes it from the function.</summary>
    public bool StoresOperationName => Game >= EGame.GAME_UE5_4;

    /// <summary>Pure calls are flagged <c>bDefaultsToPureFunc</c> from 5.5; <c>bIsPureFunc</c> before.</summary>
    public string PureFuncFlag => Game >= EGame.GAME_UE5_5 ? "bDefaultsToPureFunc" : "bIsPureFunc";

    /// <summary>
    /// What a custom event's node keeps of its function's flags: replication ("Run on Server", "Reliable") and access. Null if there's nothing to say.
    /// Since 5.3 a new node starts out as public and callable, which is part of the number then.
    /// </summary>
    public uint? EventFlags(EFunctionFlags? function)
    {
        const EFunctionFlags net = EFunctionFlags.FUNC_Net | EFunctionFlags.FUNC_NetReliable | EFunctionFlags.FUNC_NetServer | EFunctionFlags.FUNC_NetClient | EFunctionFlags.FUNC_NetMulticast;
        if (function is not { } flags) return null;
        var kept = flags & (net | EFunctionFlags.FUNC_Private | EFunctionFlags.FUNC_Protected);
        if (kept == 0) return null;
        if (Game >= EGame.GAME_UE5_3)
            kept |= EFunctionFlags.FUNC_BlueprintCallable | EFunctionFlags.FUNC_BlueprintEvent | (kept & (EFunctionFlags.FUNC_Private | EFunctionFlags.FUNC_Protected)) switch { 0 => EFunctionFlags.FUNC_Public, _ => 0 };
        return (uint) kept;
    }

    /// <summary>
    /// Casts carry <c>PureState</c> (5.8+). Before that only <c>bIsPureCast</c> exists, and 5.6/5.7 editors leave out both,
    /// so their own copies of a pure cast don't say it's pure.
    /// </summary>
    public string CastPurity(bool pure) => Game >= EGame.GAME_UE5_8 ? $"PureState={(pure ? "Pure" : "Impure")}" : pure ? "bIsPureCast=True" : null;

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
    /// For an event's or function's name, the one it overrides (<c>/Script/Engine.Actor:ReceiveBeginPlay</c>) or implements (an interface's), or null
    /// for the Blueprint's own. Cooked Blueprints keep what's overridden as the function's super struct.
    /// </summary>
    public Func<string, string> OverriddenFunction { get; init; } = _ => null;

    /// <summary>Whether a class is a gameplay ability's task, which has a node class of its own.</summary>
    public Func<string, bool> IsAbilityTask { get; init; } = _ => false;

    /// <summary>This Blueprint's class and its ancestors: a function or variable owned by one of them, used without a target, is "self".</summary>
    public IReadOnlySet<string> SelfClasses { get; init; } = new HashSet<string>();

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

    /// <summary>Nodes that add a component made from a template in the Blueprint. The template isn't copied, so the component has its class's defaults.</summary>
    public int WithoutTemplate { get; init; }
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

        var (folded, typeOverrides, dataBypass) = FoldCompilerNodes(all);

        // Pick a writer per node; the rest are reported.
        var writers = new Dictionary<BPNode, NodeWriter>();
        var skipped = new List<string>();
        foreach (var node in all.Where(n => !folded.Contains(n)))
        {
            var writer = NodeWriter.For(node, context);
            if (writer == null) skipped.Add($"{node.NodeType ?? node.GetType().Name} ({node.Name})");
            else
            {
                var own = writer.PinTypeOverride;
                writer.PinTypeOverride = pin => typeOverrides.TryGetValue(pin, out var t) ? t : own?.Invoke(pin);
                writers[node] = writer;
            }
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
        // Links that ran through folded nodes: exec goes straight through them, data comes from what they stood for.
        foreach (var node in exported)
        foreach (var pin in Pins(node))
        foreach (var other in pin.LinkedTo)
        {
            if (other?.ParentNode == null || !folded.Contains(other.ParentNode)) continue;
            foreach (var target in ThroughFolded(pin, other, folded, dataBypass))
            {
                if (!pinIds.ContainsKey(target) || !names.ContainsKey(target.ParentNode)) continue;
                AddLink(pin, target);
                AddLink(target, pin);
            }
        }

        // "self" passed into an ordinary input (Spawn Actor's Owner, Construct Object's Outer) is a Self node in the
        // editor; a call's own target pin left unwired already means self.
        var selfNodes = new List<(string Name, string PinId, GraphPin Target, BPNode Owner)>();
        var extraLinks = new Dictionary<GraphPin, List<string>>();
        foreach (var node in exported)
        {
            var writer = writers[node];
            foreach (var pin in node.Input.Where(p => p != null && writer.IncludePin(p)))
            {
                if (pin.Value != "self" || pin.IsHidden || linkMap.ContainsKey(pin)) continue;
                if (pin.PinType.PinCategory is not (PinType.Object or PinType.Interface)) continue;
                if (writer.PinName(pin) == "self" && !writer.SelfPinTakesSelfNode) continue;
                var selfName = $"K2Node_Self_{selfNodes.Count}";
                var selfPinId = Guid(context, $"self/{selfNodes.Count}");
                selfNodes.Add((selfName, selfPinId, pin, node));
                extraLinks[pin] = [$"{selfName} {selfPinId}"];
            }
        }

        var sb = new StringBuilder();
        var links = 0;
        for (var i = 0; i < exported.Count; i++)
        {
            var node = exported[i];
            var writer = writers[node];
            var name = names[node];

            sb.Append($"Begin Object Class=/Script/{writer.Module}.{writer.ClassName} Name=\"{name}\"");
            if (format.ExportPath)
                sb.Append($" ExportPath=\"/Script/{writer.Module}.{writer.ClassName}'{context.ObjectPath}:{context.GraphName}.{name}'\"");
            sb.Append("\r\n");

            foreach (var line in writer.Properties())
                sb.Append(Indent).Append(line).Append("\r\n");

            sb.Append(Indent).Append("NodePosX=").Append(Snap(node.X)).Append("\r\n");
            sb.Append(Indent).Append("NodePosY=").Append(Snap(node.Y)).Append("\r\n");
            sb.Append(Indent).Append("NodeGuid=").Append(Guid(context, $"node/{i}/{node.NodeType}/{node.Name}")).Append("\r\n");

            foreach (var pin in Pins(node).Where(writer.IncludePin))
            {
                var linked = linkMap.GetValueOrDefault(pin) ?? [];
                links += linked.Count;
                var linkTexts = linked.Select(l => $"{names[l.ParentNode]} {pinIds[l]}").Concat(extraLinks.GetValueOrDefault(pin) ?? []);
                sb.Append(Indent).Append("CustomProperties Pin ")
                    .Append(PinText(pin, writer.PinName(pin), pinIds[pin], linkTexts, format, writer))
                    .Append("\r\n");
            }

            foreach (var (hiddenName, library) in writer.HiddenFunctionPins)
            {
                sb.Append(Indent).Append("CustomProperties Pin (")
                    .Append($"PinId={Guid(context, $"node/{i}/hidden/{hiddenName}")},PinName={Quote(hiddenName)},")
                    .Append("PinType.PinCategory=\"object\",PinType.PinSubCategory=\"\",")
                    .Append($"PinType.PinSubCategoryObject={ObjectRef("/Script/CoreUObject.Class", library, format)},")
                    .Append("PinType.PinSubCategoryMemberReference=(),PinType.PinValueType=(),PinType.ContainerType=None,PinType.bIsReference=False,PinType.bIsConst=False,PinType.bIsWeakPointer=False,PinType.bIsUObjectWrapper=False,")
                    .Append(format.SinglePrecisionFlag ? "PinType.bSerializeAsSinglePrecisionFloat=False," : "")
                    .Append($"DefaultObject={Quote($"{library[..library.LastIndexOf('.')]}.Default__{library[(library.LastIndexOf('.') + 1)..]}")},")
                    .Append("PersistentGuid=00000000000000000000000000000000,bHidden=True,bNotConnectable=True,bDefaultValueIsReadOnly=True,bDefaultValueIsIgnored=False,bAdvancedView=False,bOrphanedPin=False,)\r\n");
            }

            sb.Append("End Object\r\n");
        }

        foreach (var (selfName, selfPinId, target, owner) in selfNodes)
        {
            sb.Append($"Begin Object Class=/Script/BlueprintGraph.K2Node_Self Name=\"{selfName}\"");
            if (format.ExportPath)
                sb.Append($" ExportPath=\"/Script/BlueprintGraph.K2Node_Self'{context.ObjectPath}:{context.GraphName}.{selfName}'\"");
            sb.Append("\r\n");
            // Just left of the node it feeds, roughly at the pin's row.
            var row = owner.Input.IndexOf(target);
            sb.Append(Indent).Append("NodePosX=").Append(Snap(owner.X - 160)).Append("\r\n");
            sb.Append(Indent).Append("NodePosY=").Append(Snap(owner.Y + 32 + 24 * Math.Max(row, 0))).Append("\r\n");
            sb.Append(Indent).Append("NodeGuid=").Append(Guid(context, $"selfnode/{selfName}")).Append("\r\n");
            sb.Append(Indent).Append("CustomProperties Pin (")
                .Append($"PinId={selfPinId},PinName=\"self\",Direction=\"EGPD_Output\",PinType.PinCategory=\"object\",PinType.PinSubCategory=\"self\",PinType.PinSubCategoryObject=None,")
                .Append("PinType.PinSubCategoryMemberReference=(),PinType.PinValueType=(),PinType.ContainerType=None,PinType.bIsReference=False,PinType.bIsConst=False,PinType.bIsWeakPointer=False,PinType.bIsUObjectWrapper=False,")
                .Append(format.SinglePrecisionFlag ? "PinType.bSerializeAsSinglePrecisionFloat=False," : "")
                .Append($"LinkedTo=({names[owner]} {pinIds[target]},),")
                .Append("PersistentGuid=00000000000000000000000000000000,bHidden=False,bNotConnectable=False,bDefaultValueIsReadOnly=False,bDefaultValueIsIgnored=False,bAdvancedView=False,bOrphanedPin=False,)\r\n");
            sb.Append("End Object\r\n");
            links += 2;
        }

        return new BlueprintClipboardResult
        {
            Text = sb.ToString(),
            NodeCount = exported.Count + selfNodes.Count,
            LinkCount = links / 2, // each link is written on both of its pins
            Skipped = skipped,
            WithoutTemplate = exported.Count(n => n is K2Node_AddComponent { FunctionName: K2Node_AddComponent.Template }),
        };
    }

    private static IEnumerable<GraphPin> Pins(BPNode node) => node.Input.Concat(node.Output).Where(p => p != null);

    /// <summary>UE snaps node positions to its 16 px grid.</summary>
    private static int Snap(float v) => (int) Math.Round(v / 16f) * 16;

    /// <summary>Deterministic GUIDs (same graph → same text); the editor makes fresh ones on paste.</summary>
    /// <summary>
    /// Nodes the compiler adds that the editor graph doesn't have, with what replaces them:
    /// <list type="bullet">
    /// <item>The Enhanced Input event types ActionValue from the action (bool/float/Vector2D/Vector); the compiler inserts a
    /// <c>Conv_InputActionValueTo*</c> call behind it. The call goes and ActionValue takes its type.</item>
    /// <item>Input events copy their outputs into temporaries (Assign + temporary variable). Those go; readers of a
    /// temporary read the event's output.</item>
    /// </list>
    /// Exec runs straight through every folded node.
    /// </summary>
    private static (HashSet<BPNode> Folded, Dictionary<GraphPin, GraphPinType> Types, Dictionary<GraphPin, GraphPin> Data) FoldCompilerNodes(List<BPNode> all)
    {
        var folded = new HashSet<BPNode>();
        var types = new Dictionary<GraphPin, GraphPinType>();
        var data = new Dictionary<GraphPin, GraphPin>();

        foreach (var input in all.OfType<K2Node_EnhancedInputAction>())
        {
            var actionValue = input.Output.FirstOrDefault(p => p?.PinName == "ActionValue");
            if (actionValue == null) continue;
            foreach (var conv in actionValue.LinkedTo.Select(l => l?.ParentNode).OfType<K2Node_CallFunction>().Distinct().ToList())
            {
                if (conv.FunctionName?.StartsWith("Conv_InputActionValueTo", StringComparison.Ordinal) != true) continue;
                var result = conv.Output.FirstOrDefault(p => p != null && p.PinType.PinCategory != PinType.exec);
                if (result == null) continue;
                folded.Add(conv);
                var valueType = result.PinType;
                if (string.IsNullOrEmpty(valueType.PinSubCategoryObject) || valueType.PinSubCategoryObject == None)
                {
                    valueType.PinSubCategoryObject = conv.FunctionName switch
                    {
                        "Conv_InputActionValueToAxis2D" => "/Script/CoreUObject.Vector2D",
                        "Conv_InputActionValueToAxis3D" => "/Script/CoreUObject.Vector",
                        _ => valueType.PinSubCategoryObject,
                    };
                }
                types[actionValue] = valueType;
                data[result] = actionValue;
            }
        }

        GraphPin Resolve(GraphPin pin)
        {
            for (var guard = 0; pin != null && data.TryGetValue(pin, out var next) && guard < 32; guard++) pin = next;
            return pin;
        }

        foreach (var assign in all.OfType<K2Node_AssignmentStatement>())
        {
            var source = Resolve(assign.ValuePin?.LinkedTo.FirstOrDefault());
            if (source?.ParentNode is not (K2Node_EnhancedInputAction or K2Node_InputAction or K2Node_InputAxisEvent or K2Node_InputAxisKey)) continue;
            var variable = assign.VariablePin?.LinkedTo.FirstOrDefault();
            if (variable?.ParentNode is not K2Node_TemporaryVariable temp) continue;
            folded.Add(assign);
            folded.Add(temp);
            foreach (var output in temp.Output.Where(p => p != null)) data[output] = source;
        }

        return (folded, types, data);
    }

    /// <summary>Where a link from <paramref name="from"/> to a pin of a folded node really goes.</summary>
    private static IEnumerable<GraphPin> ThroughFolded(GraphPin from, GraphPin into, HashSet<BPNode> folded, Dictionary<GraphPin, GraphPin> data)
    {
        if (into.PinType.PinCategory == PinType.exec)
        {
            // Only follow forward (out → folded in → folded out → …) so each link is found once, from its start.
            if (!from.IsOutput) yield break;
            var seen = new HashSet<BPNode>();
            var queue = new Queue<BPNode>([into.ParentNode]);
            while (queue.Count > 0)
            {
                var node = queue.Dequeue();
                if (!seen.Add(node)) continue;
                foreach (var next in node.Output.Where(p => p?.PinType.PinCategory == PinType.exec).SelectMany(p => p.LinkedTo).Where(p => p?.ParentNode != null))
                {
                    if (folded.Contains(next.ParentNode)) queue.Enqueue(next.ParentNode);
                    else yield return next;
                }
            }
            yield break;
        }

        // Data: a reader of a folded output reads what it stood for.
        if (from.IsOutput) yield break;
        var source = into;
        for (var guard = 0; source != null && folded.Contains(source.ParentNode) && guard < 32; guard++)
            source = data.GetValueOrDefault(source);
        if (source != null && !folded.Contains(source.ParentNode)) yield return source;
    }

    private static string Guid(BlueprintClipboardContext context, string key)
    {
        var hash = MD5.HashData(Encoding.UTF8.GetBytes($"{context.ObjectPath}:{context.GraphName}/{key}"));
        return Convert.ToHexString(hash);
    }

    private static string PinText(GraphPin pin, string name, string id, IEnumerable<string> links, BlueprintClipboardFormat format, NodeWriter writer)
    {
        var selfClass = writer.SelfClass;
        var t = writer.PinTypeOverride?.Invoke(pin) ?? pin.PinType;
        var sb = new StringBuilder("(");
        void Prop(string key, string value) => sb.Append(key).Append('=').Append(value).Append(',');

        Prop("PinId", id);
        if (!string.IsNullOrEmpty(name)) Prop("PinName", Quote(name)); // unnamed pins (FlipFlop's input) have no PinName
        var extras = writer.PinExtras(pin);
        if (IsSelfPin(pin, name)) Prop("PinFriendlyName", writer.SelfFriendlyName);
        else if (extras?.FriendlyName is { } friendly) Prop("PinFriendlyName", friendly);
        if (pin.IsOutput) Prop("Direction", Quote("EGPD_Output"));

        // Constants carry no class (a class literal is just "class"); the editor types the pin as the parameter.
        var typeObject = t.PinSubCategoryObject;
        if ((string.IsNullOrEmpty(typeObject) || typeObject == None) && pin.Property?.PinType is { } paramType && paramType.PinCategory == t.PinCategory)
            typeObject = paramType.PinSubCategoryObject;
        var (category, subCategory, subObject) = Category(t.PinCategory, typeObject, format);
        var self = IsSelfPin(pin, name);
        if (self)
        {
            // The target ("self") pin is typed as the class that owns the function/variable; for static library
            // calls it is hidden and defaults to the library's class default object.
            (category, subCategory, subObject) = string.IsNullOrEmpty(selfClass) ? ("object", "self", null) : ("object", "", selfClass);
        }
        else if (category == "wildcard" && writer.ResolvedWildcard is { } resolved)
        {
            (category, subCategory, subObject) = resolved;
        }
        Prop("PinType.PinCategory", Quote(category));
        Prop("PinType.PinSubCategory", Quote(subCategory));
        Prop("PinType.PinSubCategoryObject", subObject == null ? "None" : ObjectRef(TypeClassOf(category, subObject), subObject, format));
        Prop("PinType.PinSubCategoryMemberReference", extras?.MemberReference ?? "()");
        Prop("PinType.PinValueType", t.ContainerType == EPinContainerType.Map ? TerminalType(t.PinSubCategory, format) : "()");
        Prop("PinType.ContainerType", t.ContainerType switch
        {
            EPinContainerType.Array => "Array",
            EPinContainerType.Set => "Set",
            EPinContainerType.Map => "Map",
            _ => "None",
        });
        Prop("PinType.bIsReference", Bool(t.IsReference || extras?.RefConst == true));
        Prop("PinType.bIsConst", Bool(extras?.RefConst == true));
        Prop("PinType.bIsWeakPointer", "False");
        Prop("PinType.bIsUObjectWrapper", "False");
        if (format.SinglePrecisionFlag) Prop("PinType.bSerializeAsSinglePrecisionFloat", "False");

        if (self)
        {
            // A class path is "/Package/Path.Class"; its CDO is "/Package/Path.Default__Class". A bare name has no package to write.
            if (pin.Value?.StartsWith("Default__", StringComparison.Ordinal) == true && selfClass?.LastIndexOf('.') is > 0 and var dot)
                Prop("DefaultObject", Quote($"{NormalizePath(selfClass[..dot])}.{pin.Value}"));
        }
        else if (!pin.IsOutput && t.PinCategory != PinType.exec && !string.IsNullOrEmpty(pin.Value))
        {
            switch (category)
            {
                case "struct":
                    Prop("DefaultValue", Quote(StructDefault(subObject, pin.Value)));
                    break;
                case "softobject" or "softclass":
                    // Soft references are kept as the path's text.
                    if (pin.Value.StartsWith('/')) Prop("DefaultValue", Quote(NormalizePath(pin.Value)));
                    break;
                case "object" or "class" or "interface":
                    // Only real object paths: "self" and bare class names aren't something the editor can load.
                    var objectPath = pin.Value.StartsWith('/') ? pin.Value : pin.ObjectPath;
                    if (pin.Value != None && !string.IsNullOrEmpty(objectPath)) Prop("DefaultObject", Quote(NormalizePath(objectPath)));
                    break;
                case "real":
                    Prop("DefaultValue", Quote(double.TryParse(pin.Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var real)
                        ? (subCategory == "float" ? ((float) real).ToString("F6", CultureInfo.InvariantCulture) : real.ToString("F6", CultureInfo.InvariantCulture))
                        : pin.Value));
                    break;
                case "text":
                    Prop("DefaultTextValue", $"INVTEXT({Quote(pin.Value)})");
                    break;
                default:
                    Prop("DefaultValue", Quote(pin.StoredValue ?? pin.Value));
                    break;
            }
        }

        var linkList = links.ToList();
        if (linkList.Count > 0) Prop("LinkedTo", "(" + string.Concat(linkList.Select(l => l + ",")) + ")");

        Prop("PersistentGuid", "00000000000000000000000000000000");
        Prop("bHidden", Bool(pin.IsHidden && writer.ClassName != "K2Node_ForEachElementInEnum")); // its Skip Hidden is only hidden here
        Prop("bNotConnectable", "False");
        Prop("bDefaultValueIsReadOnly", "False");
        Prop("bDefaultValueIsIgnored", "False");
        Prop("bAdvancedView", "False");
        Prop("bOrphanedPin", "False");
        return sb.Append(')').ToString();
    }

    private static bool IsSelfPin(GraphPin pin, string name) => !pin.IsOutput && name == "self";

    private static readonly System.Text.RegularExpressions.Regex StructField = new(@"(\w+)=([^\s;,)]+)");
    private static readonly System.Text.RegularExpressions.Regex TransformParts = new(@"^\{T:(?<T>.*) R:(?<R>.*) S:(?<S>.*)\}$");

    /// <summary>
    /// Struct pin defaults in the editor's text: the decompiler gives "(X=1.000 Y=2.000 Z=3.000)", the editor wants
    /// "1.000000,2.000000,3.000000" for vectors, "pitch,yaw,roll" for rotators, "location|rotation|scale" for transforms, "(R=…,G=…,B=…,A=…)" for linear colors and
    /// the bare key name for FKey. Other structs pass through.
    /// </summary>
    internal static string StructDefault(string structPath, string value)
    {
        var name = structPath?[(structPath.LastIndexOf('.') + 1)..];
        if (name == "Transform" && TransformParts.Match(value) is { Success: true } parts)
        {
            return string.Join('|', new[] { ("T", "XYZ"), ("R", "PYR"), ("S", "XYZ") }.Select(part => string.Join(',', part.Item2.Select(key =>
                double.TryParse(StructField.Matches(parts.Groups[part.Item1].Value).FirstOrDefault(m => m.Groups[1].Value[0] == key)?.Groups[2].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var number)
                    ? number.ToString("F6", CultureInfo.InvariantCulture) : "0.000000"))));
        }

        // Nested structs repeat field names: the first one wins, and only the simple structs below are rewritten anyway.
        var fields = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (System.Text.RegularExpressions.Match m in StructField.Matches(value))
            fields.TryAdd(m.Groups[1].Value, m.Groups[2].Value);
        string F(string key) => double.TryParse(fields.GetValueOrDefault(key, "0"), NumberStyles.Float, CultureInfo.InvariantCulture, out var d)
            ? d.ToString("F6", CultureInfo.InvariantCulture) : "0.000000";
        return name switch
        {
            "Vector" when fields.ContainsKey("X") => $"{F("X")},{F("Y")},{F("Z")}",
            "Vector2D" when fields.ContainsKey("X") => $"(X={F("X")},Y={F("Y")})",
            "Rotator" when fields.ContainsKey("P") || fields.ContainsKey("Pitch") =>
                fields.ContainsKey("P") ? $"{F("P")},{F("Y")},{F("R")}" : $"{F("Pitch")},{F("Yaw")},{F("Roll")}",
            "LinearColor" when fields.ContainsKey("R") => $"(R={F("R")},G={F("G")},B={F("B")},A={F("A")})",
            "Key" when fields.TryGetValue("KeyName", out var key) => key,
            // Members without names (no .jmap) can't be told apart.
            _ => fields.Count == 0 && value.Length > 2 && value[0] == '(' ? "" : value,
        };
    }

    /// <summary>K2 pin category, sub-category and sub-category object (path) for a decompiler pin type.</summary>
    internal static (string Category, string SubCategory, string SubObject) Category(PinType type, string subObject, BlueprintClipboardFormat format)
    {
        var obj = string.IsNullOrEmpty(subObject) || subObject == None ? null : NormalizePath(subObject);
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

    /// <summary>A pin type as a node's property (<c>FEdGraphPinType</c>): only what differs from the default.</summary>
    private static string VariableType(GraphPinType type, BlueprintClipboardFormat format)
    {
        var (category, subCategory, subObject) = Category(type.PinCategory, type.PinSubCategoryObject, format);
        var sb = new StringBuilder($"(PinCategory={Quote(category)}");
        if (!string.IsNullOrEmpty(subCategory)) sb.Append($",PinSubCategory={Quote(subCategory)}");
        if (!string.IsNullOrEmpty(subObject) && subObject != None) sb.Append($",PinSubCategoryObject={ObjectRef(TypeClassOf(category, subObject), subObject, format)}");
        if (type.ContainerType == EPinContainerType.Map) sb.Append($",PinValueType={TerminalType(type.PinSubCategory, format)}");
        if (type.ContainerType != EPinContainerType.None) sb.Append($",ContainerType={type.ContainerType}");
        return sb.Append(')').ToString();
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
    private static readonly System.Text.RegularExpressions.Regex ContentPath = new(@"^/?(?:[^/]+/Plugins/(?:[^/]+/)*?(?<plugin>[^/]+)|[^/]+)/Content/(?<rest>.*)$");

    /// <summary>
    /// Cooked archives can name packages by their on-disk path (<c>Game/Content/Maps/X</c>); the editor wants
    /// mount points (<c>/Game/Maps/X</c>, <c>/PluginName/X</c>).
    /// </summary>
    internal static string NormalizePath(string path)
    {
        if (string.IsNullOrEmpty(path) || path.StartsWith("/Script/", StringComparison.Ordinal)) return path;
        var m = ContentPath.Match(path);
        if (!m.Success) return path;
        return m.Groups["plugin"].Success ? $"/{m.Groups["plugin"].Value}/{m.Groups["rest"].Value}" : $"/Game/{m.Groups["rest"].Value}";
    }

    internal static string ObjectRef(string classPath, string objectPath, BlueprintClipboardFormat format)
    {
        // UserDefinedStruct moved from Engine to CoreUObject in 5.5 (UserDefinedEnum stayed in Engine).
        if (classPath == "/Script/Engine.UserDefinedStruct" && format.Game >= EGame.GAME_UE5_5) classPath = "/Script/CoreUObject.UserDefinedStruct";
        return format.TopLevelAssetPaths
            ? Quote($"{classPath}'{NormalizePath(objectPath)}'")
            : $"{classPath[(classPath.LastIndexOf('.') + 1)..]}'{Quote(NormalizePath(objectPath))}'";
    }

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

        /// <summary>Type to write instead of the decompiler's (pins retyped by a fold).</summary>
        public Func<GraphPin, GraphPinType?> PinTypeOverride { get; set; }

        /// <summary>The pin named "self" is an ordinary input that takes a Self node (Construct Object's Outer from 5.0).</summary>
        public bool SelfPinTakesSelfNode { get; init; }

        /// <summary>Script package of the node class (Enhanced Input's node lives in InputBlueprintNodes).</summary>
        public string Module { get; init; } = "BlueprintGraph";
        public Func<IEnumerable<string>> Properties { get; init; } = () => [];
        public Func<GraphPin, string> PinName { get; init; } = DefaultPinName;

        /// <summary>Pins the editor's node doesn't have (e.g. the library target of an <c>Array_Get</c> written as a GET node).</summary>
        public Func<GraphPin, bool> IncludePin { get; init; } = _ => true;

        /// <summary>Friendly name of the target pin (delegate nodes use their own text key).</summary>
        public string SelfFriendlyName { get; init; } = "NSLOCTEXT(\"K2Node\", \"Target\", \"Target\")";

        /// <summary>Per-pin overrides: friendly name, member reference (delegate signatures), reference/const flags.</summary>
        public Func<GraphPin, (string FriendlyName, string MemberReference, bool RefConst)?> PinExtras { get; init; } = _ => null;

        /// <summary>Hidden pins the editor keeps but the decompiler doesn't model: (name, owning library class).</summary>
        public IReadOnlyList<(string Name, string Library)> HiddenFunctionPins { get; init; } = [];

        /// <summary>Class the target ("self") pin is typed as: the function's or variable's owner.</summary>
        public string SelfClass { get; init; }

        /// <summary>Type that replaces wildcard pins (macros whose wildcards the editor resolved from a connection).</summary>
        public (string Category, string SubCategory, string SubObject)? ResolvedWildcard { get; init; }

        private static string DefaultPinName(GraphPin pin) => pin.PinName switch
        {
            "Target" when !pin.IsOutput && pin.PinType.PinCategory is PinType.Object or PinType.Interface or PinType.Class => "self",
            _ => pin.PinName,
        };

        /// <summary>
        /// Whether the editor takes a plain call of the function; pasting one of another drops the node with its wires (UK2Node_CallFunction::CanPasteHere). That goes for functions that aren't
        /// BlueprintCallable and for those only the compiler calls (BlueprintInternalUseOnly, which isn't in the games), as parts of a node that wasn't put back together.
        /// </summary>
        internal static bool IsPlaceable(K2Node_CallFunction call)
        {
            if (call.FunctionFlags is { } flags && !flags.HasFlag(CUE4Parse.UE4.Objects.UObject.EFunctionFlags.FUNC_BlueprintCallable)) return false;
            var name = call.FunctionName;
            var owner = string.IsNullOrEmpty(call.DeclaringClass) ? call.OuterName ?? "" : call.DeclaringClass;
            return owner[(owner.LastIndexOf('.') + 1)..] switch
            {
                "Actor" => name is not ("AddComponent" or "AddComponentByClass" or "FinishAddComponent"),
                // What the rules of a state machine ask about: the numbers of its states mean nothing elsewhere.
                "AnimInstance" => !name.StartsWith("GetInstance", StringComparison.Ordinal) && !name.StartsWith("GetRelevantAnim", StringComparison.Ordinal) && !name.StartsWith("WasAnimNotify", StringComparison.Ordinal)
                                  && name is not ("GetCurrentStateName" or "QueryTransitionEvent" or "QueryAndMarkTransitionEvent"),
                "KismetSystemLibrary" => !SpawnStatement.IsByNameSetter(name) && name is not ("LoadAsset" or "LoadAssetClass" or "LoadAssets" or "Conv_SoftObjectReferenceToObject"
                                  or "Conv_SoftClassReferenceToClass" or "Conv_ObjectToSoftObjectReference" or "Conv_ClassToSoftClassReference"),
                "GameplayStatics" => name is not ("BeginDeferredActorSpawnFromClass" or "BeginSpawningActorFromBlueprint" or "FinishSpawningActor" or "SpawnObject"),
                "WidgetBlueprintLibrary" => name is not ("Create" or "CreateDragDropOperation"),
                "KismetTextLibrary" => name != "Format",
                "AIBlueprintHelperLibrary" => name != "CreateMoveToProxyObject",
                "DataTableFunctionLibrary" => name != "GetDataTableRowFromName",
                "BlueprintInstancedStructLibrary" => name is not ("MakeInstancedStruct" or "GetInstancedStructValue" or "SetInstancedStructValue"),
                "FieldNotificationLibrary" => !name.StartsWith("SetPropertyValue", StringComparison.Ordinal),
                "KismetNodeHelperLibrary" or "NetPushModelHelpers" or "SubsystemBlueprintLibrary" => false,
                _ => true,
            };
        }

        public static NodeWriter For(BPNode node, BlueprintClipboardContext context)
        {
            var format = context.Format;
            // Without a jmap only the engine's own are known.
            bool AbilityTask(K2Node_AsyncTask t) => context.IsAbilityTask(t.FactoryClass) || t.FactoryClass.StartsWith("/Script/GameplayAbilities.AbilityTask_", StringComparison.Ordinal);
            switch (node)
            {
                // "Equal (Enum)": takes the entry's name, where the comparison of bytes it compiles to takes a number. It can't compare two different enums; that was made with the one for bytes.
                case K2Node_PromotableOperator { FunctionName: "EqualEqual_ByteByte" or "NotEqual_ByteByte" } compare when compare.Input.Select(p => p.PinType.PinSubCategoryObject).Distinct().ToList() is [{ Length: > 0 } o] && o != None:
                    return new NodeWriter { ClassName = compare.FunctionName == "EqualEqual_ByteByte" ? "K2Node_EnumEquality" : "K2Node_EnumInequality" };

                case K2Node_PromotableOperator op:
                    // The node title is the operator symbol; the math function (e.g. Add_VectorVector) is kept separately.
                    if (string.IsNullOrEmpty(op.FunctionName)) return null;
                    var opOwner = string.IsNullOrEmpty(op.OuterName) ? "/Script/Engine.KismetMathLibrary" : op.OuterName;
                    var opPromotable = format.IsPromotable(op.FunctionName, opOwner, op.Input);
                    var opCommutative = !opPromotable && CommutativeOperators.Contains(op.FunctionName);
                    return new NodeWriter
                    {
                        ClassName = opPromotable ? "K2Node_PromotableOperator"
                            : opCommutative ? "K2Node_CommutativeAssociativeBinaryOperator" : "K2Node_CallFunction",
                        Properties = () =>
                        {
                            var props = new List<string>();
                            if (opPromotable && format.StoresOperationName) props.Add($"OperationName={Quote(BlueprintClipboardFormat.OperationName(op.FunctionName))}");
                            var extra = op.Input.Count(p => p.PinType.PinCategory != PinType.exec && p.PinName is not ("Target" or "self")) - 2;
                            if ((opPromotable || opCommutative) && extra > 0) props.Add($"NumAdditionalInputs={extra}");
                            props.Add($"{format.PureFuncFlag}=True");
                            props.Add($"FunctionReference=(MemberParent={ObjectRef(ClassOfClass(opOwner), opOwner, format)},MemberName={Quote(op.FunctionName)})");
                            return props;
                        },
                    };

                case K2Node_CallArrayFunction arrayGet when arrayGet.FunctionName == "Array_Get":
                    // The editor's GET node compiles to KismetArrayLibrary::Array_Get; paste it back as the GET node.
                    return new NodeWriter
                    {
                        ClassName = "K2Node_GetArrayItem",
                        Properties = () => ["bReturnByRefDesired=False"],
                        IncludePin = pin => pin.PinName is not ("Target" or "self"),
                        PinName = pin => pin.PinName switch { "TargetArray" => "Array", "Index" => "Dimension 1", "Item" => "Output", _ => pin.PinName },
                    };

                case K2Node_Message message:
                    return new NodeWriter
                    {
                        ClassName = "K2Node_Message",
                        Properties = () => [$"FunctionReference={MemberReference(message.OuterName, message.FunctionName, context)}"],
                        SelfClass = "/Script/CoreUObject.Object", // anything can get a message
                    };

                case K2Node_AddComponent add:
                    return new NodeWriter
                    {
                        ClassName = add.FunctionName == K2Node_AddComponent.ByClass ? "K2Node_AddComponentByClass" : "K2Node_AddComponent",
                        // The editor makes a new template on paste, of the returned class: as a plain call the node would look for one that doesn't exist and add nothing.
                        Properties = () => add.FunctionName == K2Node_AddComponent.ByClass ? [] : new[]
                        {
                            add.Exposed.Count > 0 ? "bHasExposedVariable=True" : null,
                            $"TemplateBlueprint={Quote(NormalizePath(context.ObjectPath))}",
                            add.ComponentClass == null ? null : $"TemplateType={ObjectRef(ClassOfClass(add.ComponentClass), add.ComponentClass, format)}",
                            $"FunctionReference=(MemberName={Quote(add.FunctionName)},bSelfContext=True)",
                        }.Where(p => p != null).ToList(),
                        SelfClass = add.OuterName,
                        PinName = pin => add.Exposed.Contains(pin) ? pin.PinName : DefaultPinName(pin), // a variable can be called Target, too
                    };

                // As a plain call it would call this Blueprint's own version, without end.
                case K2Node_CallParentFunction parent:
                    return new NodeWriter
                    {
                        ClassName = "K2Node_CallParentFunction",
                        Properties = () => new[]
                        {
                            parent.Pure ? $"{format.PureFuncFlag}=True" : null,
                            $"FunctionReference={MemberReference(parent.OuterName, parent.FunctionName, context)}",
                        }.Where(p => p != null).ToList(),
                        SelfClass = parent.OuterName,
                    };

                case K2Node_ConvertAsset:
                    return new NodeWriter { ClassName = "K2Node_ConvertAsset" };

                case K2Node_CallFunction { FunctionName: "Ease" or "VEase" or "REase" or "TEase", OuterName: MathLibrary } ease:
                    return new NodeWriter
                    {
                        ClassName = "K2Node_EaseFunction",
                        Properties = () => [$"EaseFunctionName={Quote(ease.FunctionName)}"],
                        PinName = pin => pin.PinName switch { "EasingFunc" => "Function", "bShortestPath" => "ShortestPath", "ReturnValue" => "Result", _ => pin.PinName },
                    };

                case K2Node_CallFunction { OuterName: "/Script/Engine.SubsystemBlueprintLibrary" } getSubsystem when getSubsystem.FunctionName.EndsWith("Subsystem", StringComparison.Ordinal):
                    var subsystem = getSubsystem.Input.Find(p => p.PinName == "Class") is { LinkedTo.Count: 0, ObjectPath: { Length: > 0 } constant } ? constant : null;
                    return new NodeWriter
                    {
                        ClassName = getSubsystem.FunctionName == "GetEngineSubsystem" ? "K2Node_GetEngineSubsystem" : "K2Node_GetSubsystem",
                        Properties = () => subsystem == null ? [] : [$"CustomClass={ObjectRef(ClassOfClass(subsystem), subsystem, format)}"],
                        // The world context only shows in function libraries.
                        IncludePin = pin => pin.PinName == "ContextObject" ? pin.LinkedTo.Count > 0 : pin.PinName is not ("Target" or "self") && (pin.PinName != "Class" || subsystem == null),
                        PinName = pin => pin.PinName == "ContextObject" ? "WorldContext" : pin.PinName,
                    };

                // The editor has nodes for these two; the function's Enum input follows from the value's type.
                case K2Node_CallFunction { FunctionName: "GetEnumeratorUserFriendlyName" or "GetEnumeratorName", OuterName: "/Script/Engine.KismetNodeHelperLibrary" } enumName:
                    return new NodeWriter
                    {
                        ClassName = enumName.FunctionName == "GetEnumeratorName" ? "K2Node_GetEnumeratorName" : "K2Node_GetEnumeratorNameAsString",
                        IncludePin = pin => pin.PinName is "EnumeratorValue" or "ReturnValue",
                        PinName = pin => pin.PinName == "EnumeratorValue" ? "Enumerator" : pin.PinName,
                    };

                case K2Node_CallFunction { FunctionName: "GetValidValue", OuterName: "/Script/Engine.KismetNodeHelperLibrary" } toEnum
                    when toEnum.Output.FirstOrDefault()?.PinType.PinSubCategoryObject is { Length: > 0 } castEnum && castEnum != None:
                    return new NodeWriter
                    {
                        ClassName = "K2Node_CastByteToEnum",
                        Properties = () => [$"Enum={ObjectRef(TypeClassOf("byte", castEnum), castEnum, format)}", "bSafe=True"],
                        IncludePin = pin => pin.PinName is "EnumeratorValue" or "ReturnValue",
                        PinName = pin => pin.PinName == "EnumeratorValue" ? "Byte" : pin.PinName,
                    };

                case K2Node_ForEachElementInEnum loop:
                    return new NodeWriter
                    {
                        ClassName = "K2Node_ForEachElementInEnum",
                        Properties = () => [$"Enum={ObjectRef(TypeClassOf("byte", loop.EnumPath), loop.EnumPath, format)}"],
                    };

                case K2Node_CreateDelegate create:
                    return new NodeWriter
                    {
                        ClassName = "K2Node_CreateDelegate",
                        Properties = () => [$"SelectedFunctionName={Quote(create.FunctionName)}"],
                        SelfClass = "/Script/CoreUObject.Object",
                        SelfFriendlyName = "NSLOCTEXT(\"K2Node\", \"CreateDelegate_ObjectInputName\", \"Object\")",
                        PinName = pin => pin == create.ObjectPin ? "self" : "OutputDelegate",
                        PinExtras = pin => pin == create.EventPin ? ("NSLOCTEXT(\"K2Node\", \"CreateDelegate_DelegateOutName\", \"Event\")", null, false) : null,
                    };

                case K2Node_CallFunction call:
                    // A call on self: the function belongs to this class or a parent, and the target pin (if any) isn't
                    // wired to another object. Static library calls have their own owner and are never "self".
                    var targetPin = call.Input.FirstOrDefault(p => p.PinName is "Target" or "self");
                    var onSelf = (context.SelfClasses.Contains(call.OuterName ?? "") || string.IsNullOrEmpty(call.OuterName))
                                 && (targetPin == null || targetPin.LinkedTo.Count == 0 && targetPin.Value is null or "" or "self");
                    var promotable = call.Pure && node is not K2Node_CallArrayFunction && format.IsPromotable(call.FunctionName, call.OuterName ?? "", call.Input);
                    var commutative = !promotable && CommutativeOperators.Contains(call.FunctionName);
                    if (!promotable && !commutative && node is not K2Node_CallArrayFunction && !IsPlaceable(call)) return null;
                    // "Get InputAxis X" has nodes of its own, which also register the axis.
                    var axisProperty = call.OuterName != "/Script/Engine.Actor" ? null : call.FunctionName switch
                    {
                        "GetInputAxisValue" => "InputAxisName",
                        "GetInputAxisKeyValue" or "GetInputVectorAxisValue" => "InputAxisKey",
                        _ => null,
                    };
                    return new NodeWriter
                    {
                        ClassName = promotable ? "K2Node_PromotableOperator"
                            : commutative ? "K2Node_CommutativeAssociativeBinaryOperator"
                            : axisProperty != null ? $"K2Node_{call.FunctionName}"
                            : node is K2Node_CallArrayFunction ? "K2Node_CallArrayFunction" : "K2Node_CallFunction",
                        Properties = () =>
                        {
                            var props = new List<string>();
                            if (promotable && format.StoresOperationName) props.Add($"OperationName={Quote(BlueprintClipboardFormat.OperationName(call.FunctionName))}");
                            var extra = call.Input.Count(p => p.PinType.PinCategory != PinType.exec && p.PinName is not ("Target" or "self")) - 2;
                            if (commutative && extra > 0) props.Add($"NumAdditionalInputs={extra}");
                            if (axisProperty != null && call.Input.FirstOrDefault(p => p.PinName == axisProperty)?.Value is { } axisValue)
                                props.Add($"{axisProperty}={(axisProperty == "InputAxisName" ? Quote(axisValue) : StructDefault("/Script/InputCore.Key", axisValue))}");
                            if (call.Pure) props.Add($"{format.PureFuncFlag}=True");
                            props.Add($"FunctionReference={(onSelf ? $"(MemberName={Quote(call.FunctionName)},bSelfContext=True)" : MemberReference(call.OuterName, call.FunctionName, context))}");
                            return props;
                        },
                        SelfClass = string.IsNullOrEmpty(call.OuterName) ? null : call.OuterName,
                    };

                case K2Node_MakeStruct make when !string.IsNullOrEmpty(make.StructPath) && make.StructPath != None && make.StructPath.Contains('.'):
                    // Output pin named after the struct (StructType->GetFName()), inputs after the member properties.
                    var madeStruct = make.StructPath[(make.StructPath.LastIndexOf('.') + 1)..];
                    return new NodeWriter
                    {
                        ClassName = "K2Node_MakeStruct",
                        Properties = () => [$"StructType={ObjectRef(TypeClassOf("struct", make.StructPath), make.StructPath, format)}", "bMadeAfterOverridePinRemoval=True"],
                        PinName = pin => pin.IsOutput ? madeStruct
                            : make.Input.IndexOf(pin) is >= 0 and var i && i < make.MemberNames.Count ? make.MemberNames[i]
                            : DefaultPinName(pin),
                    };

                case K2Node_VariableGet structGet when structGet.TargetPin?.PinType.PinCategory == PinType.Struct:
                    // A struct member read (EX_StructMemberContext) is a Break node in the editor. Its input pin is named
                    // after the struct; outputs keep the member's full name (Blueprint structs: "MemberVar_0_<guid>").
                    var structPath = structGet.TargetPin.PinType.PinSubCategoryObject;
                    // The struct pin can come untyped (e.g. a member of a function's struct result); the member's owner is the struct.
                    if (string.IsNullOrEmpty(structPath) || structPath == None) structPath = structGet.Property.Owner;
                    if (string.IsNullOrEmpty(structPath) || structPath == None || !structPath.Contains('.')) return null;
                    var structName = structPath[(structPath.LastIndexOf('.') + 1)..];
                    return new NodeWriter
                    {
                        ClassName = "K2Node_BreakStruct",
                        Properties = () => [$"StructType={ObjectRef(TypeClassOf("struct", structPath), structPath, format)}", "bMadeAfterOverridePinRemoval=True"],
                        PinName = pin => pin == structGet.TargetPin ? structName : pin.IsOutput ? structGet.Property.Name : DefaultPinName(pin),
                    };

                case K2Node_VariableGet get:
                    return new NodeWriter
                    {
                        ClassName = "K2Node_VariableGet",
                        Properties = () => [$"VariableReference={VariableReference(get.Property, get.TargetPin == null, context)}"],
                        SelfClass = get.Property.Owner,
                    };

                // An element of an array: the editor's node takes what to set as a pin.
                case K2Node_VariableSet { ValuePin: var newValue } setRef when setRef.Input.Find(p => p.PinName == "Reference") is { } target:
                    return new NodeWriter
                    {
                        ClassName = "K2Node_VariableSetRef",
                        PinName = pin => pin == target ? "Target" : pin == newValue ? "Value" : DefaultPinName(pin),
                        PinTypeOverride = pin => pin == target ? target.PinType with { IsReference = true } : null,
                    };

                case K2Node_VariableSet set:
                    return new NodeWriter
                    {
                        ClassName = "K2Node_VariableSet",
                        Properties = () => [$"VariableReference={VariableReference(set.Property, !HasTarget(set), context)}"],
                        SelfClass = set.Property.Owner,
                    };

                // These two are at home in macros, but the editor also takes them in graphs.
                case K2Node_TemporaryVariable temp:
                    return new NodeWriter
                    {
                        ClassName = "K2Node_TemporaryVariable",
                        Properties = () => temp.Comment.Length == 0
                            ? [$"VariableType={VariableType(temp.VarPin.PinType, format)}"]
                            : [$"VariableType={VariableType(temp.VarPin.PinType, format)}", "bCommentBubbleVisible=True", $"NodeComment={Quote(temp.Comment)}"],
                    };

                case K2Node_AssignmentStatement:
                    return new NodeWriter { ClassName = "K2Node_AssignmentStatement" };

                case K2Node_InputKey or K2Node_InputDebugKey when ((K2Node_Event) node).InputProperties.Count > 0:
                    return new NodeWriter
                    {
                        ClassName = node.GetType().Name,
                        Module = node is K2Node_InputDebugKey ? "InputBlueprintNodes" : "BlueprintGraph",
                        Properties = () => ((K2Node_Event) node).InputProperties,
                    };

                case K2Node_InputAction action when action is not (K2Node_InputKey or K2Node_InputDebugKey):
                    return new NodeWriter
                    {
                        ClassName = "K2Node_InputAction",
                        Properties = () => [$"InputActionName={Quote(action.InputEventName.Replace("InputAction ", ""))}", .. action.InputProperties],
                    };

                case K2Node_InputAxisKey axisKey when axisKey.InputProperties.Count > 0:
                    return new NodeWriter
                    {
                        ClassName = "K2Node_InputAxisKeyEvent",
                        Properties = () =>
                        [
                            .. axisKey.InputProperties,
                            $"EventReference=(MemberParent={ObjectRef("/Script/CoreUObject.Package", "/Script/Engine", format)})",
                            $"CustomFunctionName={Quote(axisKey.FunctionName)}",
                        ],
                        PinName = EventPinName,
                    };

                case K2Node_InputAxisEvent axis when !string.IsNullOrEmpty(axis.InputAxisName):
                    return new NodeWriter
                    {
                        ClassName = "K2Node_InputAxisEvent",
                        Properties = () =>
                        [
                            $"InputAxisName={Quote(AxisName(axis.InputAxisName))}",
                            .. axis.InputProperties,
                            $"EventReference=(MemberParent={ObjectRef("/Script/CoreUObject.Package", "/Script/Engine", format)})",
                            $"CustomFunctionName={Quote(axis.FunctionName)}",
                        ],
                        PinName = EventPinName,
                    };

                case K2Node_ComponentBoundEvent bound when bound.DelegateOwnerClass != null && bound.SignatureFunction != null:
                    return new NodeWriter
                    {
                        ClassName = "K2Node_ComponentBoundEvent",
                        Properties = () =>
                        [
                            $"DelegatePropertyName={Quote(bound.DelegateName)}",
                            $"DelegateOwnerClass={ObjectRef(ClassOfClass(bound.DelegateOwnerClass), bound.DelegateOwnerClass, format)}",
                            $"ComponentPropertyName={Quote(bound.ComponentName)}",
                            "EventReference=(" + (bound.SignatureOuter == null ? "" : $"MemberParent={ObjectRef(SignatureOuterClass(bound.SignatureOuter), bound.SignatureOuter, format)},")
                                               + $"MemberName={Quote(bound.SignatureFunction)})",
                            "bInternalEvent=True",
                            $"CustomFunctionName={Quote(bound.FunctionName)}",
                        ],
                        PinName = EventPinName,
                    };

                case K2Node_EnhancedInputAction enhanced when !string.IsNullOrEmpty(enhanced.InputActionPath):
                    return new NodeWriter
                    {
                        ClassName = "K2Node_EnhancedInputAction",
                        Module = "InputBlueprintNodes",
                        Properties = () => [$"InputAction={ObjectRef("/Script/EnhancedInput.InputAction", enhanced.InputActionPath, format)}"],
                        // Cooked parameter names differ from the editor node's pins in some versions.
                        PinName = pin => pin.PinName switch
                        {
                            "SourceAction" => "InputAction",
                            "ElapsedTime" => "ElapsedSeconds",
                            "TriggeredTime" => "TriggeredSeconds",
                            _ => pin.PinName,
                        },
                    };

                case K2Node_SpawnActorFromClass:
                    return new NodeWriter
                    {
                        ClassName = "K2Node_SpawnActorFromClass",
                        // The world context pin is filled in by the node itself.
                        IncludePin = pin => pin.PinName != "WorldContextObject",
                        PinName = pin => pin.PinName switch
                        {
                            "ActorClass" => "Class",
                            _ => pin.IsOutput && pin.PinType.PinCategory == PinType.exec ? "then" : pin.IsOutput ? "ReturnValue" : pin.PinName,
                        },
                    };

                case K2Node_CreateWidget:
                    return new NodeWriter
                    {
                        ClassName = "K2Node_CreateWidget",
                        Module = "UMGEditor",
                        // Compiles to UWidgetBlueprintLibrary::Create(WorldContextObject, WidgetType, OwningPlayer).
                        IncludePin = pin => pin.PinName != "WorldContextObject",
                        PinName = pin => pin.PinName switch
                        {
                            "WidgetType" => "Class",
                            _ => pin.IsOutput && pin.PinType.PinCategory == PinType.exec ? "then" : pin.IsOutput ? "ReturnValue" : pin.PinName,
                        },
                    };

                case K2Node_CreateDragDropOperation:
                    return new NodeWriter
                    {
                        ClassName = "K2Node_CreateDragDropOperation",
                        Module = "UMGEditor",
                        IncludePin = pin => !pin.IsHidden, // the library it compiles to
                        PinName = pin => pin.PinName == "OperationClass" ? "Class" : DefaultPinName(pin),
                    };

                case K2Node_SetFieldsInStruct setFields when !string.IsNullOrEmpty(setFields.StructPath) && setFields.StructPath != None && setFields.StructPath.Contains('.'):
                    var setStructType = setFields.StructPath;
                    var memberStart = setFields.Input.IndexOf(setFields.StructRefPin) + 1;
                    return new NodeWriter
                    {
                        ClassName = "K2Node_SetFieldsInStruct",
                        // Set Members shows no member pins unless listed: the editor rebuilds the rest of the list from the struct.
                        Properties = () =>
                        [
                            .. setFields.MemberNames.Select((m, i) => $"ShowPinForProperties({i})=(PropertyName={Quote(m)},bShowPin=True,bCanToggleVisibility=True)"),
                            $"StructType={ObjectRef(TypeClassOf("struct", setStructType), setStructType, format)}",
                            "bMadeAfterOverridePinRemoval=True",
                        ],
                        PinName = pin => pin == setFields.StructRefPin ? "StructRef"
                            : pin.IsOutput && pin.PinType.PinCategory != PinType.exec ? "StructOut"
                            : setFields.Input.IndexOf(pin) - memberStart is var m && m >= 0 && m < setFields.MemberNames.Count ? setFields.MemberNames[m]
                            : DefaultPinName(pin),
                        // The struct goes in and out by reference.
                        PinTypeOverride = pin =>
                        {
                            if (pin != setFields.StructRefPin && !(pin.IsOutput && pin.PinType.PinCategory != PinType.exec)) return null;
                            var t = pin.PinType;
                            if (string.IsNullOrEmpty(t.PinSubCategoryObject) || t.PinSubCategoryObject == None) t.PinSubCategoryObject = setStructType;
                            t.IsReference = true;
                            return t;
                        },
                    };

                case K2Node_GenericCreateObject:
                    var outerPinName = format.Game >= EGame.GAME_UE5_0 ? "self" : "Outer"; // renamed in 5.0
                    return new NodeWriter
                    {
                        ClassName = "K2Node_GenericCreateObject",
                        SelfClass = "/Script/CoreUObject.Object",
                        SelfFriendlyName = "NSLOCTEXT(\"K2Node\", \"OuterPinFriendlyName\", \"Outer\")",
                        SelfPinTakesSelfNode = true,
                        PinName = pin => pin.PinName switch
                        {
                            "ObjectClass" => "Class",
                            "Outer" => outerPinName,
                            _ => pin.IsOutput && pin.PinType.PinCategory == PinType.exec ? "then" : pin.IsOutput ? "ReturnValue" : pin.PinName,
                        },
                    };

                case K2Node_WidgetAnimationEvent animation:
                    return new NodeWriter
                    {
                        ClassName = "K2Node_WidgetAnimationEvent",
                        Module = "UMGEditor",
                        Properties = () => new[]
                        {
                            animation.Action == WidgetAnimationEventType.Finished ? "Action=Finished" : null, // Started is the default
                            $"AnimationPropertyName={Quote(animation.AnimationPropertyName)}",
                            string.IsNullOrEmpty(animation.UserTag) ? null : $"UserTag={Quote(animation.UserTag)}",
                            $"SourceWidgetBlueprint={ObjectRef("/Script/UMGEditor.WidgetBlueprint", context.ObjectPath, format)}",
                            $"EventReference=(MemberParent={ObjectRef("/Script/CoreUObject.Package", "/Script/UMG", format)})",
                            $"CustomFunctionName={Quote(animation.FunctionName)}",
                        }.Where(p => p != null).ToList(),
                        PinName = EventPinName,
                    };

                case K2Node_ComponentBoundEvent or K2Node_InputAction or K2Node_EnhancedInputAction or K2Node_InputAxisEvent or K2Node_InputAxisKey:
                    return null; // binding not resolved: component or delegate not in the mappings, no input asset

                case K2Node_Event evt:
                    var overridden = context.OverriddenFunction(evt.FunctionName);
                    if (overridden == null)
                    {
                        return new NodeWriter
                        {
                            ClassName = "K2Node_CustomEvent",
                            Properties = () => new[] { $"CustomFunctionName={Quote(evt.FunctionName)}", format.EventFlags(evt.FunctionFlags) is { } flags ? $"FunctionFlags={flags}" : null }.Where(p => p != null).ToList(),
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
                    var resultOf = context.OverriddenFunction(context.GraphName);
                    return new NodeWriter
                    {
                        ClassName = "K2Node_FunctionResult",
                        Properties = () =>
                        [
                            resultOf == null
                                ? $"FunctionReference=(MemberName={Quote(context.GraphName)})"
                                : $"FunctionReference=(MemberParent={ObjectRef(ClassOfClass(OwnerOf(resultOf)), OwnerOf(resultOf), format)},MemberName={Quote(context.GraphName)})",
                        ],
                    };

                case K2Node_IfThenElse:
                    return new NodeWriter { ClassName = "K2Node_IfThenElse" };

                case K2Node_SwitchEnum switchEnum:
                    var selection = switchEnum.Input.FirstOrDefault(p => p.PinName == "Selection");
                    var enumPath = selection?.PinType.PinSubCategoryObject is { Length: > 0 } ep && ep != None ? ep : null;
                    if (enumPath == null) return null; // the editor needs the enum
                    var entries = switchEnum.Output.Where(p => p.PinName != "Default").Select(p => CaseName(p.PinName)).ToList();
                    return new NodeWriter
                    {
                        ClassName = "K2Node_SwitchEnum",
                        Properties = () => [$"Enum={ObjectRef(TypeClassOf("byte", enumPath), enumPath, format)}", .. entries.Select((e, i) => $"EnumEntries({i})={Quote(e)}")],
                        PinName = pin => pin.IsOutput && pin.PinType.PinCategory == PinType.exec && pin.PinName != "Default" ? CaseName(pin.PinName) : DefaultPinName(pin),
                        HiddenFunctionPins = [("NotEqual_ByteByte", MathLibrary)],
                    };

                case K2Node_SwitchString or K2Node_SwitchName:
                    var caseNames = node.Output.Where(p => p.PinName != "Default").Select(p => p.PinName).ToList();
                    return new NodeWriter
                    {
                        ClassName = node is K2Node_SwitchString ? "K2Node_SwitchString" : "K2Node_SwitchName",
                        Properties = () => [.. caseNames.Select((c, i) => $"PinNames({i})={Quote(c)}")],
                        HiddenFunctionPins = [node is K2Node_SwitchString ? ("NotEqual_StriStri", "/Script/Engine.KismetStringLibrary") : ("NotEqual_NameName", MathLibrary)],
                    };

                case K2Node_SwitchInteger:
                    return new NodeWriter { ClassName = "K2Node_SwitchInteger", HiddenFunctionPins = [("NotEqual_IntInt", MathLibrary)] };

                case K2Node_Select select:
                    var indexType = Category(select.IndexPin.PinType.PinCategory, select.IndexPin.PinType.PinSubCategoryObject, format);
                    var overEnum = indexType is { Category: "byte", SubObject: not null } && select.Cases.All(c => !int.TryParse(c.PinName, out _));
                    return new NodeWriter
                    {
                        ClassName = "K2Node_Select",
                        Properties = () =>
                        {
                            var props = new List<string>();
                            if (select.Cases.Count != 2) props.Add($"NumOptionPins={select.Cases.Count}");
                            props.Add($"IndexPinType=(PinCategory={Quote(indexType.Category)},PinSubCategory={Quote(indexType.SubCategory)}" +
                                      (indexType.SubObject == null ? ")" : $",PinSubCategoryObject={ObjectRef(TypeClassOf(indexType.Category, indexType.SubObject), indexType.SubObject, format)})"));
                            if (overEnum)
                            {
                                props.Add($"Enum={ObjectRef(TypeClassOf("byte", indexType.SubObject), indexType.SubObject, format)}");
                                props.AddRange(select.Cases.Select((c, i) => $"EnumEntries({i})={Quote(CaseName(c.PinName))}"));
                            }
                            return props;
                        },
                        PinName = pin => pin == select.IndexPin ? "Index"
                            : overEnum && select.Cases.Contains(pin) ? CaseName(pin.PinName)
                            : select.Cases.IndexOf(pin) is >= 0 and var i ? $"Option {i}"
                            : pin.IsOutput ? "ReturnValue" : DefaultPinName(pin),
                    };

                case K2Node_MakeArray or K2Node_MakeSet:
                    var elements = node.Input.Count;
                    return new NodeWriter
                    {
                        ClassName = node is K2Node_MakeSet ? "K2Node_MakeSet" : "K2Node_MakeArray",
                        Properties = () => [$"NumInputs={elements}"],
                    };

                case K2Node_MakeMap:
                    var pairs = node.Input.Count / 2;
                    return new NodeWriter
                    {
                        ClassName = "K2Node_MakeMap",
                        Properties = () => pairs == 1 ? [] : [$"NumInputs={pairs}"],
                    };

                case K2Node_GetArrayItem get:
                    return new NodeWriter
                    {
                        ClassName = "K2Node_GetArrayItem",
                        Properties = () => ["bReturnByRefDesired=False"],
                        PinName = pin => pin == get.VarPin ? "Output" : pin == get.IndexPin ? "Dimension 1" : pin == get.ArrayPin ? "Array" : DefaultPinName(pin),
                    };

                case K2Node_CallDelegate or K2Node_AddDelegate or K2Node_RemoveDelegate or K2Node_ClearDelegate:
                    var delegateName = node switch
                    {
                        K2Node_CallDelegate d => d.GetDelegateName(),
                        K2Node_AddDelegate d => d.GetDelegateName(),
                        K2Node_RemoveDelegate d => d.GetDelegateName(),
                        K2Node_ClearDelegate d => d.GetDelegateName(),
                        _ => null,
                    };
                    if (string.IsNullOrEmpty(delegateName)) return null;
                    var delegateTarget = node.Input.FirstOrDefault(p => p.PinName is "Target" or "self");
                    var delegateOnSelf = delegateTarget == null || delegateTarget.LinkedTo.Count == 0;
                    var delegateOwner = delegateTarget?.PinType.PinSubCategoryObject is { Length: > 0 } dob && dob != None ? dob : null;
                    if (delegateOnSelf) delegateOwner = context.GeneratedClassPath ?? delegateOwner;
                    var signature = delegateOwner == null ? "()"
                        : $"(MemberParent={ObjectRef(ClassOfClass(delegateOwner), delegateOwner, format)},MemberName={Quote(delegateName + "__DelegateSignature")})";
                    return new NodeWriter
                    {
                        ClassName = node.GetType().Name,
                        SelfClass = delegateOwner,
                        SelfFriendlyName = "NSLOCTEXT(\"K2Node\", \"BaseMCDelegateSelfPinName\", \"Target\")",
                        PinExtras = pin => pin.PinName == "Event"
                            ? ("NSLOCTEXT(\"K2Node\", \"PinFriendlyDelegatetName\", \"Event\")", signature, true)
                            : null,
                        Properties = () =>
                        [
                            delegateOnSelf || delegateOwner == null
                                ? $"DelegateReference=(MemberName={Quote(delegateName)},bSelfContext=True)"
                                : $"DelegateReference=(MemberParent={ObjectRef(ClassOfClass(delegateOwner), delegateOwner, format)},MemberName={Quote(delegateName)})",
                        ],
                        PinName = pin => pin.PinName == "Event" ? "Delegate" : DefaultPinName(pin),
                    };

                case K2Node_Timeline timeline when !string.IsNullOrEmpty(timeline.Name):
                    return new NodeWriter
                    {
                        ClassName = "K2Node_Timeline",
                        // A GUID no template has makes the editor create a new (empty) timeline for the pasted node.
                        Properties = () => [$"TimelineName={Quote(timeline.Name)}", $"TimelineGuid={Guid(context, $"timeline/{timeline.Name}")}", "bCanRenameNode=True"],
                        // "Play from Start" → PlayFromStart
                        PinName = pin => string.Concat(pin.PinName.Split(' ').Select(w => w.Length == 0 ? w : char.ToUpperInvariant(w[0]) + w[1..])),
                    };

                case K2Node_AsyncTask { FactoryFunction: "CreateProxyObjectForPlayMontage" }:
                    return new NodeWriter { ClassName = "K2Node_PlayMontage", Module = "AnimGraph" };

                case K2Node_AsyncTask { FactoryFunction: "CreateMoveToProxyObject", FactoryClass: "/Script/AIModule.AIBlueprintHelperLibrary" }:
                    return new NodeWriter { ClassName = "K2Node_AIMoveTo", Module = "AIGraph" };

                // Play Animation with Finished event: a class per factory function, the ones without "New" are "(legacy)" since 5.6.
                case K2Node_AsyncTask { FactoryClass: "/Script/UMG.WidgetAnimationPlayCallbackProxy" } play when PlayAnimationClass(play.FactoryFunction) is { } playClass:
                    return new NodeWriter { ClassName = playClass, Module = "UMGEditor" };

                // Nodes for UBlueprintAsyncActionBase factories (Download Image, …), AI tasks and gameplay abilities' tasks.
                // Others (online calls) have node classes of their own that the call doesn't tell.
                case K2Node_AsyncTask task when !string.IsNullOrEmpty(task.ProxyClass) && task.ProxyClass != None &&
                                                (task.ActivateFunction == "Activate" || task.ActivateFunction == "ReadyForActivation" && (task.FactoryClass.StartsWith("/Script/AIModule.", StringComparison.Ordinal) || AbilityTask(task))):
                    return new NodeWriter
                    {
                        ClassName = task.ActivateFunction == "Activate" ? "K2Node_AsyncAction" : AbilityTask(task) ? "K2Node_LatentAbilityCall" : "K2Node_LatentGameplayTaskCall",
                        Module = task.ActivateFunction == "Activate" ? "BlueprintGraph" : AbilityTask(task) ? "GameplayAbilitiesEditor" : "GameplayTasksEditor",
                        Properties = () =>
                        [
                            $"ProxyFactoryFunctionName={Quote(task.FactoryFunction)}",
                            $"ProxyFactoryClass={ObjectRef(ClassOfClass(task.FactoryClass), task.FactoryClass, format)}",
                            $"ProxyClass={ObjectRef(ClassOfClass(task.ProxyClass), task.ProxyClass, format)}",
                        ],
                    };

                case K2Node_GetDataTableRow:
                    return new NodeWriter { ClassName = "K2Node_GetDataTableRow" };

                case K2Node_LoadAsset load:
                    return new NodeWriter { ClassName = load.IsClass ? "K2Node_LoadAssetClass" : "K2Node_LoadAsset" };

                case K2Node_FormatText text:
                    return new NodeWriter
                    {
                        ClassName = "K2Node_FormatText",
                        Properties = () => text.ArgumentNames.Select((n, i) => $"PinNames({i})={Quote(n)}").ToList(),
                    };

                case K2Node_ExecutionSequence:
                    return new NodeWriter
                    {
                        ClassName = "K2Node_ExecutionSequence",
                        // "Then 0" → then_0
                        PinName = pin => pin.IsOutput && pin.PinName.StartsWith("Then ", StringComparison.OrdinalIgnoreCase) ? $"then_{pin.PinName[5..]}" : DefaultPinName(pin),
                    };

                case K2Node_ClassDynamicCast classCast:
                    return Cast("K2Node_ClassDynamicCast", classCast, classCast.ExecPin == null);

                case K2Node_DynamicCast cast:
                    return Cast("K2Node_DynamicCast", cast, cast.ExecPin == null);

                case K2Node_MacroInstance { Name: "DoOnce MultiInput" }:
                    return new NodeWriter { ClassName = "K2Node_DoOnceMultiInput" };

                case K2Node_MacroInstance macro:
                    var graph = StandardMacroGraph(macro.Name);
                    if (graph == null) return null;
                    const string macros = "/Engine/EditorBlueprintResources/StandardMacros.StandardMacros";
                    var known = StandardMacros.GetValueOrDefault(graph);
                    // Wildcards (ForEachLoop's element) take the type of the connected array.
                    var arrayPin = macro.Input.FirstOrDefault(p => p.PinType.ContainerType == EPinContainerType.Array && p.PinType.PinCategory != PinType.Wildcard);
                    (string, string, string)? wildcard = arrayPin == null ? null : Category(arrayPin.PinType.PinCategory, arrayPin.PinType.PinSubCategoryObject, format);
                    return new NodeWriter
                    {
                        ClassName = "K2Node_MacroInstance",
                        Properties = () =>
                        {
                            var guid = known.Guid == null ? "" : $",GraphGuid={known.Guid}";
                            var props = new List<string>
                            {
                                $"MacroGraphReference=(MacroGraph={ObjectRef("/Script/Engine.EdGraph", $"{macros}:{graph}", format)},GraphBlueprint={ObjectRef("/Script/Engine.Blueprint", macros, format)}{guid})",
                            };
                            if (wildcard is var (wc, _, wo))
                                props.Add($"ResolvedWildcardType=(PinCategory={Quote(wc)}{(wo == null ? "" : $",PinSubCategoryObject={ObjectRef(TypeClassOf(wc, wo), wo, format)}")},ContainerType=Array)");
                            return props;
                        },
                        // The editor's names by position (the decompiler's are display names: "Loop Body" → LoopBody).
                        PinName = pin =>
                        {
                            var names = pin.IsOutput ? known.Outputs : known.Inputs;
                            var list = pin.IsOutput ? macro.Output : macro.Input;
                            var index = list.IndexOf(pin);
                            return names != null && names.Length == list.Count && index >= 0 ? names[index] : pin.PinName.Replace(" ", "");
                        },
                        ResolvedWildcard = wildcard,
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
                    Properties = () => format.CastPurity(pure) is { } purity
                        ? [$"TargetType={ObjectRef(ClassOfClass(path), path, format)}", purity]
                        : [$"TargetType={ObjectRef(ClassOfClass(path), path, format)}"],
                    // Output is "As<Class>" (the display name with its spaces removed); the class cast's input is "Class".
                    PinName = pin => pin == cast.AsObjectPin ? $"As{display.Replace(" ", "")}"
                        : pin == cast.ObjectPin ? (cls == "K2Node_ClassDynamicCast" ? "Class" : "Object")
                        : DefaultPinName(pin),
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

        private const string MathLibrary = "/Script/Engine.KismetMathLibrary";

        /// <summary>The decompiler titles axis events "InputAxis X"; the property holds just "X".</summary>
        private static string AxisName(string name) => name.StartsWith("InputAxis ", StringComparison.Ordinal) ? name["InputAxis ".Length..] : name;

        /// <summary>"ECollisionResponse::ECR_Block" → "ECR_Block".</summary>
        private static string CaseName(string name) => name.Contains("::") ? name[(name.LastIndexOf("::", StringComparison.Ordinal) + 2)..] : name;

        /// <summary>Event/entry exec output is "then"; parameters keep their names.</summary>
        /// <summary>A signature's outer is a package for engine delegates ("/Script/Engine") and a class otherwise.</summary>
        private static string SignatureOuterClass(string outer) => outer.Contains('.') ? ClassOfClass(outer) : "/Script/CoreUObject.Package";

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
            // A function's local variable: its owner is the function ("…Actor_C:MyFunction").
            if (owner?.LastIndexOf(':') is > 0 and var colon)
                return $"(MemberScope={Quote(owner[(colon + 1)..])},MemberName={Quote(property.Name)})";
            if (self && (string.IsNullOrEmpty(owner) || owner == context.GeneratedClassPath))
                return $"(MemberName={Quote(property.Name)},bSelfContext=True)";
            var parent = $"MemberParent={ObjectRef(ClassOfClass(owner), owner, context.Format)}";
            return self
                ? $"({parent},MemberName={Quote(property.Name)},bSelfContext=True)"
                : $"({parent},MemberName={Quote(property.Name)})";
        }
    }

    /// <summary>
    /// Functions the editor places as <c>K2Node_CommutativeAssociativeBinaryOperator</c> (their UFUNCTION has the
    /// <c>CommutativeAssociativeBinaryOperator</c> meta tag): A, B and optional extra inputs C, D, …
    /// </summary>
    internal static readonly HashSet<string> CommutativeOperators =
    [
        "Concat_StrStr", "Add_IntInt", "Add_Int64Int64", "Add_ByteByte", "Add_DoubleDouble", "Add_FloatFloat", "Add_VectorVector",
        "Add_Vector2DVector2D", "Add_Vector4Vector4", "Add_LinearColorLinearColor", "Add_IntPointIntPoint",
        "Multiply_IntInt", "Multiply_Int64Int64", "Multiply_ByteByte", "Multiply_DoubleDouble", "Multiply_FloatFloat",
        "Multiply_VectorVector", "Multiply_Vector2DVector2D", "Multiply_LinearColorLinearColor",
        "BooleanAND", "BooleanOR", "BooleanXOR", "And_IntInt", "Or_IntInt", "Xor_IntInt", "And_Int64Int64", "Or_Int64Int64", "Xor_Int64Int64",
        "Max", "Min", "FMax", "FMin", "MaxInt64", "MinInt64", "BMax", "BMin",
    ];

    /// <summary>
    /// The engine's standard macros: graph GUID (the same in 4.27 and 5.6) and pin names in order, from editor clipboard
    /// samples. Inputs/outputs are null where no sample has shown them yet (names then fall back to the decompiler's,
    /// spaces removed).
    /// </summary>
    internal static readonly Dictionary<string, (string Guid, string[] Inputs, string[] Outputs)> StandardMacros = new()
    {
        ["ForEachLoop"] = ("99DBFD5540A796041F72A5A9DA655026", ["Exec", "Array"], ["LoopBody", "Array Element", "Array Index", "Completed"]),
        ["ForEachLoopWithBreak"] = ("F07560274C5742E391E84B8F394CFB36", ["Exec", "Array", "Break"], ["LoopBody", "Array Element", "Array Index", "Completed"]),
        ["ForLoop"] = ("55C904AF4B45FE1761FB55A8DB9FB801", ["execute", "FirstIndex", "LastIndex"], ["LoopBody", "Index", "Completed"]),
        ["ForLoopWithBreak"] = ("1FCFFE2843C702031581E5A273BD4C6B", ["Execute", "FirstIndex", "LastIndex", "Break"], ["LoopBody", "Index", "Completed"]),
        ["ReverseForEachLoop"] = ("6DB5FE084A27CDF3569C7980D75D7E14", ["Exec", "Array"], ["LoopBody", "ArrayElement", "ArrayIndex", "Completed"]),
        ["Do N"] = ("E8C56B2F4535DC8B7DB8469140DCA455", ["Enter", "n", "Reset"], ["Exit", "Counter"]),
        ["WhileLoop"] = ("FA93B260444755CD702C21A123E9A987", ["execute", "Condition"], ["LoopBody", "Completed"]),
        ["DoOnce"] = ("1281F54248A2ECB5B8B2C5B24AE6FDF4", ["execute", "Reset", "Start Closed"], ["Completed"]),
        ["FlipFlop"] = ("BFFFAAE4434E166F549665AD1AA89B60", [""], ["A", "B", "IsA"]),
        ["Gate"] = ("5FD0ADDB41B99E726A411F8E87B5F37C", ["Enter", "Open", "Close", "Toggle", "bStartClosed"], ["Exit"]),
        ["IsValid"] = ("64422BCD430703FF5CAEA8B79A32AA65", ["exec", "InputObject"], ["Is Valid", "Is Not Valid"]),
        ["IncrementInt"] = ("ABF609A74436C3ED7357E59E21A41B9A", [" ", "Value"], ["  ", "Result"]),
        ["DecrementInt"] = ("313497C74768FD0B41B3D18DA5D1DAA4", [" ", "Value"], ["  ", "Result"]),
        ["CompareInt"] = ("8C6421D24FF3518D73B9DBA737995BC4", ["Exec", "Input", "CompareWith"], [">", "==", "<"]),
    };

    private static string PlayAnimationClass(string factory) => factory switch
    {
        "CreatePlayAnimationProxyObject" => "K2Node_PlayAnimation",
        "CreatePlayAnimationTimeRangeProxyObject" => "K2Node_PlayAnimationTimeRange",
        "NewPlayAnimationProxyObject" => "K2Node_PlayAnimation2",
        "NewPlayAnimationTimeRangeProxyObject" => "K2Node_PlayAnimationTimeRange2",
        _ => null,
    };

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
        "Do N" => "Do N",
        "Flip Flop" => "FlipFlop",
        "Gate" => "Gate",
        "Is Valid" => "IsValid",
        "++" => "IncrementInt",
        "--" => "DecrementInt",
        "Compare Int" => "CompareInt",
        _ => null,
    };
}
