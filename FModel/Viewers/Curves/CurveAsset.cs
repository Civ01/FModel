using System;
using System.Collections.Generic;
using System.Linq;
using CUE4Parse.UE4.Assets;
using CUE4Parse.UE4.Assets.Exports;
using CUE4Parse.UE4.Assets.Objects;
using CUE4Parse.UE4.Objects.Core.Math;
using CUE4Parse.UE4.Objects.Engine.Curves;
using CUE4Parse.UE4.Objects.UObject;
using SkiaSharp;

namespace FModel.Viewers.Curves;

public enum CurveAssetKind
{
    Float,
    Vector,
    LinearColor
}

/// <summary>
/// Read-only snapshot of one key, independent of the curve flavour. Only has the tangents that shape the line: arriving if the key before is cubic,
/// leaving if this one is.
/// </summary>
public readonly record struct CurveKeyInfo(
    int Index,
    float Time,
    float Value,
    ERichCurveInterpMode InterpMode,
    ERichCurveTangentMode? TangentMode,
    float? ArriveTangent,
    float? LeaveTangent,
    float? ArriveWeight = null,
    float? LeaveWeight = null);

public sealed class CurveChannel
{
    public string Name { get; }
    public FRealCurve Curve { get; }
    public SKColor Color { get; }
    public IReadOnlyList<CurveKeyInfo> Keys { get; }
    public bool IsVisible { get; set; } = true;

    public bool HasKeys => Keys.Count > 0;
    public float FirstKeyTime => HasKeys ? Keys[0].Time : 0f;
    public float LastKeyTime => HasKeys ? Keys[^1].Time : 0f;

    /// <summary>Why the curve couldn't be read; null if it was. Without this it would look like one without keys.</summary>
    public string Problem { get; init; }

    /// <summary>What the engine takes for a channel without keys, if that isn't the curve's own default value.</summary>
    public float? ValueWithoutKeys { get; init; }

    public CurveChannel(string name, FRealCurve curve, SKColor color)
    {
        Name = name;
        Curve = curve;
        Color = color;
        Keys = ExtractKeys(curve);
    }

    /// <summary>Evaluates the channel the way UE does, including pre/post infinity extrapolation.</summary>
    public float Eval(double time) => !HasKeys && ValueWithoutKeys is { } value ? value : Curve.Eval((float) time);

    private static IReadOnlyList<CurveKeyInfo> ExtractKeys(FRealCurve curve)
    {
        switch (curve)
        {
            case FRichCurve rich when rich.Keys is { Length: > 0 }:
                return rich.Keys.Select((k, i) =>
                {
                    var leaves = k.InterpMode == ERichCurveInterpMode.RCIM_Cubic;
                    var arrives = i > 0 ? rich.Keys[i - 1].InterpMode == ERichCurveInterpMode.RCIM_Cubic : leaves;
                    return new CurveKeyInfo(i, k.Time, k.Value, k.InterpMode, leaves ? k.TangentMode : null, arrives ? k.ArriveTangent : null, leaves ? k.LeaveTangent : null,
                        arrives && k.TangentWeightMode is ERichCurveTangentWeightMode.RCTWM_WeightedArrive or ERichCurveTangentWeightMode.RCTWM_WeightedBoth ? k.ArriveTangentWeight : null,
                        leaves && k.TangentWeightMode is ERichCurveTangentWeightMode.RCTWM_WeightedLeave or ERichCurveTangentWeightMode.RCTWM_WeightedBoth ? k.LeaveTangentWeight : null);
                }).ToArray();
            case FSimpleCurve simple when simple.Keys is { Length: > 0 }:
                return simple.Keys.Select((k, i) => new CurveKeyInfo(i, k.Time, k.Value, simple.InterpMode, null, null, null)).ToArray();
            default:
                return Array.Empty<CurveKeyInfo>();
        }
    }
}

/// <summary>
/// A curve asset broken down into channels: 1 for <see cref="UCurveFloat"/>, X/Y/Z for
/// <see cref="UCurveVector"/>, R/G/B/A for <see cref="UCurveLinearColor"/>.
/// </summary>
public sealed class CurveAsset
{
    // Channel colors follow UE's curve editor convention.
    public static readonly SKColor FloatColor = new(0xF0, 0xA0, 0x4B);
    public static readonly SKColor RedColor = new(0xF0, 0x5A, 0x5A);
    public static readonly SKColor GreenColor = new(0x6C, 0xCB, 0x5F);
    public static readonly SKColor BlueColor = new(0x4F, 0x9B, 0xF5);
    public static readonly SKColor AlphaColor = new(0xC8, 0xC8, 0xC8);

    public string Name { get; }
    public CurveAssetKind Kind { get; }
    public IReadOnlyList<CurveChannel> Channels { get; }

    /// <summary>Its place in the package, which a link may have instead of the name.</summary>
    public int ExportIndex { get; private set; }

    /// <summary>The asset's Adjust… settings, which the game applies to the color; null if they change nothing.</summary>
    public ColorAdjustments Adjustments { get; private init; }

    /// <summary>Channels that couldn't be read, with the reason; null if all were.</summary>
    public string Problem
    {
        get
        {
            var unread = Channels.Where(c => c.Problem != null).ToList();
            return unread.Count == 0 ? null : string.Join(", ", unread.GroupBy(c => c.Problem).Select(g => $"{string.Join(", ", g.Select(c => c.Name))}: {g.Key}"));
        }
    }

    private CurveAsset(string name, CurveAssetKind kind, IReadOnlyList<CurveChannel> channels)
    {
        Name = name;
        Kind = kind;
        Channels = channels;
    }

    /// <summary>Builds an asset from already-made channels (tests, embedded curves).</summary>
    public static CurveAsset FromChannels(string name, CurveAssetKind kind, IReadOnlyList<CurveChannel> channels) => new(name, kind, channels);

    /// <summary>
    /// All curves of a package, in its order: a Blueprint has one for each track of its timelines. <paramref name="known"/> is one of them, maybe of a class of the game's own.
    /// </summary>
    public static IReadOnlyList<CurveAsset> AllOf(IPackage package, UObject known)
    {
        var curves = new List<CurveAsset>();
        for (var i = 0; i < package.ExportMapLength; i++)
        {
            var export = new FPackageIndex(package, i + 1).ResolvedObject;
            var type = export?.Class?.Name.Text;
            if (type is not ("CurveFloat" or "CurveVector" or "CurveLinearColor") && type != known.ExportType) continue;
            if (export.Object?.Value is not { } loaded || !TryCreate(loaded, out var curve)) continue;
            curve.ExportIndex = i;
            curves.Add(curve);
        }
        return curves;
    }

    public static bool TryCreate(UObject obj, out CurveAsset asset)
    {
        asset = obj switch
        {
            UCurveFloat => new CurveAsset(obj.Name, CurveAssetKind.Float,
            [
                ReadChannel(obj, "Value", "FloatCurve", 0, FloatColor)
            ]),
            UCurveVector => new CurveAsset(obj.Name, CurveAssetKind.Vector,
            [
                ReadChannel(obj, "X", "FloatCurves", 0, RedColor),
                ReadChannel(obj, "Y", "FloatCurves", 1, GreenColor),
                ReadChannel(obj, "Z", "FloatCurves", 2, BlueColor)
            ]),
            UCurveLinearColor => new CurveAsset(obj.Name, CurveAssetKind.LinearColor,
            [
                ReadChannel(obj, "R", "FloatCurves", 0, RedColor),
                ReadChannel(obj, "G", "FloatCurves", 1, GreenColor),
                ReadChannel(obj, "B", "FloatCurves", 2, BlueColor),
                ReadChannel(obj, "A", "FloatCurves", 3, AlphaColor, 1f)
            ]) { Adjustments = ColorAdjustments.Read(obj) },
            _ => null
        };
        return asset != null;
    }

    /// <summary>
    /// Reads a curve straight from the property tags by name and array index.
    /// The engine stores the channel's number with each one, so their order doesn't matter. It also stores curves without keys, so one that's
    /// missing is a problem: CUE4Parse stops at the first thing it can't read and keeps what it has.
    /// </summary>
    private static CurveChannel ReadChannel(UObject obj, string name, string propertyName, int arrayIndex, SKColor color, float? withoutKeys = null)
    {
        string problem;
        try
        {
            var property = obj.Properties.FirstOrDefault(p => p.Name.Text == propertyName && p.ArrayIndex == arrayIndex);
            switch (property?.Tag?.GenericValue)
            {
                case FScriptStruct { StructType: FRealCurve curve }:
                    return new CurveChannel(name, curve, color) { ValueWithoutKeys = withoutKeys };
                case FScriptStruct { StructType: FStructFallback fallback }:
                    return new CurveChannel(name, new FRichCurve(fallback), color) { ValueWithoutKeys = withoutKeys };
            }
            problem = property == null ? "not found in the asset" : "its data isn't a curve";
        }
        catch (Exception e)
        {
            problem = e.GetBaseException().Message.Split('\n')[0].Trim();
        }
        return new CurveChannel(name, new FRichCurve(), color) { Problem = problem };
    }

    /// <summary>Linear color at <paramref name="time"/> as the game gets it (<c>UCurveLinearColor::GetLinearColorValue</c>).</summary>
    public (float R, float G, float B, float A) EvalColor(double time)
    {
        if (Kind != CurveAssetKind.LinearColor) return (0, 0, 0, 1);
        var color = (Channels[0].Eval(time), Channels[1].Eval(time), Channels[2].Eval(time), Channels[3].Eval(time));
        return Adjustments?.Apply(color) ?? color;
    }
}

/// <summary>Settings of a color curve that change its color after the channels (<c>UCurveLinearColor::GetAdjustedColorValue</c>, the same in 4.27 and 5.8).</summary>
public sealed record ColorAdjustments(float Hue, float Saturation, float Brightness, float BrightnessCurve, float Vibrance, float MinAlpha, float MaxAlpha)
{
    private static readonly ColorAdjustments None = new(0, 1, 1, 1, 0, 0, 1);

    public static ColorAdjustments Read(UObject obj)
    {
        var read = new ColorAdjustments(Get("AdjustHue", None.Hue), Get("AdjustSaturation", None.Saturation), Get("AdjustBrightness", None.Brightness),
            Get("AdjustBrightnessCurve", None.BrightnessCurve), Get("AdjustVibrance", None.Vibrance), Get("AdjustMinAlpha", None.MinAlpha), Get("AdjustMaxAlpha", None.MaxAlpha));
        return read == None ? null : read;

        float Get(string name, float ifNotStored) => obj.GetOrDefault(name, ifNotStored);
    }

    public (float R, float G, float B, float A) Apply((float R, float G, float B, float A) color)
    {
        var max = Math.Max(color.R, Math.Max(color.G, color.B));
        var hsv = max <= 0 ? new FLinearColor(0, 0, 0, color.A) : new FLinearColor(color.R, color.G, color.B, color.A).LinearRGBToHsv();
        var (hue, saturation, value) = (hsv.R + Hue, hsv.G, hsv.B * Brightness);
        if (Math.Abs(BrightnessCurve - 1) > 1e-4f && BrightnessCurve != 0) value = MathF.Pow(value, BrightnessCurve);
        if (Math.Abs(Vibrance) > 1e-4f) saturation += Math.Clamp(Vibrance, 0, 1) * 0.5f * MathF.Pow(1 - saturation, 5);
        saturation = Math.Clamp(saturation * Saturation, 0, 1);
        hue %= 360;
        if (hue < 0) hue += 360;
        if (max < 1 + 1e-4f) value = Math.Clamp(value, 0, 1); // colors above 1 stay above
        var rgb = new FLinearColor(hue, saturation, value, 1).HSVToLinearRGB();
        return (rgb.R, rgb.G, rgb.B, MinAlpha + (MaxAlpha - MinAlpha) * color.A);
    }
}
