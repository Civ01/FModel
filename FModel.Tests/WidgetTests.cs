using System;
using System.Linq;
using System.Text;
using CUE4Parse.UE4.Objects.Core.Misc;
using CUE4Parse.UE4.Objects.Engine.Curves;
using CUE4Parse.UE4.Objects.MovieScene;
using FModel.Viewers.Core;
using FModel.Viewers.Widgets;
using SkiaSharp;
using Xunit;

namespace FModel.Tests;

/// <summary>Layout, defaults and hover of the widget preview with hand-made widgets; the rules are Slate's.</summary>
public class WidgetTests
{
    /// <summary>Properties as they'd come out of a .jmap.</summary>
    private static WidgetProps Props(string json)
    {
        const string before = """{"names":["x"],"objects":{"/Script/A.B":{"Content":1},"/Script/UMG.Default__Test":{"class":"Test","property_values":{""";
        return new WidgetDefaults(Encoding.UTF8.GetBytes($"{before}{(string.IsNullOrWhiteSpace(json) ? "" : json + ",")}\"RenderTransformPivot\":{{\"X\":0.5,\"Y\":0.5}}}}}}}}}}")).Get("test");
    }

    private static WidgetNode Node(string kind, string props = "", params (string Slot, WidgetNode Child)[] children)
    {
        var node = new WidgetNode { Name = kind, ClassName = kind, Kind = kind, Props = Props(props) };
        foreach (var (slot, child) in children)
        {
            child.Parent = node;
            child.Slot = Props(slot);
            child.SlotClass = kind + "Slot";
            node.Children.Add(child);
        }
        return node;
    }

    private static WidgetNode Box(float width, float height, string props = "") =>
        Node("Spacer", $$""" "Size":{"X":{{width}},"Y":{{height}}}{{(props == "" ? "" : "," + props)}}""");

    private static void Layout(WidgetNode root, SKSize? screen = null, bool showHidden = false) => new WidgetLayout(new WidgetResources(null, null), showHidden).Run(root, screen);

    private static SKRect Rect(WidgetNode node) => node.Matrix.MapRect(SKRect.Create(node.Size));

    private static string Canvas(float minX, float minY, float maxX, float maxY, float left, float top, float right, float bottom, float alignX = 0, float alignY = 0, string more = "") =>
        "\"LayoutData\":{" + $"\"Anchors\":{{\"Minimum\":{Point(minX, minY)},\"Maximum\":{Point(maxX, maxY)}}},\"Alignment\":{Point(alignX, alignY)}," +
        $"\"Offsets\":{{\"Left\":{left},\"Top\":{top},\"Right\":{right},\"Bottom\":{bottom}}}}}{more}";

    private static string Point(float x, float y) => FormattableString.Invariant($"{{\"X\":{x},\"Y\":{y}}}");

    [Fact]
    public void Canvas_PlacesByAnchorOffsetAndAlignment()
    {
        var (centered, stretched, corner) = (Box(1, 1), Box(1, 1), Box(30, 10));
        Layout(Node("CanvasPanel", "", (Canvas(.5f, .5f, .5f, .5f, 10, 0, 200, 100, .5f, .5f), centered), (Canvas(0, 0, 1, 0, 5, 6, 7, 40), stretched),
            (Canvas(1, 1, 1, 1, -4, -2, 0, 0, 1, 1, """,  "bAutoSize":true"""), corner)), new SKSize(1000, 500));

        Assert.Equal(new SKRect(410, 200, 610, 300), Rect(centered));
        Assert.Equal(new SKRect(5, 6, 993, 46), Rect(stretched));
        Assert.Equal(new SKRect(966, 488, 996, 498), Rect(corner)); // the size it asks for
    }

    [Fact]
    public void Box_SharesWhatIsLeft_AndAlignsInItsCell()
    {
        var (first, one, three) = (Box(100, 20), Box(5, 5), Box(5, 5));
        Layout(Node("HorizontalBox", "",
            (""" "Padding":{"Left":10,"Top":0,"Right":10,"Bottom":0},"VerticalAlignment":"EVerticalAlignment::VAlign_Center" """, first),
            (""" "Size":{"SizeRule":"ESlateSizeRule::Fill","Value":1} """, one),
            (""" "Size":{"SizeRule":"ESlateSizeRule::Fill","Value":3},"HorizontalAlignment":"HAlign_Right","VerticalAlignment":"VAlign_Bottom" """, three)), new SKSize(520, 60));

        Assert.Equal(new SKRect(10, 20, 110, 40), Rect(first));
        Assert.Equal(new SKRect(120, 0, 220, 60), Rect(one));
        Assert.Equal(new SKRect(515, 55, 520, 60), Rect(three));
    }

    [Fact]
    public void Grid_SizesColumnsByTheirWidest_AndFillsTheRest()
    {
        var (a, b, c) = (Box(50, 10), Box(80, 10), Box(20, 30));
        Layout(Node("GridPanel", """ "ColumnFill":[0,1] """, (""" "Row":0,"Column":0 """, a), (""" "Row":1,"Column":0 """, b), (""" "Row":1,"Column":1 """, c)), new SKSize(300, 100));
        Assert.Equal(new SKRect(0, 0, 80, 10), Rect(a));
        Assert.Equal(new SKRect(0, 10, 80, 40), Rect(b));
        Assert.Equal(new SKRect(80, 10, 300, 40), Rect(c));
    }

    [Fact]
    public void ScaleBox_KeepsProportions()
    {
        var child = Box(100, 50);
        Layout(Node("ScaleBox", """ "Stretch":"EStretch::ScaleToFit" """, (""" "HorizontalAlignment":"HAlign_Center","VerticalAlignment":"VAlign_Center" """, child)), new SKSize(400, 400));
        Assert.Equal(new SKRect(0, 100, 400, 300), Rect(child));
    }

    [Fact]
    public void SizeBox_OverridesTheContentsSize()
    {
        var root = Node("SizeBox", """ "bOverride_WidthOverride":1,"WidthOverride":64,"HeightOverride":99 """, ("", Box(10, 20)));
        Layout(root);
        Assert.Equal(new SKSize(64, 20), root.Size); // the height isn't switched on
    }

    [Theory]
    [InlineData("Collapsed", false, 10)] // gives up its space
    [InlineData("Hidden", false, 40)] // keeps it
    [InlineData("Collapsed", true, 40)]
    public void InvisibleWidgets(string visibility, bool showHidden, float height)
    {
        var root = Node("VerticalBox", "", ("", Box(5, 10)), ("", Box(5, 30, $"\"Visibility\":\"ESlateVisibility::{visibility}\"")));
        Layout(root, null, showHidden);
        Assert.Equal(height, root.Size.Height);
        Assert.Equal(!showHidden, new WidgetLayout(null, showHidden).Hidden(root.Children[1]));
    }

    [Fact]
    public void RenderTransform_TurnsAroundThePivot()
    {
        var child = Box(100, 20, """ "RenderTransform":{"Translation":{"X":5,"Y":0},"Scale":{"X":1,"Y":1},"Shear":{"X":0,"Y":0},"Angle":90} """);
        Layout(Node("Overlay", "", ("", child)), new SKSize(100, 20));
        var rect = Rect(child);
        Assert.Equal((45, -40, 20, 100), (MathF.Round(rect.Left), MathF.Round(rect.Top), MathF.Round(rect.Width), MathF.Round(rect.Height)));
    }

    [Fact]
    public void Text_WrapsAtTheWidthItGets()
    {
        var text = Node("TextBlock", """ "Text":"several words that do not fit into one line","AutoWrapText":true,"Font":{"Size":12} """);
        Layout(Node("VerticalBox", "", ("", text)), new SKSize(90, 500));
        var single = Node("TextBlock", """ "Text":"several words that do not fit into one line","Font":{"Size":12} """);
        Layout(single);
        Assert.True(text.Size.Height >= single.Size.Height * 3);
        Assert.True(single.Size.Width > 90);
    }

    [Fact]
    public void Defaults_AreMergedMemberByMember()
    {
        var merged = Props(""" "Style":{"Normal":{"DrawAs":"Box","Margin":4},"Size":1},"Text":"a" """).With(Props(""" "style":{"Normal":{"Margin":9}} """));
        Assert.Equal("Box", merged.Struct("Style").Struct("Normal").Enum("DrawAs"));
        Assert.Equal(9, merged.Struct("Style").Struct("Normal").Number("Margin"));
        Assert.Equal(1, merged.Struct("Style").Number("Size"));
        Assert.Equal("a", merged.Text("Text"));
    }

    [Theory]
    [InlineData(1080, 2)]
    [InlineData(1500, 2)] // constant until the next key
    [InlineData(2160, 4)]
    [InlineData(100, 1)]
    [InlineData(9000, 4)]
    public void UiScale_ComesFromTheLastCurve(int pixels, float expected)
    {
        const string ini = """
            [/Script/Engine.UserInterfaceSettings]
            UIScaleCurve=(EditorCurveData=(Keys=),ExternalCurve=None)
            ApplicationScale=1.000000
            UIScaleCurve=(EditorCurveData=(Keys=((Time=480.0,Value=1.0),(InterpMode=RCIM_Constant,Time=1080.000000,Value=2.000000),(Time=2160.0,Value=4.0))),ExternalCurve=None)
            """;
        Assert.Equal(expected, WidgetPreview.UiScale(ini, new SKSizeI(10_000, pixels)));
    }

    [Theory]
    [InlineData(1920, 1080, 1)]
    [InlineData(1080, 1920, 1)]
    [InlineData(1280, 720, 0.666f)]
    [InlineData(3840, 2160, 2)]
    public void UiScale_WithoutACurve_IsTheEngines(int width, int height, float expected) =>
        Assert.Equal(expected, WidgetPreview.UiScale("[Other]", new SKSizeI(width, height)), 3);

    [Theory]
    [InlineData("ShortestSide", 500)]
    [InlineData("LongestSide", 800)]
    [InlineData("Horizontal", 500)]
    [InlineData("Vertical", 800)]
    public void UiScale_FollowsTheProjectsRule(string rule, float side) =>
        Assert.Equal(side / 1000, WidgetPreview.UiScale($"UIScaleRule={rule}\r\nUIScaleCurve=(EditorCurveData=(Keys=((Time=0,Value=0),(Time=1000,Value=1.0))))\r\n", new SKSizeI(500, 800)), 3);

    [Fact]
    public void UiScale_ToFitADesignSize() =>
        Assert.Equal(1.5f, WidgetPreview.UiScale("UIScaleRule=ScaleToFit\nDesignScreenSize=(X=1280,Y=720)", new SKSizeI(1920, 1200)));

    [Fact]
    public void UiScale_BetweenKeys_IsInterpolated() =>
        Assert.Equal(0.75f, WidgetPreview.UiScale("UIScaleCurve=(EditorCurveData=(Keys=((Time=0,Value=0.5),(Time=1000,Value=1.0))))", new SKSizeI(500, 500)));

    [Fact]
    public void Animation_ReplacesOnlyWhatItTouches_AndCanBeTakenBack()
    {
        var node = Box(10, 10, """ "RenderOpacity":1,"RenderTransform":{"Translation":{"X":5,"Y":6},"Angle":7} """);
        node.Slot = Props(Canvas(0, 0, 0, 0, 1, 2, 3, 4));
        var (own, slot) = (node.Props, node.Slot);
        node.Animate(false, "RenderTransform", [("RenderTransform.Translation.X", 50d), ("RenderTransform.Scale.X", 2d)]);
        node.Animate(true, "LayoutData.Offsets", [("LayoutData.Offsets.Left", 9d)]);
        Assert.Equal(new SKPoint(50, 6), node.Props.Struct("RenderTransform").Vector("Translation"));
        Assert.Equal(7, node.Props.Struct("RenderTransform").Number("Angle"));
        Assert.Equal(2d, node.Props.At("RenderTransform.Scale.X"));
        Assert.Equal(new SKRect(9, 2, 3, 4), node.Slot.Struct("LayoutData").Margin("Offsets"));
        Assert.Contains(WidgetDescription.Lines(node, 1), l => l.Text == "RenderTransform, LayoutData.Offsets from the animation");

        node.ResetAnimation();
        Assert.Same(own, node.Props);
        Assert.Same(slot, node.Slot);
        Assert.Equal(5, own.Struct("RenderTransform").Vector("Translation").X); // may be shared with other widgets
        Assert.Empty(node.Animated);
    }

    [Fact]
    public void Animation_Curve_IsReadInTicks()
    {
        static FMovieSceneTangentData Tangent(float slope) => new(slope, slope, 0, 0, ERichCurveTangentWeightMode.RCTWM_WeightedNone);
        float At(double time, ERichCurveInterpMode mode, float slope = 0) => (float) WidgetAnimation.Evaluate([new FFrameNumber(0), new FFrameNumber(60_000)],
            [(10, Tangent(slope), mode), (20, Tangent(slope), mode)], ERichCurveExtrapolation.RCCE_Constant, ERichCurveExtrapolation.RCCE_Constant, new FFrameRate(60_000, 1), time)!.Value;
        Assert.Equal(10, At(0, ERichCurveInterpMode.RCIM_Linear));
        Assert.Equal(12.5f, At(15_000, ERichCurveInterpMode.RCIM_Linear), 3);
        Assert.Equal(20, At(70_000, ERichCurveInterpMode.RCIM_Linear));
        Assert.Equal(11.5625f, At(15_000, ERichCurveInterpMode.RCIM_Cubic), 3); // eases in
        Assert.Equal(12.5f, At(15_000, ERichCurveInterpMode.RCIM_Cubic, 10 / 60_000f), 3); // tangents along the line
        Assert.Null(WidgetAnimation.Evaluate([], [], default, default, default, 0));
    }

    [Fact]
    public void NeedsScreen_OnlyIfSomethingRefersToItsSize()
    {
        bool Needs(string slot) => WidgetPreview.NeedsScreen(Node("UserWidget", "", ("", Node("CanvasPanel", "", (slot, Box(1, 1))))));
        Assert.True(Needs(Canvas(0, 0, 1, 1, 0, 0, 0, 0)));
        Assert.True(Needs(Canvas(1, 1, 1, 1, -10, 0, 5, 5)));
        Assert.False(Needs(Canvas(.5f, .5f, .5f, .5f, 0, 0, 320, 32, .5f, .5f))); // a button
        Assert.False(Needs(Canvas(0, 0, 0, 0, 10, 10, 5, 5)));
        Assert.False(WidgetPreview.NeedsScreen(Node("UserWidget", "", ("", Node("Overlay")))));
    }

    [Fact]
    public void HoverText_DescribesTheSlot()
    {
        var root = Node("CanvasPanel", "", (Canvas(0, 0, 1, 0, 5, 6, 7, 40, more: ""","ZOrder":3"""), Box(1, 1)));
        Assert.Equal("CanvasPanel: anchors (0, 0) – (1, 0) · left 5 · Y 6 · right 7 · height 40 · Z 3", WidgetDescription.Slot(root.Children[0]));
        root = Node("VerticalBox", "", (""" "Size":{"SizeRule":"Fill","Value":2},"HorizontalAlignment":"HAlign_Center","VerticalAlignment":"VAlign_Fill","Padding":{"Left":4,"Top":4,"Right":4,"Bottom":4} """, Box(1, 1)));
        Assert.Equal("VerticalBox: fill 2 · align center / fill · padding 4", WidgetDescription.Slot(root.Children[0]));
    }

    [Fact]
    public void Painter_DrawsBrushesTintsAndOpacity()
    {
        var root = Node("Border", """ "Background":{"DrawAs":"Image","TintColor":{"SpecifiedColor":{"R":1,"G":0,"B":0,"A":1}}},"BrushColor":{"R":1,"G":1,"B":1,"A":1},"RenderOpacity":0.5 """);
        var resources = new WidgetResources(null, null);
        var layout = new WidgetLayout(resources, false);
        layout.Run(root, new SKSize(10, 10));
        using var bitmap = new SKBitmap(20, 20);
        using var canvas = new SKCanvas(bitmap);
        canvas.Clear(SKColors.Black);
        new WidgetPainter(resources, layout).Draw(canvas, root);
        var pixel = bitmap.GetPixel(5, 5);
        Assert.InRange(pixel.Red, 126, 129);
        Assert.Equal(0, pixel.Green);
        Assert.Equal(SKColors.Black, bitmap.GetPixel(15, 5));
    }

    private const string Black = """ "Brush":{"DrawAs":"Image","TintColor":{"SpecifiedColor":{"R":0,"G":0,"B":0,"A":1}}},"ColorAndOpacity":{"R":1,"G":1,"B":1,"A":1} """;

    [Theory]
    [InlineData("Collapsed", true)]
    [InlineData("Visible", false)]
    public void HiddenCover_IsFaint_SoTheRestStaysVisible(string visibility, bool faint)
    {
        var cover = Node("Image", Black);
        var inside = Node("Overlay", $"\"Visibility\":\"ESlateVisibility::{visibility}\"", ("", cover)); // hidden by what it's in
        var root = Node("Overlay", "", ("", inside));
        var resources = new WidgetResources(null, null);
        var layout = new WidgetLayout(resources, true);
        layout.Run(root, new SKSize(10, 10));
        using var bitmap = new SKBitmap(10, 10);
        using var canvas = new SKCanvas(bitmap);
        canvas.Clear(SKColors.White);
        new WidgetPainter(resources, layout).Draw(canvas, root);
        Assert.Equal(faint, cover.Faint);
        Assert.InRange(bitmap.GetPixel(5, 5).Red, faint ? 185 : 0, faint ? 195 : 0);
    }

    [Theory]
    [InlineData(false, false, 255)] // left out
    [InlineData(true, true, 190)]
    public void VisibleCurtain_IsLeftOut_AndFaintWithHiddenWidgets(bool showHidden, bool faint, int brightness)
    {
        var cover = Node("Image", Black);
        var root = Node("Overlay", "", ("", Node("TextBlock")), ("", cover));
        Assert.InRange(Brightness(root, showHidden), brightness - 3, brightness + 3);
        Assert.Equal(faint, cover.Faint);
        Assert.Equal(!faint, cover.IsCurtain);

        // An image that fills a widget of its own size, like a button's icon, isn't a cover.
        var resources = new WidgetResources(null, null);
        var layout = new WidgetLayout(resources, showHidden);
        layout.Run(root, null);
        using var bitmap = new SKBitmap(10, 10);
        using var canvas = new SKCanvas(bitmap);
        new WidgetPainter(resources, layout).Draw(canvas, root);
        Assert.False(cover.Faint);
    }

    [Fact]
    public void OnlyTopmostOpaqueColors_AreCurtains()
    {
        bool Curtain(WidgetNode cover, params WidgetNode[] onTop)
        {
            Brightness(Node("Overlay", "", [("", Node("TextBlock")), ("", cover), .. onTop.Select(n => ("", n))]), false);
            return cover.IsCurtain;
        }
        var black = Black.Trim();
        Assert.True(Curtain(Node("Image", Black)));
        Assert.True(Curtain(Node("Image", Black), Node("Image", Black))); // two of them
        Assert.False(Curtain(Node("Image", Black), Node("Button"))); // the background of a page
        Assert.False(Curtain(Node("Image", black.Replace("\"A\":1}}", "\"A\":0.6}}")))); // dims
        Assert.False(Curtain(Node("Image", black.Replace("\"DrawAs\"", "\"ResourceObject\":\"/Game/T.T\",\"DrawAs\"")))); // a picture
        Assert.False(Curtain(Node("Image", black + ",\"Visibility\":\"Hidden\"")));

        // Without texts or controls below there's nothing it could hide.
        var background = Node("Image", Black);
        Brightness(Node("Overlay", "", ("", background), ("", Node("TextBlock"))), false);
        Assert.False(background.IsCurtain);
    }

    [Theory]
    [InlineData(false, 255)]
    [InlineData(true, 0)]
    public void TransparentUntilFadedIn_ShowsWithHiddenWidgets(bool showHidden, int brightness)
    {
        var picture = Node("Image", Black);
        var small = Node("SizeBox", """ "bOverride_WidthOverride":1,"WidthOverride":7,"bOverride_HeightOverride":1,"HeightOverride":7,"RenderOpacity":0 """, ("", picture));
        Assert.InRange(Brightness(Node("Overlay", "", (""" "HorizontalAlignment":"HAlign_Center","VerticalAlignment":"VAlign_Center" """, small)), showHidden), brightness - 3, brightness + 3);
    }

    /// <summary>In the middle of a white 10 × 10 screen.</summary>
    private static double Brightness(WidgetNode root, bool showHidden)
    {
        var resources = new WidgetResources(null, null);
        var layout = new WidgetLayout(resources, showHidden);
        layout.Run(root, new SKSize(10, 10));
        using var bitmap = new SKBitmap(10, 10);
        using var canvas = new SKCanvas(bitmap);
        canvas.Clear(SKColors.White);
        new WidgetPainter(resources, layout).Draw(canvas, root);
        return bitmap.GetPixel(5, 5).Red;
    }

    [Fact]
    public void Missing_SaysWhy_AndWhichWidgetsWantIt()
    {
        var resources = new WidgetResources(null, null);
        var brush = Props(""" "Brush":{"DrawAs":"Image","ResourceObject":"/Game/UI/T_Logo.T_Logo"} """).Struct("Brush");
        foreach (var widget in new[] { "Logo", "Logo", "Header", "Footer", "Splash" })
        {
            resources.Widget = widget;
            Assert.Null(resources.Image(brush).Image);
        }
        var missing = Assert.Single(resources.Missing);
        Assert.Equal("/Game/UI/T_Logo.T_Logo", missing.Name);
        Assert.Equal(4, missing.Widgets.Count);
        Assert.EndsWith("(widget Logo, Header, Footer and 1 more)", missing.ToString());
    }

    [Fact]
    public void ResizedView_FitsAgain_OnlyUntilTheUserMovesIt()
    {
        var view = new ViewTransform { Plot = SKRect.Create(100, 100) };
        view.Fit(new WorldBounds(0, 0, 10, 10), true);
        Assert.True(view.FollowsFit);
        view.PanByScreen(1, 0);
        Assert.False(view.FollowsFit);
        view.Fit(new WorldBounds(0, 0, 10, 10), true);
        view.ZoomAt(5, 5, 2, 2, 0.1, 10);
        Assert.False(view.FollowsFit);
    }
}
