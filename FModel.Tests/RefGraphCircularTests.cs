using System;
using System.IO;
using System.Linq;
using FModel.Viewers.Core;
using FModel.Viewers.RefGraph;
using SkiaSharp;
using Xunit;

namespace FModel.Tests;

public class RefGraphCircularTests
{
    // Root ↔ A and Root ↔ B are direct cycles. Root → C → Root is a two-step chain (not direct).
    // D only imports Root; Root only imports E.
    private static FakeRefSource Sample() => new FakeRefSource()
        .Package("Root").Package("A").Package("B").Package("C").Package("D").Package("E")
        .Imports("Root", "A", "B", "E", "C")
        .Imports("A", "Root")
        .Imports("B", "Root")
        .Imports("C", "D")
        .Imports("D", "Root");

    [Fact]
    public void Direct_FindsMutualImportsOnly()
    {
        var s = Sample();
        var found = CircularReferences.Find(s, FakeRefSource.Id("Root"), CircularMode.Direct);
        Assert.Equal(new[] { FakeRefSource.Id("A"), FakeRefSource.Id("B") }.OrderBy(x => x.ToString()), found.OrderBy(x => x.ToString()));
    }

    [Fact]
    public void None_FindsNothing_AndFullChainIsNotAvailableYet()
    {
        var s = Sample();
        Assert.Empty(CircularReferences.Find(s, FakeRefSource.Id("Root"), CircularMode.None));
        Assert.False(CircularReferences.IsSupported(CircularMode.FullChain));
        Assert.Throws<NotSupportedException>(() => CircularReferences.Find(s, FakeRefSource.Id("Root"), CircularMode.FullChain));
    }

    [Theory]
    [InlineData(RefDirection.Referencers)]
    [InlineData(RefDirection.Dependencies)]
    [InlineData(RefDirection.Both)]
    public void Apply_MarksDrawnNodes_InEveryDirection(RefDirection direction)
    {
        var s = Sample();
        var g = RefGraphBuilder.Build(s, FakeRefSource.Id("Root"), s.PathOf("Root"), direction, 1);
        var found = CircularReferences.Find(s, g.Root.Id, CircularMode.Direct);
        CircularReferences.Apply(g, CircularMode.Direct, found);

        Assert.Equal(2, g.CircularTotal);
        Assert.Equal(2, g.CircularDrawn); // direct cycles are depth-1 neighbours in either direction
        Assert.Equal(["A", "B"], g.Nodes.Where(n => n.IsCircular).Select(n => n.Name).OrderBy(x => x));
        Assert.False(g.Root.IsCircular);

        CircularReferences.Apply(g, CircularMode.None, CircularReferences.Find(s, g.Root.Id, CircularMode.None));
        Assert.DoesNotContain(g.Nodes, n => n.IsCircular);
        Assert.Equal(0, g.CircularTotal);
    }

    [Fact]
    public void Apply_CountsCircularPackagesThatAreNotDrawn()
    {
        var s = Sample();
        var g = RefGraphBuilder.Build(s, FakeRefSource.Id("Root"), s.PathOf("Root"), RefDirection.Referencers, 1, maxNodes: 2);
        CircularReferences.Apply(g, CircularMode.Direct, CircularReferences.Find(s, g.Root.Id, CircularMode.Direct));

        Assert.Equal(2, g.CircularTotal);
        Assert.Equal(g.Nodes.Count(n => n.IsCircular), g.CircularDrawn);
        Assert.True(g.CircularDrawn < g.CircularTotal);
    }

    [Fact]
    public void CircularNodes_Render()
    {
        var s = Sample();
        var g = RefGraphBuilder.Build(s, FakeRefSource.Id("Root"), s.PathOf("Root"), RefDirection.Both, 2);
        RefGraphLayout.Apply(g, n => RefGraphScene.MeasureNodeWidth(n));
        CircularReferences.Apply(g, CircularMode.Direct, CircularReferences.Find(s, g.Root.Id, CircularMode.Direct));

        var scene = new RefGraphScene(g);
        var viewport = new SKSize(1200, 600);
        var view = new ViewTransform { Plot = scene.GetPlotRect(viewport) };
        view.Fit(scene.GetContentBounds()!.Value, scene.UniformScale, scene.MaxScale);
        var png = SceneImageExporter.RenderPng(scene, view, viewport, ViewerTheme.Dark, SceneImageExporter.Area.Viewport);

        var dir = Path.Combine(AppContext.BaseDirectory, "TestResults", "refgraph-renders");
        Directory.CreateDirectory(dir);
        File.WriteAllBytes(Path.Combine(dir, "circular-direct.png"), png);

        using var bitmap = SKBitmap.Decode(png);
        var red = 0;
        for (var y = 0; y < bitmap.Height; y += 2)
        for (var x = 0; x < bitmap.Width; x += 2)
        {
            var c = bitmap.GetPixel(x, y);
            if (c.Red > 200 && c.Green < 110 && c.Blue < 110) red++;
        }
        Assert.True(red > 50, $"only {red} red pixels; circular outline not drawn?");
    }
}
