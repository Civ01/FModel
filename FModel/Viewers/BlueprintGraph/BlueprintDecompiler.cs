using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using CUE4Parse.MappingsProvider;
using CUE4Parse.UE4.Assets;
using CUE4Parse.UE4.IO;
using CUE4Parse.UE4.IO.Objects;
using CUE4Parse.UE4.Objects.UObject;
using Serilog;
using UEBlueprintGraphViewer;
using UEBlueprintGraphViewer.Assets;
using UEBlueprintGraphViewer.Decompiler;
using UEBlueprintGraphViewer.Nodes;
using BpSettings = UEBlueprintGraphViewer.Settings;

namespace FModel.Viewers.BlueprintGraph;

public enum BlueprintPageKind { EventGraph, Function }

/// <summary>One graph of a Blueprint: the event graph (ubergraph) or a function.</summary>
public sealed record BlueprintPage(string Name, BlueprintPageKind Kind, UFunction Function)
{
    public override string ToString() => Kind == BlueprintPageKind.EventGraph ? "Event Graph" : Name;
}

/// <summary>A Blueprint opened for graph decompilation: its class and graph pages.</summary>
public sealed class BlueprintDocument
{
    public required Asset Asset { get; init; }
    public required string ClassName { get; init; }
    public required IReadOnlyList<BlueprintPage> Pages { get; init; }

    /// <summary>Package name, e.g. <c>/Game/Characters/BP_Hero</c>.</summary>
    public string PackagePath { get; init; }

    /// <summary>
    /// For each of the Blueprint's functions and events that overrides a parent's, the parent function's path
    /// (<c>/Script/Engine.Actor:ReceiveBeginPlay</c>). Absent = defined here (custom event / new function).
    /// </summary>
    public IReadOnlyDictionary<string, string> OverriddenFunctions { get; init; } = new Dictionary<string, string>();

    /// <summary>
    /// For those that override a parent Blueprint's override: where the function comes from in the end (<c>/Script/Engine.Actor:ReceiveBeginPlay</c>).
    /// </summary>
    public IReadOnlyDictionary<string, string> OriginalFunctions { get; init; } = new Dictionary<string, string>();

    /// <summary>
    /// The Blueprint interface each function or event belongs to that this Blueprint implements (<c>/Game/BPI_Door.BPI_Door_C</c>). Not those of C++ interfaces.
    /// </summary>
    public IReadOnlyDictionary<string, string> ImplementedFunctions { get; init; } = new Dictionary<string, string>();

    /// <summary>Functions that are events: shown in the event graph instead of on a page of their own.</summary>
    public IReadOnlyCollection<string> Events { get; init; } = [];

    /// <summary>Path of the Blueprint's own class, as decompiled nodes name it.</summary>
    public string ClassPath { get; init; }

    /// <summary>Settings for copying nodes of <paramref name="page"/> to the editor's clipboard format.</summary>
    /// <param name="jmap">Used to walk native parent classes, so calls to inherited functions on self are recognised.</param>
    public BlueprintClipboardContext ClipboardContext(BlueprintPage page, BlueprintClipboardFormat format, JmapData jmap = null)
    {
        var selfClasses = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (Asset?.GeneratedClass != null) selfClasses.Add(Asset.GeneratedClass.GetPathName());
        var parent = Asset?.SuperStruct;
        for (var guard = 0; !string.IsNullOrEmpty(parent) && parent != "None" && guard < 64; guard++)
        {
            if (!selfClasses.Add(parent)) break;
            parent = jmap?.GetObjectData(parent)?.SuperStruct?.Name;
        }

        return new BlueprintClipboardContext
        {
            PackagePath = PackagePath ?? $"/Game/{ClassName}",
            GraphName = page.Kind == BlueprintPageKind.EventGraph ? "EventGraph" : page.Name,
            Format = format,
            OverriddenFunction = name => OverriddenFunctions.GetValueOrDefault(name) ?? (ImplementedFunctions.TryGetValue(name, out var ofInterface) ? $"{ofInterface}:{name}" : null),
            IsAbilityTask = path => IsA(path, "/Script/GameplayAbilities.AbilityTask"),
            SelfClasses = selfClasses,
        };

        bool IsA(string path, string type)
        {
            for (var guard = 0; !string.IsNullOrEmpty(path) && path != "None" && guard < 64; guard++)
            {
                if (path == type) return true;
                path = jmap?.GetObjectData(path)?.SuperStruct?.Name;
            }
            return false;
        }
    }
}

/// <param name="Detail">What helps to track the problem down (leftover variables and where they're used, stack trace); null if nothing more is known.</param>
public sealed record BlueprintProblem(string Message, bool IsCritical, string Detail = null)
{
    public override string ToString() => (IsCritical ? "error: " : "warning: ") + Message;

    /// <summary>Message with its detail lines (at most <paramref name="maxLines"/>) indented below, for the log and for copying.</summary>
    public string ToReport(int maxLines = 60)
    {
        if (Detail == null) return ToString();
        var lines = Detail.Split('\n');
        var text = $"{this}\n    {string.Join("\n    ", lines.Take(maxLines))}";
        return lines.Length > maxLines ? $"{text}\n    … and {lines.Length - maxLines} more" : text;
    }

    /// <summary>Splits a decompiler message: the first line is the message, the rest the detail.</summary>
    public static BlueprintProblem Parse(string text, bool isCritical)
    {
        var lines = (text ?? "").Split('\n').Select(l => l.TrimEnd()).Where(l => l.Length > 0).ToList();
        return new BlueprintProblem(lines.FirstOrDefault() ?? "", isCritical, lines.Count > 1 ? string.Join("\n", lines.Skip(1)) : null);
    }
}

/// <summary>Outcome of decompiling one page. <see cref="Graph"/> may be set even with critical problems (partial graph).</summary>
public sealed class BlueprintPageResult
{
    public BPGraph Graph { get; init; }
    public IReadOnlyList<BlueprintProblem> Problems { get; init; } = [];
    /// <summary>Set when the decompiler threw, timed out or the page couldn't be decompiled at all.</summary>
    public string Error { get; init; }
    public Exception Exception { get; init; }
    public TimeSpan DecompileTime { get; init; }
    public TimeSpan LayoutTime { get; init; }

    public bool HasCritical => Error != null || Problems.Any(p => p.IsCritical);
}

/// <summary>Thrown by <see cref="BlueprintDecompiler"/> for expected, user-facing failures (not a bug).</summary>
public class BlueprintGraphException(string message, Exception inner = null) : Exception(message, inner);

/// <summary>There's nothing to decompile: not a Blueprint, or one without a graph. Everything else is a failure.</summary>
public sealed class NoBlueprintGraphException(string message) : BlueprintGraphException(message);

/// <summary>
/// Runs UEBlueprintGraphViewer's decompiler for FModel. Every call is isolated so a bad Blueprint can't take FModel
/// down: it runs on its own thread with a large stack (the decompiler and layout recurse), under a time limit, and
/// any exception becomes an error result. A stack overflow is the one failure .NET can't catch, which is why the
/// stack is large.
/// <para>
/// The decompiler reads global settings (<see cref="BpSettings.Instance"/>: macros, layout flags), so calls are
/// serialized. jmap data (engine function signatures, required) is parsed once per file and cached.
/// </para>
/// </summary>
public static class BlueprintDecompiler
{
    public const int StackSize = 256 * 1024 * 1024;
    public static readonly TimeSpan DefaultTimeout = TimeSpan.FromSeconds(30);

    private static readonly object Gate = new();
    private static bool _macrosLoaded;
    private static (string Path, DateTime Stamp, JmapData Data) _jmap;
    private static (TypeMappings Mappings, IoGlobalData ScriptObjects, JmapData Data) _classData;

    /// <summary>True for a mappings file the decompiler can use (.jmap or .jmap.gz).</summary>
    public static bool IsJmapPath(string path) =>
        !string.IsNullOrEmpty(path) &&
        (path.EndsWith(".jmap", StringComparison.OrdinalIgnoreCase) || path.EndsWith(".jmap.gz", StringComparison.OrdinalIgnoreCase));

    /// <summary>Parses (or returns the cached) jmap. Throws <see cref="BlueprintGraphException"/> with a readable message.</summary>
    public static JmapData GetJmap(string path, out TimeSpan loadTime)
    {
        loadTime = TimeSpan.Zero;
        if (!IsJmapPath(path))
            throw new BlueprintGraphException("The Blueprint graph needs a .jmap as the mappings file (Settings → mappings, local file).");
        if (!File.Exists(path))
            throw new BlueprintGraphException($"Mappings file not found: {path}");

        var stamp = File.GetLastWriteTimeUtc(path);
        lock (Gate)
        {
            if (_jmap.Data != null && string.Equals(_jmap.Path, path, StringComparison.OrdinalIgnoreCase) && _jmap.Stamp == stamp)
                return _jmap.Data;
        }

        var timer = Stopwatch.StartNew();
        var data = Isolated(() => new JmapData(path), DefaultTimeout * 4, out var error, out var exception);
        if (data == null)
            throw new BlueprintGraphException($"Couldn't read the jmap ({error})", exception);
        loadTime = timer.Elapsed;

        lock (Gate) _jmap = (path, stamp, data);
        return data;
    }

    /// <summary>
    /// What's known about C++ classes: the .jmap if the mappings file is one, else what the loaded mappings have (members, but no functions).
    /// </summary>
    /// <param name="scriptObjects">The game's list of C++ objects, for their full paths; null if it has none (.pak only).</param>
    public static JmapData GetClassData(string mappingPath, TypeMappings mappings, IoGlobalData scriptObjects, out TimeSpan loadTime)
    {
        if (IsJmapPath(mappingPath)) return GetJmap(mappingPath, out loadTime);

        loadTime = TimeSpan.Zero;
        lock (Gate)
            if (_classData.Data != null && ReferenceEquals(_classData.Mappings, mappings) && ReferenceEquals(_classData.ScriptObjects, scriptObjects)) return _classData.Data;

        var timer = Stopwatch.StartNew();
        var data = Isolated(() => new JmapData(mappings, ScriptPaths(scriptObjects).GetValueOrDefault), DefaultTimeout, out var error, out var exception);
        if (data == null) throw new BlueprintGraphException($"Couldn't use the mappings ({error})", exception);
        loadTime = timer.Elapsed;
        lock (Gate) _classData = (mappings, scriptObjects, data);
        return data;
    }

    /// <summary>"Actor" → "/Script/Engine.Actor", for the names that only one module has.</summary>
    private static Dictionary<string, string> ScriptPaths(IoGlobalData scriptObjects)
    {
        var paths = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        // Every game has these, and pin colors depend on them.
        foreach (var name in (string[]) ["Vector", "Vector2D", "Vector4", "Rotator", "Quat", "Transform", "LinearColor", "Color", "Guid", "DateTime", "Timespan"]) paths[name] = $"/Script/CoreUObject.{name}";
        if (scriptObjects == null) return paths;

        var entries = scriptObjects.ScriptObjectEntriesMap;
        var found = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var entry in entries.Values)
        {
            // Objects right in a module: classes, structs and enums. Functions are in their class.
            if (!entries.TryGetValue(entry.OuterIndex, out var module) || !module.OuterIndex.IsNull) continue;
            var name = NameOf(entry);
            found[name] = found.ContainsKey(name) ? null : $"{NameOf(module)}.{name}";
        }
        foreach (var (name, path) in found)
            if (path != null) paths[name] = path;
        return paths;

        string NameOf(FScriptObjectEntry entry) => new FName(entry.ObjectName, scriptObjects.GlobalNameMap).Text;
    }

    /// <summary>Opens <paramref name="package"/> as a Blueprint. Throws <see cref="BlueprintGraphException"/> if it isn't one or fails.</summary>
    public static BlueprintDocument Open(IPackage package, string fileName)
    {
        var document = Isolated(() =>
        {
            lock (Gate)
            {
                EnsureMacros();
                var asset = new Asset(package, fileName);
                if (!asset.IsBP) return null;

                var pages = new List<BlueprintPage>();
                if (asset.SortedEvents.Count > 0)
                    pages.Add(new BlueprintPage("EventGraph", BlueprintPageKind.EventGraph, asset.SortedEvents[0]));
                pages.AddRange(asset.Functions
                    .OrderBy(f => f.Name, StringComparer.OrdinalIgnoreCase)
                    .Select(f => new BlueprintPage(f.Name, BlueprintPageKind.Function, f)));

                // Cooked functions keep the function they override as their super struct; custom events have none.
                var overridden = new Dictionary<string, string>();
                var originals = new Dictionary<string, string>();
                foreach (var function in asset.SortedEvents.Concat(asset.Functions))
                {
                    if (function?.SuperStruct?.ResolvedObject is not { } super) continue;
                    var path = super.GetPathName();
                    if (overridden.TryAdd(function.Name, path) && OriginalOf(super) is { } original && original != path) originals[function.Name] = original;
                }

                var implemented = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                foreach (var (function, path) in InterfaceFunctions(asset.GeneratedClass))
                    if (!overridden.ContainsKey(function)) implemented.TryAdd(function, path);

                return new BlueprintDocument
                {
                    Asset = asset,
                    ClassName = asset.GeneratedClass?.Name ?? fileName,
                    Pages = pages,
                    PackagePath = package.Name,
                    OverriddenFunctions = overridden,
                    OriginalFunctions = originals,
                    ImplementedFunctions = implemented,
                    Events = asset.SortedEvents.Select(e => e.Name).ToHashSet(StringComparer.OrdinalIgnoreCase),
                    ClassPath = asset.GeneratedClass?.GetPathName(),
                };
            }
        }, DefaultTimeout, out var error, out var exception);

        if (exception != null || error != null)
            throw new BlueprintGraphException($"Couldn't read the Blueprint ({error})", exception);
        if (document == null)
            throw new NoBlueprintGraphException("This package has no Blueprint class (BlueprintGeneratedClass) to decompile.");
        if (document.Pages.Count == 0)
            throw new NoBlueprintGraphException("This Blueprint has no event graph or functions with bytecode.");
        return document;
    }

    /// <summary>The functions of the Blueprint interfaces a class implements. One that can't be read is left out: only hover text and Go to Definition miss it.</summary>
    private static IEnumerable<(string Function, string Interface)> InterfaceFunctions(UClass type)
    {
        foreach (var implemented in type?.Interfaces ?? [])
        {
            UClass loaded = null;
            string path = null;
            try
            {
                path = implemented.Class?.ResolvedObject?.GetPathName();
                if (path?.StartsWith("/Script/", StringComparison.Ordinal) == false) loaded = implemented.Class.Load<UClass>();
            }
            catch (Exception e)
            {
                Log.Warning(e, "Blueprint graph: couldn't read the interface {Interface}", path);
            }
            foreach (var function in loaded?.FuncMap?.Keys ?? Enumerable.Empty<FName>()) yield return (function.Text, path);
        }
    }

    /// <summary>Follows overrides through parent Blueprints to the function they all come from. Null if a parent can't be read: only hover text misses it.</summary>
    private static string OriginalOf(ResolvedObject function)
    {
        try
        {
            for (var depth = 0; depth < 64; depth++)
            {
                var path = function.GetPathName();
                if (path.StartsWith("/Script/", StringComparison.Ordinal) || function.Load() is not UFunction { SuperStruct.ResolvedObject: { } super }) return path;
                function = super;
            }
        }
        catch (Exception e)
        {
            Serilog.Log.Warning(e, "Blueprint graph: couldn't follow the parents of {Function}", function.Name.Text);
        }
        return null;
    }

    /// <summary>Decompiles and lays out one page. Never throws: failures come back as <see cref="BlueprintPageResult.Error"/>.</summary>
    public static BlueprintPageResult Decompile(BlueprintDocument document, BlueprintPage page, JmapData jmap, TimeSpan? timeout = null)
    {
        TimeSpan decompileTime = default, layoutTime = default;
        List<BlueprintProblem> problems = [];

        var graph = Isolated(() =>
        {
            lock (Gate)
            {
                EnsureMacros();
                var game = new GameSettings { Jmap = jmap };
                var timer = Stopwatch.StartNew();
                var decompiler = new FunctionDecompiler(document.Asset, game, page.Function);
                var result = decompiler.Decompile(null);
                decompileTime = timer.Elapsed;
                problems = result.Problems.Select(p => BlueprintProblem.Parse(p.Message, p.IsCritical)).ToList();

                foreach (var local in decompiler.Graph.Nodes.OfType<K2Node_TemporaryVariable>())
                    local.Name = LocalVariableTitle(local);

                timer.Restart();
                decompiler.Graph.LayoutNodesMsagl(null); // the built-in layout while Settings.IsMSAGL is off
                layoutTime = timer.Elapsed;
                return decompiler.Graph;
            }
        }, timeout ?? DefaultTimeout, out var error, out var exception);

        return new BlueprintPageResult
        {
            Graph = graph,
            Problems = problems,
            Error = error,
            Exception = exception,
            DecompileTime = decompileTime,
            LayoutTime = layoutTime,
        };
    }

    /// <summary>"Local Integer (Loop Counter)": the editor's title, and in brackets what it shows as a comment above the node.</summary>
    internal static string LocalVariableTitle(K2Node_TemporaryVariable node) =>
        $"Local {BlueprintGraphTooltips.TypeName(node.VarPin.PinType)}{(node.Comment.Length > 0 ? $" ({node.Comment})" : "")}";

    private static void EnsureMacros()
    {
        if (_macrosLoaded) return;
        BpSettings.Instance.IsMSAGL = false;
        BpSettings.LoadEmbeddedMacros(BpSettings.Instance);
        _macrosLoaded = true;
    }

    /// <summary>
    /// Runs <paramref name="work"/> on a dedicated background thread with <see cref="StackSize"/> and waits up to
    /// <paramref name="timeout"/>. Returns default with <paramref name="error"/> set on exception or timeout. A timed-out
    /// thread can't be aborted; it's left to finish in the background (it holds <see cref="Gate"/> until then).
    /// </summary>
    internal static T Isolated<T>(Func<T> work, TimeSpan timeout, out string error, out Exception exception)
    {
        T result = default;
        Exception caught = null;
        var thread = new Thread(() =>
        {
            try { result = work(); }
            catch (Exception e) { caught = e; }
        }, StackSize)
        {
            IsBackground = true,
            Name = "BlueprintGraph",
            CurrentCulture = CultureInfo.InvariantCulture, // numbers in graphs and copied text have a decimal point, whatever Windows uses
        };
        thread.Start();

        if (!thread.Join(timeout))
        {
            error = $"timed out after {timeout.TotalSeconds:0} s";
            exception = null;
            return default;
        }

        exception = caught;
        error = caught == null ? null : $"{caught.GetType().Name}: {FirstLine(caught.Message)}";
        return caught == null ? result : default;
    }

    private static string FirstLine(string message)
    {
        if (string.IsNullOrEmpty(message)) return string.Empty;
        var end = message.IndexOfAny(['\r', '\n']);
        return end < 0 ? message : message[..end];
    }
}
