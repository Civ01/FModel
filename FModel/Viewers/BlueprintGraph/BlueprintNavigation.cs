using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using CUE4Parse.FileProvider.Objects;
using CUE4Parse.FileProvider.Vfs;
using CUE4Parse.UE4.Assets.Exports;
using CUE4Parse.UE4.Objects.UObject;
using FModel.Viewers.Tables;
using Serilog;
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

/// <summary>The Blueprints whose graph runs when a function of an interface is called.</summary>
/// <param name="Files">Those that have the function, by name.</param>
/// <param name="Without">How many implement the interface but leave this function out: calling it does nothing there.</param>
/// <param name="Unread">Blueprints that use the interface but weren't looked at: unreadable, or no time left.</param>
public sealed record InterfaceImplementers(IReadOnlyList<GameFile> Files, int Without, int Unread);

/// <summary>Finds the graph or node where a node's function is defined, as a double-click in the Unreal Editor does.</summary>
public static class BlueprintNavigation
{
    /// <summary>
    /// Calls lead to the class that declares the function, Bind Event to the bound event, and an event or function that overrides a parent's to that
    /// one. A variable with RepNotify leads to its OnRep function. An event or function that implements an interface's leads to the interface. Null for everything else.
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
            case K2Node_VariableGet { Property: { RepNotifyFunction: { } notify } property }:
                return Link(property.Owner, notify);
            case K2Node_VariableSet { Property: { RepNotifyFunction: { } notify } property }:
                return Link(property.Owner, notify);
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
            case K2Node_FunctionEntry entry when document?.ImplementedFunctions.TryGetValue(entry.FunctionName, out var ofInterface) == true:
                return Link(ofInterface, entry.FunctionName);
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

    /// <summary>
    /// Looks for the Blueprints that implement a Blueprint interface. They all import it, so only its referencers are read (1 to 27 in The Isle).
    /// Null if that isn't known: games with .pak files only don't have such a list, and reading every package would take too long.
    /// </summary>
    /// <param name="budget">Stops reading after this time; what's left is counted in <see cref="InterfaceImplementers.Unread"/>.</param>
    public static InterfaceImplementers Implementers(AbstractVfsFileProvider provider, GameFile interfaceFile, UClass type, string function, TimeSpan budget)
    {
        var index = provider.GetPackageRefIndex();
        if (!PackageRefIndex.TryGetPackageId(interfaceFile, out var id) || !index.Contains(id)) return null;

        var watch = Stopwatch.StartNew();
        var path = type.GetPathName();
        var files = new List<GameFile>();
        int without = 0, unread = 0;
        foreach (var referencer in index.GetReferencers(id))
        {
            if (!index.TryGetFile(referencer, out var file)) continue;
            if (watch.Elapsed > budget)
            {
                unread++;
                continue;
            }

            try
            {
                if (BlueprintMembers.ClassOf(provider.LoadPackage(file)) is not { } candidate || !Implements(candidate, path)) continue;
                if (candidate.FuncMap?.Keys.Any(name => Same(name.Text, function)) == true) files.Add(file);
                else without++;
            }
            catch (Exception e)
            {
                Log.Warning(e, "Blueprint graph: couldn't check whether {File} implements {Interface}", file.Path, path);
                unread++;
            }
        }
        files.Sort((a, b) => string.Compare(a.NameWithoutExtension, b.NameWithoutExtension, StringComparison.OrdinalIgnoreCase));
        return new InterfaceImplementers(files, without, unread);
    }

    /// <summary>Whether the class itself implements an interface; one that only inherits it from its parent doesn't.</summary>
    private static bool Implements(UClass type, string interfacePath) => type.Interfaces?.Any(i => Same(i.Class?.ResolvedObject?.GetPathName(), interfacePath)) == true;

    private static bool Same(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase); // as the engine compares names
}
