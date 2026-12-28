using System;
using System.Collections.Generic;
using System.Linq;
using CUE4Parse.UE4.Assets.Exports;
using CUE4Parse.UE4.Assets.Objects;
using CUE4Parse.UE4.Objects.Core.Math;
using CUE4Parse.UE4.Objects.Core.Misc;
using CUE4Parse.UE4.Objects.Engine.Curves;
using CUE4Parse.UE4.Objects.MovieScene;
using CUE4Parse.UE4.Objects.UObject;

namespace FModel.Viewers.Widgets;

/// <summary>
/// An animation of a widget Blueprint: gives the widgets the values they have in its first or last frame. Properties it doesn't
/// touch stay as they are. What plays before it, or a script sets along with it, isn't known.
/// </summary>
public sealed class WidgetAnimation
{
    /// <summary>What a track animates: a widget, its slot, or the whole Blueprint.</summary>
    private readonly record struct Target(string Widget, bool Slot, bool IsRoot);

    private static readonly string[] Visibilities = ["Visible", "Collapsed", "Hidden", "HitTestInvisible", "SelfHitTestInvisible"];

    /// <summary>Tracks without anything to see.</summary>
    private static readonly string[] Unseen = ["MovieSceneEventTrack", "MovieSceneAudioTrack"];

    private readonly UObject _scene;
    private readonly Dictionary<FGuid, List<Target>> _targets = [];

    public string Name { get; }

    private WidgetAnimation(UObject animation, UObject scene)
    {
        _scene = scene;
        var label = animation.GetOrDefault<string>("DisplayLabel");
        Name = !string.IsNullOrEmpty(label) ? label : animation.Name.EndsWith("_INST", StringComparison.Ordinal) ? animation.Name[..^5] : animation.Name;
        foreach (var binding in animation.GetOrDefault<FStructFallback[]>("AnimationBindings", []))
        {
            var guid = binding.GetOrDefault<FGuid>("AnimationGuid");
            if (!_targets.TryGetValue(guid, out var targets)) _targets[guid] = targets = [];
            targets.Add(new Target(binding.GetOrDefault<FName>("WidgetName").Text, !binding.GetOrDefault<FName>("SlotWidgetName").IsNone, binding.GetOrDefault<bool>("bIsRootWidget")));
        }
    }

    /// <summary>The animations of a widget Blueprint and those it inherits, by name. One that can't be read is left out and reported.</summary>
    public static IReadOnlyList<WidgetAnimation> Of(UStruct type, List<string> problems)
    {
        var animations = new List<WidgetAnimation>();
        for (var current = type; current != null; current = Load<UStruct>(current.SuperStruct))
        {
            foreach (var index in current.GetOrDefault<FPackageIndex[]>("Animations", []))
            {
                try
                {
                    if (Load<UObject>(index) is { } animation && Load<UObject>(animation.GetOrDefault<FPackageIndex>("MovieScene")) is { } scene)
                        animations.Add(new WidgetAnimation(animation, scene));
                }
                catch (Exception e)
                {
                    problems.Add($"{index.Name}: {e.Message}");
                }
            }
        }
        return [.. animations.OrderBy(a => a.Name, StringComparer.OrdinalIgnoreCase)];
    }

    /// <summary>
    /// Puts the values of the first or last frame on the widgets of this Blueprint, in place of those of another animation. Returns
    /// what of it the preview can't show.
    /// </summary>
    public IReadOnlyList<string> Apply(WidgetNode root, bool atEnd)
    {
        Reset(root);
        var skipped = new List<string>();
        var own = OwnWidgets(root);
        var tracks = (from binding in _scene.GetOrDefault<FStructFallback[]>("ObjectBindings", [])
                      from index in binding.GetOrDefault<FPackageIndex[]>("Tracks", [])
                      select (Guid: binding.GetOrDefault<FGuid>("ObjectGuid"), Track: Load<UObject>(index))).Where(t => t.Track != null && !Unseen.Contains(t.Track.ExportType)).ToList();
        var time = Time(tracks.Select(t => t.Track), atEnd);
        foreach (var (guid, track) in tracks)
        {
            try
            {
                Apply(guid, track);
            }
            catch (Exception e)
            {
                skipped.Add($"{track.Name} ({e.Message})");
            }
        }
        return skipped;

        void Apply(FGuid guid, UObject track)
        {
            var path = track.GetOrDefault<FStructFallback>("PropertyBinding") is { } property ? WidgetProps.From(property.Properties).Text("PropertyPath") : track.GetOrDefault<string>("PropertyPath");
            foreach (var target in _targets.GetValueOrDefault(guid) ?? [])
            {
                var node = target.IsRoot ? root : own.GetValueOrDefault(target.Widget);
                // A section is there before and after its time too, with the value at its edge. Without any the property isn't touched.
                if (Section(track, time) is not { } section) continue;
                if (node == null)
                {
                    skipped.Add($"{target.Widget}, which isn't in this Blueprint");
                    continue;
                }
                var values = path == null ? null : Values(section, path, (target.Slot ? node.Slot : node.Props) ?? new WidgetProps(), time);
                if (values == null) skipped.Add($"{path ?? track.ExportType.Replace("MovieScene", "").Replace("Track", "")} of {target.Widget}");
                else if (values.Count > 0) node.Animate(target.Slot, path, values);
            }
        }
    }

    /// <summary>Gives all widgets their own values back.</summary>
    public static void Reset(WidgetNode root)
    {
        foreach (var node in WidgetPreview.All(root)) node.ResetAnimation();
    }

    /// <summary>Widgets by name, without those inside of other widget Blueprints: they have the same names there.</summary>
    private static Dictionary<string, WidgetNode> OwnWidgets(WidgetNode root)
    {
        var tree = root.Children.FirstOrDefault()?.Tree;
        var own = new Dictionary<string, WidgetNode>(StringComparer.OrdinalIgnoreCase);
        foreach (var node in WidgetPreview.All(root).Skip(1))
            if (node.Tree == tree) own.TryAdd(node.Name, node);
        return own;
    }

    // ---- time, all in ticks ----

    private readonly record struct Range(double From, double To)
    {
        public static readonly Range All = new(double.NegativeInfinity, double.PositiveInfinity);
        public double Distance(double time) => time < From ? From - time : time > To ? time - To : 0;
    }

    /// <summary>An end that isn't included (a range up to 100 holds the ticks 0 – 99) still counts, as the last key usually sits on it.</summary>
    private static Range? RangeOf(UObject export, string property)
    {
        if (!export.TryGetValue(out FMovieSceneFrameRange range, property)) return null;
        var (lower, upper) = (range.Value.LowerBound, range.Value.UpperBound);
        return new Range(lower.Type == ERangeBoundTypes.Open ? double.NegativeInfinity : lower.Value.Value, upper.Type == ERangeBoundTypes.Open ? double.PositiveInfinity : upper.Value.Value);
    }

    private double Time(IEnumerable<UObject> tracks, bool atEnd)
    {
        var range = RangeOf(_scene, "PlaybackRange") ?? new Range(0, 0);
        if (!atEnd) return double.IsFinite(range.From) ? range.From : 0;
        if (double.IsFinite(range.To) && range.To > range.From) return range.To;
        // No length of its own: up to the end of the last section.
        return tracks.SelectMany(Sections).Select(s => RangeOf(s, "SectionRange")?.To ?? 0).Where(double.IsFinite).DefaultIfEmpty(0).Max();
    }

    private static IEnumerable<UObject> Sections(UObject track) =>
        track.GetOrDefault<FPackageIndex[]>("Sections", []).Select(Load<UObject>).Where(s => s != null && s.GetOrDefault("bIsActive", true));

    /// <summary>The section in charge at a time, or the closest. Of several, the one on top.</summary>
    private static UObject Section(UObject track, double time) => Sections(track)
        .OrderBy(s => (RangeOf(s, "SectionRange") ?? Range.All).Distance(time))
        .ThenByDescending(s => RangeOf(s, "SectionRange")?.From ?? double.NegativeInfinity)
        .ThenByDescending(s => s.GetOrDefault<int>("OverlapPriority")).ThenBy(s => s.GetOrDefault<int>("RowIndex")).FirstOrDefault();

    // ---- values ----

    /// <summary>What a section sets, by property; null if the preview doesn't know how. A channel without keys leaves its value alone.</summary>
    private static List<(string Path, object Value)> Values(UObject section, string path, WidgetProps current, double time)
    {
        var values = new List<(string, object)>();
        var known = true;
        void Add(string channel, int index, string member)
        {
            if (Channel(section, channel, index) is not { } value) return;
            if (!TryEvaluate(value, time, out var number)) known = false;
            else if (number is { } n) values.Add((member == null ? path : $"{path}.{member}", n));
        }

        switch (section.ExportType)
        {
            case "MovieSceneFloatSection" or "MovieSceneDoubleSection":
                Add("FloatCurve", 0, null);
                Add("DoubleCurve", 0, null);
                break;
            case "MovieScene2DTransformSection":
                var mask = section.GetOrDefault<FStructFallback>("TransformMask")?.GetOrDefault("Mask", 0x7Fu) ?? 0x7F;
                (string Channel, int Index, string Member)[] parts =
                    [("Translation", 0, "Translation.X"), ("Translation", 1, "Translation.Y"), ("Rotation", 0, "Angle"), ("Scale", 0, "Scale.X"), ("Scale", 1, "Scale.Y"), ("Shear", 0, "Shear.X"), ("Shear", 1, "Shear.Y")];
                for (var i = 0; i < parts.Length; i++)
                    if ((mask & (1u << i)) != 0) Add(parts[i].Channel, parts[i].Index, parts[i].Member);
                break;
            case "MovieSceneColorSection":
                // A slate color holds the color inside. One that follows the foreground doesn't any more.
                var isSlate = current.At(path) is WidgetProps color && color.ContainsKey("SpecifiedColor");
                foreach (var part in new[] { "Red", "Green", "Blue", "Alpha" }) Add($"{part}Curve", 0, $"{(isSlate ? "SpecifiedColor." : "")}{part[0]}");
                if (isSlate && values.Count > 0) values.Add(($"{path}.ColorUseRule", "UseColor_Specified"));
                break;
            case "MovieSceneMarginSection":
                foreach (var side in new[] { "Left", "Top", "Right", "Bottom" }) Add($"{side}Curve", 0, side);
                break;
            case "MovieSceneVectorSection" or "MovieSceneFloatVectorSection" or "MovieSceneDoubleVectorSection":
                for (var i = 0; i < 2; i++) Add("Curves", i, i == 0 ? "X" : "Y");
                break;
            case "MovieSceneByteSection" when path == "Visibility":
                if (Step(section, "ByteCurve", time) is { } entry and >= 0 && entry < Visibilities.Length) values.Add((path, Visibilities[(int) entry]));
                break;
            case "MovieSceneBoolSection":
                if (Step(section, "BoolCurve", time) is { } on) values.Add((path, on != 0));
                break;
            default: return null;
        }
        return known && !IsAdded(section) ? values : null;
    }

    /// <summary>Values that go on top of others instead of replacing them: what's below isn't followed.</summary>
    private static bool IsAdded(UObject section) =>
        section.GetOrDefault<FStructFallback>("BlendType") is { } type && WidgetProps.From(type.Properties).Enum("BlendType") is { } blend && (blend.StartsWith("Additive") || blend == "Relative");

    private static object Channel(UObject section, string name, int index) =>
        (section.Properties.FirstOrDefault(p => p.ArrayIndex == index && p.Name.Text == name)?.Tag?.GenericValue as FScriptStruct)?.StructType;

    /// <summary>False if it's in a form that isn't known. The value is null if the channel has none, neither keys nor a default.</summary>
    private static bool TryEvaluate(object channel, double time, out double? value)
    {
        value = null;
        switch (channel)
        {
            case FMovieSceneChannel<float> { StructFallback: null } c:
                value = Evaluate(c.Times, [.. c.Values.Select(v => (v.Value, v.Tangent, v.InterpMode))], c.PreInfinityExtrap, c.PostInfinityExtrap, c.TickResolution, time) ?? (c.bHasDefaultValue ? c.DefaultValue : null);
                return true;
            case FMovieSceneChannel<double> { StructFallback: null } c:
                value = Evaluate(c.Times, [.. c.Values.Select(v => ((float) v.Value, v.Tangent, v.InterpMode))], c.PreInfinityExtrap, c.PostInfinityExtrap, c.TickResolution, time) ?? (c.bHasDefaultValue ? c.DefaultValue : null);
                return true;
            default: return false;
        }
    }

    /// <summary>As an ordinary curve over seconds: tangents are per tick here and per second there.</summary>
    internal static double? Evaluate(FFrameNumber[] times, (float Value, FMovieSceneTangentData Tangent, ERichCurveInterpMode Mode)[] values,
        ERichCurveExtrapolation before, ERichCurveExtrapolation after, FFrameRate resolution, double time)
    {
        if (times == null || times.Length == 0 || times.Length != values.Length) return null;
        var perSecond = resolution is { Numerator: > 0, Denominator: > 0 } ? resolution.Numerator / (float) resolution.Denominator : 60_000;
        var curve = new FRichCurve { PreInfinityExtrap = before, PostInfinityExtrap = after, Keys = new FRichCurveKey[times.Length] };
        for (var i = 0; i < times.Length; i++)
        {
            var (value, tangent, mode) = values[i];
            curve.Keys[i] = new FRichCurveKey(times[i].Value / perSecond, value, tangent.ArriveTangent * perSecond, tangent.LeaveTangent * perSecond, mode)
                { ArriveTangentWeight = tangent.ArriveTangentWeight, LeaveTangentWeight = tangent.LeaveTangentWeight, TangentWeightMode = tangent.TangentWeightMode };
        }
        return curve.Eval((float) (time / perSecond));
    }

    /// <summary>A channel that jumps from value to value (an enum, a checkbox).</summary>
    private static double? Step(UObject section, string name, double time)
    {
        if (section.GetOrDefault<FStructFallback>(name) is not { } fallback) return null;
        var channel = WidgetProps.From(fallback.Properties);
        double Number(object value) => value switch { double number => number, bool flag => flag ? 1 : 0, WidgetProps frame => frame.Number("Value"), _ => 0 };
        var (times, values) = (channel.List("Times"), channel.List("Values"));
        if (times.Count == 0 || times.Count != values.Count) return channel.Bool("bHasDefaultValue") ? Number(channel.Object("DefaultValue")) : null;
        var next = times.FindIndex(t => Number(t) > time);
        return Number(values[next < 0 ? ^1 : Math.Max(0, next - 1)]);
    }

    private static T Load<T>(FPackageIndex index) where T : UObject
    {
        try
        {
            return index is { IsNull: false } ? index.Load<T>() : null;
        }
        catch
        {
            return null; // not in these archives
        }
    }
}
