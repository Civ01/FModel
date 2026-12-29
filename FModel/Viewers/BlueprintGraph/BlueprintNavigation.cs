using System;
using System.Linq;
using CUE4Parse.UE4.Assets.Exports;
using CUE4Parse.UE4.Objects.UObject;
using UEBlueprintGraphViewer;
using UEBlueprintGraphViewer.Nodes;

namespace FModel.Viewers.BlueprintGraph;

/// <summary>What a node uses: a function or event, and the class to look for it in (then in its parents).</summary>
/// <param name="ClassPath">Null if the class isn't known.</param>
public sealed record BlueprintLink(string ClassPath, string Function)
{
    public bool IsCpp => ClassPath?.StartsWith("/Script/", StringComparison.Ordinal) == true;
    /// <summary>Might lead to a graph. Whether there is one shows only once the Blueprint is loaded.</summary>
    public bool IsBlueprint => ClassPath != null && !IsCpp;
}

/// <summary>Finds the graph or node where a node's function is defined, as a double-click in the Unreal Editor does.</summary>
public static class BlueprintNavigation
{
    /// <summary>
    /// Calls lead to the class that declares the function, Bind Event to the bound event, and an event or function that overrides a parent's to that
    /// one. Null for everything else.
    /// </summary>
    public static BlueprintLink LinkOf(BPNode node, BlueprintDocument document)
    {
        switch (node)
        {
            case K2Node_CallFunction call:
                return Link(call.DeclaringClass ?? call.OuterName, call.FunctionName);
            case K2Node_PromotableOperator op:
                return Link(op.DeclaringClass ?? op.OuterName, op.FunctionName);
            case K2Node_AsyncTask task:
                return Link(task.DeclaringClass, task.FactoryFunction);
            case K2Node_AddDelegate or K2Node_RemoveDelegate:
                // Connected: another object's function (Create Event), or the event comes from elsewhere and which one it is isn't known.
                return node.Input.Find(p => p.PinName == "Event") switch
                {
                    { IsConnected: true } bound => bound.LinkedTo[0].ParentNode is K2Node_CreateDelegate create ? LinkOf(create, document) : null,
                    { Value.Length: > 0 } bound when document != null => Link(document.ClassPath, bound.Value),
                    _ => null,
                };
            case K2Node_CreateDelegate create:
                return Link(create.ObjectPin.PinType.PinSubCategoryObject, create.FunctionName);
            case K2Node_FunctionEntry entry when document?.OverriddenFunctions.TryGetValue(entry.FunctionName, out var parent) == true:
                return parent.LastIndexOf(':') is > 0 and var end ? Link(parent[..end], parent[(end + 1)..]) : null;
            default:
                return null;
        }

        static BlueprintLink Link(string path, string function)
        {
            if (string.IsNullOrEmpty(function)) return null;
            path = string.IsNullOrEmpty(path) ? null : BlueprintClipboardExporter.NormalizePath(path);
            return new BlueprintLink(path?.StartsWith('/') == true ? path : null, function);
        }
    }

    public static bool IsOwn(BlueprintLink link, BlueprintDocument document) =>
        link.ClassPath != null && document?.ClassPath != null && link.ClassPath.Equals(BlueprintClipboardExporter.NormalizePath(document.ClassPath), StringComparison.OrdinalIgnoreCase);

    /// <summary>The page that shows a function or event; null if this Blueprint doesn't have it.</summary>
    public static BlueprintPage PageOf(BlueprintDocument document, string function) =>
        document.Pages.FirstOrDefault(p => p.Kind == BlueprintPageKind.Function && Same(p.Name, function)) ??
        (document.Events.Any(e => Same(e, function)) ? document.Pages.FirstOrDefault(p => p.Kind == BlueprintPageKind.EventGraph) : null);

    /// <summary>The node a function or event starts with.</summary>
    public static BPNode NodeOf(BPGraph graph, string function) => graph.Nodes.OfType<K2Node_FunctionEntry>().FirstOrDefault(n => Same(n.FunctionName, function));

    /// <summary>The Blueprint class that has a function, from <paramref name="type"/> upwards. Null if it's C++'s or a parent can't be loaded.</summary>
    public static UClass Declaring(UStruct type, string function)
    {
        for (var depth = 0; type is UClass and not UScriptClass && depth < 64; depth++)
        {
            var current = (UClass) type;
            if (current.FuncMap?.Keys.Any(name => Same(name.Text, function)) == true) return current;
            type = current.SuperStruct is { IsNull: false } super ? super.Load<UStruct>() : null;
        }
        return null;
    }

    private static bool Same(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase); // as the engine compares names
}
