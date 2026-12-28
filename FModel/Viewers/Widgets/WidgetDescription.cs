using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using CUE4Parse.UE4.Objects.UObject;
using SkiaSharp;

namespace FModel.Viewers.Widgets;

/// <summary>What the hover text says about a widget.</summary>
public static class WidgetDescription
{
    public enum Tone { Normal, Title, Dim }

    private const int MaxText = 90;

    public static IReadOnlyList<(string Text, Tone Tone)> Lines(WidgetNode node, float scale)
    {
        var lines = new List<(string, Tone)> { ($"{node.Name}  ·  {node.ClassName}", Tone.Title) };

        // Which of the widget Blueprints on the way down it's from.
        var owners = new List<string>();
        for (var parent = node.Parent; parent != null; parent = parent.Parent)
            if (parent.BlueprintPath != null && parent.Parent != null) owners.Insert(0, parent.Name);
        if (owners.Count > 0) lines.Add(($"in {string.Join(" › ", owners)}", Tone.Dim));

        if (Slot(node) is { } slot) lines.Add((slot, Tone.Normal));
        var at = node.Matrix.MapPoint(0, 0);
        lines.Add(($"Size {Number(node.Size.Width)} × {Number(node.Size.Height)} at {Number(at.X)}, {Number(at.Y)}{(scale == 1 ? "" : $"  (× {Number(scale)} on screen)")}", Tone.Normal));

        if (node.Kind is "TextBlock" or "RichTextBlock" && node.Props.Text("Text") is { Length: > 0 } text) lines.Add(($"Text \"{Short(text)}\"", Tone.Normal));
        if (FontOf(node) is { } font) lines.Add((font, Tone.Normal));
        if (Image(node) is { } image) lines.Add(($"Image {image.Name}", Tone.Normal));
        if (node.Animated.Count > 0) lines.Add(($"{string.Join(", ", node.Animated)} from the animation", Tone.Dim));
        if (node.Visibility is "Collapsed" or "Hidden") lines.Add(($"{node.Visibility}{(node.Animated.Contains("Visibility") ? "" : " by default")}", Tone.Dim));
        if (node.Props.Number("RenderOpacity", 1) is var opacity and < 1) lines.Add((opacity <= 0 && !node.Animated.Contains("RenderOpacity") ? "Opacity 0 by default: an animation or script fades it in" : $"Opacity {Number(opacity)}", Tone.Dim));
        if (node.IsCurtain) lines.Add(("Covers everything until a script or animation takes it away: left out here", Tone.Dim));
        if (node.Faint) lines.Add(("Covers everything: drawn faint here", Tone.Dim));
        if (node.Note != null) lines.Add((node.Note, Tone.Dim));
        return lines;
    }

    /// <summary>How the parent places it, or null for the root of a widget Blueprint.</summary>
    public static string Slot(WidgetNode node)
    {
        if (node.Slot is not { } slot || node.SlotClass == null) return null;
        var parts = new List<string>();
        if (node.SlotClass == "CanvasPanelSlot")
        {
            var data = slot.Struct("LayoutData");
            var anchors = data.Struct("Anchors");
            var (min, max) = (anchors.Vector("Minimum"), anchors.Vector("Maximum"));
            parts.Add(min == max ? $"anchor {Point(min)}" : $"anchors {Point(min)} – {Point(max)}");
            var offsets = data.Margin("Offsets");
            var automatic = slot.Bool("bAutoSize");
            parts.Add($"{(min.X == max.X ? "X" : "left")} {Number(offsets.Left)}");
            parts.Add($"{(min.Y == max.Y ? "Y" : "top")} {Number(offsets.Top)}");
            if (min.X != max.X || !automatic) parts.Add($"{(min.X == max.X ? "width" : "right")} {Number(offsets.Right)}");
            if (min.Y != max.Y || !automatic) parts.Add($"{(min.Y == max.Y ? "height" : "bottom")} {Number(offsets.Bottom)}");
            if (automatic) parts.Add("size to content");
            if (data.Vector("Alignment") is var alignment && alignment != default) parts.Add($"alignment {Point(alignment)}");
            if (slot.Number("ZOrder") is var order and not 0) parts.Add($"Z {Number(order)}");
        }
        else
        {
            if (slot.ContainsKey("Size") && slot.Struct("Size") is { Count: > 0 } size) parts.Add(size.Enum("SizeRule") == "Fill" ? $"fill {Number(size.Number("Value", 1))}" : "auto");
            if (slot.ContainsKey("Row")) parts.Add($"row {Number(slot.Number("Row"))}, column {Number(slot.Number("Column"))}");
            var horizontal = slot.Enum("HorizontalAlignment").Replace("HAlign_", "").ToLowerInvariant();
            var vertical = slot.Enum("VerticalAlignment").Replace("VAlign_", "").ToLowerInvariant();
            if (horizontal != "" || vertical != "") parts.Add(horizontal == vertical ? $"align {horizontal}" : $"align {horizontal} / {vertical}".Trim(' ', '/'));
            var padding = slot.Margin("Padding");
            if (padding != default)
                parts.Add(padding.Left == padding.Top && padding.Top == padding.Right && padding.Right == padding.Bottom
                    ? $"padding {Number(padding.Left)}"
                    : $"padding {Number(padding.Left)}, {Number(padding.Top)}, {Number(padding.Right)}, {Number(padding.Bottom)}");
        }
        return $"{node.SlotClass.Replace("Slot", "")}: {string.Join(" · ", parts)}".TrimEnd(' ', ':');
    }

    private static string FontOf(WidgetNode node)
    {
        if (node.Kind != "TextBlock" || node.Props.Struct("Font") is not { Count: > 0 } font) return null;
        var name = font.GetValueOrDefault("FontObject") switch { FPackageIndex { IsNull: false } index => index.Name, string path => path[(path.LastIndexOf('.') + 1)..], _ => null };
        return $"Font {name ?? "default"} {font.Enum("TypefaceFontName")} {Number(font.Number("Size"))}".Replace("  ", " ");
    }

    /// <summary>The asset a widget's own brush shows, for the hover text and Go To.</summary>
    public static (string Name, string Package)? Image(WidgetNode node)
    {
        var brush = node.Kind switch
        {
            "Image" or "Widget" => node.Props.Struct("Brush"),
            "Border" => node.Props.Struct("Background"),
            "Button" => node.Props.Struct("WidgetStyle").Struct("Normal"),
            _ => null,
        };
        if (brush?.GetValueOrDefault("ResourceObject") is not FPackageIndex { IsNull: false } index) return null;
        try
        {
            return index.ResolvedObject is { } asset ? (asset.Name.Text, asset.Package.Name) : null;
        }
        catch
        {
            return null; // not in these archives
        }
    }

    private static string Short(string text)
    {
        text = text.ReplaceLineEndings(" ");
        return text.Length <= MaxText ? text : text[..MaxText] + "…";
    }

    private static string Point(SKPoint point) => $"({Number(point.X)}, {Number(point.Y)})";

    private static string Number(float value) => Math.Round(value, 2).ToString("0.##", CultureInfo.InvariantCulture);
}
