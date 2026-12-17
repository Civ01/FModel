using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using CUE4Parse.Encryption.Aes;
using CUE4Parse.FileProvider;
using CUE4Parse.MappingsProvider.Jmap;
using CUE4Parse.UE4.Objects.Core.Misc;
using CUE4Parse.UE4.Versions;
using FModel.Viewers.BlueprintGraph;
using FModel.Viewers.Core;
using SkiaSharp;
using UEBlueprintGraphViewer.Nodes;
using Xunit;
using static UEBlueprintGraphViewer.Engine.EngineBPData;
using static UEBlueprintGraphViewer.Engine.EngineEnums;

namespace FModel.Tests;

public class BlueprintGraphColorTests
{
    private static float Hue(SKColor c)
    {
        c.ToHsv(out var h, out _, out _);
        return h;
    }

    [Fact]
    public void PinColors_FollowTheEditorScheme()
    {
        // Bool red, object blue, class purple, exec white, string pink, float/double the same "real" green.
        var b = BlueprintGraphColors.PinColor(PinType.Bool);
        Assert.True(b.Red > 100 && b.Green < 20 && b.Blue < 20, $"bool {b}");

        var o = BlueprintGraphColors.PinColor(PinType.Object);
        Assert.InRange(Hue(o), 190, 230);

        var c = BlueprintGraphColors.PinColor(PinType.Class);
        Assert.InRange(Hue(c), 250, 290);

        Assert.Equal(new SKColor(255, 255, 255), BlueprintGraphColors.PinColor(PinType.exec));
        Assert.Equal(BlueprintGraphColors.PinColor(PinType.Float), BlueprintGraphColors.PinColor(PinType.Double));
        Assert.Equal(BlueprintGraphColors.PinColor(PinType.Byte), BlueprintGraphColors.PinColor(PinType.Enum));
        Assert.Equal(BlueprintGraphColors.DefaultPin, BlueprintGraphColors.PinColor(PinType.Unknown));
    }

    [Fact]
    public void LinearColors_AreSrgbEncoded()
    {
        // UE's FLinearColor(0.5) is sRGB 188, not 128.
        var c = BlueprintGraphColors.Linear(0.5f, 0f, 1f);
        Assert.InRange(c.Red, 186, 190);
        Assert.Equal(0, c.Green);
        Assert.Equal(255, c.Blue);
    }

    [Fact]
    public void PureAndImpureCalls_HaveDifferentTitles()
    {
        var impure = new BPNode { NodeType = "K2Node_CallFunction", Name = "Print String" };
        var pure = new BPNode { NodeType = "K2Node_CallFunction", Name = "Get Actor Location", Pure = true };
        var evt = new BPNode { NodeType = "K2Node_Event", Name = "Event BeginPlay" };

        Assert.Equal(BlueprintGraphColors.FunctionCallTitle, BlueprintGraphColors.TitleColor(impure));
        Assert.Equal(BlueprintGraphColors.PureFunctionCallTitle, BlueprintGraphColors.TitleColor(pure));
        Assert.Equal(BlueprintGraphColors.EventTitle, BlueprintGraphColors.TitleColor(evt));
        Assert.NotEqual(BlueprintGraphColors.TitleColor(pure), BlueprintGraphColors.TitleColor(impure));
    }

    [Fact]
    public void Wires_UseUnrealTangents()
    {
        // Forward: tangent = |dx| + |dy| (each clamped to 1000); control points at ±T/3.
        using var forward = BlueprintGraphScene.WirePath(0, 0, 300, 90);
        var pts = forward.Points;
        Assert.Equal(4, pts.Length);
        Assert.Equal(130f, pts[1].X, 0.01f);
        Assert.Equal(300f - 130f, pts[2].X, 0.01f);

        // Backward: 2·min(|dx|,200) + 1.5·min(|dy|,200) → loops out to the right of the source.
        using var backward = BlueprintGraphScene.WirePath(500, 0, 100, 100);
        Assert.Equal(500f + (400f + 150f) / 3f, backward.Points[1].X, 0.01f);
    }
}

public class BlueprintGraphTooltipTests
{
    private static GraphPinType T(PinType category, string obj = "", EPinContainerType container = EPinContainerType.None, PinType sub = PinType.Unknown, bool byRef = false) =>
        new() { PinCategory = category, PinSubCategoryObject = obj, ContainerType = container, PinSubCategory = sub, IsReference = byRef };

    [Theory]
    [InlineData(PinType.Bool, "", EPinContainerType.None, PinType.Unknown, false, "Boolean")]
    [InlineData(PinType.Object, "/Script/Engine.Actor", EPinContainerType.None, PinType.Unknown, false, "Actor Object Reference")]
    [InlineData(PinType.Class, "/Script/Engine.Pawn", EPinContainerType.None, PinType.Unknown, false, "Pawn Class Reference")]
    [InlineData(PinType.Name, "None", EPinContainerType.Array, PinType.Unknown, false, "Array of Name")]
    [InlineData(PinType.Name, "", EPinContainerType.Map, PinType.Int, false, "Map of Name to Integer")]
    [InlineData(PinType.Struct, "/Script/CoreUObject.Vector2D", EPinContainerType.Set, PinType.Unknown, true, "Set of Vector2D (Structure), by ref")]
    [InlineData(PinType.Double, "", EPinContainerType.None, PinType.Unknown, false, "Float (double-precision)")]
    [InlineData(PinType.Byte, "/Game/Enums/E_Slot.E_Slot", EPinContainerType.None, PinType.Unknown, false, "E_Slot (Enum, Byte)")]
    public void TypeNames_UseEditorWording(PinType category, string obj, EPinContainerType container, PinType sub, bool byRef, string expected)
    {
        Assert.Equal(expected, BlueprintGraphTooltips.TypeName(T(category, obj, container, sub, byRef)));
    }

    private static (BPNode Node, GraphPin In, GraphPin Out) TwoPinNode()
    {
        var node = new BPNode { NodeType = "K2Node_CallFunction", Name = "Set Text", X = 100, Y = 100, NodeWidth = 240, NodeHeight = 120 };
        var input = new GraphPin("InText", "a very long default " + new string('x', 200), EEdGraphPinDirection.EGPD_Input, T(PinType.Text));
        var output = new GraphPin("ReturnValue", EEdGraphPinDirection.EGPD_Output, T(PinType.Bool));
        node.AddInputPin(input);
        node.AddOutputPin(output);
        return (node, input, output);
    }

    [Fact]
    public void PinAt_FindsTheRowOnThePointersSide()
    {
        var (node, input, output) = TwoPinNode();
        Assert.Equal(147f, input.Y);
        Assert.Same(input, BlueprintGraphScene.PinAt(node, node.X + 30, input.Y + 5));
        Assert.Same(output, BlueprintGraphScene.PinAt(node, node.Right - 30, output.Y - 5));
        Assert.Null(BlueprintGraphScene.PinAt(node, node.X + 30, node.Y + 10));   // title bar → node tooltip
        Assert.Null(BlueprintGraphScene.PinAt(node, node.X + 30, input.Y + 40));  // below the last row
    }

    [Fact]
    public void PinTooltip_ShowsTypeFullValueAndConnections()
    {
        var (node, input, output) = TwoPinNode();
        var target = new BPNode { NodeType = "K2Node_IfThenElse", Name = "Branch" };
        var condition = new GraphPin("Condition", EEdGraphPinDirection.EGPD_Input, T(PinType.Bool));
        target.AddInputPin(condition);
        output.Connect(condition);

        var outLines = BlueprintGraphTooltips.ForPin(output).Select(l => l.Text).ToList();
        Assert.Equal("ReturnValue", outLines[0]);
        Assert.Contains("Output  ·  Boolean", outLines);
        Assert.Contains("  Branch  ·  Condition", outLines);

        var inLines = BlueprintGraphTooltips.ForPin(input).Select(l => l.Text).ToList();
        Assert.Contains("Default value:", inLines);
        Assert.Contains("Not connected", inLines);
        // 220 characters wrapped at 90, nothing cut
        Assert.Equal(input.Value, string.Concat(inLines.SkipWhile(l => l != "Default value:").Skip(1).TakeWhile(l => l.StartsWith("  ")).Select(l => l[2..])));
    }

    [Fact]
    public void NodeTooltip_ShowsFunctionOwnerAndPurity()
    {
        var call = new K2Node_CallFunction("PrintString", "/Script/Engine.KismetSystemLibrary", [], null, false) { NodeType = "K2Node_CallFunction" };
        var lines = BlueprintGraphTooltips.ForNode(call).Select(l => l.Text).ToList();
        Assert.Contains("Class: K2Node_CallFunction", lines);
        Assert.Contains("Function: PrintString", lines);
        Assert.Contains("Owner: KismetSystemLibrary  (/Script/Engine)", lines);
        Assert.Contains("Impure", lines);

        var pure = new K2Node_CallFunction("GetActorLocation", "/Script/Engine.Actor", [], null, true) { NodeType = "K2Node_CallFunction" };
        Assert.Contains("Pure (no execution pins)", BlueprintGraphTooltips.ForNode(pure).Select(l => l.Text));
    }

    [Fact]
    public void Scene_DrawsTheCardOnlyWhileHovering()
    {
        var (node, input, _) = TwoPinNode();
        var graph = new UEBlueprintGraphViewer.BPGraph();
        graph.Nodes.Add(node);
        var scene = new BlueprintGraphScene();
        scene.SetGraph(graph);
        var viewport = new SKSize(800, 500);
        var view = new ViewTransform { Plot = scene.GetPlotRect(viewport), ScaleX = 1, ScaleY = 1, OriginX = 0, OriginY = 0 };

        byte[] Render()
        {
            // Not SceneImageExporter: it clears the hover on purpose (no pointer in exports).
            using var surface = SKSurface.Create(new SKImageInfo((int) viewport.Width, (int) viewport.Height));
            scene.Render(surface.Canvas, viewport, view, ViewerTheme.Dark);
            using var image = surface.Snapshot();
            using var data = image.Encode(SKEncodedImageFormat.Png, 100);
            return data.ToArray();
        }

        var plain = Render();
        var plainExport = SceneImageExporter.RenderPng(scene, view, viewport, ViewerTheme.Dark, SceneImageExporter.Area.Viewport, 1f);
        Assert.True(scene.UpdateHover(view.ToScreen(node.X + 40, input.Y), view));
        Assert.Same(input, scene.HoveredPin);
        var hovered = Render();
        Assert.NotEqual(plain, hovered);

        Directory.CreateDirectory(Path.Combine(AppContext.BaseDirectory, "TestResults", "bp-renders"));
        File.WriteAllBytes(Path.Combine(AppContext.BaseDirectory, "TestResults", "bp-renders", "tooltip-pin.png"), hovered);

        scene.ShowTooltips = false;
        var noCard = Render();
        scene.ShowTooltips = true;
        Assert.NotEqual(hovered, noCard);

        // Exports never show the card.
        Assert.Equal(plainExport, SceneImageExporter.RenderPng(scene, view, viewport, ViewerTheme.Dark, SceneImageExporter.Area.Viewport, 1f));
        Assert.Null(scene.HoveredNode);
        Assert.Null(scene.HoveredNode);
    }
}

public class BlueprintDecompilerIsolationTests
{
    [Fact]
    public void Isolated_ReturnsErrorsInsteadOfThrowing()
    {
        var value = BlueprintDecompiler.Isolated<int>(() => throw new InvalidOperationException("boom\nsecond line"),
            TimeSpan.FromSeconds(5), out var error, out var exception);
        Assert.Equal(0, value);
        Assert.Equal("InvalidOperationException: boom", error);
        Assert.IsType<InvalidOperationException>(exception);
    }

    [Fact]
    public void Isolated_TimesOut()
    {
        using var release = new ManualResetEventSlim();
        var timer = Stopwatch.StartNew();
        var value = BlueprintDecompiler.Isolated(() => { release.Wait(); return 1; }, TimeSpan.FromMilliseconds(200), out var error, out _);
        release.Set();
        Assert.Equal(0, value);
        Assert.StartsWith("timed out", error);
        Assert.True(timer.Elapsed < TimeSpan.FromSeconds(5));
    }

    [Fact]
    public void Isolated_HasADeepStack()
    {
        // The decompiler recurses over expression trees; 50k frames would overflow a default 1 MB thread stack.
        static int Depth(int n) => n == 0 ? 0 : 1 + Depth(n - 1);
        Assert.Equal(50_000, BlueprintDecompiler.Isolated(() => Depth(50_000), TimeSpan.FromSeconds(10), out var error, out _));
        Assert.Null(error);
    }

    [Fact]
    public void GetJmap_RejectsNonJmapMappings()
    {
        Assert.Throws<BlueprintGraphException>(() => BlueprintDecompiler.GetJmap("C:/x/Game.usmap", out _));
        Assert.Throws<BlueprintGraphException>(() => BlueprintDecompiler.GetJmap(null, out _));
        Assert.Throws<BlueprintGraphException>(() => BlueprintDecompiler.GetJmap("/nope/missing.jmap", out _));
        Assert.True(BlueprintDecompiler.IsJmapPath("a/b/Game.JMAP.gz"));
    }
}

/// <summary>
/// Decompiles, lays out and renders every Blueprint of a real game. Needs test data, so it's skipped unless
/// BPGRAPH_PAKS (paks folder) and BPGRAPH_JMAP are set; BPGRAPH_AES and BPGRAPH_GAME (EGame name, default GAME_UE5_6)
/// are optional. BPGRAPH_LIMIT caps the number of packages. See ENVIRONMENT.md.
/// </summary>
public class BlueprintGraphGameTests(ITestOutputHelper output)
{
    private static readonly string OutputDir = Path.Combine(AppContext.BaseDirectory, "TestResults", "bp-renders");

    [Fact]
    public void EveryBlueprint_DecompilesAndRenders_WithoutThrowing()
    {
        var paks = Environment.GetEnvironmentVariable("BPGRAPH_PAKS");
        var jmapPath = Environment.GetEnvironmentVariable("BPGRAPH_JMAP");
        if (string.IsNullOrEmpty(paks) || string.IsNullOrEmpty(jmapPath))
            Assert.Skip("Set BPGRAPH_PAKS and BPGRAPH_JMAP to run against a game.");

        var game = Enum.Parse<EGame>(Environment.GetEnvironmentVariable("BPGRAPH_GAME") ?? "GAME_UE5_6");
        var aes = Environment.GetEnvironmentVariable("BPGRAPH_AES");
        var limit = int.TryParse(Environment.GetEnvironmentVariable("BPGRAPH_LIMIT"), out var l) ? l : int.MaxValue;

        var provider = new DefaultFileProvider(paks, SearchOption.TopDirectoryOnly, new VersionContainer(game));
        provider.MappingsContainer = new JmapTypeMappingsProvider(jmapPath);
        provider.Initialize();
        if (!string.IsNullOrEmpty(aes)) provider.SubmitKey(new FGuid(), new FAesKey(aes));
        provider.Mount();
        provider.ReadScriptData = true;

        var jmap = BlueprintDecompiler.GetJmap(jmapPath, out var jmapTime);
        output.WriteLine($"jmap {jmapTime.TotalMilliseconds:0} ms");

        var candidates = provider.Files.Values
            .Where(f => f.Extension == "uasset" && (f.NameWithoutExtension.StartsWith("BP_") || f.NameWithoutExtension.StartsWith("WBP_") || f.NameWithoutExtension.StartsWith("ABP_")))
            .OrderBy(f => f.Path).Take(limit).ToList();

        int documents = 0, notBlueprint = 0, pages = 0, clean = 0, warnings = 0, failed = 0, rendered = 0;
        var errors = new Dictionary<string, int>();
        var biggest = (Nodes: 0, Name: "", Png: Array.Empty<byte>());
        var viewport = new SKSize(1280, 800);

        foreach (var file in candidates)
        {
            BlueprintDocument document;
            try
            {
                document = BlueprintDecompiler.Open(provider.LoadPackage(file), file.NameWithoutExtension);
            }
            catch (BlueprintGraphException)
            {
                notBlueprint++;
                continue;
            }
            documents++;

            foreach (var page in document.Pages)
            {
                pages++;
                var result = BlueprintDecompiler.Decompile(document, page, jmap); // must not throw
                if (result.Error != null)
                {
                    failed++;
                    var key = result.Error.Length > 90 ? result.Error[..90] : result.Error;
                    errors[key] = errors.GetValueOrDefault(key) + 1;
                    continue;
                }
                if (result.Problems.Count > 0) warnings++; else clean++;

                var scene = new BlueprintGraphScene();
                scene.SetGraph(result.Graph);
                var view = new ViewTransform { Plot = scene.GetPlotRect(viewport) };
                if (scene.GetContentBounds() is { } bounds) view.Fit(bounds, scene.UniformScale, scene.MaxScale);
                var png = SceneImageExporter.RenderPng(scene, view, viewport, ViewerTheme.Dark, SceneImageExporter.Area.Viewport);
                Assert.True(png.Length > 0);
                rendered++;
                if (scene.NodeCount > biggest.Nodes && scene.NodeCount < 60)
                {
                    // Close-up at 1:1 on the leftmost node, where titles, pin names and value boxes are drawn.
                    var first = result.Graph.Nodes.Where(n => n != null).MinBy(n => n.X);
                    var close = new ViewTransform { Plot = view.Plot, ScaleX = 1, ScaleY = 1, OriginX = first.X - 40, OriginY = first.Y - 200 };
                    biggest = (scene.NodeCount, $"{file.NameWithoutExtension}.{page.Name}",
                        SceneImageExporter.RenderPng(scene, close, viewport, ViewerTheme.Dark, SceneImageExporter.Area.Viewport, 1f));
                }
            }
        }

        output.WriteLine($"{candidates.Count} candidates, {documents} Blueprints, {notBlueprint} not BP; {pages} pages: {clean} clean, {warnings} with warnings, {failed} failed; {rendered} rendered");
        foreach (var (error, count) in errors.OrderByDescending(e => e.Value)) output.WriteLine($"  {count}× {error}");

        if (biggest.Png.Length > 0)
        {
            Directory.CreateDirectory(OutputDir);
            File.WriteAllBytes(Path.Combine(OutputDir, $"{biggest.Name}.png"), biggest.Png);
        }

        Assert.True(documents > 0);
        Assert.True(clean > failed, "most pages should decompile");
    }
}
