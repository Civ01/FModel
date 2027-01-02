using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using CUE4Parse.Encryption.Aes;
using CUE4Parse.FileProvider;
using CUE4Parse.MappingsProvider;
using CUE4Parse.MappingsProvider.Jmap;
using CUE4Parse.MappingsProvider.Usmap;
using CUE4Parse.UE4.Objects.Core.Math;
using CUE4Parse.UE4.Objects.Core.Misc;
using CUE4Parse.UE4.Versions;
using FModel.Viewers.BlueprintGraph;
using FModel.Viewers.Core;
using SkiaSharp;
using UEBlueprintGraphViewer;
using UEBlueprintGraphViewer.Decompiler;
using UEBlueprintGraphViewer.Engine;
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
    public void LeftoverTemps_AreDescribedWithTheirEventAndUsers()
    {
        static GraphPinType T(PinType c) => new() { PinCategory = c };
        var evt = new K2Node_Event("OnPing", [], null);
        var property = (UEBlueprintGraphViewer.Engine.PropertyData) System.Runtime.CompilerServices.RuntimeHelpers.GetUninitializedObject(typeof(UEBlueprintGraphViewer.Engine.PropertyData));
        (property.Name, property.PinType) = ("Temp_bool_IsClosed_Variable", T(PinType.Bool));
        var temp = new K2Node_TemporaryVariable(property, null);
        var assign = new K2Node_AssignmentStatement(new GraphPin("Variable", EEdGraphPinDirection.EGPD_Input, T(PinType.Bool)),
            new GraphPin("Value", "true", EEdGraphPinDirection.EGPD_Input, T(PinType.Bool)), null);
        UEBlueprintGraphViewer.Engine.Utils.Connect(evt.ExecOutPin!, assign.ExecPin!);
        UEBlueprintGraphViewer.Engine.Utils.Connect(temp.VarPin, assign.VariablePin);
        Assert.Equal(["Temp_bool_IsClosed_Variable (Bool) in OnPing: set by Assign (= true); read by nothing"],
            UEBlueprintGraphViewer.Decompiler.LeftoverTemps.Describe([temp, assign]));

        var problem = BlueprintProblem.Parse("Found temps.\r\nline a\nline b", false);
        Assert.Equal("Found temps.", problem.Message);
        Assert.Equal("warning: Found temps.\n    line a\n    line b", problem.ToReport());
        Assert.Equal("warning: Found temps.\n    line a\n    … and 1 more", problem.ToReport(1));
        Assert.Null(BlueprintProblem.Parse("one line", true).Detail);
    }

    [Fact]
    public void FunctionFlags_ShortListHidesDefaults()
    {
        var bpDefault = CUE4Parse.UE4.Objects.UObject.EFunctionFlags.FUNC_Public | CUE4Parse.UE4.Objects.UObject.EFunctionFlags.FUNC_BlueprintCallable
            | CUE4Parse.UE4.Objects.UObject.EFunctionFlags.FUNC_BlueprintEvent | CUE4Parse.UE4.Objects.UObject.EFunctionFlags.FUNC_Event
            | CUE4Parse.UE4.Objects.UObject.EFunctionFlags.FUNC_HasDefaults;
        Assert.Empty(BlueprintGraphFlags.Describe(bpDefault));
        Assert.Equal(["Exec"], BlueprintGraphFlags.Describe(bpDefault | CUE4Parse.UE4.Objects.UObject.EFunctionFlags.FUNC_Exec));
        var rpc = CUE4Parse.UE4.Objects.UObject.EFunctionFlags.FUNC_Net | CUE4Parse.UE4.Objects.UObject.EFunctionFlags.FUNC_NetServer
            | CUE4Parse.UE4.Objects.UObject.EFunctionFlags.FUNC_NetReliable | CUE4Parse.UE4.Objects.UObject.EFunctionFlags.FUNC_Static;
        Assert.Equal(["Server, Reliable", "Static"], BlueprintGraphFlags.Describe(rpc));

        var names = BlueprintGraphFlags.Names(bpDefault | CUE4Parse.UE4.Objects.UObject.EFunctionFlags.FUNC_Exec);
        Assert.Equal(["FUNC_Exec", "FUNC_Event", "FUNC_Public", "FUNC_HasDefaults", "FUNC_BlueprintCallable", "FUNC_BlueprintEvent"], names);
        Assert.Equal("0x0C820A00", BlueprintGraphFlags.Hex(bpDefault | CUE4Parse.UE4.Objects.UObject.EFunctionFlags.FUNC_Exec));
        Assert.Equal(["FUNC_Exec | FUNC_Event | FUNC_Public |", "FUNC_HasDefaults | FUNC_BlueprintCallable | FUNC_BlueprintEvent"],
            BlueprintGraphFlags.NameLines(names).ToList());
    }

    [Fact]
    public void PropertyFlags_ShortListHidesDefaults()
    {
        var plain = CUE4Parse.UE4.Objects.UObject.EPropertyFlags.Edit | CUE4Parse.UE4.Objects.UObject.EPropertyFlags.BlueprintVisible
            | CUE4Parse.UE4.Objects.UObject.EPropertyFlags.ZeroConstructor | CUE4Parse.UE4.Objects.UObject.EPropertyFlags.DisableEditOnInstance
            | CUE4Parse.UE4.Objects.UObject.EPropertyFlags.IsPlainOldData | CUE4Parse.UE4.Objects.UObject.EPropertyFlags.NoDestructor
            | CUE4Parse.UE4.Objects.UObject.EPropertyFlags.HasGetValueTypeHash;
        Assert.Empty(BlueprintGraphFlags.Describe(plain));
        var replicated = plain | CUE4Parse.UE4.Objects.UObject.EPropertyFlags.Net | CUE4Parse.UE4.Objects.UObject.EPropertyFlags.RepNotify
            | CUE4Parse.UE4.Objects.UObject.EPropertyFlags.SaveGame;
        Assert.Equal(["Replicated (RepNotify)", "Save Game"], BlueprintGraphFlags.Describe(replicated));
        Assert.Equal(["CPF_Edit", "CPF_Net"], BlueprintGraphFlags.Names(CUE4Parse.UE4.Objects.UObject.EPropertyFlags.Edit | CUE4Parse.UE4.Objects.UObject.EPropertyFlags.Net));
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
        Assert.Contains("Target: KismetSystemLibrary  (Engine module)", lines); // where it's declared wasn't found
        Assert.Contains("Declared in: unknown (not in the loaded archives or mappings)", lines);
        Assert.Contains("Impure", lines);

        call.DeclaringClass = call.OuterName;
        lines = BlueprintGraphTooltips.ForNode(call).Select(l => l.Text).ToList();
        Assert.Contains("Declared in: KismetSystemLibrary  (Engine module)", lines);
        Assert.DoesNotContain(lines, l => l.StartsWith("Target"));

        var pure = new K2Node_CallFunction("GetActorLocation", "/Script/Engine.Actor", [], null, true) { NodeType = "K2Node_CallFunction" };
        Assert.Contains("Pure (no execution pins)", BlueprintGraphTooltips.ForNode(pure).Select(l => l.Text));
    }

    [Fact]
    public void NodeTooltip_TellsWhereMembersComeFrom()
    {
        const string self = "/Game/BP_Hero.BP_Hero_C";
        var document = new BlueprintDocument
        {
            Asset = null, ClassName = "BP_Hero_C", Pages = [], ClassPath = self,
            OverriddenFunctions = new Dictionary<string, string> { ["ReceiveTick"] = "/Script/Engine.Actor:ReceiveTick", ["OnHit"] = "/Game/BP_Base.BP_Base_C:OnHit" },
            OriginalFunctions = new Dictionary<string, string> { ["OnHit"] = "/Script/MyGame.MyActor:OnHit" },
        };
        string[] Lines(BPNode node) => BlueprintGraphTooltips.ForNode(node, false, document).Select(l => l.Text).Where(l => l.Contains("eclared") || l.StartsWith("Overrides")).ToArray();
        Assert.Equal(["Overrides: Actor  (Engine module)"], Lines(new K2Node_Event("ReceiveTick", [], null)));
        Assert.Equal(["Overrides: BP_Base  (/Game/BP_Base)", "First declared in: MyActor  (MyGame module)"], Lines(new K2Node_Event("OnHit", [], null)));
        Assert.Equal(["Declared in: this Blueprint"], Lines(new K2Node_Event("MyEvent", [], null)));

        // The owner is also on the variable's own pin, which is most of the node.
        var property = (UEBlueprintGraphViewer.Engine.PropertyData) System.Runtime.CompilerServices.RuntimeHelpers.GetUninitializedObject(typeof(UEBlueprintGraphViewer.Engine.PropertyData));
        (property.Name, property.Owner, property.PinType) = ("Health", self, new GraphPinType { PinCategory = PinType.Int });
        var get = new K2Node_VariableGet(property, "Health", null, null);
        Assert.Equal(["Get Health", "Class: K2Node_VariableGet", "Type: Integer", "Declared in: this Blueprint"], BlueprintGraphTooltips.ForNode(get, false, document).Take(4).Select(l => l.Text));
        Assert.Contains("Declared in: this Blueprint", BlueprintGraphTooltips.ForPin(get.VarPin, false, document).Select(l => l.Text));

        Assert.Equal("AITask  (AIModule)", BlueprintGraphTooltips.Owner("/Script/AIModule.AITask", document));
        Assert.Equal("Fire  (local variable)", BlueprintGraphTooltips.Owner(self + ":Fire", document));
        Assert.Null(BlueprintGraphTooltips.Owner("None", document));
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

        // A bigger font makes the card bigger, but never bigger than the viewport. Room for any font: the build machines' differ.
        viewport = new SKSize(4000, 1000);
        hovered = Render();
        try
        {
            BlueprintGraphScene.HoverFontSize = 18;
            var bigger = Render();
            Assert.NotEqual(hovered, bigger);
            File.WriteAllBytes(Path.Combine(AppContext.BaseDirectory, "TestResults", "bp-renders", "tooltip-pin-18.png"), bigger);
            BlueprintGraphScene.HoverFontSize = 500;
            Assert.Equal(BlueprintGraphScene.MaxHoverFontSize, BlueprintGraphScene.HoverFontSize);
            BlueprintGraphScene.HoverFontSize = 11;
            Assert.Equal(hovered, Render());
        }
        finally
        {
            BlueprintGraphScene.HoverFontSize = 11;
        }

        // Exports never show the card.
        viewport = new SKSize(800, 500);
        Assert.Equal(plainExport, SceneImageExporter.RenderPng(scene, view, viewport, ViewerTheme.Dark, SceneImageExporter.Area.Viewport, 1f));
        Assert.Null(scene.HoveredNode);
        Assert.Null(scene.HoveredNode);
    }
}

public class BlueprintClipboardTests
{
    private static GraphPinType T(PinType category, string obj = "") => new() { PinCategory = category, PinSubCategoryObject = obj };

    [Fact]
    public void Dragging_MovesNodesPinsAndWires_AndResetsWithTheGraph()
    {
        var (nodes, evt, print, branch) = Graph();
        foreach (var n in nodes)
        {
            (n.NodeWidth, n.NodeHeight) = (200, 100);
            foreach (var pin in n.Input) (pin.X, pin.Y) = (n.X, n.Y + 40);
            foreach (var pin in n.Output) (pin.X, pin.Y) = (n.X + 200, n.Y + 40);
        }
        var graph = new UEBlueprintGraphViewer.BPGraph();
        graph.Nodes.AddRange(nodes);
        var scene = new BlueprintGraphScene();
        scene.SetGraph(graph);
        var viewport = new SKSize(1000, 600);
        var view = new ViewTransform { Plot = scene.GetPlotRect(viewport), ScaleX = 0.5, ScaleY = 0.5, OriginX = -100, OriginY = -100 };
        var bounds = scene.GetContentBounds();
        var original = SceneImageExporter.RenderPng(scene, view, viewport, ViewerTheme.Dark, SceneImageExporter.Area.Viewport, 1f);

        Assert.False(scene.BeginDrag(view.ToScreen(250, 50), view)); // empty space: the canvas pans

        // Only the grabbed node moves; screen distance is divided by the zoom.
        Assert.True(scene.BeginDrag(view.ToScreen(print.X + 5, print.Y + 5), view));
        Assert.True(scene.DragBy(10, 300, view));
        Assert.True(scene.DragBy(-5, 0, view));
        scene.EndDrag();
        Assert.Equal((310f, 607f), (print.X, print.Y));
        Assert.Equal((310f, 647f), (print.ExecPin!.X, print.ExecPin.Y));
        Assert.Equal((0f, 600f), (evt.X, branch.X));
        Assert.NotEqual(bounds, scene.GetContentBounds());
        Assert.Contains("NodePosY=608", BlueprintClipboardExporter.Export(graph.Nodes, Context(EGame.GAME_UE5_6)).Text); // copies use the new spot

        // Wires end at the moved pins: same picture as a graph laid out that way from the start.
        var moved = SceneImageExporter.RenderPng(scene, view, viewport, ViewerTheme.Dark, SceneImageExporter.Area.Viewport, 1f);
        Assert.NotEqual(original, moved);
        var fresh = new BlueprintGraphScene();
        fresh.SetGraph(graph);
        Assert.Equal(SceneImageExporter.RenderPng(fresh, view, viewport, ViewerTheme.Dark, SceneImageExporter.Area.Viewport, 1f), moved);

        // Grabbing a selected node moves the whole selection; an unselected one moves alone.
        scene.ToggleAt(view.ToScreen(evt.X + 5, evt.Y + 5), view);
        scene.ToggleAt(view.ToScreen(branch.X + 5, branch.Y + 5), view);
        Assert.True(scene.BeginDrag(view.ToScreen(evt.X + 5, evt.Y + 5), view));
        scene.DragBy(20, 0, view);
        scene.EndDrag();
        Assert.Equal((40f, 640f, 310f), (evt.X, branch.X, print.X));
        Assert.Equal([evt, branch], scene.SelectedNodes); // still in graph order

        // Showing another graph puts everything back (graphs are cached and reused).
        scene.SetGraph(null);
        Assert.Equal((0f, 300f, 7f, 600f), (evt.X, print.X, print.Y, branch.X));
        scene.SetGraph(graph);
        Assert.Equal(bounds, scene.GetContentBounds());
        Assert.Equal(original, SceneImageExporter.RenderPng(scene, view, viewport, ViewerTheme.Dark, SceneImageExporter.Area.Viewport, 1f));
    }

    /// <summary>Custom event → PrintString("say \"hi\"") → Branch, laid out left to right.</summary>
    private static (List<BPNode> Nodes, BPNode Event, BPNode Print, BPNode Branch) Graph()
    {
        var evt = new K2Node_Event("OnPing", [new GraphPin("Count", EEdGraphPinDirection.EGPD_Output, T(PinType.Int))], null) { NodeType = "K2Node_Event", X = 0, Y = 0 };
        var target = new GraphPin("Target", "Default__KismetSystemLibrary", EEdGraphPinDirection.EGPD_Input, T(PinType.Class));
        target.HidePin();
        var print = new K2Node_CallFunction("PrintString", "/Script/Engine.KismetSystemLibrary",
        [
            target,
            new GraphPin("InString", "say \"hi\"\nnow", EEdGraphPinDirection.EGPD_Input, T(PinType.String)),
            new GraphPin("Duration", "2.000000", EEdGraphPinDirection.EGPD_Input, T(PinType.Float)),
        ], null, false) { NodeType = "K2Node_CallFunction", X = 300, Y = 7 };
        var branch = new K2Node_IfThenElse_ForTest();
        evt.ExecOutPin!.Connect(print.ExecPin!);
        print.ExecOutPin!.Connect(branch.Exec);
        return ([evt, print, branch], evt, print, branch);
    }

    private sealed class K2Node_IfThenElse_ForTest : BPNode
    {
        public readonly GraphPin Exec = new("execute", EEdGraphPinDirection.EGPD_Input, new GraphPinType { PinCategory = PinType.exec });
        public K2Node_IfThenElse_ForTest()
        {
            NodeType = "K2Node_IfThenElse";
            Name = "Branch";
            X = 600;
            AddInputPin(Exec);
        }
    }

    private static BlueprintClipboardContext Context(EGame game) => new()
    {
        PackagePath = "/Game/Test/BP_Test",
        GraphName = "EventGraph",
        Format = new BlueprintClipboardFormat(game),
    };

    [Theory]
    [InlineData(EGame.GAME_UE4_27, "(PinCategory=\"float\",ContainerType=Array)", "(PinCategory=\"struct\",PinSubCategoryObject=ScriptStruct'\"/Script/Engine.HitResult\"')")]
    [InlineData(EGame.GAME_UE5_6, "(PinCategory=\"real\",PinSubCategory=\"double\",ContainerType=Array)", "(PinCategory=\"struct\",PinSubCategoryObject=\"/Script/CoreUObject.ScriptStruct'/Script/Engine.HitResult'\")")]
    public void LocalVariables_AndSetByRef(EGame game, string doubles, string hit)
    {
        BPNode Local(string name, GraphPinType type)
        {
            var property = (UEBlueprintGraphViewer.Engine.PropertyData) System.Runtime.CompilerServices.RuntimeHelpers.GetUninitializedObject(typeof(UEBlueprintGraphViewer.Engine.PropertyData));
            (property.Name, property.PinType) = (name, type);
            return new K2Node_TemporaryVariable(property, null) { NodeType = "K2Node_TemporaryVariable" };
        }
        var counter = Local("Temp_int_Loop_Counter_Variable_3", T(PinType.Int));
        var assign = new K2Node_AssignmentStatement(new GraphPin("Variable", EEdGraphPinDirection.EGPD_Input, T(PinType.Int)),
            new GraphPin("Value", "5", EEdGraphPinDirection.EGPD_Input, T(PinType.Int)), null) { NodeType = "K2Node_AssignmentStatement" };
        UEBlueprintGraphViewer.Engine.Utils.Connect(counter.Output[0], assign.VariablePin);
        var setRef = new K2Node_VariableSet(null, new GraphPin("New value", "7", EEdGraphPinDirection.EGPD_Input, T(PinType.Int)),
            new GraphPin("Reference", EEdGraphPinDirection.EGPD_Input, T(PinType.Int)), null) { NodeType = "K2Node_VariableSet" };

        var clip = BlueprintClipboardExporter.Export([counter, assign, setRef, Local("Temp_real_Variable", T(PinType.Double) with { ContainerType = EPinContainerType.Array }),
            Local("Temp_struct_Variable", T(PinType.Struct, "/Script/Engine.HitResult"))], Context(game));
        BlueprintClipboardCheck.Validate(clip);

        Assert.Empty(clip.Skipped);
        Assert.Equal(1, clip.LinkCount);
        string[] expected = ["VariableType=(PinCategory=\"int\")", "bCommentBubbleVisible=True", "NodeComment=\"Loop Counter\"", $"VariableType={doubles}", $"VariableType={hit}",
            "Class=/Script/BlueprintGraph.K2Node_AssignmentStatement ", "Class=/Script/BlueprintGraph.K2Node_VariableSetRef ", "PinName=\"Target\"", "PinName=\"Value\""];
        Assert.All(expected, e => Assert.Contains(e, clip.Text));
    }

    [Fact]
    public void Ue56_UsesTopLevelPathsRealPinsAndExportPath()
    {
        var (nodes, _, _, _) = Graph();
        var clip = BlueprintClipboardExporter.Export(nodes, Context(EGame.GAME_UE5_6));
        BlueprintClipboardCheck.Validate(clip);
        var text = clip.Text;

        Assert.Equal(2, clip.NodeCount); // the test Branch class isn't a known K2 node type → skipped
        Assert.Single(clip.Skipped);
        Assert.Contains("Begin Object Class=/Script/BlueprintGraph.K2Node_CustomEvent Name=\"K2Node_CustomEvent_0\" ExportPath=\"/Script/BlueprintGraph.K2Node_CustomEvent'/Game/Test/BP_Test.BP_Test:EventGraph.K2Node_CustomEvent_0'\"", text);
        Assert.Contains("CustomFunctionName=\"OnPing\"", text);
        Assert.Contains("FunctionReference=(MemberParent=\"/Script/CoreUObject.Class'/Script/Engine.KismetSystemLibrary'\",MemberName=\"PrintString\")", text);
        Assert.Contains("PinName=\"self\",PinFriendlyName=NSLOCTEXT(\"K2Node\", \"Target\", \"Target\"),PinType.PinCategory=\"object\",PinType.PinSubCategory=\"\",PinType.PinSubCategoryObject=\"/Script/CoreUObject.Class'/Script/Engine.KismetSystemLibrary'\"", text);
        Assert.Contains("DefaultObject=\"/Script/Engine.Default__KismetSystemLibrary\"", text);
        Assert.Contains("DefaultValue=\"say \\\"hi\\\"\\nnow\"", text);
        Assert.Contains("PinType.PinCategory=\"real\",PinType.PinSubCategory=\"float\"", text);
        Assert.Contains("PinType.bSerializeAsSinglePrecisionFloat=False", text);
        Assert.Contains("DefaultValue=\"2.000000\"", text); // editor style: 6 decimals
        Assert.Contains("NodePosY=0", text); // 7 snaps to the 16 px grid
        Assert.Equal(1, clip.LinkCount);  // the link to the skipped Branch is dropped
        Assert.EndsWith("End Object\r\n", text);
    }

    [Fact]
    public void MakeStruct_UsesStructAndMemberNames()
    {
        var member = new GraphPin("MemberVar_0", "true", EEdGraphPinDirection.EGPD_Input, T(PinType.Bool));
        var make = new K2Node_MakeStruct("BP_Struct", [member], null)
        {
            NodeType = "K2Node_MakeStruct",
            StructPath = "/Game/Mods/X/BP_Struct.BP_Struct",
            MemberNames = ["MemberVar_0_BA56A81945C66230D62C13BF97243E88"],
        };
        var text = BlueprintClipboardExporter.Export([make], Context(EGame.GAME_UE5_6)).Text;

        Assert.Contains("Class=/Script/BlueprintGraph.K2Node_MakeStruct", text);
        Assert.Contains("StructType=\"/Script/CoreUObject.UserDefinedStruct'/Game/Mods/X/BP_Struct.BP_Struct'\"", text);
        Assert.Contains("PinName=\"MemberVar_0_BA56A81945C66230D62C13BF97243E88\"", text);
        Assert.Contains("PinName=\"BP_Struct\"", text);
        Assert.Contains("DefaultValue=\"true\"", text);
    }

    [Theory]
    [InlineData(EGame.GAME_UE5_4, "\"/Script/Engine.UserDefinedStruct'/Game/S.S'\"")]
    [InlineData(EGame.GAME_UE5_5, "\"/Script/CoreUObject.UserDefinedStruct'/Game/S.S'\"")]
    [InlineData(EGame.GAME_UE4_27, "UserDefinedStruct'\"/Game/S.S\"'")]
    public void UserDefinedStruct_MovedToCoreUObjectIn55(EGame game, string expected)
    {
        Assert.Equal(expected, BlueprintClipboardExporter.ObjectRef("/Script/Engine.UserDefinedStruct", "/Game/S.S", new BlueprintClipboardFormat(game)));
    }

    [Theory]
    [InlineData("Sandfox/Content/Mods/X/Actor.Actor_C", "/Game/Mods/X/Actor.Actor_C")]
    [InlineData("/Game/Mods/X/Actor.Actor_C", "/Game/Mods/X/Actor.Actor_C")]
    [InlineData("TheIsle/Plugins/Foo/Bar/Content/BP_A.BP_A_C", "/Bar/BP_A.BP_A_C")]
    [InlineData("/Script/Engine.Actor", "/Script/Engine.Actor")]
    public void NormalizePath_MapsDiskPathsToMountPoints(string path, string expected)
    {
        Assert.Equal(expected, BlueprintClipboardExporter.NormalizePath(path));
    }

    [Fact]
    public void AIMoveTo_HasItsOwnNodeClass()
    {
        var node = new K2Node_AsyncTask("AI MoveTo", "CreateMoveToProxyObject", "/Script/AIModule.AIBlueprintHelperLibrary", [], null) { ProxyClass = "/Script/AIModule.AIAsyncTaskBlueprintProxy" };
        var clip = BlueprintClipboardExporter.Export([node], Context(EGame.GAME_UE5_6));
        Assert.Contains("Class=/Script/AIGraph.K2Node_AIMoveTo ", clip.Text);
        Assert.DoesNotContain("ProxyFactory", clip.Text);
    }

    [Fact]
    public void AbilityTask_HasItsOwnNodeClass()
    {
        var context = Context(EGame.GAME_UE5_6) with { IsAbilityTask = path => path == "/Script/Game.MyAbilityTask" };
        string Copy(string type, BlueprintClipboardContext from) => BlueprintClipboardExporter.Export([new K2Node_AsyncTask("Wait", "Wait", type, [], null) { ProxyClass = type, ActivateFunction = "ReadyForActivation" }], from).Text;

        Assert.Contains("Class=/Script/GameplayAbilitiesEditor.K2Node_LatentAbilityCall ", Copy("/Script/Game.MyAbilityTask", context));
        Assert.Contains("Class=/Script/GameplayAbilitiesEditor.K2Node_LatentAbilityCall ", Copy("/Script/GameplayAbilities.AbilityTask_WaitDelay", Context(EGame.GAME_UE5_6))); // the engine's, without a jmap
        Assert.Contains("Class=/Script/GameplayTasksEditor.K2Node_LatentGameplayTaskCall ", Copy("/Script/AIModule.AITask_MoveTo", context));
        Assert.Equal("", Copy("/Script/Game.SomethingElse", context)); // unknown: left out
    }

    [Fact]
    public void WidgetAnimationNodes_AreCopiedAsSuch()
    {
        var text = BlueprintClipboardExporter.Export([new K2Node_WidgetAnimationEvent("Evt_1", WidgetAnimationEventType.Finished, "FadeIn", "Menu", null)], Context(EGame.GAME_UE4_27)).Text;
        Assert.Contains("Class=/Script/UMGEditor.K2Node_WidgetAnimationEvent ", text);
        Assert.Contains("Action=Finished", text);
        Assert.Contains("AnimationPropertyName=\"FadeIn\"", text);
        Assert.Contains("UserTag=\"Menu\"", text);
        Assert.Contains("EventReference=(MemberParent=Package'\"/Script/UMG\"')", text);
        text = BlueprintClipboardExporter.Export([new K2Node_WidgetAnimationEvent("Evt_1", WidgetAnimationEventType.Started, "FadeIn", "None", null)], Context(EGame.GAME_UE4_27)).Text;
        Assert.DoesNotContain("Action=", text);
        Assert.DoesNotContain("UserTag", text);
    }

    [Theory]
    [InlineData("CreatePlayAnimationProxyObject", "K2Node_PlayAnimation")]
    [InlineData("CreatePlayAnimationTimeRangeProxyObject", "K2Node_PlayAnimationTimeRange")]
    [InlineData("NewPlayAnimationProxyObject", "K2Node_PlayAnimation2")]
    [InlineData("NewPlayAnimationTimeRangeProxyObject", "K2Node_PlayAnimationTimeRange2")]
    public void PlayAnimationWithFinishedEvent_HasAClassPerFunction(string factory, string type)
    {
        const string proxy = "/Script/UMG.WidgetAnimationPlayCallbackProxy";
        var node = new K2Node_AsyncTask("Play Animation", factory, proxy, [], null) { ProxyClass = proxy };
        Assert.Contains($"Class=/Script/UMGEditor.{type} ", BlueprintClipboardExporter.Export([node], Context(EGame.GAME_UE5_6)).Text);
    }

    [Fact]
    public void Numbers_HaveADecimalPoint_WhateverWindowsUses()
    {
        var before = Thread.CurrentThread.CurrentCulture;
        try
        {
            Thread.CurrentThread.CurrentCulture = new System.Globalization.CultureInfo("tr-TR");
            Assert.Equal("0.75", BlueprintDecompiler.Isolated(() => 0.75f.ToString(), TimeSpan.FromSeconds(10), out _, out _));
        }
        finally { Thread.CurrentThread.CurrentCulture = before; }
    }

    [Fact]
    public void Layout_KeepsWhatNothingLeadsTo()
    {
        static K2Node_CallFunction Call(string name) => new(name, "/Script/Game.Player", [], null, false);
        var (entry, a, b, unread) = (new K2Node_FunctionEntry("Run", [], null), Call("A"), Call("B"), new K2Node_CallFunction("Get", "/Script/Game.Player", [new GraphPin("ReturnValue", EEdGraphPinDirection.EGPD_Output, T(PinType.Int))], null, true));
        var timeline = new K2Node_Timeline("Never Played", [], null);
        // A loop without a way in used to be impossible: such nodes weren't laid out at all.
        Utils.Connect(a.ExecOutPin, b.ExecPin);
        Utils.Connect(b.ExecOutPin, a.ExecPin);
        var graph = new BPGraph { Nodes = [entry, a, b, unread, timeline] };
        graph.LayoutNodesMsagl(null);

        Assert.Equivalent(new HashSet<BPNode> { entry, a, b, timeline }, graph.Nodes.ToHashSet());
        Assert.Equal([unread], graph.Unused);
        Assert.Equal(4, graph.Nodes.Select(n => (n.X, n.Y)).Distinct().Count());
    }

    [Fact]
    public void UnreadNodes_GoWithWhatWasOnlyThereForThem()
    {
        static GraphPin Pin(string name, EEdGraphPinDirection direction) => new(name, direction, T(PinType.Int));
        K2Node_CallFunction Pure(string name, params GraphPin[] pins) => new(name, "/Script/Game.Player", [.. pins, Pin("ReturnValue", EEdGraphPinDirection.EGPD_Output)], null, true);
        var (shared, single) = (Pure("Shared"), Pure("Single"));
        var unread = Pure("Unread", Pin("A", EEdGraphPinDirection.EGPD_Input), Pin("B", EEdGraphPinDirection.EGPD_Input));
        var other = Pure("Other", Pin("A", EEdGraphPinDirection.EGPD_Input));
        Utils.Connect(shared.Output[0], unread.Input[0]);
        Utils.Connect(single.Output[0], unread.Input[1]);
        Utils.Connect(shared.Output[0], other.Input[0]);
        var graph = new BPGraph { Nodes = [shared, single, unread, other] };
        graph.RemoveUnread(shared); // read by two
        Assert.Equal(4, graph.Nodes.Count);
        graph.RemoveUnread(unread);
        Assert.Equal([shared, other], graph.Nodes);
    }

    /// <summary>Numbers from sample 33: "Run on Server" with Reliable, and "Multicast".</summary>
    [Theory]
    [InlineData(EGame.GAME_UE4_27, 0x0C2200C0u, "FunctionFlags=2097344")]
    [InlineData(EGame.GAME_UE4_27, 0x0C024040u, "FunctionFlags=16448")]
    [InlineData(EGame.GAME_UE5_6, 0x0C2200C0u, "FunctionFlags=203555008")]
    [InlineData(EGame.GAME_UE5_6, 0x0C024040u, "FunctionFlags=201474112")]
    [InlineData(EGame.GAME_UE4_27, 0x0C020000u, null)]
    [InlineData(EGame.GAME_UE5_6, 0x0C020000u, null)]
    public void CustomEvents_KeepTheirReplication(EGame game, uint flags, string expected)
    {
        var copied = BlueprintClipboardExporter.Export([new K2Node_Event("Fire", [], null) { FunctionFlags = (CUE4Parse.UE4.Objects.UObject.EFunctionFlags) flags }], Context(game)).Text;
        if (expected == null) Assert.DoesNotContain("FunctionFlags", copied);
        else Assert.Contains($"   {expected}\r\n", copied);
    }

    [Fact]
    public void EnumValues_AreShownAndCopiedByName()
    {
        var mappings = new TypeMappings();
        mappings.Enums["EMode"] = new Dictionary<long, string> { [0] = "Forward", [1] = "Reverse" };
        var values = new EnumValues(null, new GameSettings { Jmap = BlueprintDecompiler.GetClassData(null, mappings, null, out _) });
        const string path = "/Script/Game.EMode";
        GraphPin Pin(string name, string value, string type = "") => new(name, value, EEdGraphPinDirection.EGPD_Input, T(PinType.Byte, type));

        var (typed, unknown, plain) = (Pin("Mode", "1", path), Pin("Other", "7", path), Pin("Byte", "1"));
        var (a, b) = (Pin("A", "", path), Pin("B", "1"));
        var source = new GraphPin("Mode", EEdGraphPinDirection.EGPD_Output, T(PinType.Byte, path));
        Utils.Connect(source, a);
        var call = new K2Node_CallFunction("Play", "/Script/Game.Player", [typed, unknown, plain], null, false);
        var equal = new K2Node_PromotableOperator("EqualEqual_ByteByte", [a, b, new GraphPin("ReturnValue", EEdGraphPinDirection.EGPD_Output, T(PinType.Bool))], null);
        values.Apply([call, equal]);

        Assert.Equal(["Reverse", "7", "1"], new[] { typed, unknown, plain }.Select(p => p.Value));
        Assert.Contains("DefaultValue=\"Reverse\"", BlueprintClipboardExporter.Export([call], Context(EGame.GAME_UE5_6)).Text);
        Assert.Equal(("Reverse", path), (b.Value, b.PinType.PinSubCategoryObject));
        var copied = BlueprintClipboardExporter.Export([equal], Context(EGame.GAME_UE4_27)).Text;
        Assert.Contains("Class=/Script/BlueprintGraph.K2Node_EnumEquality ", copied);
        Assert.Contains("DefaultValue=\"Reverse\"", copied);

        // Two different enums can only have been compared as bytes (sample 31).
        var (one, other) = (Pin("A", "", path), Pin("B", "", "/Script/Game.EOther"));
        var unequal = new K2Node_PromotableOperator("NotEqual_ByteByte", [one, other, new GraphPin("ReturnValue", EEdGraphPinDirection.EGPD_Output, T(PinType.Bool))], null);
        Assert.Contains("Class=/Script/BlueprintGraph.K2Node_CallFunction ", BlueprintClipboardExporter.Export([unequal], Context(EGame.GAME_UE4_27)).Text);

        // A Select over an enum has a pin per entry.
        var index = Pin("Index", "");
        Utils.Connect(source, index);
        var select = new K2Node_Select(index, [Pin("0", "5"), Pin("1", "6")], null);
        values.Apply([select]);
        Assert.Equal(["EMode::Forward", "EMode::Reverse"], select.Cases.Select(c => c.PinName.Contains("::") ? c.PinName : $"EMode::{c.PinName}"));
        copied = BlueprintClipboardExporter.Export([select], Context(EGame.GAME_UE4_27)).Text;
        Assert.Contains("EnumEntries(1)=\"Reverse\"", copied);
        Assert.Contains("PinName=\"Reverse\"", copied);

        // A Blueprint's enum: what's shown isn't what's copied.
        var own = new EnumData("/Game/E_Mode.E_Mode") { Elements = { ["E_Mode::NewEnumerator1"] = 1 }, DisplayNames = { ["NewEnumerator1"] = "Very Fast" } };
        Assert.Equal("Very Fast", own.DisplayName(own.EntryOf(1)!));
        Assert.Null(own.EntryOf(2));
    }

    [Theory] // samples 02 and 27 in 4.27 and 5.6; the rest from the engine's FTypePromotion
    [InlineData(EGame.GAME_UE4_27, "Add_VectorVector", PinType.Struct, "K2Node_CommutativeAssociativeBinaryOperator", false)]
    [InlineData(EGame.GAME_UE4_27, "Less_IntInt", PinType.Int, "K2Node_CallFunction", false)]
    [InlineData(EGame.GAME_UE5_3, "Less_IntInt", PinType.Int, "K2Node_PromotableOperator", false)] // the name isn't stored yet
    [InlineData(EGame.GAME_UE5_6, "Add_VectorVector", PinType.Struct, "K2Node_PromotableOperator", true)]
    [InlineData(EGame.GAME_UE5_6, "EqualEqual_ObjectObject", PinType.Object, "K2Node_PromotableOperator", true)]
    [InlineData(EGame.GAME_UE5_6, "EqualEqual_StriStri", PinType.String, "K2Node_CallFunction", false)]
    [InlineData(EGame.GAME_UE5_6, "Subtract_DateTimeDateTime", PinType.Struct, "K2Node_CallFunction", false)]
    [InlineData(EGame.GAME_UE5_6, "BooleanAND", PinType.Bool, "K2Node_CommutativeAssociativeBinaryOperator", false)]
    public void Operators_HaveTheNodeOfTheirVersion(EGame game, string function, PinType type, string node, bool named)
    {
        GraphPin[] pins = [new("A", EEdGraphPinDirection.EGPD_Input, T(type)), new("B", EEdGraphPinDirection.EGPD_Input, T(type)), new("ReturnValue", EEdGraphPinDirection.EGPD_Output, T(type))];
        var text = BlueprintClipboardExporter.Export([new K2Node_CallFunction(function, "/Script/Engine.KismetMathLibrary", [.. pins], null, true)], Context(game)).Text;
        Assert.Contains($"Class=/Script/BlueprintGraph.{node} ", text);
        Assert.Equal(named, text.Contains($"OperationName=\"{function.Split('_')[0]}\""));
    }

    [Fact]
    public void InputEvents_AreCopiedWithKeyAndFlags()
    {
        var text = BlueprintClipboardExporter.Export(
        [
            new K2Node_InputKey("InpActEvt_Ctrl_E_K2Node_InputKeyEvent_0", "Ctrl E", [], null) { InputProperties = ["InputKey=E", "bConsumeInput=False", "bControl=True"] },
            new K2Node_InputDebugKey("InpActEvt_E_K2Node_InputDebugKeyEvent_1", "Debug Key E", [], null) { InputProperties = ["InputKey=E"] },
            new K2Node_InputAction("InpActEvt_Jump_K2Node_InputActionEvent_2", "InputAction Jump", [], null),
            new K2Node_InputAxisKey("InpAxisKeyEvt_MouseX_K2Node_InputAxisKeyEvent_3", "MouseX", [], null) { InputProperties = ["AxisKey=MouseX"] },
        ], Context(EGame.GAME_UE4_27)).Text.ReplaceLineEndings("\n");

        Assert.Contains("Class=/Script/BlueprintGraph.K2Node_InputKey Name=\"K2Node_InputKey_0\"\n   InputKey=E\n   bConsumeInput=False\n   bControl=True\n", text);
        Assert.Contains("Class=/Script/InputBlueprintNodes.K2Node_InputDebugKey Name=\"K2Node_InputDebugKey_0\"\n   InputKey=E\n", text);
        Assert.Contains("   InputActionName=\"Jump\"\n", text);
        Assert.Contains("Class=/Script/BlueprintGraph.K2Node_InputAxisKeyEvent Name=\"K2Node_InputAxisKeyEvent_0\"\n   AxisKey=MouseX\n", text);
        Assert.Contains("CustomFunctionName=\"InpAxisKeyEvt_MouseX_K2Node_InputAxisKeyEvent_3\"", text);
    }

    [Fact]
    public void CreateEvent_AndInterfaceEvent_AreCopiedAsSuch()
    {
        var create = new K2Node_CreateDelegate("Refresh", new GraphPin("Object", "", EEdGraphPinDirection.EGPD_Input, Utils.MakePinType(PinType.Object)), null);
        var copied = BlueprintClipboardExporter.Export([create], Context(EGame.GAME_UE5_6)).Text;
        Assert.Contains("SelectedFunctionName=\"Refresh\"", copied);
        Assert.Contains("PinName=\"self\"", copied);
        Assert.Contains("PinName=\"OutputDelegate\"", copied);

        var context = Context(EGame.GAME_UE5_6) with { OverriddenFunction = name => name == "Open" ? "/Game/BPI_Door.BPI_Door_C:Open" : null };
        var text = BlueprintClipboardExporter.Export([new K2Node_Event("Open", [], null)], context).Text;
        Assert.Contains("Class=/Script/BlueprintGraph.K2Node_Event ", text);
        Assert.Contains("EventReference=(MemberParent=\"/Script/Engine.BlueprintGeneratedClass'/Game/BPI_Door.BPI_Door_C'\",MemberName=\"Open\")", text);
    }

    [Theory]
    [InlineData(EGame.GAME_UE4_27, true, "bIsPureCast=True")]
    [InlineData(EGame.GAME_UE5_7, false, null)]
    [InlineData(EGame.GAME_UE5_8, true, "PureState=Pure")]
    [InlineData(EGame.GAME_UE5_8, false, "PureState=Impure")]
    public void CastPurity_IsPureStateFrom58(EGame game, bool pure, string expected)
    {
        Assert.Equal(expected, new BlueprintClipboardFormat(game).CastPurity(pure));
    }

    [Theory]
    [InlineData(EGame.GAME_UE4_27, "bIsPureFunc")]
    [InlineData(EGame.GAME_UE5_4, "bIsPureFunc")]
    [InlineData(EGame.GAME_UE5_5, "bDefaultsToPureFunc")]
    [InlineData(EGame.GAME_UE5_6, "bDefaultsToPureFunc")]
    public void PureFuncFlag_RenamedIn55(EGame game, string flag)
    {
        Assert.Equal(flag, new BlueprintClipboardFormat(game).PureFuncFlag);
    }

    [Fact]
    public void Ue427_UsesOldPathsAndFloatPins()
    {
        var (nodes, _, _, _) = Graph();
        var text = BlueprintClipboardExporter.Export(nodes, Context(EGame.GAME_UE4_27)).Text;
        Assert.DoesNotContain("ExportPath=", text);
        Assert.Contains("MemberParent=Class'\"/Script/Engine.KismetSystemLibrary\"'", text);
        Assert.Contains("PinType.PinCategory=\"float\",PinType.PinSubCategory=\"\"", text);
        Assert.DoesNotContain("bSerializeAsSinglePrecisionFloat", text);
    }

    [Fact]
    public void OverriddenEvents_AreEventNodesWithTheirParent()
    {
        var evt = new K2Node_Event("ReceiveBeginPlay", [], null) { NodeType = "K2Node_Event" };
        var context = Context(EGame.GAME_UE5_6) with { OverriddenFunction = n => n == "ReceiveBeginPlay" ? "/Script/Engine.Actor:ReceiveBeginPlay" : null };
        var text = BlueprintClipboardExporter.Export([evt], context).Text;
        Assert.Contains("Class=/Script/BlueprintGraph.K2Node_Event ", text);
        Assert.Contains("EventReference=(MemberParent=\"/Script/CoreUObject.Class'/Script/Engine.Actor'\",MemberName=\"ReceiveBeginPlay\")", text);
        Assert.Contains("bOverrideFunction=True", text);
        Assert.Contains("PinName=\"then\",Direction=\"EGPD_Output\"", text);
    }

    [Theory]
    [InlineData("/Script/CoreUObject.Vector", "(X=1.000 Y=2.300 Z=-4.000)", "1.000000,2.300000,-4.000000")]
    [InlineData("/Script/CoreUObject.Rotator", "(P=0 Y=90 R=0)", "0.000000,90.000000,0.000000")]
    [InlineData("/Script/CoreUObject.LinearColor", "(R=0.216667; G=0; B=0.03504; A=1)", "(R=0.216667,G=0.000000,B=0.035040,A=1.000000)")]
    [InlineData("/Script/InputCore.Key", "(KeyName=Tilde)", "Tilde")]
    [InlineData("/Script/CoreUObject.Transform", "{T:X=1.000 Y=-2.500 Z=0.000 R:P=0.000 Y=90.000 R=0.000 S:X=1.000 Y=1.000 Z=0.0001}", "1.000000,-2.500000,0.000000|0.000000,90.000000,0.000000|1.000000,1.000000,0.000100")]
    [InlineData("/Script/CoreUObject.Transform", "(Rotation=(X=0 Y=0 Z=0 W=1) Translation=(X=1 Y=2 Z=3))", "(Rotation=(X=0 Y=0 Z=0 W=1) Translation=(X=1 Y=2 Z=3))")]
    public void StructDefaults_UseEditorText(string type, string value, string expected)
    {
        Assert.Equal(expected, BlueprintClipboardExporter.StructDefault(type, value));
    }

    [Fact]
    public void TransformConstant_KeepsRoundAngles()
    {
        // 90 degrees of yaw, as stored: turning it back gives 89.999992.
        var half = MathF.Sqrt(0.5f);
        var constant = (CUE4Parse.UE4.Kismet.EX_TransformConst) System.Runtime.CompilerServices.RuntimeHelpers.GetUninitializedObject(typeof(CUE4Parse.UE4.Kismet.EX_TransformConst));
        constant.Value = new FTransform(new FQuat(0, 0, half, half), new FVector(1f / 3, 0, 0), new FVector(1, 1, 1));
        Assert.True(Utils.ParseConstExpr(constant, null, out var value, out _));
        Assert.Equal("0.333333,0.000000,0.000000|0.000000,90.000000,0.000000|1.000000,1.000000,1.000000", BlueprintClipboardExporter.StructDefault("/Script/CoreUObject.Transform", value));
    }

    [Fact]
    public void StandardMacros_MapToEngineGraphNames()
    {
        Assert.Equal("ForEachLoop", BlueprintClipboardExporter.StandardMacroGraph("For Each Loop"));
        Assert.Equal("ForEachLoopWithBreak", BlueprintClipboardExporter.StandardMacroGraph("For Each Loop with Break"));
        Assert.Equal("IsValid", BlueprintClipboardExporter.StandardMacroGraph("Is Valid"));
        Assert.Null(BlueprintClipboardExporter.StandardMacroGraph("Foreach Enum"));
    }

    [Fact]
    public void Selection_MarqueeToggleClear()
    {
        var (nodes, evt, print, _) = Graph();
        foreach (var n in nodes) { n.NodeWidth = 200; n.NodeHeight = 80; }
        var graph = new UEBlueprintGraphViewer.BPGraph();
        graph.Nodes.AddRange(nodes);
        var scene = new BlueprintGraphScene();
        scene.SetGraph(graph);
        var view = new ViewTransform { Plot = new SKRect(0, 0, 1000, 500), ScaleX = 1, ScaleY = 1, OriginX = 0, OriginY = 0 };
        var changes = 0;
        scene.SelectionChanged += () => changes++;

        Assert.True(scene.SelectInRect(new SKRect(-10, -10, 350, 50), view, additive: false));
        Assert.Equal([evt, print], scene.SelectedNodes);
        Assert.False(scene.SelectInRect(new SKRect(-10, -10, 350, 50), view, additive: false)); // same set: no change
        Assert.True(scene.ToggleAt(view.ToScreen(10, 10), view));
        Assert.Equal([print], scene.SelectedNodes);
        Assert.True(scene.SelectInRect(new SKRect(590, -10, 700, 50), view, additive: true));
        Assert.Equal(2, scene.SelectedCount);
        Assert.True(scene.ClearSelection());
        Assert.False(scene.ClearSelection());
        Assert.Equal(4, changes);

        scene.SelectAll();
        scene.SetGraph(graph); // a new graph drops the selection
        Assert.Equal(0, scene.SelectedCount);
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

    [Fact]
    public void OtherMappings_GiveMembersAndEnums()
    {
        var mappings = new TypeMappings();
        mappings.Types["Actor"] = new Struct(mappings, "Actor", null, new Dictionary<int, PropertyInfo> { [0] = new(0, "Tags", new PropertyType("ArrayProperty", innerType: new PropertyType("NameProperty"))) }, 1);
        mappings.Types["Pawn"] = new Struct(mappings, "Pawn", "Actor", new Dictionary<int, PropertyInfo>
        {
            [2] = new(2, "Role", new PropertyType("ByteProperty", enumName: "ENetRole")),
            [1] = new(1, "Slots", new PropertyType("IntProperty"), 2), [0] = new(0, "Slots", new PropertyType("IntProperty"), 2), // a fixed array
            [3] = new(3, "Speed", new PropertyType("StructProperty", "Vector")),
        }, 4);
        mappings.Enums["ENetRole"] = new Dictionary<long, string> { [3] = "ROLE_Authority" };

        var data = BlueprintDecompiler.GetClassData("C:/x/Game.usmap", mappings, null, out _);
        Assert.False(data.HasFunctions);
        Assert.Same(data, BlueprintDecompiler.GetClassData(null, mappings, null, out _));
        var pawn = data.GetObjectData("/Script/Engine.Pawn");
        Assert.Equal(["Slots : Integer", "Role : ENetRole (Enum, Byte)", "Speed : Vector", "Tags : Array of Name"], pawn.GetAllProperties().Select(p => $"{p.Name} : {BlueprintGraphTooltips.TypeName(p.PinType)}"));
        Assert.Equal(BlueprintGraphColors.VectorPin, BlueprintGraphColors.PinColor(pawn.Properties["Speed"].PinType)); // also without the game's list of paths
        Assert.Equal(3, data.TryFindEnum("/Script/Engine.ENetRole").Elements["ROLE_Authority"]);
        Assert.Null(data.GetObjectData("/Script/Engine.Gun"));

        Assert.False(BlueprintDecompiler.GetClassData(null, null, null, out _).HasFunctions); // no mappings at all
    }

    [Theory]
    [InlineData("KismetMathLibrary", "FClamp", true, true, true)]
    [InlineData("KismetArrayLibrary", "Array_Add", true, false, true)]
    [InlineData("KismetArrayLibrary", "Array_Get", true, true, true)]
    [InlineData("GameplayStatics", "GetAllActorsOfClass", true, false, true)] // named like a pure one
    [InlineData("AITask_MoveTo", "AIMoveTo", true, false, false)]
    [InlineData("GameHero", "GetHealth", false, true, false)]
    [InlineData("GameHero", "bIsDead", false, true, false)]
    [InlineData("GameHero", "K2_SpawnGun", false, false, false)]
    [InlineData("GameHero", "GetOrCreateGun", false, false, false)]
    [InlineData("ABP_Hero_C", "TryGetPawnOwner", false, true, false)] // AnimInstance's
    public void Purity_WithoutFlags(string library, string function, bool isStatic, bool pure, bool certain)
    {
        Assert.Equal(pure, KnownFunctions.IsPure(library, function, isStatic, out var isCertain));
        Assert.Equal(certain, isCertain);
    }

    [Fact]
    public void Tooltip_NamesTheStructAMemberIsReadFrom()
    {
        var type = new GraphPinType { PinCategory = PinType.Struct, PinSubCategoryObject = "/Script/Paper2D.SpriteFrame" };
        var target = new GraphPin("", EEdGraphPinDirection.EGPD_Input, type);
        var get = new K2Node_VariableGet(new PropertyData("Flipbook", "/Script/Paper2D.SpriteFrame", "ObjectProperty", 0, "", "None", "None", "None", "", ""), "Flipbook", target, null);
        Assert.Equal(["SpriteFrame", "Input  ·  SpriteFrame (Structure)"], BlueprintGraphTooltips.ForPin(get.TargetPin).Take(2).Select(l => l.Text));
    }

    private static BlueprintDocument Hero(params BlueprintPage[] pages) => new()
    {
        Asset = null, ClassName = "BP_Hero_C", Pages = pages, ClassPath = "/Game/BP_Hero.BP_Hero_C",
        ImplementedFunctions = new Dictionary<string, string> { ["Open"] = "/Game/BPI_Door.BPI_Door_C" }, Events = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "OnHit", "ReceiveTick" },
        OverriddenFunctions = new Dictionary<string, string> { ["ReceiveTick"] = "/Script/Engine.Actor:ReceiveTick", ["OnHit"] = "/Game/BP_Base.BP_Base_C:OnHit" },
    };

    [Fact]
    public void Definition_IsWhereTheEditorWouldGo()
    {
        var document = Hero();
        BlueprintLink Of(BPNode node) => BlueprintNavigation.LinkOf(node, document);

        // The class that declares it, not the one it's called on.
        var call = new K2Node_CallFunction("Fire", "/Game/BP_Gun.BP_Gun_C", [], null, false) { DeclaringClass = "/Game/BP_Weapon.BP_Weapon_C" };
        Assert.Equal(new BlueprintLink("/Game/BP_Weapon.BP_Weapon_C", "Fire"), Of(call));
        Assert.Contains("Double-click: go to Fire", BlueprintGraphTooltips.ForNode(call, false, document).Select(l => l.Text));

        var native = Of(new K2Node_CallFunction("PrintString", "/Script/Engine.KismetSystemLibrary", [], null, false));
        Assert.True(native.IsCpp && !native.IsBlueprint);
        Assert.Null(Of(new K2Node_CallFunction("SetText", "?", [], null, false)).ClassPath); // a class that isn't loaded

        // An event that overrides another leads to that one.
        Assert.Equal(new BlueprintLink("/Game/BP_Base.BP_Base_C", "OnHit"), Of(new K2Node_Event("OnHit", [], null)));
        Assert.Contains("Double-click: go to the parent's OnHit", BlueprintGraphTooltips.ForNode(new K2Node_Event("OnHit", [], null), false, document).Select(l => l.Text));
        Assert.True(Of(new K2Node_Event("ReceiveTick", [], null)).IsCpp);
        Assert.Null(Of(new K2Node_Event("MyEvent", [], null)));

        // One that implements an interface's leads to the interface, which stands for the other Blueprints that do.
        var open = new K2Node_Event("Open", [], null);
        Assert.Equal(new BlueprintLink("/Game/BPI_Door.BPI_Door_C", "Open"), Of(open));
        var hover = BlueprintGraphTooltips.ForNode(open, false, document).Select(l => l.Text).ToList();
        Assert.Contains(hover, l => l.StartsWith("Implements:") && l.Contains("BPI_Door"));
        Assert.Contains("Double-click: other Blueprints that implement Open", hover);
        Assert.DoesNotContain("Declared in: this Blueprint", hover);

        // Bind Event: the event, unless another node says which.
        K2Node_AddDelegate Bind(string value) => new(new DelegateData { Name = "OnDied", ContextInputPin = new GraphPin("self", "", EEdGraphPinDirection.EGPD_Input, new GraphPinType { PinCategory = PinType.Object }, null),
            Delegate = new GraphPin("", value, EEdGraphPinDirection.EGPD_Input, new GraphPinType { PinCategory = PinType.Delegate }, null) }, null);
        Assert.Equal(new BlueprintLink("/Game/BP_Hero.BP_Hero_C", "HeroDied"), Of(Bind("HeroDied")));
        Assert.True(BlueprintNavigation.IsOwn(Of(Bind("HeroDied")), document));
        Assert.Null(Of(Bind("")));

        // A function of another object: from its Create Event node, and from the Bind Event node it's connected to.
        var create = new K2Node_CreateDelegate("Refresh", new GraphPin("Object", "", EEdGraphPinDirection.EGPD_Input,
            new GraphPinType { PinCategory = PinType.Object, PinSubCategoryObject = "/Game/BP_Weather.BP_Weather_C" }, null), null);
        var toOther = Bind("");
        Utils.Connect(create.EventPin, toOther.Input.Find(p => p.PinName == "Event"));
        Assert.Equal(new BlueprintLink("/Game/BP_Weather.BP_Weather_C", "Refresh"), Of(create));
        Assert.Equal(Of(create), Of(toOther));
        Assert.False(BlueprintNavigation.IsOwn(Of(toOther), document));
        Assert.Null(Of(new BPNode("Branch", null)));
    }

    [Fact]
    public void Definition_IsAPage_OrANodeInTheEventGraph()
    {
        var (events, reload) = (new BlueprintPage("EventGraph", BlueprintPageKind.EventGraph, null), new BlueprintPage("Reload", BlueprintPageKind.Function, null));
        var document = Hero(events, reload);
        Assert.Same(reload, BlueprintNavigation.PageOf(document, "reload")); // names don't have a case
        Assert.Same(events, BlueprintNavigation.PageOf(document, "OnHit"));
        Assert.Null(BlueprintNavigation.PageOf(document, "Gone"));

        var graph = new UEBlueprintGraphViewer.BPGraph();
        graph.AddNode(new K2Node_CallFunction("OnHit", "/Game/BP_Hero.BP_Hero_C", [], null, false));
        var evt = new K2Node_Event("OnHit", [], null);
        graph.AddNode(evt);
        Assert.Same(evt, BlueprintNavigation.NodeOf(graph, "onhit"));

        var type = new CUE4Parse.UE4.Objects.Engine.UBlueprintGeneratedClass { Name = "BP_Hero_C", FuncMap = new Dictionary<CUE4Parse.UE4.Objects.UObject.FName, CUE4Parse.UE4.Objects.UObject.FPackageIndex> { ["OnHit"] = new() }, SuperStruct = new() };
        Assert.Same(type, BlueprintNavigation.Declaring(type, "OnHit"));
        Assert.Null(BlueprintNavigation.Declaring(type, "Gone"));
        Assert.Null(BlueprintNavigation.Declaring(null, "OnHit"));
    }

    [Fact]
    public void Tooltip_SaysWhenPurityIsAssumed()
    {
        var call = new K2Node_CallFunction("GetHealth", "/Script/Game.Hero", [], null, true) { IsPurityAssumed = true };
        Assert.Contains("Pure (no execution pins), going by its name (no .jmap)", BlueprintGraphTooltips.ForNode(call).Select(l => l.Text));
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
            Assert.Skip("Set BPGRAPH_PAKS and BPGRAPH_JMAP (\"none\" for a game that loads without mappings) to run against a game.");
        CUE4Parse.Globals.FatalObjectSerializationErrors = true; // else a class or function that's only half read is just a line in the log
        if (jmapPath == "none") jmapPath = null;

        var game = Enum.Parse<EGame>(Environment.GetEnvironmentVariable("BPGRAPH_GAME") ?? "GAME_UE5_6");
        var aes = Environment.GetEnvironmentVariable("BPGRAPH_AES");
        var limit = int.TryParse(Environment.GetEnvironmentVariable("BPGRAPH_LIMIT"), out var l) ? l : int.MaxValue;

        var provider = new DefaultFileProvider(paks, SearchOption.TopDirectoryOnly, new VersionContainer(game));
        if (jmapPath != null) provider.MappingsContainer = BlueprintDecompiler.IsJmapPath(jmapPath) ? new JmapTypeMappingsProvider(jmapPath) : new FileUsmapTypeMappingsProvider(jmapPath);
        provider.Initialize();
        if (!string.IsNullOrEmpty(aes)) provider.SubmitKey(new FGuid(), new FAesKey(aes));
        provider.Mount();
        provider.PostMount();
        provider.ReadScriptData = true;

        var jmap = BlueprintDecompiler.GetClassData(jmapPath, provider.MappingsForGame, provider.GlobalData, out var jmapTime);
        output.WriteLine($"jmap {jmapTime.TotalMilliseconds:0} ms");

        var candidates = provider.Files.Values
            .Where(f => f.Extension is "uasset" or "umap") // a Blueprint can have any name: GA_, AC_, none at all
            .OrderBy(f => f.Path).Take(limit).ToList();

        int documents = 0, notBlueprint = 0, unopened = 0, unreadable = 0, incomplete = 0, pages = 0, clean = 0, warnings = 0, failed = 0, rendered = 0;
        int copiedNodes = 0, copiedLinks = 0;
        var wrong = new List<string>();
        var skippedTypes = new Dictionary<string, int>();
        var clipboardDir = Path.Combine(AppContext.BaseDirectory, "TestResults", "bp-clipboard");
        Directory.CreateDirectory(clipboardDir);
        var errors = new Dictionary<string, int>();
        var macroCounts = new Dictionary<string, int>();
        var flagWords = new Dictionary<string, int>();
        var problemReport = new List<string>();
        var localsReport = new List<string>();
        int nodesWithFlags = 0, flaggedNodes = 0;
        int searchHits = 0, componentHits = 0;
        var slowestSearch = (Ms: 0.0, Name: "");
        var biggest = (Nodes: 0, Name: "", Png: Array.Empty<byte>());
        var viewport = new SKSize(1280, 800);

        var definitions = new Dictionary<BlueprintLink, string>();
        var definitionCounts = new Dictionary<string, int>();
        var missingDefinitions = new List<string>();
        var interfaces = new List<string>();
        var slowestInterface = 0.0;
        var documentsByPackage = new Dictionary<string, BlueprintDocument>();
        string Definition(BlueprintLink link)
        {
            var dot = link.ClassPath.LastIndexOf('.');
            if (!provider.TryGetGameFile(provider.FixPath(link.ClassPath[..dot]), out var declaringFile)) return "class not loaded";
            var start = provider.LoadPackage(declaringFile).GetExports().OfType<CUE4Parse.UE4.Objects.UObject.UClass>().FirstOrDefault(c => c.Name == link.ClassPath[(dot + 1)..]);
            if (BlueprintNavigation.Declaring(start, link.Function) is not { } type) return "not found";
            if (type.ClassFlags.HasFlag(CUE4Parse.UE4.Objects.UObject.EClassFlags.CLASS_Interface))
            {
                var watch = Stopwatch.StartNew();
                var found = BlueprintNavigation.Implementers(provider, provider.TryGetGameFile(provider.FixPath(type.Owner!.Name), out var interfaceFile) ? interfaceFile : null, type, link.Function, TimeSpan.FromSeconds(10));
                slowestInterface = Math.Max(slowestInterface, watch.Elapsed.TotalMilliseconds);
                if (found == null) return "interface, not looked up";
                foreach (var file in found.Files) // each has to lead somewhere
                {
                    var implementer = BlueprintDecompiler.Open(provider.LoadPackage(file), file.NameWithoutExtension);
                    if (BlueprintNavigation.PageOf(implementer, link.Function) == null || !implementer.ImplementedFunctions.ContainsKey(link.Function)) return "not found";
                }
                interfaces.Add($"{link.Function} of {type.Name}: {found.Files.Count}{(found.Without > 0 ? $", {found.Without} without it" : "")}{(found.Unread > 0 ? $", {found.Unread} unread" : "")}");
                return found.Files.Count switch { 0 => "interface, nowhere implemented", 1 => "interface, one Blueprint", _ => "interface, several" };
            }
            var package = type.Owner!;
            if (!documentsByPackage.TryGetValue(package.Name, out var declaring)) documentsByPackage[package.Name] = declaring = BlueprintDecompiler.Open(package, type.Name);
            return BlueprintNavigation.PageOf(declaring, link.Function) is { } at ? at.Kind == BlueprintPageKind.EventGraph ? "event" : "function" : "not found";
        }

        foreach (var file in candidates)
        {
            CUE4Parse.UE4.Assets.IPackage package;
            try { package = provider.LoadPackage(file); }
            catch (Exception e)
            {
                unreadable++; // the package itself, before the decompiler sees it
                output.WriteLine($"UNREADABLE {file.Path}: {e.Message}");
                continue;
            }
            BlueprintDocument document;
            try { document = BlueprintDecompiler.Open(package, file.NameWithoutExtension); }
            catch (NoBlueprintGraphException)
            {
                notBlueprint++;
                foreach (var line in BlueprintGraphChecks.OfPackage(package, null)) Wrong($"{file.Path}: {line}");
                continue;
            }
            catch (Exception e)
            {
                unopened++;
                output.WriteLine($"UNOPENED {file.Path}: {e.Message}");
                continue;
            }
            documents++;
            foreach (var line in BlueprintGraphChecks.OfPackage(package, document)) Wrong($"{file.Path}: {line}");

            foreach (var page in document.Pages)
            {
                pages++;
                var result = BlueprintDecompiler.Decompile(document, page, jmap); // must not throw
                if (result.Error != null)
                {
                    failed++;
                    var key = result.Error.Length > 90 ? result.Error[..90] : result.Error;
                    errors[key] = errors.GetValueOrDefault(key) + 1;
                    output.WriteLine($"FAILED {file.Path} / {page.Name}: {key}");
                    continue;
                }
                foreach (var line in BlueprintGraphChecks.OfPage(document, page, result)) Wrong($"{file.Path} / {page}: {line}");
                if (result.HasCritical)
                {
                    incomplete++;
                    output.WriteLine($"INCOMPLETE {file.Path} / {page.Name}: {result.Problems.First(p => p.IsCritical)}");
                }
                else if (result.Problems.Count > 0) warnings++;
                else clean++;
                if (result.Problems.Count > 0) problemReport.Add($"{file.Path} / {page}\n{string.Join("\n", result.Problems.Select(p => p.ToReport(int.MaxValue)))}\n");
                var locals = result.Graph.Nodes.Where(n => n is K2Node_TemporaryVariable or K2Node_AssignmentStatement).ToList();
                if (locals.Count > 0) localsReport.Add($"{file.Path} / {page}\n    {string.Join("\n    ", UEBlueprintGraphViewer.Decompiler.LeftoverTemps.Describe(locals))}\n");
                foreach (var macro in result.Graph.Nodes.Where(n => n.NodeType == "K2Node_MacroInstance"))
                    macroCounts[macro.Name] = macroCounts.GetValueOrDefault(macro.Name) + 1;
                foreach (var node in result.Graph.Nodes)
                {
                    // Hover text must build for every node and pin, short and verbose.
                    var shortLines = BlueprintGraphTooltips.ForNode(node);
                    BlueprintGraphTooltips.ForNode(node, true);
                    foreach (var pin in node.Input.Concat(node.Output)) BlueprintGraphTooltips.ForPin(pin, true);
                    if (node.FunctionFlags == null) continue;
                    nodesWithFlags++;
                    var flagLine = shortLines.FirstOrDefault(l => l.Text.StartsWith("Flags: ")).Text;
                    if (flagLine == null) continue;
                    flaggedNodes++;
                    foreach (var word in flagLine["Flags: ".Length..].Split("  ·  ")) flagWords[word] = flagWords.GetValueOrDefault(word) + 1;
                }

                // Go to Definition: every function of a Blueprint is somewhere, unless its class isn't in the archives.
                foreach (var node in result.Graph.Nodes)
                {
                    if (BlueprintNavigation.LinkOf(node, document) is not { } link) continue;
                    var where = link.IsCpp ? "C++" : link.ClassPath == null ? "class not loaded" : null;
                    if (where == null && !definitions.TryGetValue(link, out where))
                    {
                        definitions[link] = where = Definition(link);
                        if (where == "not found" && missingDefinitions.Count < 12) missingDefinitions.Add($"{link.Function} of {link.ClassPath}, from {file.NameWithoutExtension} / {page}");
                    }
                    definitionCounts[where] = definitionCounts.GetValueOrDefault(where) + 1;
                }

                // Search: index the page and look for something common.
                var searchTime = Stopwatch.StartNew();
                var search = new BlueprintGraphSearch(result.Graph.Nodes);
                searchHits += search.Find("get").Count;
                if (searchTime.Elapsed.TotalMilliseconds > slowestSearch.Ms) slowestSearch = (searchTime.Elapsed.TotalMilliseconds, $"{file.NameWithoutExtension} / {page}, {result.Graph.Nodes.Count} nodes");
                componentHits += search.Find("e", BlueprintSearchKind.Components).Count;

                // UE clipboard text for the whole page: must be well-formed and self-consistent.
                var clip = BlueprintClipboardExporter.Export(result.Graph.Nodes, document.ClipboardContext(page, new BlueprintClipboardFormat(game), jmap));
                try { BlueprintClipboardCheck.Validate(clip); }
                catch (Xunit.Sdk.XunitException e)
                {
                    incomplete++;
                    output.WriteLine($"INCOMPLETE {file.Path} / {page.Name}: copied text: {e.Message.ReplaceLineEndings(" ")}");
                }
                copiedNodes += clip.NodeCount;
                copiedLinks += clip.LinkCount;
                foreach (var skip in clip.Skipped)
                {
                    var type = skip.StartsWith("K2Node_AsyncTask") ? skip : skip[..skip.IndexOf(' ')]; // async nodes: which one matters
                    skippedTypes[type] = skippedTypes.GetValueOrDefault(type) + 1;
                }
                if (file.NameWithoutExtension == "BP_TestHuman")
                    File.WriteAllText(Path.Combine(clipboardDir, $"{file.NameWithoutExtension}.{page.Name}.txt"), clip.Text);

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

        output.WriteLine($"{candidates.Count} candidates, {documents} Blueprints, {notBlueprint} without a graph, {unopened} unopened, {unreadable} unreadable; {pages} pages: {clean} clean, {warnings} with warnings, {incomplete} incomplete, {failed} failed, {wrong.Count} wrong; {rendered} rendered");
        foreach (var (error, count) in errors.OrderByDescending(e => e.Value)) output.WriteLine($"  {count}× {error}");
        var problemPath = Path.Combine(AppContext.BaseDirectory, "TestResults", "bp-problems.txt");
        File.WriteAllLines(problemPath, problemReport);
        output.WriteLine($"problems: {problemReport.Count} graphs, details in {problemPath}");
        var localsPath = Path.Combine(AppContext.BaseDirectory, "TestResults", "bp-locals.txt");
        File.WriteAllLines(localsPath, localsReport);
        output.WriteLine($"locals: {localsReport.Count} graphs with Local variable or Assign nodes (placed, or a macro without a pattern), details in {localsPath}");
        output.WriteLine($"flags: {nodesWithFlags} nodes with function flags, {flaggedNodes} show a Flags line: " +
                         string.Join(", ", flagWords.OrderByDescending(w => w.Value).Select(w => $"{w.Key} {w.Value}")));
        output.WriteLine($"search: {searchHits} hits for \"get\", {componentHits} component nodes with an \"e\"; slowest index + search {slowestSearch.Ms:0} ms ({slowestSearch.Name})");
        output.WriteLine($"interfaces: slowest {slowestInterface:0} ms; {string.Join("; ", interfaces)}");
        output.WriteLine($"definitions: {string.Join(", ", definitionCounts.OrderByDescending(d => d.Value).Select(d => $"{d.Key} {d.Value}"))}{string.Concat(missingDefinitions.Select(m => $"\n  {m}"))}");
        output.WriteLine("macros: " + string.Join(", ", macroCounts.OrderBy(m => m.Key).Select(m => $"{m.Key} {m.Value}")));
        output.WriteLine($"clipboard: {copiedNodes} nodes, {copiedLinks} links exported; skipped: " +
                         string.Join(", ", skippedTypes.OrderByDescending(k => k.Value).Select(k => $"{k.Key} {k.Value}")));

        if (biggest.Png.Length > 0)
        {
            Directory.CreateDirectory(OutputDir);
            File.WriteAllBytes(Path.Combine(OutputDir, $"{biggest.Name}.png"), biggest.Png);
        }

        Assert.True(documents > 0);
        // A leftover in Sandfox: it binds an event that its class doesn't have.
        // And only a jmap knows the C++ functions of the parent classes.
        var hasFunctions = BlueprintDecompiler.IsJmapPath(jmapPath);
        missingDefinitions.RemoveAll(m => !hasFunctions || m.StartsWith("FinishAttractMode of /Game/Blueprints/Core/GM_MainMenu.", StringComparison.Ordinal));
        Assert.Equal((0, 0, 0, 0, 0, 0), (unopened, unreadable, failed, incomplete, wrong.Count, missingDefinitions.Count));
        return;

        void Wrong(string line)
        {
            if (wrong.Count < 50) output.WriteLine($"WRONG {line.ReplaceLineEndings(" ")}");
            wrong.Add(line);
        }
    }
}

/// <summary>Structural checks on clipboard text: balanced blocks, unique names, every link resolves and is reciprocal.</summary>
internal static class BlueprintClipboardCheck
{
    private static readonly System.Text.RegularExpressions.Regex BeginRx = new(@"^Begin Object Class=/Script/\w+\.(\w+) Name=""(\w+)""");
    private static readonly System.Text.RegularExpressions.Regex PinRx = new(@"^   CustomProperties Pin \(PinId=([0-9A-F]{32}),");
    private static readonly System.Text.RegularExpressions.Regex LinksRx = new(@"LinkedTo=\(([^)]*)\)");

    public static Dictionary<string, Dictionary<string, List<(string Node, string Pin)>>> Validate(BlueprintClipboardResult clip)
    {
        var nodes = new Dictionary<string, Dictionary<string, List<(string, string)>>>();
        string current = null;
        var begins = 0;
        foreach (var line in clip.Text.Split("\r\n"))
        {
            if (line.Length == 0) continue;
            if (BeginRx.Match(line) is { Success: true } b)
            {
                Assert.Null(current);
                current = b.Groups[2].Value;
                Assert.True(nodes.TryAdd(current, new Dictionary<string, List<(string, string)>>()), $"duplicate node name {current}");
                begins++;
            }
            else if (line == "End Object")
            {
                Assert.NotNull(current);
                current = null;
            }
            else if (PinRx.Match(line) is { Success: true } p)
            {
                Assert.NotNull(current);
                var links = new List<(string, string)>();
                if (LinksRx.Match(line) is { Success: true } l)
                {
                    foreach (var link in l.Groups[1].Value.Split(',', StringSplitOptions.RemoveEmptyEntries))
                    {
                        var parts = link.Split(' ');
                        Assert.Equal(2, parts.Length);
                        links.Add((parts[0], parts[1]));
                    }
                }
                Assert.True(nodes[current].TryAdd(p.Groups[1].Value, links), "duplicate pin id");
                Assert.EndsWith(",)", line);
            }
            else
            {
                Assert.NotNull(current);
                Assert.StartsWith("   ", line);
            }
        }
        Assert.Null(current);
        Assert.Equal(clip.NodeCount, begins);

        foreach (var (node, pins) in nodes)
        foreach (var (pinId, links) in pins)
        foreach (var (otherNode, otherPin) in links)
        {
            Assert.True(nodes.TryGetValue(otherNode, out var other), $"{node} links to missing node {otherNode}");
            Assert.True(other.TryGetValue(otherPin, out var back), $"{node} links to missing pin {otherNode} {otherPin}");
            Assert.Contains((node, pinId), back);
        }
        return nodes;
    }
}
