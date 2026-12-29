using System;
using System.Collections.Generic;
using System.Linq;
using CUE4Parse.UE4.Assets.Exports;
using CUE4Parse.UE4.Assets.Objects;
using CUE4Parse.UE4.Assets.Objects.Properties;
using CUE4Parse.UE4.Objects.Engine.Curves;
using CUE4Parse.UE4.Objects.UObject;
using FModel.Viewers.Core;
using FModel.Viewers.Curves;
using SkiaSharp;
using Xunit;
using static CUE4Parse.UE4.Objects.Engine.Curves.ERichCurveExtrapolation;
using static CUE4Parse.UE4.Objects.Engine.Curves.ERichCurveInterpMode;
using static FModel.Tests.CurveTestUtil;

namespace FModel.Tests;

/// <summary>From the asset to the picture: nothing is lost, and what can't be read is said.</summary>
public class CurveRulesTests
{
    private static CurveAsset Float(string name, params FRichCurveKey[] keys) =>
        CurveAsset.FromChannels(name, CurveAssetKind.Float, [new CurveChannel("Value", Curve(RCCE_Constant, RCCE_Linear, keys), CurveAsset.FloatColor)]);

    private static CurveAsset Color(string name, Func<int, FRealCurve> channel) => CurveAsset.FromChannels(name, CurveAssetKind.LinearColor,
    [
        new CurveChannel("R", channel(0), CurveAsset.RedColor), new CurveChannel("G", channel(1), CurveAsset.GreenColor),
        new CurveChannel("B", channel(2), CurveAsset.BlueColor), new CurveChannel("A", channel(3), CurveAsset.AlphaColor) { ValueWithoutKeys = 1 }
    ]);

    /// <summary>Four channels with 1 to 7 keys of any kind, between a thousandth and tens of thousands.</summary>
    private static CurveAsset Random(int seed)
    {
        var random = new Random(seed);
        var scale = MathF.Pow(10, random.Next(-3, 5));
        var offset = random.Next(3) == 0 ? scale * random.Next(-3, 3) : 0;
        return Color($"random {seed}", _ =>
        {
            var time = 0f;
            return Curve((ERichCurveExtrapolation) random.Next(5), (ERichCurveExtrapolation) random.Next(5), Enumerable.Range(0, random.Next(1, 8)).Select(_ =>
                Key(time += 0.2f + random.NextSingle(), offset + scale * random.NextSingle(), (ERichCurveInterpMode) random.Next(3), scale * (random.NextSingle() - 0.5f), scale * (random.NextSingle() - 0.5f))).ToArray());
        });
    }

    public static IEnumerable<TheoryDataRow<string>> Names => Assets().Select(a => new TheoryDataRow<string>(a.Name));

    private static IEnumerable<CurveAsset> Assets()
    {
        yield return CurveSceneTests.FloatSample();
        yield return CurveSceneTests.VectorSample();
        yield return CurveSceneTests.ColorSample();
        yield return Float("small", Key(0, 0), Key(1, 0.001f));
        yield return Float("far from zero", Key(0, 5000), Key(1, 5001));
        yield return Float("small numbers", Key(-0.000132f, 0.00015f), Key(1, 0.5f));
        yield return Float("one key", Key(3, 0.00015f));
        yield return Float("not a number", Key(0, 0), Key(1, float.NaN), Key(2, 5), Key(3, 1));
        yield return Float("overshoot", Key(0, 0, RCIM_Cubic, 0, 40), Key(1, 1, RCIM_Cubic), Key(100, 0));
        yield return Float("smart auto", Key(0, 0, RCIM_Cubic) with { TangentMode = (ERichCurveTangentMode) 4 }, Key(1, 1));
        yield return Color("dark, no alpha", i => i == 3 ? new FRichCurve() : Curve(RCCE_Constant, RCCE_Constant, Key(0, i == 2 ? 0.2f : 0), Key(1, 0.05f)));
        for (var seed = 0; seed < 30; seed++) yield return Random(seed);
    }

    [Theory]
    [MemberData(nameof(Names))]
    public void WhatIsShownIsTheCurve(string name) => Assert.Empty(CurveChecks.All(Assets().Single(a => a.Name == name)));

    private static FPropertyTag Channel(int index, FRichCurve curve) =>
        new() { Name = new FName("FloatCurves"), ArrayIndex = index, Tag = curve == null ? null : new StructProperty(new FScriptStruct(curve)) };

    private static CurveAsset Read(UObject asset, params FPropertyTag[] properties)
    {
        asset.Name = "Curve";
        asset.Properties.AddRange(properties);
        Assert.True(CurveAsset.TryCreate(asset, out var curve));
        return curve;
    }

    private static FRichCurve Constant(float value) => Curve(RCCE_Constant, RCCE_Constant, Key(0, value));

    [Fact]
    public void Reading_TakesChannelsByTheirNumber_AndSaysWhatIsMissing()
    {
        var color = Read(new UCurveLinearColor(), Channel(2, Constant(3)), Channel(3, new FRichCurve()), Channel(0, Constant(1)), Channel(1, Constant(2)));
        Assert.Null(color.Problem);
        Assert.Equal([1f, 2f, 3f, 1f], color.Channels.Select(c => c.Eval(0))); // alpha without keys is 1

        var vector = Read(new UCurveVector(), Channel(0, Constant(1)), Channel(1, null));
        Assert.Equal("Y: its data isn't a curve, Z: not found in the asset", vector.Problem);
        var scene = new CurveScene(vector);
        var view = new ViewTransform { FlipY = true, Plot = scene.GetPlotRect(new SKSize(900, 380)) };
        view.Fit(scene.GetContentBounds()!.Value, false);
        scene.UpdateHover(new SKPoint(view.Plot.MidX + 40, view.Plot.Top + 5), view);
        Assert.Equal(["Time", "X"], scene.HoverLines(view, ViewerTheme.Dark).Select(l => l.Text.Split(' ')[0])); // no made-up zeros
        Assert.Null(Read(new UCurveVector(), Channel(0, new FRichCurve()), Channel(1, new FRichCurve()), Channel(2, new FRichCurve())).Problem); // no keys isn't a problem
    }

    /// <summary>Red at a third of the way to blue; expected values from the engine's formula by hand.</summary>
    [Theory]
    [InlineData("AdjustHue", 120f, 0f, 1f, 0f, 0.5f)]
    [InlineData("AdjustHue", -120f, 0f, 0f, 1f, 0.5f)]
    [InlineData("AdjustSaturation", 0f, 1f, 1f, 1f, 0.5f)]
    [InlineData("AdjustBrightness", 0.5f, 0.5f, 0f, 0f, 0.5f)]
    [InlineData("AdjustMinAlpha", 1f, 1f, 0f, 0f, 1f)]
    public void ColorAdjustments_AreInTheStrip(string name, float value, float r, float g, float b, float a)
    {
        var curve = Read(new UCurveLinearColor(), Channel(0, Constant(1)), Channel(1, Constant(0)), Channel(2, Constant(0)), Channel(3, Constant(0.5f)),
            new FPropertyTag { Name = new FName(name), Tag = new FloatProperty(value) });
        Assert.Equal((r, g, b, a), curve.EvalColor(0));
        Assert.Equal([1f, 0f, 0f, 0.5f], curve.Channels.Select(c => c.Eval(0))); // the lines are the channels themselves
    }

    [Fact]
    public void Strip_HasTheColorOfItsTime()
    {
        var scene = new CurveScene(CurveSceneTests.ColorSample());
        var view = new ViewTransform { FlipY = true, Plot = scene.GetPlotRect(new SKSize(900, 380)) };
        view.Fit(scene.GetContentBounds()!.Value, false);
        using var bitmap = new SKBitmap(900, 380);
        using (var canvas = new SKCanvas(bitmap)) scene.Render(canvas, new SKSize(900, 380), view, ViewerTheme.Dark);
        // At 0 it's opaque 1, 0, 0.1, which is 255, 0, 89 in sRGB.
        var color = bitmap.GetPixel((int) view.ToScreenX(0), 380 - 14);
        Assert.InRange(color.Red, 251, 255);
        Assert.InRange(color.Green, 0, 8);
        Assert.InRange(color.Blue, 81, 97);
    }

    [Fact]
    public void Hover_NamesEveryKeyAtThePlace_AndWeights()
    {
        var weighted = Key(1, 1, RCIM_Cubic, 2, 3, ERichCurveTangentWeightMode.RCTWM_WeightedBoth, 0.25f, 0.5f);
        var scene = new CurveScene(Color("same", i => Curve(RCCE_Constant, RCCE_Constant, Key(0, i, RCIM_Cubic), i == 3 ? Key(1, 1) : weighted)));
        scene.Asset.Channels[1].IsVisible = false;
        var view = new ViewTransform { FlipY = true, Plot = scene.GetPlotRect(new SKSize(900, 380)) };
        view.Fit(scene.GetContentBounds()!.Value, false);
        scene.UpdateHover(view.ToScreen(1, 1), view);
        Assert.Equal(["R  ·  key 2/2", "B  ·  key 2/2", "A  ·  key 2/2", "Time   1", "Value  1", "R, B: Interp Cubic (Auto)", "R, B: Tangents  in 2 (weight 0.25)  out 3 (weight 0.5)",
            "A: Interp Linear", "A: Tangents  in 0"], scene.HoverLines(view, ViewerTheme.Dark).Select(l => l.Text));
        scene.UpdateHover(view.ToScreen(0, 1), view); // G's, which is hidden
        Assert.Equal(["Time", "R", "B", "A"], scene.HoverLines(view, ViewerTheme.Dark).Select(l => l.Text.Split(' ')[0]));
    }

    [Fact]
    public void LongNumbers_AreNotCutOff()
    {
        var scene = new CurveScene(Float("large", Key(0, 0), Key(1, 2e9f)));
        var view = new ViewTransform { FlipY = true, Plot = scene.GetPlotRect(new SKSize(900, 380)) };
        view.Fit(scene.GetContentBounds()!.Value, false);
        using var bitmap = new SKBitmap(900, 380);
        using (var canvas = new SKCanvas(bitmap)) scene.Render(canvas, new SKSize(900, 380), view, ViewerTheme.Dark);
        Assert.All(Enumerable.Range(0, 340), y => Assert.Equal(ViewerTheme.Dark.Background, bitmap.GetPixel(0, y)));
        Assert.Contains(Enumerable.Range(0, 340 * 50), i => bitmap.GetPixel(i % 50, i / 50) != ViewerTheme.Dark.Background);
    }
}
