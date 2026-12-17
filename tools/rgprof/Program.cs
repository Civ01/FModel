// Headless ref-graph profiler (see ENVIRONMENT.md, "Profiling harnesses").
// Usage: dotnet run -c Release -- <paks dir> <EGame> <aes key or -> <mode> [args]
//   survey                      index stats and the most-referenced packages
//   types <n>                   n package-header reads (asset type pass), timed
//   cycles [names...]           circular-reference statistics (SCC + per-root closures)
//   direct                      direct circular check for every package
//   <path part> Dir:depth[:maxNodes[:r]] ...   build + layout + scene for one root; ":r" = radial layout
using System;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using CUE4Parse.Encryption.Aes;
using CUE4Parse.FileProvider;
using CUE4Parse.FileProvider.Vfs;
using CUE4Parse.UE4.IO.Objects;
using CUE4Parse.UE4.Objects.Core.Misc;
using CUE4Parse.UE4.Versions;
using FModel.Viewers.RefGraph;

var dir = args[0];
var game = Enum.Parse<EGame>(args[1]);
var aes = args.Length > 2 && args[2] != "-" ? args[2] : null;
var mode = args.Length > 3 ? args[3] : "survey";

var sw = Stopwatch.StartNew();
var provider = new DefaultFileProvider(dir, System.IO.SearchOption.TopDirectoryOnly, new VersionContainer(game));
provider.Initialize();
if (aes != null) provider.SubmitKey(new FGuid(), new FAesKey(aes));
provider.Mount();
Console.WriteLine($"mounted {provider.MountedVfs.Count} vfs, {provider.Files.Count} files in {sw.ElapsedMilliseconds} ms");

sw.Restart();
var index = provider.GetPackageRefIndex();
Console.WriteLine($"index: {index.PackageCount} packages in {sw.ElapsedMilliseconds} ms");
var source = new PackageRefIndexSource(index);

var packages = provider.FilesById.ToList();
if (mode == "survey")
{
    var byRefs = packages.Select(p => (p.Value.Path, Refs: index.GetReferencers(p.Key).Count, Deps: index.GetDependencies(p.Key).Count)).OrderByDescending(x => x.Refs).ToList();
    Console.WriteLine("top referenced:"); foreach (var x in byRefs.Take(8)) Console.WriteLine($"  {x.Refs,6} refs {x.Deps,4} deps  {x.Path}");
    var near100 = byRefs.Where(x => x.Refs is >= 90 and <= 130).Take(5).ToList();
    Console.WriteLine("~100 refs:"); foreach (var x in near100) Console.WriteLine($"  {x.Refs,6} refs {x.Deps,4} deps  {x.Path}");
    return;
}

if (mode == "direct")
{
    var t = Stopwatch.StartNew();
    var res = packages.Select(p => (p.Value.Path, Count: CircularReferences.Find(source, p.Key, CircularMode.Direct).Count)).ToList();
    Console.WriteLine($"direct check for all {res.Count} packages: {t.ElapsedMilliseconds} ms ({t.Elapsed.TotalMilliseconds * 1000 / res.Count:F1} us each); packages with any: {res.Count(r => r.Count > 0)}");
    foreach (var r in res.OrderByDescending(r => r.Count).Take(6)) Console.WriteLine($"  {r.Count,4}  {r.Path}");
    return;
}

if (mode == "cycles")
{
    // Dense ids for the whole index.
    var t0 = Stopwatch.StartNew();
    var ids = packages.Select(p => p.Key).Distinct().ToList();
    var idx = new System.Collections.Generic.Dictionary<FPackageId, int>(ids.Count);
    for (var i = 0; i < ids.Count; i++) idx[ids[i]] = i;
    var adj = new int[ids.Count][];
    long edges = 0;
    for (var i = 0; i < ids.Count; i++)
    {
        adj[i] = index.GetDependencies(ids[i]).Where(idx.ContainsKey).Select(d => idx[d]).ToArray();
        edges += adj[i].Length;
    }
    var mapMs = t0.ElapsedMilliseconds;

    // A) one Tarjan SCC pass over the whole index (iterative).
    t0.Restart();
    int n = ids.Count, counter = 0, compCount = 0;
    var order = new int[n]; var low = new int[n]; var comp = new int[n];
    Array.Fill(order, -1);
    var onStack = new bool[n]; var stack = new System.Collections.Generic.Stack<int>();
    var call = new System.Collections.Generic.Stack<(int v, int i)>();
    for (var s0 = 0; s0 < n; s0++)
    {
        if (order[s0] >= 0) continue;
        call.Push((s0, 0)); order[s0] = low[s0] = counter++; stack.Push(s0); onStack[s0] = true;
        while (call.Count > 0)
        {
            var (v, i) = call.Pop();
            if (i < adj[v].Length)
            {
                call.Push((v, i + 1));
                var w = adj[v][i];
                if (order[w] < 0) { order[w] = low[w] = counter++; stack.Push(w); onStack[w] = true; call.Push((w, 0)); }
                else if (onStack[w]) low[v] = Math.Min(low[v], order[w]);
                continue;
            }
            if (low[v] == order[v])
            {
                int w; do { w = stack.Pop(); onStack[w] = false; comp[w] = compCount; } while (w != v);
                compCount++;
            }
            if (call.Count > 0) { var parent = call.Peek().v; low[parent] = Math.Min(low[parent], low[v]); }
        }
    }
    var tarjanMs = t0.ElapsedMilliseconds;
    var sizes = new int[compCount]; foreach (var c in comp) sizes[c]++;
    var cyclic = sizes.Where(x => x > 1).ToList();
    Console.WriteLine($"{n} packages, {edges} edges; id map {mapMs} ms, Tarjan {tarjanMs} ms");
    Console.WriteLine($"cyclic SCCs: {cyclic.Count}, packages in cycles: {cyclic.Sum()} ({100.0 * cyclic.Sum() / n:F1}%), largest SCC: {cyclic.DefaultIfEmpty(0).Max()}");
    Console.WriteLine("largest 5: " + string.Join(", ", cyclic.OrderByDescending(x => x).Take(5)));

    // B) per-root: forward closure ∩ backward closure (what a lazy, no-precompute version would do).
    var radj = new System.Collections.Generic.List<int>[n];
    for (var i = 0; i < n; i++) radj[i] = new();
    for (var i = 0; i < n; i++) foreach (var d in adj[i]) radj[d].Add(i);
    var rnd = new Random(1);
    var sample = Enumerable.Range(0, 300).Select(_ => rnd.Next(n)).ToList();
    foreach (var name in args.Skip(4)) { var k = ids.FindIndex(id => index.TryGetFile(id, out var f) && f.NameWithoutExtension == name); if (k >= 0) sample.Insert(0, k); }
    var mark = new int[n]; var stamp = 0; var times = new System.Collections.Generic.List<double>();
    var q = new System.Collections.Generic.Queue<int>();
    int Closure(int root, System.Func<int, System.Collections.Generic.IEnumerable<int>> next, int tag)
    {
        var count = 0; q.Clear(); q.Enqueue(root); mark[root] = tag;
        while (q.Count > 0) { var v = q.Dequeue(); count++; foreach (var w in next(v)) if (mark[w] != tag) { mark[w] = tag; q.Enqueue(w); } }
        return count;
    }
    var fwdMark = new bool[n];
    foreach (var (r, k) in sample.Select((r, k) => (r, k)))
    {
        var t = Stopwatch.StartNew();
        stamp++; var f = Closure(r, v => adj[v], stamp);
        for (var i = 0; i < n; i++) fwdMark[i] = mark[i] == stamp;
        stamp++; var b = 0; var both = 0; q.Clear(); q.Enqueue(r); mark[r] = stamp;
        while (q.Count > 0) { var v = q.Dequeue(); b++; if (fwdMark[v]) both++; foreach (var w in radj[v]) if (mark[w] != stamp) { mark[w] = stamp; q.Enqueue(w); } }
        t.Stop(); times.Add(t.Elapsed.TotalMilliseconds);
        if (k < args.Length - 4 || k < 0) Console.WriteLine($"  {(index.TryGetFile(ids[r], out var file) ? file.NameWithoutExtension : "?")}: forward {f}, backward {b}, circular with root {both - 1}, SCC says {sizes[comp[r]] - 1}, {t.Elapsed.TotalMilliseconds:F1} ms");
    }
    times.Sort();
    Console.WriteLine($"per-root closures (incl. an O(n) mark copy): median {times[times.Count / 2]:F1} ms, p95 {times[(int)(times.Count * 0.95)]:F1} ms, max {times[^1]:F1} ms");
    return;
}

if (mode == "types")
{
    var sample = packages.Where((_, i) => i % 97 == 0).Take(int.Parse(args[4])).ToList();
    var t = Stopwatch.StartNew();
    int ok = 0, failed = 0;
    foreach (var (id, file) in sample)
    {
        try
        {
            var pkg = provider.LoadPackage(file);
            var mainIndex = pkg.GetExportIndex(file.NameWithoutExtension, StringComparison.OrdinalIgnoreCase);
            if (mainIndex < 0) mainIndex = 0;
            var cls = new CUE4Parse.UE4.Objects.UObject.FPackageIndex(pkg, mainIndex + 1).ResolvedObject?.Class?.Name.Text;
            if (cls != null) ok++; else { if (failed++ < 2) Console.WriteLine($"  {file.Path}: class null, exports={pkg.ExportMapLength}"); }
        }
        catch (Exception ex) { if (failed++ < 2) Console.WriteLine($"  {file.Path}: {ex.GetType().Name}: {ex.Message.Split((char)10)[0]}"); }
    }
    Console.WriteLine($"type pass: {sample.Count} headers in {t.ElapsedMilliseconds} ms ({t.Elapsed.TotalMilliseconds / sample.Count:F2} ms each), ok={ok} failed={failed}");
    return;
}

// mode = path to profile; args[4..] = directions/depths
var target = packages.First(p => p.Value.Path.Contains(mode, StringComparison.OrdinalIgnoreCase));
Console.WriteLine($"root: {target.Value.Path}  refs={index.GetReferencers(target.Key).Count} deps={index.GetDependencies(target.Key).Count}");
foreach (var spec in args.Skip(4))
{
    var parts = spec.Split(':');
    var direction = Enum.Parse<RefDirection>(parts[0]);
    var depth = int.Parse(parts[1]);
    var cts = new CancellationTokenSource(TimeSpan.FromSeconds(int.Parse(parts.Length > 2 ? parts[2] : "60")));
    sw.Restart();
    var graph = RefGraphBuilder.Build(source, target.Key, target.Value.Path, direction, depth, cancellationToken: cts.Token);
    var buildMs = sw.ElapsedMilliseconds;
    sw.Restart();
    try
    {
        var radial = parts.Length > 3 && parts[3] == "r";
        if (radial) RefGraphRadialLayout.Apply(graph, n => RefGraphScene.MeasureNodeWidth(n), cts.Token);
        else RefGraphLayout.Apply(graph, n => RefGraphScene.MeasureNodeWidth(n), cts.Token);
        var layoutMs = sw.ElapsedMilliseconds;
        sw.Restart();
        var scene = new RefGraphScene(graph);
        var sceneMs = sw.ElapsedMilliseconds;
        var size = new SkiaSharp.SKSize(1600, 500);
        var view = new FModel.Viewers.Core.ViewTransform { Plot = scene.GetPlotRect(size) };
        view.Fit(scene.GetContentBounds()!.Value, true, scene.MaxScale);
        using var surface = SkiaSharp.SKSurface.Create(new SkiaSharp.SKImageInfo(1600, 500));
        scene.Render(surface.Canvas, size, view, FModel.Viewers.Core.ViewerTheme.Dark); // warm-up
        sw.Restart();
        for (var i = 0; i < 5; i++) scene.Render(surface.Canvas, size, view, FModel.Viewers.Core.ViewerTheme.Dark);
        var fitFrame = sw.ElapsedMilliseconds / 5.0;
        var root = graph.Root;
        scene.UpdateHover(view.ToScreen(root.X + 5, root.Y + 5), view);
        sw.Restart();
        for (var i = 0; i < 5; i++) scene.Render(surface.Canvas, size, view, FModel.Viewers.Core.ViewerTheme.Dark);
        var hoverFrame = sw.ElapsedMilliseconds / 5.0;
        using (var img = surface.Snapshot()) using (var data = img.Encode(SkiaSharp.SKEncodedImageFormat.Png, 90))
            System.IO.File.WriteAllBytes($"/tmp/rg-{direction}-{depth}{(radial ? "-r" : "")}.png", data.ToArray());
        Console.WriteLine($"{direction} d{depth}{(radial ? " radial" : "")}: {graph.Nodes.Count} nodes {graph.Edges.Count} edges truncated={graph.Truncated} | build {buildMs} ms | layout {layoutMs} ms | scene {sceneMs} ms | frame fit {fitFrame:F0} ms, hover {hoverFrame:F0} ms");
    }
    catch (OperationCanceledException)
    {
        Console.WriteLine($"{direction} d{depth}: {graph.Nodes.Count} nodes {graph.Edges.Count} edges truncated={graph.Truncated} | build {buildMs} ms | layout TIMED OUT after {sw.ElapsedMilliseconds} ms");
    }
}
