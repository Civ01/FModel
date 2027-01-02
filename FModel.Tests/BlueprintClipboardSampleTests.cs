using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using CUE4Parse.FileProvider;
using CUE4Parse.MappingsProvider.Jmap;
using CUE4Parse.UE4.Versions;
using FModel.Viewers.BlueprintGraph;
using Xunit;

namespace FModel.Tests;

/// <summary>
/// Clipboard text as the editor writes it, parsed into nodes and pins (enough to compare our export with it).
/// </summary>
internal sealed class ClipNode
{
    public string Class;
    public string Name;
    public readonly Dictionary<string, string> Props = new();
    public readonly List<Dictionary<string, string>> Pins = [];

    public string Key
    {
        get
        {
            // Its function's name ends in a number that can change when it's cooked.
            if (Props.TryGetValue("AnimationPropertyName", out var animation)) return $"{Class}|{animation} {Props.GetValueOrDefault("Action", "Started")}";
            // "E" and "Ctrl E".
            if (Props.TryGetValue("InputKey", out var key)) return $"{Class}|{string.Concat(new[] { "bControl", "bAlt", "bShift", "bCommand" }.Where(Props.ContainsKey))} {key}";
            foreach (var p in new[] { "FunctionReference", "VariableReference", "CustomFunctionName", "EventReference", "MacroGraphReference", "TargetType", "StructType", "Enum", "DelegateReference", "TimelineName", "ComponentPropertyName", "InputAction", "InputAxisName" })
                if (Props.TryGetValue(p, out var v)) return $"{(p == "FunctionReference" && IsCall ? "call" : Class)}|{p}={ClipText.Normalize(v)}";
            return Class;
        }
    }

    /// <summary>One function can be any of these: in UE5 a new "+" is a promotable operator, one from a 4.27 graph stays what it was.</summary>
    private bool IsCall => Class[(Class.LastIndexOf('.') + 1)..] is "K2Node_CallFunction" or "K2Node_CommutativeAssociativeBinaryOperator" or "K2Node_PromotableOperator";

    public Dictionary<string, string> Pin(string name) => Pins.FirstOrDefault(p => string.Equals(p.GetValueOrDefault("PinName", ""), name, StringComparison.OrdinalIgnoreCase)); // FNames ignore case
}

internal static class ClipText
{
    public static List<ClipNode> Parse(string text)
    {
        var nodes = new List<ClipNode>();
        ClipNode current = null;
        foreach (var raw in text.Replace("\r\n", "\n").Split('\n'))
        {
            var line = raw.TrimEnd();
            if (line.StartsWith("Begin Object ", StringComparison.Ordinal))
            {
                current = new ClipNode
                {
                    Class = Between(line, "Class=", " "),
                    Name = Between(line, "Name=\"", "\""),
                };
                nodes.Add(current);
            }
            else if (line == "End Object") current = null;
            else if (current != null && line.TrimStart().StartsWith("CustomProperties Pin (", StringComparison.Ordinal))
            {
                var body = line.TrimStart()["CustomProperties Pin ".Length..];
                current.Pins.Add(Fields(body[1..^1]));
            }
            else if (current != null && line.Contains('='))
            {
                var t = line.Trim();
                var eq = t.IndexOf('=');
                current.Props[t[..eq]] = t[(eq + 1)..];
            }
        }
        return nodes;
    }

    /// <summary>The decompiled graph as text: one node per block with its pins, values and links (debugging aid).</summary>
    internal static string DumpGraph(IReadOnlyList<UEBlueprintGraphViewer.Nodes.BPNode> nodes)
    {
        var index = nodes.Select((n, i) => (n, i)).ToDictionary(x => x.n, x => x.i);
        var sb = new StringBuilder();
        foreach (var (node, i) in nodes.Select((n, i) => (n, i)))
        {
            sb.AppendLine($"[{i}] {node.NodeType} \"{node.Name}\"");
            foreach (var (pins, dir) in new[] { (node.Input, "in "), (node.Output, "out") })
            foreach (var pin in pins.Where(p => p != null))
            {
                var links = string.Join(", ", pin.LinkedTo.Where(l => l?.ParentNode != null && index.ContainsKey(l.ParentNode)).Select(l => $"[{index[l.ParentNode]}].{l.PinName}"));
                sb.AppendLine($"    {dir} {pin.PinName} : {pin.PinType.PinCategory}{(string.IsNullOrEmpty(pin.Value) ? "" : $" = {pin.Value}")}{(links.Length > 0 ? $" -> {links}" : "")}");
            }
        }
        return sb.ToString();
    }

    private static string Between(string s, string a, string b)
    {
        var i = s.IndexOf(a, StringComparison.Ordinal);
        if (i < 0) return null;
        i += a.Length;
        var j = s.IndexOf(b, i, StringComparison.Ordinal);
        return j < 0 ? s[i..] : s[i..j];
    }

    /// <summary>Splits "a=1,b=(x,y),c="q,r"," at top-level commas.</summary>
    public static Dictionary<string, string> Fields(string body)
    {
        var result = new Dictionary<string, string>();
        var depth = 0;
        var quoted = false;
        var start = 0;
        for (var i = 0; i <= body.Length; i++)
        {
            var c = i < body.Length ? body[i] : ',';
            if (quoted)
            {
                if (c == '\\') i++;
                else if (c == '"') quoted = false;
                continue;
            }
            switch (c)
            {
                case '"': quoted = true; break;
                case '(': depth++; break;
                case ')': depth--; break;
                case ',' when depth == 0:
                    var part = body[start..i];
                    start = i + 1;
                    if (part.Length == 0) break;
                    var eq = part.IndexOf('=');
                    if (eq > 0) result[part[..eq]] = part[(eq + 1)..];
                    break;
            }
        }
        return result;
    }

    /// <summary>Drops MemberGuid (the editor's ids) so references compare by name.</summary>
    public static string Normalize(string v) => System.Text.RegularExpressions.Regex.Replace(v, @",?MemberGuid=[0-9A-F]{32}", "");

    public static List<(string Node, string Pin)> Links(Dictionary<string, string> pin, ClipNode owner, List<ClipNode> all)
    {
        if (!pin.TryGetValue("LinkedTo", out var v)) return [];
        var list = new List<(string, string)>();
        foreach (var link in v.Trim('(', ')').Split(',', StringSplitOptions.RemoveEmptyEntries))
        {
            var parts = link.Split(' ');
            var other = all.FirstOrDefault(n => n.Name == parts[0]);
            var otherPin = other?.Pins.FirstOrDefault(p => p.GetValueOrDefault("PinId") == parts[1]);
            list.Add((parts[0], otherPin?.GetValueOrDefault("PinName") ?? "?"));
        }
        return list;
    }
}

/// <summary>
/// Compares our export of a cooked test Blueprint with the editor's own Ctrl+C text of the same graphs.
/// Opt-in: BPSAMPLES = folder with &lt;version&gt;/Paks and &lt;version&gt;/NN_name.txt, BPSAMPLES_VERSION (default 5.6),
/// BPSAMPLES_JMAP = a jmap of the same engine version, the folder in BPSAMPLES_FOLDER (default /Game/Mods/UEGraphExport).
/// Writes a report to TestResults/bp-samples/report-&lt;version&gt;.txt; it doesn't fail on differences (it measures them).
/// </summary>
public class BlueprintClipboardSampleTests(ITestOutputHelper output)
{
    private static readonly HashSet<string> IgnoredNodeProps = ["NodePosX", "NodePosY", "NodeGuid", "ExportPath", "bCommentBubblePinned", "NodeComment", "bCommentBubbleVisible"];
    private static readonly HashSet<string> IgnoredPinFields = ["PinId", "LinkedTo", "PersistentGuid"];

    /// <summary>
    /// For the samples v22. Matched nodes, differences in properties and pins (mostly tooltips and defaults that the editor fills in again), missing links. Not one may
    /// get worse; when one gets better, put the new number here.
    /// </summary>
    private static readonly Dictionary<string, (int Matched, int Differences, int MissingLinks)> Expected = new()
    {
        ["4.27"] = (607, 3871, 87), ["5.6"] = (618, 3351, 85), ["5.8"] = (264, 1437, 49),
    };

    [Fact]
    public void ExportMatchesEditorSamples()
    {
        var root = Environment.GetEnvironmentVariable("BPSAMPLES");
        var jmapPath = Environment.GetEnvironmentVariable("BPSAMPLES_JMAP");
        if (string.IsNullOrEmpty(root) || string.IsNullOrEmpty(jmapPath)) Assert.Skip("Set BPSAMPLES and BPSAMPLES_JMAP.");
        var version = Environment.GetEnvironmentVariable("BPSAMPLES_VERSION") ?? "5.6";
        var folder = Environment.GetEnvironmentVariable("BPSAMPLES_FOLDER") ?? "/Game/Mods/UEGraphExport";
        var game = Enum.Parse<EGame>("GAME_UE" + version.Replace('.', '_'));
        var dir = Path.Combine(root, version);

        var provider = new DefaultFileProvider(Path.Combine(dir, "Paks"), SearchOption.TopDirectoryOnly, new VersionContainer(game));
        provider.MappingsContainer = new JmapTypeMappingsProvider(jmapPath);
        provider.Initialize();
        provider.SubmitKey(new CUE4Parse.UE4.Objects.Core.Misc.FGuid(), new CUE4Parse.Encryption.Aes.FAesKey(new byte[32]));
        provider.Mount();
        provider.ReadScriptData = true;

        var jmap = BlueprintDecompiler.GetJmap(jmapPath, out _);
        var documents = new[] { "Actor", "Actor2", "Actor3", "Widget", "Widget2", "GA_Test" }.Where(name => version != "5.8" || name == "Actor").Select(name => (Name: name, File: provider.Files.Values.FirstOrDefault(f => f.Extension == "uasset" && ("/" + f.PathWithoutExtension).EndsWith($"{folder["/Game".Length..]}/{name}", StringComparison.OrdinalIgnoreCase))))
            .Where(d => d.File != null).Select(d => (d.Name, Document: BlueprintDecompiler.Open(provider.LoadPackage(d.File), d.Name))).ToList(); // 5.8 only has the first
        Assert.NotEmpty(documents);

        var report = new StringBuilder();
        var outDir = Path.Combine(AppContext.BaseDirectory, "TestResults", "bp-samples", version);
        Directory.CreateDirectory(outDir);
        var ours = new List<ClipNode>();
        var wrong = new List<string>();
        foreach (var (asset, document) in documents)
        foreach (var page in document.Pages)
        {
            var graph = asset == "Actor" ? page.Name : $"{asset}.{page.Name}";
            var result = BlueprintDecompiler.Decompile(document, page, jmap);
            wrong.AddRange(BlueprintGraphChecks.OfPage(document, page, result).Select(line => $"{graph}: {line}"));
            if (result.Error != null) { report.AppendLine($"page {graph}: ERROR {result.Error}"); continue; }
            var clip = BlueprintClipboardExporter.Export(result.Graph.Nodes, document.ClipboardContext(page, new BlueprintClipboardFormat(game), jmap));
            File.WriteAllText(Path.Combine(outDir, $"ours.{graph}.txt"), clip.Text);
            if (Environment.GetEnvironmentVariable("BPSAMPLES_DUMPGRAPH") == "1")
                File.WriteAllText(Path.Combine(outDir, $"graph.{graph}.txt"), ClipText.DumpGraph(result.Graph.Nodes));
            foreach (var bound in result.Graph.Nodes.OfType<UEBlueprintGraphViewer.Nodes.K2Node_ComponentBoundEvent>())
                report.AppendLine($"bound event {bound.Name}: component {bound.ComponentName} ({bound.ComponentClass ?? "class unknown"}), delegate {bound.DelegateName} on {bound.DelegateOwnerClass ?? "?"}, signature {bound.SignatureOuter}:{bound.SignatureFunction}");
            report.AppendLine($"page {graph}: {result.Graph.Nodes.Count} nodes, exported {clip.NodeCount}, skipped [{string.Join(", ", clip.Skipped)}]; problems: {string.Join(" | ", result.Problems.Select(p => p.Message))}");
            var parsed = ClipText.Parse(clip.Text);
            foreach (var n in parsed) n.Name = $"{asset}:{page.Name}/{n.Name}";
            // links were written with page-local names
            foreach (var n in parsed)
            foreach (var pin in n.Pins)
                if (pin.TryGetValue("LinkedTo", out var l))
                    pin["LinkedTo"] = "(" + string.Join(",", l.Trim('(', ')').Split(',', StringSplitOptions.RemoveEmptyEntries).Select(x => $"{asset}:{page.Name}/{x}")) + ",)";
            ours.AddRange(parsed);
        }

        var totals = new Dictionary<string, int>();
        var examples = new Dictionary<string, string>();
        int sampleNodes = 0, matched = 0;
        foreach (var sampleFile in Directory.GetFiles(dir, "*.txt").OrderBy(f => f))
        {
            var sample = ClipText.Parse(File.ReadAllText(sampleFile));
            if (sample.Count == 0) continue;
            var number = Path.GetFileName(sampleFile)[..2];
            var from = sampleFile.EndsWith("_56.txt", StringComparison.Ordinal) ? "Widget2:" : number == "14" || sampleFile.EndsWith("24_interface_calls.txt", StringComparison.Ordinal) ? "Widget:" : number == "22" ? "GA_Test:" : number is "31" or "32" or "33" ? "Actor2:" : number is "34" or "35" or "36" ? "Actor3:" : "Actor:"; // which Blueprint the graph is of
            var pairs = Pair(sample, ours.Where(n => n.Name.StartsWith(from, StringComparison.Ordinal)).ToList());
            sampleNodes += sample.Count;
            matched += pairs.Count;
            report.AppendLine();
            report.AppendLine($"== {Path.GetFileName(sampleFile)}: {pairs.Count}/{sample.Count} nodes matched");
            foreach (var s in sample.Where(s => !pairs.ContainsKey(s)))
            {
                report.AppendLine($"   MISSING {s.Key}");
                Count($"missing node {s.Class}", s.Key);
            }

            foreach (var (s, o) in pairs)
            {
                if (s.Class != o.Class) Diff("class differs", $"{s.Key}: want {s.Class} got {o.Class}");
                foreach (var (k, v) in s.Props)
                {
                    if (IgnoredNodeProps.Contains(k)) continue;
                    var ov = o.Props.GetValueOrDefault(k);
                    if (ov == null) Diff($"{s.Class}: missing prop {k}", $"{k}={v}");
                    else if (ClipText.Normalize(ov) != ClipText.Normalize(v)) Diff($"{s.Class}: prop {k} differs", $"want {v}\n      got  {ov}");
                }
                foreach (var k in o.Props.Keys.Where(k => !s.Props.ContainsKey(k) && !IgnoredNodeProps.Contains(k)))
                    Diff($"{s.Class}: extra prop {k}", $"{k}={o.Props[k]}");

                foreach (var sp in s.Pins)
                {
                    var name = sp.GetValueOrDefault("PinName", "");
                    var op = o.Pin(name);
                    if (op == null) { Diff($"{s.Class}: missing pin", $"{name} ({sp.GetValueOrDefault("PinType.PinCategory")}) — ours: {string.Join(", ", o.Pins.Select(p => p.GetValueOrDefault("PinName", "")))}"); continue; }
                    foreach (var (k, v) in sp)
                    {
                        if (IgnoredPinFields.Contains(k)) continue;
                        var ov = op.GetValueOrDefault(k);
                        if (ov == null) Diff($"pin field {k} missing", $"{s.Class}.{name}: {k}={v}");
                        else if (ClipText.Normalize(ov) != ClipText.Normalize(v)) Diff($"pin field {k} differs", $"{s.Class}.{name}: want {v} got {ov}");
                    }
                    foreach (var k in op.Keys.Where(k => !sp.ContainsKey(k) && !IgnoredPinFields.Contains(k)))
                        Diff($"pin field {k} extra", $"{s.Class}.{name}: {k}={op[k]}");

                    // Links: compare by (paired node, pin name).
                    var want = ClipText.Links(sp, s, sample).Select(l => (sample.FirstOrDefault(n => n.Name == l.Node), l.Pin)).Where(l => l.Item1 != null).ToList();
                    var got = ClipText.Links(op, o, ours).Select(l => (ours.FirstOrDefault(n => n.Name == l.Node), l.Pin)).ToList();
                    foreach (var (wn, wp) in want)
                    {
                        if (!pairs.TryGetValue(wn, out var on)) continue; // other end not matched: counted already
                        if (got.Any(g => g.Item1 == on && string.Equals(g.Item2, wp, StringComparison.OrdinalIgnoreCase))) continue;
                        Diff("link missing", $"{s.Class}.{name} → {wn.Class}.{wp}");
                        if (sp.GetValueOrDefault("Direction") != null) report.AppendLine($"   LINK missing {s.Name}.{name} → {wn.Name}.{wp}");
                    }
                }
                foreach (var op in o.Pins.Where(op => s.Pin(op.GetValueOrDefault("PinName", "")) == null))
                    Diff($"{s.Class}: extra pin", op.GetValueOrDefault("PinName", ""));
            }
        }

        report.AppendLine();
        report.AppendLine($"TOTAL: {matched}/{sampleNodes} sample nodes matched");
        foreach (var (k, n) in totals.OrderByDescending(t => t.Value))
            report.AppendLine($"{n,5}  {k}\n      e.g. {examples[k]}");
        var reportPath = Path.Combine(outDir, "report.txt");
        File.WriteAllText(reportPath, report.ToString());
        var score = (Matched: matched, Differences: totals.Values.Sum(), MissingLinks: totals.GetValueOrDefault("link missing"));
        output.WriteLine($"{matched}/{sampleNodes} matched, {score.Differences} differences, {score.MissingLinks} missing links; report: {reportPath}");
        foreach (var line in wrong) output.WriteLine($"WRONG {line.ReplaceLineEndings(" ")}");
        Assert.Empty(wrong);
        if (Expected.TryGetValue(version, out var expected))
            Assert.True(score.Matched >= expected.Matched && score.Differences <= expected.Differences && score.MissingLinks <= expected.MissingLinks, $"worse than before: {score}, was {expected}");
        return;

        void Count(string k, string example)
        {
            totals[k] = totals.GetValueOrDefault(k) + 1;
            examples.TryAdd(k, example);
        }
        void Diff(string k, string example) => Count(k, example);
    }

    /// <summary>
    /// Pairs editor nodes with ours: unique keys first, then by following links (same pin name → same neighbor class),
    /// then leftovers with the same key in order.
    /// </summary>
    private static Dictionary<ClipNode, ClipNode> Pair(List<ClipNode> sample, List<ClipNode> ours)
    {
        var pairs = new Dictionary<ClipNode, ClipNode>();
        var used = new HashSet<ClipNode>();
        var oursByKey = ours.GroupBy(n => n.Key).ToDictionary(g => g.Key, g => g.ToList());
        var sampleByKey = sample.GroupBy(n => n.Key).ToDictionary(g => g.Key, g => g.ToList());

        foreach (var (key, list) in sampleByKey)
            if (list.Count == 1 && oursByKey.TryGetValue(key, out var o) && o.Count == 1 && key != list[0].Class)
                Add(list[0], o[0]);

        var changed = true;
        while (changed)
        {
            changed = false;
            foreach (var (s, o) in pairs.ToList())
            foreach (var sp in s.Pins)
            {
                var op = o.Pin(sp.GetValueOrDefault("PinName", ""));
                if (op == null) continue;
                var sl = ClipText.Links(sp, s, sample).Select(l => sample.First(n => n.Name == l.Node)).Where(n => !pairs.ContainsKey(n)).ToList();
                var ol = ClipText.Links(op, o, ours).Select(l => ours.FirstOrDefault(n => n.Name == l.Node)).Where(n => n != null && !used.Contains(n)).ToList();
                foreach (var sn in sl)
                {
                    var match = ol.FirstOrDefault(on => on.Key == sn.Key) ?? ol.FirstOrDefault(on => on.Class == sn.Class);
                    if (match == null) continue;
                    Add(sn, match);
                    ol.Remove(match);
                    changed = true;
                }
            }
        }

        // Leftovers: same key, preferring nodes in a connected graph that already has paired nodes.
        var component = Components(ours);
        var live = pairs.Values.Select(n => component[n]).ToHashSet();
        foreach (var s in sample.Where(s => !pairs.ContainsKey(s)))
            if (oursByKey.TryGetValue(s.Key, out var list) &&
                (list.FirstOrDefault(n => !used.Contains(n) && live.Contains(component[n])) ?? (live.Count == 0 ? list.FirstOrDefault(n => !used.Contains(n)) : null)) is { } o)
                Add(s, o);
        return pairs;

        static Dictionary<ClipNode, int> Components(List<ClipNode> nodes)
        {
            var id = new Dictionary<ClipNode, int>();
            var byName = nodes.ToDictionary(n => n.Name);
            var next = 0;
            foreach (var start in nodes)
            {
                if (id.ContainsKey(start)) continue;
                var stack = new Stack<ClipNode>([start]);
                id[start] = next;
                while (stack.Count > 0)
                {
                    var n = stack.Pop();
                    foreach (var pin in n.Pins)
                    foreach (var (other, _) in ClipText.Links(pin, n, nodes))
                        if (byName.TryGetValue(other, out var o) && id.TryAdd(o, next)) stack.Push(o);
                }
                next++;
            }
            // links are written on both pins, so one direction is enough
            return id;
        }

        void Add(ClipNode s, ClipNode o)
        {
            pairs[s] = o;
            used.Add(o);
        }
    }
}
