using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using CUE4Parse.UE4.IO.Objects;
using FModel.Viewers.Core;
using FModel.Viewers.RefGraph;
using SkiaSharp;
using Xunit;

namespace FModel.Tests;

/// <summary>In-memory package graph: "A imports B" edges plus which packages are mounted.</summary>
internal sealed class FakeRefSource : IPackageRefSource
{
    private readonly Dictionary<FPackageId, List<FPackageId>> _deps = new();
    private readonly Dictionary<FPackageId, List<FPackageId>> _refs = new();
    private readonly Dictionary<FPackageId, string> _paths = new();

    public static FPackageId Id(string name) => FPackageId.FromName("/Game/" + name);

    public FakeRefSource Package(string name, string directory = "Game/Content/Test")
    {
        _paths[Id(name)] = $"{directory}/{name}.uasset";
        return this;
    }

    public FakeRefSource Imports(string from, params string[] to)
    {
        foreach (var target in to)
        {
            Get(_deps, Id(from)).Add(Id(target));
            Get(_refs, Id(target)).Add(Id(from));
        }
        return this;
    }

    private static List<FPackageId> Get(Dictionary<FPackageId, List<FPackageId>> map, FPackageId id) =>
        map.TryGetValue(id, out var list) ? list : map[id] = new List<FPackageId>();

    public IReadOnlyList<FPackageId> GetDependencies(FPackageId id) => _deps.TryGetValue(id, out var d) ? d : [];
    public IReadOnlyList<FPackageId> GetReferencers(FPackageId id) => _refs.TryGetValue(id, out var r) ? r : [];
    public bool TryGetPath(FPackageId id, out string path) => _paths.TryGetValue(id, out path);
    public string PathOf(string name) => _paths[Id(name)];

    private readonly Dictionary<FPackageId, int> _copies = new();
    public int GetCopyCount(FPackageId id) => _copies.GetValueOrDefault(id, 1);
    public FakeRefSource Copies(string name, int count)
    {
        _copies[Id(name)] = count;
        return this;
    }
}

public class RefGraphTests
{
    // Level → BP_Hero → (M_Hero → T_Hero, SK_Hero) ; BP_Enemy → M_Hero ; BP_Hero → /Engine thing not mounted
    private static FakeRefSource Sample()
    {
        var s = new FakeRefSource();
        foreach (var n in new[] { "Map_Level", "BP_Hero", "BP_Enemy", "M_Hero", "T_Hero", "SK_Hero", "WBP_Hud" }) s.Package(n);
        s.Imports("Map_Level", "BP_Hero", "BP_Enemy");
        s.Imports("BP_Hero", "M_Hero", "SK_Hero", "NotMounted");
        s.Imports("BP_Enemy", "M_Hero");
        s.Imports("M_Hero", "T_Hero");
        s.Imports("WBP_Hud", "BP_Hero");
        return s;
    }

    private static RefGraphModel Build(FakeRefSource s, string root, RefDirection direction, int depth, int maxNodes = 2000) =>
        RefGraphBuilder.Build(s, FakeRefSource.Id(root), s.PathOf(root), direction, depth, maxNodes);

    private static string[] Names(RefGraphModel g) => g.Nodes.Select(n => n.Name).OrderBy(x => x).ToArray();

    [Fact]
    public void Dependencies_Depth1_AreDirectImportsOnly()
    {
        var g = Build(Sample(), "BP_Hero", RefDirection.Dependencies, 1);
        Assert.Equal(["BP_Hero", "M_Hero", "SK_Hero"], Names(g));
        Assert.All(g.Edges, e => Assert.Equal("BP_Hero", e.From.Name));
    }

    [Fact]
    public void Referencers_Depth1_MatchFindReferences()
    {
        var g = Build(Sample(), "BP_Hero", RefDirection.Referencers, 1);
        Assert.Equal(["BP_Hero", "Map_Level", "WBP_Hud"], Names(g));
        Assert.All(g.Edges, e => Assert.Equal("BP_Hero", e.To.Name)); // edges still point importer → imported
    }

    [Fact]
    public void Both_Depth2_GoesBothWays()
    {
        // Each side walks one direction only: BP_Enemy merely shares M_Hero, so it isn't part of BP_Hero's graph.
        var g = Build(Sample(), "BP_Hero", RefDirection.Both, 2);
        Assert.Equal(["BP_Hero", "M_Hero", "Map_Level", "SK_Hero", "T_Hero", "WBP_Hud"], Names(g));
    }

    [Fact]
    public void UnmountedImports_AreCountedNotDrawn()
    {
        var g = Build(Sample(), "BP_Hero", RefDirection.Dependencies, 1);
        Assert.Equal(1, g.Root.UnresolvedCount);
        Assert.DoesNotContain(g.Nodes, n => n.Name == "NotMounted");
    }

    [Fact]
    public void FrontierNodes_ReportHiddenNeighbours()
    {
        var g = Build(Sample(), "BP_Hero", RefDirection.Dependencies, 1);
        g.TryGetNode(FakeRefSource.Id("M_Hero"), out var material);
        Assert.Equal(1, material.HiddenDependencies); // T_Hero beyond depth
        Assert.Equal(1, material.HiddenReferencers);  // BP_Enemy not on the dependency side
        Assert.Equal(2, g.Root.HiddenReferencers);    // Map_Level, WBP_Hud
    }

    [Fact]
    public void NodeCap_TruncatesTheGraph()
    {
        var s = new FakeRefSource().Package("Hub");
        var targets = Enumerable.Range(0, 50).Select(i => $"T_{i}").ToArray();
        foreach (var t in targets) s.Package(t);
        s.Imports("Hub", targets);

        var g = Build(s, "Hub", RefDirection.Dependencies, 1, maxNodes: 10);
        Assert.True(g.Truncated);
        Assert.Equal(10, g.Nodes.Count);
        Assert.Equal(41, g.Root.HiddenDependencies);
    }

    [Fact]
    public void Cycles_Terminate()
    {
        var s = new FakeRefSource().Package("A").Package("B").Package("C");
        s.Imports("A", "B").Imports("B", "C").Imports("C", "A");
        var g = Build(s, "A", RefDirection.Both, 5);
        Assert.Equal(3, g.Nodes.Count);
        Assert.Equal(3, g.Edges.Count);
    }

    [Fact]
    public void Expand_AddsOneLevelForThatNode()
    {
        var s = Sample();
        var g = Build(s, "BP_Hero", RefDirection.Dependencies, 1);
        g.TryGetNode(FakeRefSource.Id("M_Hero"), out var material);
        var added = RefGraphBuilder.Expand(g, s, material, RefDirection.Both);
        Assert.Equal(2, added); // T_Hero (dependency) and BP_Enemy (referencer)
        Assert.Contains(g.Edges, e => e.From.Name == "BP_Enemy" && e.To.Name == "M_Hero");
        Assert.Equal(0, material.HiddenDependencies);
    }

    [Theory]
    [InlineData("T_Grass", AssetKind.Texture)]
    [InlineData("MI_Rock", AssetKind.MaterialInstance)]
    [InlineData("BP_Door", AssetKind.Blueprint)]
    [InlineData("WBP_Menu", AssetKind.WidgetBlueprint)]
    [InlineData("SM_Rock", AssetKind.StaticMesh)]
    [InlineData("Whatever", AssetKind.Other)]
    public void KindFromName(string name, AssetKind kind) => Assert.Equal(kind, AssetKinds.FromName(name, "Game/Content"));

    [Theory]
    [InlineData("Texture2D", AssetKind.Texture)]
    [InlineData("MaterialInstanceConstant", AssetKind.MaterialInstance)]
    [InlineData("WidgetBlueprintGeneratedClass", AssetKind.WidgetBlueprint)]
    [InlineData("BlueprintGeneratedClass", AssetKind.Blueprint)]
    [InlineData("SkeletalMesh", AssetKind.SkeletalMesh)]
    [InlineData("DataTable", AssetKind.Data)]
    [InlineData("World", AssetKind.Level)]
    public void KindFromClass(string className, AssetKind kind) => Assert.Equal(kind, AssetKinds.FromClass(className));

    [Fact]
    public void Layout_FlowsFromImporterToImported()
    {
        var g = Build(Sample(), "BP_Hero", RefDirection.Both, 3);
        RefGraphLayout.Apply(g, n => RefGraphScene.MeasureNodeWidth(n));

        Assert.All(g.Nodes, n => Assert.True(n.Width >= RefGraphScene.MinNodeWidth && n.Height > 0));
        Assert.True(g.Edges.Count(e => e.To.X > e.From.X) > g.Edges.Count / 2);

        // Forward edges leave room for a readable curve between columns.
        foreach (var e in g.Edges.Where(e => e.To.X > e.From.X))
            Assert.True(e.To.X - (e.From.X + e.From.Width) >= RefGraphLayout.LayerSeparation * 0.8f, $"{e.From.Name} → {e.To.Name} gap {e.To.X - (e.From.X + e.From.Width)}");

        // No overlapping cards.
        foreach (var a in g.Nodes)
        foreach (var b in g.Nodes.Where(b => b != a))
            Assert.False(SKRect.Create(a.X, a.Y, a.Width, a.Height).IntersectsWith(SKRect.Create(b.X, b.Y, b.Width, b.Height)), $"{a.Name} overlaps {b.Name}");
    }

    [Fact]
    public void Layout_LargeGraphFinishesQuickly()
    {
        var s = new FakeRefSource();
        var rnd = new Random(1);
        for (var i = 0; i < 1500; i++) s.Package($"P_{i}");
        for (var i = 1; i < 1500; i++) s.Imports($"P_{rnd.Next(0, i)}", $"P_{i}");

        var g = Build(s, "P_0", RefDirection.Dependencies, 5);
        var sw = System.Diagnostics.Stopwatch.StartNew();
        RefGraphLayout.Apply(g, n => RefGraphScene.MeasureNodeWidth(n));
        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(2), $"layout took {sw.Elapsed}");
    }

    [Fact]
    public void BigLayers_WrapIntoSubColumns()
    {
        var s = new FakeRefSource().Package("Hub");
        var targets = Enumerable.Range(0, 400).Select(i => $"T_{i}").ToArray();
        foreach (var t in targets) s.Package(t);
        s.Imports("Hub", targets);

        var g = Build(s, "Hub", RefDirection.Dependencies, 1);
        RefGraphLayout.Apply(g, n => RefGraphScene.MeasureNodeWidth(n));
        var layer = g.Nodes.Where(n => n.Layer == 1).ToList();
        var columns = layer.Select(n => n.X).Distinct().Count();
        var height = layer.Max(n => n.Y + n.Height) - layer.Min(n => n.Y);
        var width = layer.Max(n => n.X + n.Width) - layer.Min(n => n.X);

        Assert.True(columns > 1, "400-node layer should wrap");
        Assert.True(height < 400 * RefGraphLayout.NodeHeight / 3, $"wrapped layer is {height}px tall");
        Assert.InRange(width / height, 0.3, 3.5); // roughly square block
        Assert.True(layer.Min(n => n.X) > g.Root.X + g.Root.Width, "dependencies stay right of the root");
    }

    [Fact]
    public void PrimaryEdges_FormASpanningTree()
    {
        var g = Build(Sample(), "BP_Hero", RefDirection.Both, 3);
        Assert.Equal(g.Nodes.Count - 1, g.PrimaryEdgeCount);
        foreach (var node in g.Nodes.Where(n => !n.IsRoot))
            Assert.Single(g.Edges, e => e.IsPrimary && (e.From == node && e.To.Depth < node.Depth || e.To == node && e.From.Depth < node.Depth));
    }

    [Fact]
    public void DenseGraph_LaysOutQuickly()
    {
        // Shape of TheIsle's MI_Trim_Metal_003 (Referencers, depth 2): ~280 referencers, ~800 second-level
        // referencers, ~11,700 edges. MSAGL needed ~11 s for this.
        var s = new FakeRefSource().Package("Root");
        var rnd = new Random(7);
        var level1 = Enumerable.Range(0, 280).Select(i => $"SM_{i}").ToArray();
        var level2 = Enumerable.Range(0, 800).Select(i => $"BP_{i}").ToArray();
        foreach (var n in level1.Concat(level2)) s.Package(n);
        foreach (var n in level1) s.Imports(n, "Root");
        foreach (var n in level2) s.Imports(n, Enumerable.Range(0, 14).Select(_ => level1[rnd.Next(level1.Length)]).Distinct().ToArray());

        var g = Build(s, "Root", RefDirection.Referencers, 2);
        Assert.True(g.Edges.Count > 10000);
        var sw = System.Diagnostics.Stopwatch.StartNew();
        RefGraphLayout.Apply(g, n => RefGraphScene.MeasureNodeWidth(n));
        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(2), $"layout took {sw.Elapsed}");

        var scene = new RefGraphScene(g);
        Assert.True(scene.IsDense);
        Assert.False(scene.DrawsAllEdges);
        scene.ShowAllEdges = true;
        Assert.True(scene.DrawsAllEdges);
    }

    [Fact]
    public void TypeFilter_FindsMatches_AndTheWayToThem()
    {
        var g = Build(Sample(), "BP_Hero", RefDirection.Both, 2);
        RefNode Node(string name) => g.Nodes.Single(n => n.Name == name);
        foreach (var node in g.Nodes)
            node.ClassName = node.Name switch { "T_Hero" => "Texture2D", "M_Hero" => "Material", "WBP_Hud" => null, _ => "Other" };

        var filter = new RefGraphTypeFilter(g, "Texture2D");
        Assert.Equal([Node("T_Hero")], filter.Matches);
        Assert.Equal(["BP_Hero", "M_Hero"], filter.OnTheWay.Select(n => n.Name).Order());
        Assert.Equal(["BP_Hero>M_Hero", "M_Hero>T_Hero"], filter.Edges.Select(i => $"{g.Edges[i].From.Name}>{g.Edges[i].To.Name}").Order());
        Assert.Equal([("Material", 1), ("Other", 3), ("Texture2D", 1)], RefGraphTypeFilter.Classes(g)); // WBP_Hud isn't known yet

        // Referencers are found against the direction of their edges.
        Node("WBP_Hud").ClassName = "WidgetBlueprintGeneratedClass";
        filter = new RefGraphTypeFilter(g, "WidgetBlueprintGeneratedClass");
        Assert.Equal(["WBP_Hud>BP_Hero"], filter.Edges.Select(i => $"{g.Edges[i].From.Name}>{g.Edges[i].To.Name}"));
        Assert.Empty(new RefGraphTypeFilter(g, "Gone").Matches);
    }

    [Fact]
    public void HideFiltered_KeepsTheMatchesAndTheirConnection()
    {
        var g = Build(Sample(), "BP_Hero", RefDirection.Both, 2);
        foreach (var node in g.Nodes) node.ClassName = node.Name;
        RefGraphLayout.Apply(g, _ => 200);
        var before = g.Nodes.Select(n => (n.X, n.Y)).ToList();

        var only = RefGraphTypeFilter.Only(g, "T_Hero");
        Assert.Equal(["BP_Hero", "M_Hero", "T_Hero"], only.Nodes.Select(n => n.Name).Order());
        Assert.Equal(["BP_Hero>M_Hero", "M_Hero>T_Hero"], only.Edges.Where(e => e.IsPrimary).Select(e => $"{e.From.Name}>{e.To.Name}").Order());
        Assert.Equal("BP_Hero", only.Root.Name);
        Assert.All(only.Edges, e => Assert.True(only.Nodes.Contains(e.From) && only.Nodes.Contains(e.To)));

        // Laying it out leaves the graph on screen alone.
        RefGraphLayout.Apply(only, _ => 100);
        Assert.Equal(before, g.Nodes.Select(n => (n.X, n.Y)));
        Assert.Equal(200, g.Root.Width);

        // A selected node that is still there stays selected, a hidden one doesn't.
        var scene = new RefGraphScene(g);
        scene.SelectAll();
        scene.SetGraph(only);
        Assert.Equal(3, scene.SelectedCount);

        // Nothing of that class, or not known yet: the root alone.
        Assert.Equal([g.Root.Name], RefGraphTypeFilter.Only(g, "Gone").Nodes.Select(n => n.Name));
    }

    [Fact]
    public void TypeFilter_DimsTheRest_ButNotAroundThePointer()
    {
        var g = Build(Sample(), "BP_Hero", RefDirection.Dependencies, 2);
        foreach (var node in g.Nodes) (node.ClassName, node.Kind) = (node.Name, AssetKind.Texture);
        RefGraphLayout.Apply(g, _ => 200);
        var scene = new RefGraphScene(g) { TypeFilter = "T_Hero" };
        var size = new SKSize(1200, 700);
        var view = new ViewTransform { Plot = scene.GetPlotRect(size) };
        view.Fit(scene.GetContentBounds()!.Value, true, scene.MaxScale);
        using var bitmap = new SKBitmap(1200, 700);
        using var canvas = new SKCanvas(bitmap);
        // Brightness of the colored stripe on a card's left edge.
        int Stripe(string name)
        {
            var n = g.Nodes.Single(x => x.Name == name);
            return bitmap.GetPixel((int) view.ToScreenX(n.X + 2), (int) view.ToScreenY(n.Y + n.Height / 2)).Red;
        }
        scene.Render(canvas, size, view, ViewerTheme.Dark);
        Assert.True(Stripe("T_Hero") > Stripe("M_Hero") && Stripe("M_Hero") > Stripe("SK_Hero"));
        Assert.Equal(Stripe("T_Hero"), Stripe("BP_Hero")); // the root

        var root = g.Root;
        scene.UpdateHover(view.ToScreen(root.X + root.Width / 2, root.Y + root.Height / 2), view);
        scene.Render(canvas, size, view, ViewerTheme.Dark);
        Assert.Equal(Stripe("BP_Hero"), Stripe("SK_Hero"));
    }

    [Fact]
    public void Scene_RendersHitTestsAndHovers()
    {
        var g = Build(Sample(), "BP_Hero", RefDirection.Both, 2);
        RefGraphLayout.Apply(g, n => RefGraphScene.MeasureNodeWidth(n));
        var scene = new RefGraphScene(g);
        var viewport = new SKSize(1200, 600);
        var view = new ViewTransform { Plot = scene.GetPlotRect(viewport) };
        view.Fit(scene.GetContentBounds()!.Value, scene.UniformScale, scene.MaxScale);

        var root = g.Root;
        var center = view.ToScreen(root.X + root.Width / 2, root.Y + root.Height / 2);
        Assert.Same(root, scene.HitTest(center, view));
        Assert.Null(scene.HitTest(new SKPoint(2, 2), view));
        Assert.True(scene.UpdateHover(center, view));

        var png = SceneImageExporter.RenderPng(scene, view, viewport, ViewerTheme.Dark, SceneImageExporter.Area.Viewport);
        Assert.True(png.Length > 1000);
        var dir = Path.Combine(AppContext.BaseDirectory, "TestResults", "refgraph-renders");
        Directory.CreateDirectory(dir);
        File.WriteAllBytes(Path.Combine(dir, "sample.png"), png);

        // Hovered render, for eyeballing the highlight.
        using var surface = SKSurface.Create(new SKImageInfo(2400, 1200));
        surface.Canvas.Scale(2);
        scene.UpdateHover(center, view);
        scene.Render(surface.Canvas, viewport, view, ViewerTheme.Dark);
        using var image = surface.Snapshot();
        using var data = image.Encode(SKEncodedImageFormat.Png, 100);
        File.WriteAllBytes(Path.Combine(dir, "sample-hover.png"), data.ToArray());
    }

    [Fact]
    public void PackagesInSeveralArchives_AreOneMarkedNode()
    {
        var g = Build(Sample().Copies("BP_Hero", 2).Copies("SK_Hero", 3), "BP_Hero", RefDirection.Both, 1);
        Assert.Equal(["BP_Hero 2", "SK_Hero 3"], g.Nodes.Where(n => n.Copies > 1).Select(n => $"{n.Name} {n.Copies}").OrderBy(x => x));
        Assert.Single(g.Nodes, n => n.Name == "SK_Hero");

        var lines = RefGraphScene.DescribeCopies([("pakchunk1.utoc", 5421), ("pakchunk2.utoc", 5430)]).Select(l => l.Text).ToArray();
        Assert.Equal(["Stored in 2 archives:", "  pakchunk1.utoc  ·  5,421 bytes  ·  read by the game", "  pakchunk2.utoc  ·  5,430 bytes"], lines);

        // The badge is drawn: the picture differs from the same graph without copies.
        var plain = Build(Sample(), "BP_Hero", RefDirection.Both, 1);
        byte[] Render(RefGraphModel graph)
        {
            RefGraphLayout.Apply(graph, n => RefGraphScene.MeasureNodeWidth(n));
            var scene = new RefGraphScene(graph);
            var viewport = new SKSize(1200, 600);
            var view = new ViewTransform { Plot = scene.GetPlotRect(viewport) };
            view.Fit(scene.GetContentBounds()!.Value, scene.UniformScale, scene.MaxScale);
            return SceneImageExporter.RenderPng(scene, view, viewport, ViewerTheme.Dark, SceneImageExporter.Area.Viewport);
        }
        Assert.NotEqual(Render(plain), Render(g));
    }

    [Fact]
    public void HoverCard_OpensOnRequestAndClosesWithTheNode()
    {
        var g = Build(Sample(), "BP_Hero", RefDirection.Both, 2);
        RefGraphLayout.Apply(g, n => RefGraphScene.MeasureNodeWidth(n));
        var asked = new List<RefNode>();
        var scene = new RefGraphScene(g) { ContainersOf = n => { asked.Add(n); return [("pakchunk23-Windows.utoc", 1234)]; } };
        var viewport = new SKSize(1200, 600);
        var view = new ViewTransform { Plot = scene.GetPlotRect(viewport) };
        view.Fit(scene.GetContentBounds()!.Value, scene.UniformScale, scene.MaxScale);
        var other = g.Nodes.First(n => !n.IsRoot);
        SKPoint Center(RefNode n) => view.ToScreen(n.X + n.Width / 2, n.Y + n.Height / 2);

        using var surface = SKSurface.Create(new SKImageInfo(1200, 600));
        void Render() => scene.Render(surface.Canvas, viewport, view, ViewerTheme.Dark);

        Assert.False(scene.WantsHoverCard);
        Assert.False(scene.ShowHoverCard(new SKPoint(2, 2))); // nothing hovered

        scene.UpdateHover(Center(g.Root), view);
        Render();
        Assert.True(scene.WantsHoverCard);
        Assert.Empty(asked); // not before the pointer has rested

        Assert.True(scene.ShowHoverCard(Center(g.Root)));
        Assert.False(scene.WantsHoverCard);
        Render();
        Assert.Equal([g.Root], asked);
        using (var image = surface.Snapshot())
        using (var data = image.Encode(SKEncodedImageFormat.Png, 100))
        {
            var dir = Path.Combine(AppContext.BaseDirectory, "TestResults", "refgraph-renders");
            Directory.CreateDirectory(dir);
            File.WriteAllBytes(Path.Combine(dir, "hover-card.png"), data.ToArray());
        }

        scene.UpdateHover(Center(g.Root) + new SKPoint(1, 0), view); // still the same node
        Assert.False(scene.WantsHoverCard);
        scene.UpdateHover(Center(other), view);
        Render();
        Assert.True(scene.WantsHoverCard);
        Assert.Single(asked); // closed

        scene.ShowHoverCard(Center(other));
        Assert.True(scene.HideHoverCard());
        scene.ShowHoverCard(Center(other));
        SceneImageExporter.RenderPng(scene, view, viewport, ViewerTheme.Dark, SceneImageExporter.Area.Viewport);
        Assert.Single(asked); // not in an export

        scene.UpdateHover(Center(other), view);
        scene.ShowHoverCard(Center(other));
        scene.SetGraph(g);
        Assert.False(scene.HideHoverCard()); // gone with the old graph
    }

    [Theory]
    [InlineData("Game/Content/A.uasset", 40, new[] { "Game/Content/A.uasset" })]
    [InlineData("Game/Content/Maps/A.uasset", 14, new[] { "Game/Content/", "Maps/A.uasset" })]
    [InlineData("Game/VeryLongFolder/A.uasset", 8, new[] { "Game/", "VeryLong", "Folder/", "A.uasset" })]
    [InlineData("Game/A", 0, new[] { "G", "a", "m", "e", "/", "A" })]
    [InlineData("", 10, new string[0])]
    public void HoverCard_BreaksLongPathsAtSlashes(string path, int width, string[] lines) =>
        Assert.Equal(lines, HoverCard.WrapPath(path, width, s => s.Length));

    private static (RefGraphScene Scene, ViewTransform View) Show(RefGraphModel g)
    {
        RefGraphLayout.Apply(g, _ => 200);
        var scene = new RefGraphScene(g);
        var view = new ViewTransform { Plot = scene.GetPlotRect(new SKSize(1200, 700)) };
        view.Fit(scene.GetContentBounds()!.Value, true, scene.MaxScale);
        return (scene, view);
    }

    private static SKRect Box(ViewTransform view, params RefNode[] nodes)
    {
        var a = view.ToScreen(nodes.Min(n => n.X) + 5, nodes.Min(n => n.Y) + 5);
        var b = view.ToScreen(nodes.Max(n => n.X + n.Width) - 5, nodes.Max(n => n.Y + n.Height) - 5);
        return new SKRect(a.X, a.Y, b.X, b.Y);
    }

    [Fact]
    public void Selection_BoxAddToggleAllClear()
    {
        var g = Build(Sample(), "BP_Hero", RefDirection.Both, 2);
        var (scene, view) = Show(g);
        var changes = 0;
        scene.SelectionChanged += () => changes++;
        RefNode Node(string name) => g.Nodes.Single(n => n.Name == name);
        SKPoint Center(RefNode n) => view.ToScreen(n.X + n.Width / 2, n.Y + n.Height / 2);

        Assert.True(scene.SelectInRect(Box(view, g.Root), view, false));
        Assert.Equal([g.Root], scene.SelectedNodes);
        Assert.False(scene.SelectInRect(Box(view, g.Root), view, false)); // the same again
        Assert.True(scene.SelectInRect(Box(view, Node("T_Hero")), view, true));
        Assert.Equal(2, scene.SelectedCount);
        Assert.True(scene.SelectInRect(Box(view, Node("M_Hero")), view, false)); // replaces
        Assert.Equal([Node("M_Hero")], scene.SelectedNodes);

        Assert.True(scene.ToggleAt(Center(g.Root), view));
        Assert.True(scene.IsSelected(g.Root));
        Assert.True(scene.ToggleAt(Center(g.Root), view));
        Assert.False(scene.IsSelected(g.Root));
        Assert.False(scene.ToggleAt(new SKPoint(1, 1), view)); // empty space
        Assert.Equal(5, changes);

        Assert.True(scene.SelectAll());
        Assert.Equal(g.Nodes, scene.SelectedNodes);
        Assert.True(scene.ClearSelection());
        Assert.False(scene.ClearSelection());

        scene.SetGraph(null);
        Assert.False(scene.SelectAll());
        Assert.False(scene.SelectInRect(new SKRect(0, 0, 1200, 700), view, true));
    }

    [Fact]
    public void Selection_TakesOnlyTheFilteredType_ExceptByClick()
    {
        var g = Build(Sample(), "BP_Hero", RefDirection.Both, 2);
        foreach (var node in g.Nodes) node.ClassName = node.Name.StartsWith("T_") ? "Texture2D" : "Other";
        var (scene, view) = Show(g);
        var textures = g.Nodes.Where(n => n.ClassName == "Texture2D").ToList();
        scene.SelectAll();
        scene.TypeFilter = "Texture2D";
        Assert.Equal(g.Nodes.Count, scene.SelectedCount); // the filter alone changes nothing

        scene.SelectAll();
        Assert.Equal(textures, scene.SelectedNodes);
        scene.ClearSelection();
        scene.SelectInRect(new SKRect(0, 0, 1200, 700), view, false);
        Assert.Equal(textures, scene.SelectedNodes);
        scene.ToggleAt(view.ToScreen(g.Root.X + 100, g.Root.Y + 10), view);
        Assert.True(scene.IsSelected(g.Root));
    }

    [Fact]
    public void Selection_StaysOnPackagesThatAreStillDrawn()
    {
        var deep = Build(Sample(), "BP_Hero", RefDirection.Both, 2);
        var (scene, _) = Show(deep);
        scene.SelectAll();
        var changes = 0;
        scene.SelectionChanged += () => changes++;

        var shallow = Build(Sample(), "BP_Hero", RefDirection.Both, 1);
        RefGraphLayout.Apply(shallow, _ => 200);
        Assert.True(shallow.Nodes.Count < deep.Nodes.Count);
        scene.SetGraph(shallow);
        Assert.Equal(shallow.Nodes, scene.SelectedNodes); // the new graph's nodes, not the old ones
        Assert.Equal(1, changes);
        scene.SetGraph(null);
        Assert.Equal(0, scene.SelectedCount);
        Assert.Equal(2, changes);
    }

    [Fact]
    public void Selection_IsOutlined_AlsoWhenDimmed()
    {
        var g = Build(Sample(), "BP_Hero", RefDirection.Both, 2);
        foreach (var node in g.Nodes) node.ClassName = node.Name;
        var (scene, view) = Show(g);
        using var bitmap = new SKBitmap(1200, 700);
        using var canvas = new SKCanvas(bitmap);
        int Orange()
        {
            scene.Render(canvas, new SKSize(1200, 700), view, ViewerTheme.Dark);
            return bitmap.Pixels.Count(p => p == SelectionStyle.Border);
        }

        Assert.Equal(0, Orange());
        scene.ToggleAt(view.ToScreen(g.Root.X + 100, g.Root.Y + 10), view);
        var one = Orange();
        Assert.True(one > 0);
        scene.TypeFilter = "T_Hero";
        Assert.Equal(one, Orange());
    }

    [Fact]
    public void QueueSummary_SaysWhatHappened()
    {
        Assert.Equal("Queued 3 of 3 assets for export", new QueueSummary(3) { Queued = 3 }.ToString());
        Assert.Equal("Queued 3 of 3 assets for export. 2 more that they depend on aren't in the loaded archives", new QueueSummary(3) { Queued = 3, NotLoaded = 2 }.ToString());
        Assert.Equal("Queued 0 of 1 asset for export: 1 has nothing to convert", new QueueSummary(1) { NothingToConvert = 1 }.ToString());
        Assert.Equal("Queued 1,234 of 8,279 assets for export: 7,045 have nothing to convert", new QueueSummary(8279) { Queued = 1234, NothingToConvert = 7045 }.ToString());
        var summary = new QueueSummary(60) { Queued = 30, NothingToConvert = 15, AlreadyQueued = 1, Stopped = true };
        for (var i = 0; i < 12; i++) summary.Failures.Add(($"Game/A{i}.uasset", "broken"));
        Assert.Equal("Queued 30 of 60 assets for export: 15 have nothing to convert, 1 is already queued, 12 failed, stopped", summary.ToString());
        Assert.Equal(QueueSummary.MaxListed + 1, summary.FailureLines().Count());
        Assert.Equal("    … and 2 more, see the log file", summary.FailureLines().Last());
        Assert.True(summary.HasProblems);
    }

    private static readonly FakeRefSource Chained = new FakeRefSource()
        .Package("BP_A").Package("BP_B").Package("SM_1").Package("M_1").Package("T_1").Package("T_2").Package("BP_User")
        .Imports("BP_A", "SM_1", "BP_B", "Missing")
        .Imports("BP_B", "BP_A", "T_2")
        .Imports("SM_1", "M_1")
        .Imports("M_1", "T_1", "T_2")
        .Imports("BP_User", "BP_A");

    private static string[] Names(IEnumerable<FPackageId> ids) => ids.Select(id => new[] { "BP_A", "BP_B", "SM_1", "M_1", "T_1", "T_2", "BP_User", "Missing" }.Single(n => FakeRefSource.Id(n).Equals(id))).ToArray();

    [Fact]
    public void Chain_FollowsDependenciesToTheEnd_EachOnce()
    {
        var chain = DependencyChain.Build(Chained, [FakeRefSource.Id("BP_A")]);
        // BP_B imports BP_A again; nothing that uses BP_A; nothing that isn't loaded.
        Assert.Equal(["BP_A", "SM_1", "BP_B", "M_1", "T_2", "T_1"], Names(chain.Packages));
        Assert.Equal(1, chain.Missing);
        Assert.Equal(3, chain.Depth);
        Assert.Equal([1, 2, 2, 1, 0], Enumerable.Range(0, 5).Select(chain.CountAt));
        Assert.Equal(["BP_A", "SM_1", "BP_B"], Names(chain.DownTo(1)));
        Assert.Equal(6, chain.DownTo(99).Count());
    }

    [Fact]
    public void Chain_OfSeveral_CountsSharedOnesOnce()
    {
        var chain = DependencyChain.Build(Chained, new[] { "SM_1", "BP_B", "SM_1" }.Select(FakeRefSource.Id));
        Assert.Equal(2, chain.CountAt(0));
        Assert.Equal(6, chain.Packages.Count);
        var (id, count) = DependencyChain.FindLargest(Chained, new[] { "T_1", "SM_1", "BP_B" }.Select(FakeRefSource.Id));
        Assert.Equal(["BP_B"], Names([id]));
        Assert.Equal(6, count);

        var nothing = DependencyChain.Build(Chained, []);
        Assert.Equal((0, 0, 0), (nothing.Packages.Count, nothing.Depth, nothing.CountDownTo(3)));
        Assert.Null(nothing.SuggestedLevel());
        var alone = DependencyChain.Build(Chained, [FakeRefSource.Id("T_1")]);
        Assert.Equal((1, 0), (alone.Packages.Count, alone.Depth));
    }

    /// <summary>A root with the given number of new packages on each level.</summary>
    private static DependencyChain Levels(params int[] counts)
    {
        var source = new FakeRefSource().Package("Root");
        var parent = "Root";
        for (var level = 1; level <= counts.Length; level++)
        {
            var names = Enumerable.Range(0, counts[level - 1]).Select(i => $"L{level}_{i}").ToArray();
            foreach (var name in names) source.Package(name);
            source.Imports(parent, names);
            parent = names[0];
        }
        return DependencyChain.Build(source, [FakeRefSource.Id("Root")]);
    }

    [Fact]
    public void Chain_SuggestsTheDeepestLevelWithinTheLimit()
    {
        Assert.Equal(2, Levels(56, 812, 1500, 100).SuggestedLevel());
        Assert.Equal(1, Levels(1200, 10).SuggestedLevel()); // over the limit already, still less than all
        Assert.Null(Levels(1200).SuggestedLevel()); // would be everything
        Assert.Null(Levels(5, 5).SuggestedLevel());
    }

    [Fact]
    public void Chain_IsDescribedByLevel()
    {
        Assert.Equal("1,012 assets: 1 selected, the rest is everything it depends on.\n\nLevel 1: 2  ·  Level 2: 1,001  ·  Level 3: 1  ·  Level 4: 2  ·  Level 5: 3  ·  deeper: 2",
            Levels(2, 1001, 1, 2, 3, 1, 1).Describe("ignored", 5));
        var two = DependencyChain.Build(Chained, new[] { "SM_1", "BP_B" }.Select(FakeRefSource.Id));
        Assert.StartsWith("6 assets: 2 selected, the rest is everything they depend on.\nThe longest chain is that of BP_B, 6 assets by itself.\n1 more isn't in the loaded archives.\n\nLevel 1: 3", two.Describe("BP_B", 6));
    }

    [Fact]
    public void Chain_CanBeStopped() =>
        Assert.Throws<OperationCanceledException>(() => DependencyChain.Build(Chained, [FakeRefSource.Id("BP_A")], new CancellationToken(true)));
}
