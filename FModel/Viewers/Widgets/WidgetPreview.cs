using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using CUE4Parse.FileProvider;
using CUE4Parse.UE4.Assets;
using CUE4Parse.UE4.Assets.Exports;
using CUE4Parse.UE4.Assets.Exports.Texture;
using CUE4Parse.UE4.Objects.UObject;
using SkiaSharp;

namespace FModel.Viewers.Widgets;

/// <summary>How a preview is to be shown.</summary>
/// <param name="Screen">Screen it's made for, in pixels.</param>
/// <param name="FillScreen">Laid out for the whole screen, or at the size it asks for itself; null decides by the widget.</param>
/// <param name="ShowHidden">Also what stays hidden until a script or animation shows it.</param>
/// <param name="Animation">Shows the widgets as they are in one frame of it; null for how they start.</param>
/// <param name="AtEnd">Its last frame instead of its first.</param>
public sealed record WidgetView(SKSizeI Screen, bool? FillScreen = null, bool ShowHidden = false, WidgetAnimation Animation = null, bool AtEnd = false)
{
    public static readonly SKSizeI FullHd = new(1920, 1080);
}

/// <summary>A loaded widget Blueprint: its tree plus what's needed to draw it.</summary>
public sealed class WidgetPreview
{
    /// <summary>What the engine uses if the project has no curve of its own.</summary>
    private const string EngineCurve = "(EditorCurveData=(Keys=((Time=480,Value=0.444),(Time=720,Value=0.666),(Time=1080,Value=1.0),(Time=8640,Value=8.0))))";

    private readonly string _engineIni;

    public WidgetNode Root { get; }
    public WidgetResources Resources { get; }
    /// <summary>Its own animations and those of its parent classes.</summary>
    public IReadOnlyList<WidgetAnimation> Animations { get; }
    /// <summary>Animations that couldn't be read, and why.</summary>
    public IReadOnlyList<string> Problems { get; private init; }
    public int Count { get; }
    /// <summary>Whether it's made to fill the screen, or a part of other widgets that has a size of its own.</summary>
    public bool FillsScreen { get; }

    private WidgetPreview(WidgetNode root, WidgetResources resources, IReadOnlyList<WidgetAnimation> animations, string engineIni)
    {
        (Root, Resources, Animations, _engineIni) = (root, resources, animations, engineIni);
        Count = All(root).Count() - 1;
        FillsScreen = NeedsScreen(root);
    }

    /// <summary>A canvas with something stretched, or placed relative to another point than its top left corner, needs to know how large it is.</summary>
    internal static bool NeedsScreen(WidgetNode root) => root.Children.FirstOrDefault() is { Kind: "CanvasPanel" } canvas && canvas.Children.Any(child =>
    {
        if (child.Slot?.Struct("LayoutData") is not { } data) return false;
        var (min, max, offsets) = (data.Struct("Anchors").Vector("Minimum"), data.Struct("Anchors").Vector("Maximum"), data.Margin("Offsets"));
        return min != max || max != default && (offsets.Left != 0 || offsets.Top != 0);
    });

    public static bool IsWidgetBlueprint(UObject export) => export is UClass && export.ExportType == "WidgetBlueprintGeneratedClass";

    /// <summary>Loads the first widget Blueprint of a package. Throws with a readable message if that's not possible.</summary>
    public static WidgetPreview Load(IPackage package, IFileProvider provider, WidgetDefaults defaults, Func<UTexture, int, SKBitmap> decode)
    {
        var type = package.GetExports().FirstOrDefault(IsWidgetBlueprint) ?? throw new InvalidOperationException("This asset is not a widget Blueprint.");
        var root = new WidgetTreeLoader(provider, defaults).Load(type);
        var problems = new List<string>();
        return new WidgetPreview(root, new WidgetResources(provider, decode), WidgetAnimation.Of(type as UStruct, problems), EngineIni(provider)) { Problems = problems };
    }

    public static IEnumerable<WidgetNode> All(WidgetNode node) => node.Children.SelectMany(All).Prepend(node);

    private static string EngineIni(IFileProvider provider)
    {
        try
        {
            return provider.TrySaveAsset($"{provider.ProjectName}/Config/DefaultEngine.ini", out var data) ? Encoding.UTF8.GetString(data) : "";
        }
        catch
        {
            return "";
        }
    }

    /// <summary>The game's UI scale on a screen: 2 means a widget of 100 units is 200 pixels wide.</summary>
    public float ScaleOn(SKSizeI screen) => UiScale(_engineIni, screen);

    /// <summary>The project's rule and DPI curve from its DefaultEngine.ini, or the engine's. A rule made by the game's own code isn't known: it counts as the usual one.</summary>
    internal static float UiScale(string ini, SKSizeI screen)
    {
        static float Parse(string number) => float.Parse(number, NumberStyles.Float, CultureInfo.InvariantCulture);
        var application = Regex.Match(ini, @"^\s*ApplicationScale=([\d.]+)", RegexOptions.Multiline) is { Success: true } match ? Parse(match.Groups[1].Value) : 1;
        // Can be there more than once: the last one counts.
        string Last(string name) => Regex.Matches(ini, $@"^\s*{name}=(.*)$", RegexOptions.Multiline).LastOrDefault()?.Groups[1].Value.Trim();
        var curve = Last("UIScaleCurve") ?? EngineCurve;
        var rule = Last("UIScaleRule");
        float pixels = rule switch
        {
            "LongestSide" => Math.Max(screen.Width, screen.Height),
            "Horizontal" => screen.Width,
            "Vertical" => screen.Height,
            _ => Math.Min(screen.Width, screen.Height),
        };
        // Values left out are zero, as everywhere in Unreal's text format.
        static float Part(string key, string name) => Regex.Match(key, $@"\b{name}=([\d.]+)") is { Success: true } part ? Parse(part.Groups[1].Value) : 0;
        var keys = Regex.Matches(curve, @"\([^()]*\b(?:Time|Value)=[^()]*\)")
            .Select(k => (Time: Part(k.Value, "Time"), Value: Part(k.Value, "Value"), Steps: k.Value.Contains("RCIM_Constant"))).OrderBy(k => k.Time).ToList();
        var scale = 1f;
        if (rule == "ScaleToFit")
        {
            var design = Last("DesignScreenSize") ?? "";
            if (Part(design, "X") is > 0 and var x && Part(design, "Y") is > 0 and var y) scale = Math.Min(screen.Width / x, screen.Height / y);
        }
        else if (keys.Count > 0)
        {
            var after = keys.FindIndex(k => k.Time >= pixels);
            scale = after switch
            {
                < 0 => keys[^1].Value,
                0 => keys[0].Value,
                _ when keys[after].Time == pixels => keys[after].Value,
                _ when keys[after - 1].Steps => keys[after - 1].Value,
                _ => keys[after - 1].Value + (keys[after].Value - keys[after - 1].Value) * (pixels - keys[after - 1].Time) / (keys[after].Time - keys[after - 1].Time),
            };
        }
        return Math.Clamp(scale * application, 0.1f, 10);
    }
}
