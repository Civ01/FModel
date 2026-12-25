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

/// <summary>A loaded widget Blueprint: its tree plus what's needed to draw it.</summary>
public sealed class WidgetPreview
{
    /// <summary>Screen the preview is made for.</summary>
    public static readonly SKSizeI Screen = new(1920, 1080);

    public WidgetNode Root { get; }
    public WidgetResources Resources { get; }
    /// <summary>The game's UI scale at <see cref="Screen"/>: 2 means a widget of 100 units is 200 pixels wide.</summary>
    public float Scale { get; }
    public int Count { get; }
    /// <summary>Whether it's made to fill the screen, or a part of other widgets that has a size of its own.</summary>
    public bool FillsScreen { get; }

    private WidgetPreview(WidgetNode root, WidgetResources resources, float scale)
    {
        (Root, Resources, Scale) = (root, resources, scale);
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
        return new WidgetPreview(root, new WidgetResources(provider, decode), UiScale(provider));
    }

    public static IEnumerable<WidgetNode> All(WidgetNode node) => node.Children.SelectMany(All).Prepend(node);

    /// <summary>The project's DPI curve at the screen's shortest side, from its DefaultEngine.ini. The engine's own gives 1.</summary>
    private static float UiScale(IFileProvider provider)
    {
        try
        {
            var file = $"{provider.ProjectName}/Config/DefaultEngine.ini";
            return provider.TrySaveAsset(file, out var data) ? UiScale(Encoding.UTF8.GetString(data), Math.Min(Screen.Width, Screen.Height)) : 1;
        }
        catch
        {
            return 1;
        }
    }

    internal static float UiScale(string ini, float pixels)
    {
        static float Parse(string number) => float.Parse(number, NumberStyles.Float, CultureInfo.InvariantCulture);
        var application = Regex.Match(ini, @"^\s*ApplicationScale=([\d.]+)", RegexOptions.Multiline) is { Success: true } match ? Parse(match.Groups[1].Value) : 1;
        // Can be there more than once: the last one counts.
        var curve = Regex.Matches(ini, @"^\s*UIScaleCurve=(.*)$", RegexOptions.Multiline).LastOrDefault()?.Groups[1].Value ?? "";
        // Values left out are zero, as everywhere in Unreal's text format.
        static float Part(string key, string name) => Regex.Match(key, $@"\b{name}=([\d.]+)") is { Success: true } part ? Parse(part.Groups[1].Value) : 0;
        var keys = Regex.Matches(curve, @"\([^()]*\b(?:Time|Value)=[^()]*\)")
            .Select(k => (Time: Part(k.Value, "Time"), Value: Part(k.Value, "Value"), Steps: k.Value.Contains("RCIM_Constant"))).OrderBy(k => k.Time).ToList();
        var scale = 1f;
        if (keys.Count > 0)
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
