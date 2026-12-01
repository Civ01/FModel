using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using FModel.Viewers.Core;
using FModel.Viewers.RefGraph;
using SkiaSharp;
using Xunit;

namespace FModel.Tests;

public class RefGraphRadialTests
{
    private static RefGraphModel Build(FakeRefSource s, string root, RefDirection direction, int depth) =>
        RefGraphBuilder.Build(s, FakeRefSource.Id(root), s.PathOf(root), direction, depth);

    private static void Layout(RefGraphModel g) => RefGraphRadialLayout.Apply(g, n => RefGraphScene.MeasureNodeWidth(n));

    private static (double X, double Y) Center(RefNode n) => (n.X + n.Width / 2.0, n.Y + n.Height / 2.0);

    /// <summary>Radius in cells (card widths across, card heights down), where the rings are circles.</summary>
    private static double CellRadius(RefGraphModel g, RefNode n)
    {
        var cellW = g.Nodes.Max(x => x.Width) + RefGraphRadialLayout.GapX;
        var cellH = RefGraphLayout.NodeHeight + RefGraphRadialLayout.GapY;
        var (x, y) = Center(n);
        return Math.Sqrt(Math.Pow(x / cellW, 2) + Math.Pow(y / cellH, 2));
    }

    private static double CellAngle(RefGraphModel g, RefNode n)
    {
        var cellW = g.Nodes.Max(x => x.Width) + RefGraphRadialLayout.GapX;
        var cellH = RefGraphLayout.NodeHeight + RefGraphRadialLayout.GapY;
        var (x, y) = Center(n);
        return Math.Atan2(y / cellH, x / cellW);
    }

    private static void AssertNoOverlaps(RefGraphModel g)
    {
        var rects = g.Nodes.Select(n => (n, r: SKRect.Create(n.X, n.Y, n.Width, n.Height))).OrderBy(t => t.r.Left).ToList();
        for (var i = 0; i < rects.Count; i++)
        for (var j = i + 1; j < rects.Count && rects[j].r.Left < rects[i].r.Right; j++)
            Assert.False(rects[i].r.IntersectsWith(rects[j].r), $"{rects[i].n.Name} overlaps {rects[j].n.Name}");
    }

    private static FakeRefSource Hub(int count, out string[] targets)
    {
        var s = new FakeRefSource().Package("Hub");
        targets = Enumerable.Range(0, count).Select(i => $"T_{i}").ToArray();
        foreach (var t in targets) s.Package(t);
        return s;
    }

    [Fact]
    public void SingleRing_SurroundsTheRootWithoutOverlaps()
    {
        var s = Hub(300, out var targets);
        foreach (var t in targets) s.Imports(t, "Hub"); // 300 referencers

        var g = Build(s, "Hub", RefDirection.Referencers, 1);
        Layout(g);

        Assert.Equal(RefGraphLayoutKind.Radial, g.LayoutKind);
        AssertNoOverlaps(g);
        var (rx, ry) = Center(g.Root);
        Assert.Equal(0, rx, 3);
        Assert.Equal(0, ry, 3);

        var others = g.Nodes.Where(n => !n.IsRoot).Select(Center).ToList();
        Assert.Contains(others, c => c.X < -200);
        Assert.Contains(others, c => c.X > 200);
        Assert.Contains(others, c => c.Y < -100);
        Assert.Contains(others, c => c.Y > 100);

        // A filled disc, not one giant circle: 300 cards fit within ~12 cells (one ring would need ~60).
        Assert.True(g.Nodes.Max(n => CellRadius(g, n)) < 14, $"outer radius {g.Nodes.Max(n => CellRadius(g, n)):F1} cells");
    }

    [Fact]
    public void Depths_FormRingsGrowingOutward()
    {
        var s = new FakeRefSource();
        var rnd = new Random(3);
        for (var i = 0; i < 1200; i++) s.Package($"P_{i}");
        for (var i = 1; i < 1200; i++) s.Imports($"P_{rnd.Next(0, Math.Min(i, 1 + i / 6))}", $"P_{i}");

        var g = Build(s, "P_0", RefDirection.Dependencies, 4);
        Layout(g);
        AssertNoOverlaps(g);

        var byDepth = g.Nodes.Where(n => !n.IsRoot).GroupBy(n => n.Depth).OrderBy(x => x.Key).ToList();
        Assert.True(byDepth.Count >= 3);
        for (var i = 1; i < byDepth.Count; i++)
        {
            var innerMax = byDepth[i - 1].Max(n => CellRadius(g, n));
            var outerMin = byDepth[i].Min(n => CellRadius(g, n));
            Assert.True(outerMin > innerMax, $"depth {byDepth[i].Key} starts at {outerMin:F2} cells, inside depth {byDepth[i - 1].Key} (ends {innerMax:F2})");
        }
    }

    [Fact]
    public void Children_StayInTheirParentsSector()
    {
        var s = new FakeRefSource().Package("Root");
        for (var p = 0; p < 6; p++)
        {
            s.Package($"P_{p}").Imports($"P_{p}", "Root");
            for (var c = 0; c < 10; c++) s.Package($"C_{p}_{c}").Imports($"C_{p}_{c}", $"P_{p}");
        }

        var g = Build(s, "Root", RefDirection.Referencers, 2);
        Layout(g);
        AssertNoOverlaps(g);

        foreach (var child in g.Nodes.Where(n => n.Depth == 2))
        {
            var parentName = "P_" + child.Name.Split('_')[1];
            var parent = g.Nodes.Single(n => n.Name == parentName);
            var delta = Math.Abs(CellAngle(g, child) - CellAngle(g, parent));
            delta = Math.Min(delta, 2 * Math.PI - delta);
            Assert.True(delta < Math.PI / 3, $"{child.Name} is {delta * 180 / Math.PI:F0}° away from {parentName}");
        }
    }

    [Fact]
    public void PlaceOnCircle_KeepsOrderAndSpacing()
    {
        var rnd = new Random(5);
        // Clustered targets: most nodes want the same spot.
        var targets = Enumerable.Range(0, 40).Select(_ => 1.0 + rnd.NextDouble() * 0.3).Concat([4.0, 4.05, 6.2]).OrderBy(x => x).ToArray();
        var sep = targets.Select(_ => 0.12).ToArray();

        var placed = RefGraphRadialLayout.PlaceOnCircle(targets, sep);
        var order = Enumerable.Range(0, placed.Length).OrderBy(i => placed[i]).ToArray();
        for (var k = 0; k < order.Length; k++)
        {
            var a = placed[order[k]];
            var b = placed[order[(k + 1) % order.Length]] + (k == order.Length - 1 ? 2 * Math.PI : 0);
            Assert.True(b - a >= 0.12 - 1e-9, $"gap {b - a:F3} after node {order[k]}");
        }
        // Cyclic order is preserved.
        var shift = Array.IndexOf(order, 0);
        for (var k = 0; k < order.Length; k++)
            Assert.Equal(k, order[(shift + k) % order.Length]);
    }

    [Fact]
    public void DenseGraph_LaysOutQuicklyAndRenders()
    {
        // Same shape as RefGraphTests.DenseGraph_LaysOutQuickly (TheIsle MI_Trim_Metal_003, Referencers depth 2).
        var s = new FakeRefSource().Package("Root");
        var rnd = new Random(7);
        var level1 = Enumerable.Range(0, 280).Select(i => $"SM_{i}").ToArray();
        var level2 = Enumerable.Range(0, 800).Select(i => $"BP_{i}").ToArray();
        foreach (var n in level1.Concat(level2)) s.Package(n);
        foreach (var n in level1) s.Imports(n, "Root");
        foreach (var n in level2) s.Imports(n, Enumerable.Range(0, 14).Select(_ => level1[rnd.Next(level1.Length)]).Distinct().ToArray());

        var g = Build(s, "Root", RefDirection.Referencers, 2);
        var sw = System.Diagnostics.Stopwatch.StartNew();
        Layout(g);
        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(2), $"radial layout took {sw.Elapsed}");
        AssertNoOverlaps(g);

        var scene = new RefGraphScene(g);
        var viewport = new SKSize(1600, 900);
        var view = new ViewTransform { Plot = scene.GetPlotRect(viewport) };
        view.Fit(scene.GetContentBounds()!.Value, scene.UniformScale, scene.MaxScale);
        var png = SceneImageExporter.RenderPng(scene, view, viewport, ViewerTheme.Dark, SceneImageExporter.Area.Viewport);
        Assert.True(png.Length > 1000);

        var dir = Path.Combine(AppContext.BaseDirectory, "TestResults", "refgraph-renders");
        Directory.CreateDirectory(dir);
        File.WriteAllBytes(Path.Combine(dir, "radial-dense.png"), png);
    }

    [Fact]
    public void SmallGraph_Renders()
    {
        var s = new FakeRefSource().Package("Root");
        foreach (var kind in new[] { "BP_", "M_", "T_", "SK_", "WBP_", "ABP_" })
        for (var i = 0; i < 4; i++)
        {
            s.Package($"{kind}{i}").Imports("Root", $"{kind}{i}");
            if (i == 0) for (var j = 0; j < 5; j++) s.Package($"{kind}{i}_Sub{j}").Imports($"{kind}{i}", $"{kind}{i}_Sub{j}");
        }

        var g = Build(s, "Root", RefDirection.Dependencies, 2);
        Layout(g);
        AssertNoOverlaps(g);

        var scene = new RefGraphScene(g);
        var viewport = new SKSize(1600, 900);
        var view = new ViewTransform { Plot = scene.GetPlotRect(viewport) };
        view.Fit(scene.GetContentBounds()!.Value, scene.UniformScale, scene.MaxScale);
        var dir = Path.Combine(AppContext.BaseDirectory, "TestResults", "refgraph-renders");
        Directory.CreateDirectory(dir);
        File.WriteAllBytes(Path.Combine(dir, "radial-small.png"),
            SceneImageExporter.RenderPng(scene, view, viewport, ViewerTheme.Dark, SceneImageExporter.Area.Viewport));
    }
}
