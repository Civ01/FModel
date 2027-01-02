using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using CUE4Parse.UE4.Objects.UObject;
using UEBlueprintGraphViewer.Engine;
using UEBlueprintGraphViewer.Nodes;
using static UEBlueprintGraphViewer.Engine.EngineBPData;
using static UEBlueprintGraphViewer.Engine.EngineEnums;

namespace FModel.Viewers.BlueprintGraph;

/// <summary>What a search looks at. A node can count as several: a component's GET is a variable and a component.</summary>
public enum BlueprintSearchKind { All, Events, Functions, Variables, Components }

/// <summary>
/// Finds nodes of one graph by name. Case, spaces and underscores don't matter, so the editor's wording finds the internal
/// names: "Set Actor Location" → K2_SetActorLocation, "event beginplay" → ReceiveBeginPlay, "is dead" → bIsDead.
/// Function owners and pin values aren't searched: "Kismet" or "true" would match half the graph.
/// In quotes a term has to be the whole name: "\"Health\"" doesn't find MaxHealth.
/// </summary>
public sealed partial class BlueprintGraphSearch
{
    private readonly List<(BPNode Node, List<(BlueprintSearchKind Kind, string Key)> Names)> _index;

    public BlueprintGraphSearch(IEnumerable<BPNode> nodes)
    {
        _index = nodes.Where(n => n != null)
            .Select(n => (n, NamesOf(n).Select(x => (x.Kind, Key: Normalize(x.Name))).Where(x => x.Key.Length > 0).Distinct().ToList()))
            .ToList();
    }

    /// <summary>Matching nodes from top to bottom, then left to right, by where they are now.</summary>
    public IReadOnlyList<BPNode> Find(string term, BlueprintSearchKind kind = BlueprintSearchKind.All)
    {
        var whole = term is { Length: > 2 } && term.Trim() is ['"', .., '"'];
        var key = Normalize(whole ? term.Trim()[1..^1] : term);
        if (key.Length == 0) return [];
        return _index
            .Where(e => e.Names.Any(n => (kind == BlueprintSearchKind.All || n.Kind == kind) && (whole ? IsWhole(n.Key, key) : n.Key.Contains(key, StringComparison.Ordinal))))
            .Select(e => e.Node).OrderBy(n => n.Y).ThenBy(n => n.X).ToList();
    }

    // Names come with what's done to them: "Set Health", "Bind Event to OnDeath".
    private static readonly string[] Verbs = ["", "get", "set", "call", "event", "bindeventto", "unbindeventfrom", "unbindalleventsfrom"];
    private static bool IsWhole(string name, string key) => name.EndsWith(key, StringComparison.Ordinal) && Array.IndexOf(Verbs, name[..^key.Length]) >= 0;

    private static string Normalize(string text)
    {
        if (string.IsNullOrEmpty(text)) return "";
        var sb = new StringBuilder(text.Length);
        foreach (var c in text)
            if (c != '_' && !char.IsWhiteSpace(c)) sb.Append(char.ToLowerInvariant(c));
        return sb.ToString();
    }

    private static IEnumerable<(BlueprintSearchKind Kind, string Name)> NamesOf(BPNode node)
    {
        const BlueprintSearchKind events = BlueprintSearchKind.Events, functions = BlueprintSearchKind.Functions, variables = BlueprintSearchKind.Variables;
        switch (node)
        {
            case K2Node_ComponentBoundEvent bound:
                return [(events, bound.Name), (events, bound.DelegateName), (BlueprintSearchKind.Components, bound.ComponentName)];
            case K2Node_Event evt:
                var name = evt.Name ?? "";
                return [(events, name), (events, "Event " + (name.StartsWith("Receive", StringComparison.Ordinal) ? name["Receive".Length..] : name))];
            case K2Node_AddDelegate add:
                return [(events, add.Name), (events, BoundEvent(add))];
            case K2Node_RemoveDelegate remove:
                return [(events, remove.Name), (events, BoundEvent(remove))];
            case K2Node_CreateDelegate create:
                return [(events, "Create Event"), (events, create.FunctionName)];
            case K2Node_CallDelegate or K2Node_ClearDelegate:
                return [(events, node.Name)];

            case K2Node_VariableGet get:
                return Variable("Get", get.Property, get.VarPin?.PinName);
            case K2Node_VariableSet set:
                return Variable("Set", set.Property, null);

            case K2Node_FunctionEntry entry:
                return [(functions, entry.FunctionName)];
            case K2Node_AddComponent add:
                return [(functions, add.Name), (functions, add.FunctionName)];
            case K2Node_ConvertAsset convert:
                return [(functions, convert.Title), (functions, convert.FunctionName)];
            case K2Node_CallFunction call:
                // The title also has the owner's name, which isn't wanted; an operator's title is its symbol, which is.
                return [(functions, call.FunctionName), (functions, call.ShowNameAsBody ? call.Name : null)];
            case K2Node_PromotableOperator op:
                return [(functions, op.FunctionName), (functions, op.Name)];
            case K2Node_AsyncTask task:
                return [(functions, task.Name), (functions, task.FactoryFunction)];
            case K2Node_MacroInstance or K2Node_ForEachElementInEnum or K2Node_LoadAsset or K2Node_FormatText or K2Node_GetDataTableRow or K2Node_Timeline or
                K2Node_SpawnActorFromClass or K2Node_CreateWidget or K2Node_CreateDragDropOperation or K2Node_GenericCreateObject:
                return [(functions, node.Name)];

            default:
                return [(BlueprintSearchKind.All, node.Name)]; // Branch, casts, structs, …
        }

        static string BoundEvent(BPNode n) => n.Input.FirstOrDefault(p => p.PinName == "Event")?.Value;

        static IEnumerable<(BlueprintSearchKind, string)> Variable(string verb, PropertyData property, string pinName)
        {
            foreach (var name in new[] { property?.Name, pinName }.Where(n => !string.IsNullOrEmpty(n)).Select(n => GuidSuffix().Replace(n, "")).Distinct())
            {
                yield return (variables, $"{verb} {name}");
                if (IsComponent(property)) yield return (BlueprintSearchKind.Components, name);
            }
        }
    }

    // Members of Blueprint-made structs: "Damage_12_1B798FB04B4171F6E1871FBB1224DC14".
    [GeneratedRegex("_[0-9]+_[0-9A-F]{32}$")]
    private static partial Regex GuidSuffix();

    /// <summary>Object properties of a component class: by class name, or by the flag the engine gives to component references.</summary>
    internal static bool IsComponent(PropertyData property) =>
        property?.PinType is { PinCategory: PinType.Object, ContainerType: EPinContainerType.None } type &&
        (property.Flags.HasFlag(EPropertyFlags.InstancedReference) ||
         type.PinSubCategoryObject is { } path && (path.EndsWith("Component", StringComparison.Ordinal) || path.EndsWith("Component_C", StringComparison.Ordinal)));
}
