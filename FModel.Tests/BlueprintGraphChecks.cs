using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using CUE4Parse.UE4.Assets;
using CUE4Parse.UE4.Kismet;
using CUE4Parse.UE4.Objects.UObject;
using FModel.Viewers.BlueprintGraph;
using UEBlueprintGraphViewer.Nodes;
using static UEBlueprintGraphViewer.Engine.EngineBPData;

namespace FModel.Tests;

/// <summary>
/// What has to be true of any decompiled Blueprint, for the tests with real games and samples: "no exception" doesn't mean that nothing is missing.
/// Each line returned is a failure.
/// </summary>
internal static partial class BlueprintGraphChecks
{
    /// <summary>The only warnings that aren't the decompiler's fault: something isn't in the archives or the mappings. Any other means lost content.</summary>
    private static readonly string[] MissingData = ["Variables of classes that aren't in the archives", "A call target ("];

    public static IEnumerable<string> OfPage(BlueprintDocument document, BlueprintPage page, BlueprintPageResult result)
    {
        if (result.Error != null)
        {
            yield return result.Error;
            yield break;
        }
        foreach (var problem in result.Problems)
            if (problem.IsCritical || !MissingData.Any(m => problem.Message.StartsWith(m, StringComparison.Ordinal)) && !(problem.Message.StartsWith("Function ") && problem.Message.Contains(" not found in ")))
                yield return problem.ToReport(5);

        foreach (var node in result.Graph.Nodes)
        {
            var execs = node.Output.Where(p => p.PinType.PinCategory == PinType.exec).ToList();
            if (node is not K2Node_Timeline && execs.Any(p => p.LinkedTo.Any(l => l.ParentNode == node))) yield return $"{Name(node)} leads to itself";
            if (execs.Any(p => p.LinkedTo.Count > 1)) yield return $"{Name(node)} has an exec output with several wires";
            if (node.Output.Any(p => p.LinkedTo.Distinct().Count() < p.LinkedTo.Count)) yield return $"{Name(node)} has the same wire twice";
            if (node is not K2Node_Timeline && node.ExecPin is { LinkedTo.Count: 0 }) yield return $"nothing leads to {Name(node)}";
            if (node.ExecPin == null && execs.Count == 0 && node.Output.Count > 0 && node.Output.All(p => p.LinkedTo.Count == 0)) yield return $"nothing reads {Name(node)}";
            if (node.Pure && node.Output.SelectMany(p => p.LinkedTo).Any(l => l.ParentNode.X <= node.X)) yield return $"{Name(node)} isn't left of everything that uses it";
        }
        foreach (var copies in result.Graph.Nodes.Where(n => n.Pure && n.Output.Any(p => p.Variable != null)).GroupBy(n => n.Output.First(p => p.Variable != null).Variable).Where(g => g.Count() > 1))
            yield return $"{Name(copies.First())} is there {copies.Count()} times";
        // Getters and casts can be left over from what became one node.
        foreach (var node in result.Graph.Unused.Where(n => n is not (K2Node_VariableGet or K2Node_DynamicCast or K2Node_MakeArray { Input.Count: 0 })))
            yield return $"left out: {Name(node)}";

        if (page.Kind != BlueprintPageKind.EventGraph) yield break;
        var shown = result.Graph.Nodes.OfType<K2Node_FunctionEntry>().Select(n => n.FunctionName).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var names = result.Graph.Nodes.Select(n => n.Name).ToHashSet();
        foreach (var name in document.Asset.SortedEvents.Select(e => e.Name))
            if (!shown.Contains(name) && !AsyncEvent().IsMatch(name) && // part of the async node it belongs to
                !document.Asset.Timelines.Any(t => t.UpdateFunctionName == name || t.FinishedFunctionName == name) &&
                !document.Asset.InputEvents.Any(i => i.FunctionName == name && names.Contains(i.Name))) // Pressed and Released are one node
                yield return $"no node for the event {name}";
    }

    /// <summary>Functions with bytecode that aren't in the document; without one, there must not be any.</summary>
    public static IEnumerable<string> OfPackage(IPackage package, BlueprintDocument document)
    {
        for (var i = 0; i < package.ExportsLazy.Length; i++)
        {
            if (package.ResolvePackageIndex(new FPackageIndex(package, i + 1))?.Class?.Name.Text != "Function" || package.ExportsLazy[i].Value is not UFunction function) continue;
            var script = function.ScriptBytecode;
            if (script is not { Length: > 0 }) continue;
            if (script[^1] is not EX_EndOfScript) yield return $"the bytecode of {function.Name} is cut off";
            if (document == null ? script.Length > 3 // "Computed Jump, Return, End": the event graph of a Blueprint without events
                : function != document.Asset.UbergraphFunction && !function.FunctionFlags.HasFlag(EFunctionFlags.FUNC_Delegate) && !document.Asset.SortedEvents.Contains(function) && !document.Asset.Functions.Contains(function))
                yield return $"{function.Name} isn't shown anywhere";
        }
    }

    private static string Name(BPNode node) => $"{node.NodeType} \"{node.Name}\" @{node.StatementIndex}";

    [GeneratedRegex("_[0-9A-F]{32}$")]
    private static partial Regex AsyncEvent();
}
