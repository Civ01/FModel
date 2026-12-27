using System.Linq;
using CUE4Parse.UE4.Objects.UObject;
using FModel.Viewers.BlueprintGraph;
using FModel.Viewers.Core;
using SkiaSharp;
using UEBlueprintGraphViewer;
using UEBlueprintGraphViewer.Engine;
using UEBlueprintGraphViewer.Nodes;
using Xunit;
using static UEBlueprintGraphViewer.Engine.EngineBPData;
using static UEBlueprintGraphViewer.Engine.EngineEnums;

namespace FModel.Tests;

/// <summary>Search in the open Blueprint graph: what a term finds, the order, and moving the view to a match.</summary>
public class BlueprintGraphSearchTests
{
    private static GraphPin In(string name, PinType type, string value = "") => new(name, value, EEdGraphPinDirection.EGPD_Input, new GraphPinType { PinCategory = type });

    private static PropertyData Property(string name, PinType type, string objectClass = "", EPropertyFlags flags = 0)
    {
        var property = (PropertyData) System.Runtime.CompilerServices.RuntimeHelpers.GetUninitializedObject(typeof(PropertyData));
        (property.Name, property.Flags, property.PinType) = (name, flags, new GraphPinType { PinCategory = type, PinSubCategoryObject = objectClass });
        return property;
    }

    private static BPNode Get(PropertyData property) => new K2Node_VariableGet(property, property.Name, null, null);
    private static BPNode Set(PropertyData property) => new K2Node_VariableSet(property, In(property.Name, property.PinType.PinCategory), null, null);
    private static BPNode Call(string function, string owner = "/Script/Engine.KismetSystemLibrary") => new K2Node_CallFunction(function, owner, [In("InString", PinType.String, "BeginPlay")], null, false);

    private static readonly PropertyData Health = Property("Health", PinType.Float);
    private static readonly PropertyData Mesh = Property("BodyMesh", PinType.Object, "/Script/Engine.StaticMeshComponent");

    private static BPNode[] Nodes() =>
    [
        new K2Node_Event("ReceiveBeginPlay", [], null),                                                  // 0
        Call("K2_SetActorLocation", "/Script/Engine.Actor"),                                             // 1
        Call("PrintString"),                                                                             // 2
        Get(Health), Set(Health),                                                                        // 3, 4
        Get(Mesh),                                                                                       // 5
        new K2Node_ComponentBoundEvent("BndEvt__X", "OnComponentHit (BodyMesh)", [], null) { ComponentName = "BodyMesh", DelegateName = "OnComponentHit" }, // 6
        new K2Node_IfThenElse(In("Condition", PinType.Bool), null),                                      // 7
        Get(Property("Damage_12_1B798FB04B4171F6E1871FBB1224DC14", PinType.Float)),                      // 8
        new K2Node_PromotableOperator("Add_DoubleDouble", [In("A", PinType.Float), In("B", PinType.Float)], null), // 9
    ];

    [Theory]
    [InlineData("beginplay", BlueprintSearchKind.All, new[] { 0 })] // not the print whose text is "BeginPlay"
    [InlineData("Event BeginPlay", BlueprintSearchKind.All, new[] { 0 })]
    [InlineData("Set Actor Location", BlueprintSearchKind.All, new[] { 1 })]
    [InlineData("set actor location", BlueprintSearchKind.Variables, new int[0])]
    [InlineData("print_string", BlueprintSearchKind.Functions, new[] { 2 })]
    [InlineData("Kismet", BlueprintSearchKind.All, new int[0])] // the owner isn't searched
    [InlineData("health", BlueprintSearchKind.All, new[] { 3, 4 })]
    [InlineData("SET Health", BlueprintSearchKind.All, new[] { 4 })]
    [InlineData("\"health\"", BlueprintSearchKind.Variables, new[] { 3, 4 })] // in quotes: the whole name
    [InlineData("\"alth\"", BlueprintSearchKind.All, new int[0])]
    [InlineData("\"BodyMesh\"", BlueprintSearchKind.Components, new[] { 5, 6 })]
    [InlineData("bodymesh", BlueprintSearchKind.All, new[] { 5, 6 })]
    [InlineData("bodymesh", BlueprintSearchKind.Components, new[] { 5, 6 })]
    [InlineData("bodymesh", BlueprintSearchKind.Variables, new[] { 5 })]
    [InlineData("health", BlueprintSearchKind.Components, new int[0])]
    [InlineData("component hit", BlueprintSearchKind.Events, new[] { 6 })]
    [InlineData("branch", BlueprintSearchKind.All, new[] { 7 })]
    [InlineData("branch", BlueprintSearchKind.Functions, new int[0])]
    [InlineData("damage", BlueprintSearchKind.Variables, new[] { 8 })]
    [InlineData("1B798", BlueprintSearchKind.All, new int[0])] // GUID suffixes aren't names
    [InlineData("+", BlueprintSearchKind.All, new[] { 9 })]
    [InlineData(" _ ", BlueprintSearchKind.All, new int[0])]
    [InlineData(null, BlueprintSearchKind.All, new int[0])]
    public void Find(string term, BlueprintSearchKind kind, int[] expected)
    {
        var nodes = Nodes();
        for (var i = 0; i < nodes.Length; i++) nodes[i].SetPosition(0, i * 100);
        Assert.Equal(expected, new BlueprintGraphSearch(nodes).Find(term, kind).Select(n => System.Array.IndexOf(nodes, n)));
    }

    [Fact]
    public void Matches_GoFromTopToBottom_ThenLeftToRight()
    {
        BPNode a = Get(Health), b = Get(Health), c = Get(Health);
        a.SetPosition(0, 500);
        b.SetPosition(300, 10);
        c.SetPosition(20, 10);
        Assert.Equal([c, b, a], new BlueprintGraphSearch([a, b, c]).Find("health"));
    }

    [Fact]
    public void ComponentReferences_AreRecognizedByFlagToo()
    {
        Assert.True(BlueprintGraphSearch.IsComponent(Property("X", PinType.Object, "/Game/BP_Thing.BP_Thing_C", EPropertyFlags.InstancedReference)));
        Assert.True(BlueprintGraphSearch.IsComponent(Property("X", PinType.Object, "/Game/BP_HealthComponent.BP_HealthComponent_C")));
        Assert.False(BlueprintGraphSearch.IsComponent(Property("X", PinType.Object, "/Script/Engine.Actor")));
        Assert.False(BlueprintGraphSearch.IsComponent(Property("X", PinType.Class, "/Script/Engine.SceneComponent")));
    }

    [Fact]
    public void Focus_CentersTheNode_AndIsOutlined()
    {
        var graph = new BPGraph();
        BPNode first = Call("PrintString"), last = Call("Delay");
        foreach (var node in new[] { first, last })
        {
            graph.AddNode(node);
            node.CalculateSize();
        }
        first.SetPosition(0, 0);
        last.SetPosition(4000, 20000);
        var scene = new BlueprintGraphScene();
        scene.SetGraph(graph);
        var view = new ViewTransform { Plot = scene.GetPlotRect(new SKSize(800, 600)) };

        scene.SetMatches([first, last], last);
        scene.Focus(last, view); // before any paint

        Assert.True(view.HasBeenFitted);
        Assert.InRange(view.ScaleX, 0.9, 1.0);
        var center = view.ToScreen((last.X + last.Right) / 2, (last.Y + last.Bottom) / 2);
        Assert.InRange(center.X, 399, 401);
        Assert.InRange(center.Y, 299, 301);

        // A closer zoom stays.
        view.ZoomAt(400, 300, 1.5, 1.5, scene.MinZoom, scene.MaxZoom, scene.MaxScale);
        var scale = view.ScaleX;
        scene.Focus(first, view);
        Assert.Equal(scale, view.ScaleX);

        using var bitmap = new SKBitmap(800, 600);
        using var canvas = new SKCanvas(bitmap);
        int Cyan()
        {
            scene.Render(canvas, new SKSize(800, 600), view, ViewerTheme.Dark);
            return bitmap.Pixels.Count(p => p.Red < 100 && p.Green > 220 && p.Blue > 240);
        }
        scene.SetMatches([first], first);
        Assert.True(Cyan() > 500);
        scene.SetMatches([], null);
        Assert.Equal(0, Cyan());
    }
}
