using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using CUE4Parse.Compression;
using CUE4Parse.FileProvider;
using CUE4Parse.FileProvider.Objects;
using CUE4Parse.MappingsProvider;
using CUE4Parse.UE4.Assets.Objects;
using CUE4Parse.UE4.IO.Objects;
using CUE4Parse.UE4.Readers;
using FModel.Viewers.Core;
using FModel.Viewers.RefGraph;
using SkiaSharp;
using Xunit;

namespace FModel.Tests;

/// <summary>Rules every ref-graph has to keep, whatever it shows: nothing is left out without a sign of it.</summary>
public class RefGraphRulesTests
{
    /// <summary>240 packages that import each other at random (also themselves, and in circles). Every sixth isn't in an archive.</summary>
    private static FakeRefSource Random(int imports)
    {
        const int packages = 240;
        var source = new FakeRefSource();
        var random = new Random(imports);
        for (var i = 0; i < packages; i++)
            if (i % 6 != 5) source.Package($"P_{i}");
        foreach (var (from, to) in Enumerable.Range(0, imports).Select(_ => (random.Next(packages), random.Next(packages))).Distinct())
            source.Imports($"P_{from}", $"P_{to}");
        return source;
    }

    public static IEnumerable<TheoryDataRow<RefDirection, int, int, int>> Graphs =>
        from direction in Enum.GetValues<RefDirection>()
        from imports in new[] { 70, 600 }
        from depth in new[] { 1, 2, 5 }
        from cap in new[] { 12, 2000 }
        select new TheoryDataRow<RefDirection, int, int, int>(direction, imports, depth, cap);

    [Theory]
    [MemberData(nameof(Graphs))]
    public void NothingIsLost(RefDirection direction, int imports, int depth, int cap)
    {
        var source = Random(imports);
        var random = new Random(1);
        for (var root = 0; root < 5; root++)
        {
            var graph = RefGraphBuilder.Build(source, FakeRefSource.Id($"P_{root}"), source.PathOf($"P_{root}"), direction, depth, cap);
            var expected = Walk(source, graph.Root.Id, direction, depth);
            Assert.Equal(expected.Count > cap, graph.Truncated);
            Assert.Equal(Math.Min(cap, expected.Count), graph.Nodes.Count);
            Assert.All(graph.Nodes, n => Assert.Contains(n.Id, expected));

            CheckEverything(graph, source, direction);
            for (var i = 0; i < 2; i++)
            {
                RefGraphBuilder.Expand(graph, source, graph.Nodes[random.Next(graph.Nodes.Count)], direction);
                CheckEverything(graph, source, direction);
            }
        }
    }

    /// <summary>Everything within the depth, each side by itself.</summary>
    private static HashSet<FPackageId> Walk(FakeRefSource source, FPackageId root, RefDirection direction, int depth)
    {
        var all = new HashSet<FPackageId> { root };
        if (direction != RefDirection.Referencers) Side(source.GetDependencies);
        if (direction != RefDirection.Dependencies) Side(source.GetReferencers);
        return all;

        void Side(Func<FPackageId, IReadOnlyList<FPackageId>> next)
        {
            var level = new HashSet<FPackageId> { root };
            for (var i = 0; i < depth; i++)
            {
                level = level.SelectMany(next).Where(id => source.TryGetPath(id, out _)).ToHashSet();
                all.UnionWith(level);
            }
        }
    }

    private static void CheckEverything(RefGraphModel graph, FakeRefSource source, RefDirection direction)
    {
        // Every reference is an edge or in one of the badges.
        foreach (var node in graph.Nodes)
        {
            Assert.Equal(source.GetDependencies(node.Id).Count(id => !id.Equals(node.Id)), graph.Edges.Count(e => e.From == node) + node.HiddenDependencies + node.UnresolvedCount);
            Assert.Equal(source.GetReferencers(node.Id).Count(id => !id.Equals(node.Id)), graph.Edges.Count(e => e.To == node) + node.HiddenReferencers);
        }

        RefGraphLayout.Apply(graph, _ => 200);
        CheckPlaces(graph);
        if (direction != RefDirection.Both)
        {
            RefGraphRadialLayout.Apply(graph, _ => 200);
            CheckPlaces(graph);
        }

        // "Hide filtered" shows how the root leads to each match, and says if the graph was cut off.
        foreach (var node in graph.Nodes) node.ClassName = node.Name;
        foreach (var node in graph.Nodes.Where(n => !n.IsRoot))
        {
            var only = RefGraphTypeFilter.Only(graph, node.Name);
            Assert.Equal(graph.Truncated, only.Truncated);
            Assert.Equal(graph.Edges.Count(e => only.TryGetNode(e.From.Id, out _) && only.TryGetNode(e.To.Id, out _)), only.Edges.Count);
            var reached = new HashSet<RefNode> { only.Root };
            while (only.Edges.Any(e => reached.Contains(e.From) != reached.Contains(e.To) && (reached.Add(e.From) | reached.Add(e.To)))) { }
            Assert.Equal(only.Nodes.Count, reached.Count);
        }
    }

    private static void CheckPlaces(RefGraphModel graph)
    {
        Assert.All(graph.Nodes, n => Assert.True(float.IsFinite(n.X) && float.IsFinite(n.Y)));
        for (var i = 0; i < graph.Nodes.Count; i++)
        for (var j = i + 1; j < graph.Nodes.Count; j++)
        {
            var (a, b) = (graph.Nodes[i], graph.Nodes[j]);
            var overlap = Math.Min(a.X + a.Width, b.X + b.Width) - Math.Max(a.X, b.X) > 1 && Math.Min(a.Y + a.Height, b.Y + b.Height) - Math.Max(a.Y, b.Y) > 1;
            Assert.False(overlap, $"{a.Name} overlaps {b.Name}");
        }
    }

    /// <summary>The picture changes when an edge or a badge is taken away, also when only hovering shows it.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void EverythingCountedIsDrawn(bool dense)
    {
        var source = new FakeRefSource().Package("A").Package("B").Package("C").Package("D").Imports("A", "B", "Missing").Imports("B", "A", "C").Imports("D", "B");
        if (dense)
        {
            var many = Enumerable.Range(0, 60).ToList();
            foreach (var i in many) source.Package($"X_{i}").Imports("A", $"X_{i}");
            foreach (var i in many) source.Imports($"X_{i}", many.Where(j => (i + j) % 2 == 1).Select(j => $"X_{j}").ToArray());
        }
        var graph = RefGraphBuilder.Build(source, FakeRefSource.Id("A"), source.PathOf("A"), RefDirection.Dependencies, 2);
        RefGraphLayout.Apply(graph, _ => 200);
        Assert.Equal(dense, new RefGraphScene(graph).IsDense);
        graph.TryGetNode(FakeRefSource.Id("B"), out var b);

        var normal = Render(graph);
        (b.HiddenReferencers, var hidden) = (0, b.HiddenReferencers);
        Assert.NotEqual(normal, Render(graph));
        (b.HiddenReferencers, b.HiddenDependencies) = (hidden, 1);
        Assert.NotEqual(normal, Render(graph));
        (b.HiddenDependencies, graph.Root.UnresolvedCount) = (0, 0);
        Assert.NotEqual(normal, Render(graph));
        graph.Root.UnresolvedCount = 1;

        var ofTheRoot = graph.Edges.Where(e => e.From.IsRoot || e.To.IsRoot).ToList();
        foreach (var edge in ofTheRoot.OrderBy(e => e.IsPrimary).Take(5)) Assert.NotEqual(normal, Without(edge, null));
        foreach (var edge in graph.Edges.Except(dense ? ofTheRoot : []).Take(20).ToList())
        foreach (var end in new[] { edge.From, edge.To })
            Assert.False(Render(graph, end).AsSpan().SequenceEqual(Without(edge, end)), $"hovering {end.Name} doesn't show {edge.From.Name} → {edge.To.Name}");

        byte[] Without(RefEdge edge, RefNode hover)
        {
            var at = graph.Edges.IndexOf(edge);
            graph.Edges.RemoveAt(at);
            var picture = Render(graph, hover);
            graph.Edges.Insert(at, edge);
            return picture;
        }
    }

    private static byte[] Render(RefGraphModel graph, RefNode hover = null)
    {
        var scene = new RefGraphScene(graph);
        var size = new SKSize(1200, 700);
        var view = new ViewTransform { Plot = scene.GetPlotRect(size) };
        view.Fit(scene.GetContentBounds()!.Value, true, scene.MaxScale);
        if (hover != null) Assert.True(scene.UpdateHover(view.ToScreen(hover.X + 100, hover.Y + 20), view));
        using var bitmap = new SKBitmap(1200, 700);
        using (var canvas = new SKCanvas(bitmap)) scene.Render(canvas, size, view, ViewerTheme.Dark);
        return bitmap.Bytes;
    }

    [Fact]
    public void Both_LeavesRoomForTheOtherSide()
    {
        var source = new FakeRefSource().Package("Hub").Package("Map_1").Package("Map_2").Imports("Map_1", "Hub").Imports("Map_2", "Hub");
        foreach (var i in Enumerable.Range(0, 50)) source.Package($"T_{i}").Imports("Hub", $"T_{i}");
        var graph = RefGraphBuilder.Build(source, FakeRefSource.Id("Hub"), source.PathOf("Hub"), RefDirection.Both, 1, 20);
        Assert.Equal((true, 20, 2, 0), (graph.Truncated, graph.Nodes.Count, graph.Nodes.Count(n => n.Layer < 0), graph.Root.HiddenReferencers));
    }

    private sealed class BrokenFile(string path) : GameFile(path, 1)
    {
        public int Reads;
        public override bool IsEncrypted => false;
        public override CompressionMethod CompressionMethod => CompressionMethod.None;
        public override byte[] Read(FByteBulkDataHeader? header = null) => throw Fail();
        public override FArchive CreateReader(FByteBulkDataHeader? header = null) => throw Fail();
        private Exception Fail()
        {
            Reads++;
            return new InvalidDataException("the file is damaged");
        }
    }

    [Fact]
    public void UnreadableAssets_SayWhy_AndAreTriedAgainWithOtherMappings()
    {
        using var provider = new DefaultFileProvider(AppContext.BaseDirectory, SearchOption.TopDirectoryOnly, new CUE4Parse.UE4.Versions.VersionContainer());
        var file = new BrokenFile("Game/Content/T_Broken.uasset");
        var id = FakeRefSource.Id("T_Broken");
        AssetClassResolver.Result Resolve() => AssetClassResolver.Resolve(provider, id, file);

        Assert.Equal(("", "the file is damaged"), (Resolve().ClassName, Resolve().Error));
        Assert.True(AssetClassResolver.TryGetCached(provider, id, out _));
        var reads = file.Reads;
        provider.MappingsContainer = new NoMappings();
        Assert.False(AssetClassResolver.TryGetCached(provider, id, out _));
        Resolve();
        Assert.True(file.Reads > reads);

        // Not "nothing to convert".
        Assert.Throws<InvalidDataException>(() => ConvertibleAsset.Load(provider, file, false));
    }

    private sealed class NoMappings : AbstractTypeMappingsProvider
    {
        public override TypeMappings MappingsForGame { get; protected set; } = new();
        public override void Load(string path, StringComparer comparer = null) { }
        public override void Load(byte[] bytes, StringComparer comparer = null) { }
        public override void Reload() { }
    }

    [Fact]
    public void UnreadableAssets_AreLoggedByReason()
    {
        Assert.Equal(["Ref-graph: the type of 4 assets can't be read, so the Type filter doesn't find them", "    A and 2 more: no mappings", "    B: damaged"],
            AssetClassResolver.DescribeFailures([("A", "no mappings"), ("B", "damaged"), ("C", "no mappings"), ("D", "no mappings")]));
        Assert.Equal("    … and 2 other reasons", AssetClassResolver.DescribeFailures([("A", "1"), ("B", "2"), ("C", "3")], 1).Last());
    }
}
