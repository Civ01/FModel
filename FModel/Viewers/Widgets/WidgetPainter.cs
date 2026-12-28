using System;
using System.Collections.Generic;
using System.Linq;
using SkiaSharp;

namespace FModel.Viewers.Widgets;

/// <summary>Draws an arranged widget tree the way Slate's renderer does: brushes, text, tints and opacity.</summary>
public sealed class WidgetPainter(WidgetResources resources, WidgetLayout layout)
{
    /// <summary>What children inherit: tint (multiplied) and the foreground color for text that follows it.</summary>
    private readonly record struct Look(SKColorF Tint, SKColorF Foreground, bool Hidden = false)
    {
        public Look Tinted(SKColorF by) => this with { Tint = Multiply(Tint, by) };
    }

    private static readonly SKColorF White = new(1, 1, 1);
    private static readonly SKColor Unknown = new(0xC8, 0x8C, 0xFF);

    private const float FaintOpacity = 0.25f;
    /// <summary>Part of the screen from which a hidden widget counts as covering it.</summary>
    private const float Covering = 0.8f;
    private WidgetNode _root;
    private bool _content; // something worth seeing is drawn already

    public void Draw(SKCanvas canvas, WidgetNode root)
    {
        (_root, _content) = (root, false);
        FindCurtains();
        Draw(canvas, root, new Look(White, White), canvas.TotalMatrix);
    }

    /// <summary>With the hidden widgets, a fully transparent color counts as one a script or animation sets later. Not if the shown animation set it.</summary>
    private SKColorF Shown(WidgetNode node, string property, SKColorF color) => layout.ShowHidden && color.Alpha <= 0 && !node.Animated.Contains(property) ? color.WithAlpha(1) : color;

    private static bool IsContent(WidgetNode node) => node.Kind is "TextBlock" or "RichTextBlock" or "Button" or "CheckBox" or "Slider" or "ProgressBar" or "EditableText" or "EditableTextBox";

    /// <summary>
    /// Opaque plain colors that would hide all texts and controls, with none of them on top. A UI can't stay like that: its script hides
    /// them. With the hidden widgets they're drawn faint instead.
    /// </summary>
    private void FindCurtains()
    {
        var drawn = new List<(WidgetNode Node, bool Opaque)>();
        Collect(_root, 1);
        var first = drawn.FindIndex(d => IsContent(d.Node));
        for (var i = drawn.Count - 1; first >= 0 && i > first && !IsContent(drawn[i].Node); i--)
            drawn[i].Node.IsCurtain = drawn[i].Opaque && layout.AtScreen && !layout.ShowHidden && Covers(drawn[i].Node);

        void Collect(WidgetNode node, float alpha)
        {
            node.IsCurtain = false;
            if (!node.Arranged || layout.Hidden(node)) return;
            alpha *= Math.Clamp(node.Props.Number("RenderOpacity", 1), 0, 1);
            if (alpha <= 0) return;
            drawn.Add((node, node.Animated.Count == 0 && alpha * PlainAlpha(node) > 0.95f)); // one that's animated is what's to be seen
            foreach (var child in Ordered(node)) Collect(child, alpha);
        }
    }

    /// <summary>How opaque the plain color is that a widget fills itself with; 0 if it has an image or nothing.</summary>
    private static float PlainAlpha(WidgetNode node)
    {
        var (brush, color) = node.Kind switch { "Image" => ("Brush", "ColorAndOpacity"), "Border" => ("Background", "BrushColor"), _ => (null, null) };
        if (brush == null || node.Props.Struct(brush) is not { Count: > 0 } look || look.Enum("DrawAs") == "NoDrawType" || WidgetResources.HasImage(look)) return 0;
        return look.SlateColor("TintColor", White).Alpha * node.Props.Color(color).Alpha;
    }

    private bool Covers(WidgetNode node)
    {
        var area = SKRect.Intersect(node.Matrix.MapRect(SKRect.Create(node.Size)), SKRect.Create(_root.Size));
        return area.Width * area.Height >= Covering * _root.Size.Width * _root.Size.Height;
    }

    private void Draw(SKCanvas canvas, WidgetNode node, Look look, SKMatrix view)
    {
        if (!node.Arranged || layout.Hidden(node)) return;
        var props = node.Props;
        var opacity = Math.Clamp(props.Number("RenderOpacity", 1), 0, 1);
        if (opacity <= 0)
        {
            // Waits for an animation to fade it in.
            if (!layout.ShowHidden || node.Animated.Contains("RenderOpacity")) return;
            opacity = 1;
            if (node != _root) look = look with { Hidden = true };
        }
        if (opacity < 1) look = look.Tinted(new SKColorF(1, 1, 1, opacity));
        // If the whole Blueprint starts hidden, that says nothing about its parts.
        if (node != _root && WidgetLayout.HiddenByDefault(node)) look = look with { Hidden = true };
        // Hidden, or on top of texts and controls: a fade or loading screen that goes away in the game. Not in a widget of its own size, which images often fill.
        var covers = layout.AtScreen && node.Kind is ("Image" or "Border" or "Button" or "Widget") && Covers(node);
        node.IsOverContent = covers && _content;
        node.Faint = covers && (look.Hidden || layout.ShowHidden && _content);
        if (node.IsCurtain) return;
        _content |= !node.Faint && IsContent(node);
        var own = node.Faint ? look.Tinted(new SKColorF(1, 1, 1, FaintOpacity)) : look; // not for what's inside
        resources.Widget = node.Name;
        var area = SKRect.Create(node.Size);

        var restore = canvas.Save();
        canvas.SetMatrix(view.PreConcat(node.Matrix));
        if (Clips(node)) canvas.ClipRect(area);

        switch (node.Kind)
        {
            case "Image":
                Brush(canvas, props.Struct("Brush"), area, own.Tinted(props.Color("ColorAndOpacity")));
                break;
            case "Border":
                Brush(canvas, props.Struct("Background"), area, own.Tinted(props.Color("BrushColor")));
                look = look.Tinted(Shown(node, "ContentColorAndOpacity", props.Color("ContentColorAndOpacity")));
                break;
            case "UserWidget":
                look = look.Tinted(Shown(node, "ColorAndOpacity", props.Color("ColorAndOpacity"))) with { Foreground = props.SlateColor("ForegroundColor", look.Foreground) };
                break;
            case "Button":
            {
                var style = props.Struct("WidgetStyle");
                Brush(canvas, style.Struct("Normal"), area, own.Tinted(props.Color("BackgroundColor")));
                look = look.Tinted(props.Color("ColorAndOpacity")) with { Foreground = style.SlateColor("NormalForeground", look.Foreground) };
                break;
            }
            case "CheckBox":
            {
                var image = props.Struct("WidgetStyle").Struct(WidgetLayout.CheckBoxImage(node));
                var size = image.Vector("ImageSize", 16, 16);
                Brush(canvas, image, SKRect.Create(0, (area.Height - size.Y) / 2, size.X, size.Y), look);
                break;
            }
            case "ProgressBar": ProgressBar(canvas, props, area, look); break;
            case "Slider": Slider(canvas, props, area, look); break;
            case "TextBlock":
                Text(canvas, node, area, look.Tinted(White), Shown(node, "ColorAndOpacity", props.SlateColor("ColorAndOpacity", look.Foreground)), props);
                break;
            case "RichTextBlock":
            {
                var style = resources.RichStyle(props);
                Text(canvas, node, area, look, style.SlateColor("ColorAndOpacity", look.Foreground), style);
                break;
            }
            case "EditableText" or "EditableTextBox" or "MultiLineEditableText" or "MultiLineEditableTextBox":
            {
                var style = props.Struct("WidgetStyle");
                if (node.Kind.EndsWith("Box", StringComparison.Ordinal))
                {
                    Brush(canvas, style.Struct("BackgroundImageNormal"), area, look.Tinted(style.SlateColor("BackgroundColor", White)));
                    var padding = style.Margin("Padding");
                    area = new SKRect(padding.Left, padding.Top, Math.Max(padding.Left, area.Width - padding.Right), Math.Max(padding.Top, area.Height - padding.Bottom));
                }
                Text(canvas, node, area, look, style.SlateColor("ForegroundColor", look.Foreground), props);
                break;
            }
            case "ComboBox" or "ComboBoxString" or "ComboBoxKey":
            {
                var style = props.Struct("WidgetStyle").Struct("ComboButtonStyle");
                Brush(canvas, style.Struct("ButtonStyle").Struct("Normal"), area, look);
                var arrow = style.Struct("DownArrowImage");
                var size = arrow.Vector("ImageSize", 10, 10);
                Brush(canvas, arrow, SKRect.Create(area.Width - size.X - 8, (area.Height - size.Y) / 2, size.X, size.Y), look);
                Text(canvas, node, new SKRect(8, 4, area.Width - 18, area.Height - 4), look, props.SlateColor("ForegroundColor", look.Foreground), props);
                break;
            }
            case "SpinBox": Brush(canvas, props.Struct("WidgetStyle").Struct("BackgroundBrush"), area, look); break;
            case "Throbber":
            {
                var pieces = Math.Clamp((int) props.Number("NumberOfPieces", 3), 1, 50);
                for (var i = 0; i < pieces; i++) Brush(canvas, props.Struct("Image"), SKRect.Create(area.Width * i / pieces, 0, area.Width / pieces, area.Height), look);
                break;
            }
            case "Widget" when props.ContainsKey("Brush"): Brush(canvas, props.Struct("Brush"), area, own.Tinted(props.Color("ColorAndOpacity"))); break;
            case "Widget" or "ListView" or "TileView" or "TreeView": Placeholder(canvas, node, area); break;
        }

        foreach (var child in Ordered(node)) Draw(canvas, child, look, view);
        canvas.RestoreToCount(restore);
    }

    /// <summary>Children in the engine's order, bottom first: in a canvas by ZOrder, else as listed.</summary>
    public static IEnumerable<WidgetNode> Ordered(WidgetNode node) => node.Kind == "CanvasPanel" ? node.Children.OrderBy(c => c.Slot?.Number("ZOrder") ?? 0) : node.Children;

    /// <summary>Whether children are cut off at its edges.</summary>
    public static bool Clips(WidgetNode node) => node.Props.Enum("Clipping") is "ClipToBounds" or "ClipToBoundsAlways" or "ClipToBoundsWithoutIntersecting"
                                                 || node.Kind is "ScrollBox" or "ListView" or "TileView" or "TreeView";

    private static void Placeholder(SKCanvas canvas, WidgetNode node, SKRect area)
    {
        if (area.Width < 1 || area.Height < 1) return;
        using var paint = new SKPaint { Color = Unknown.WithAlpha(0xB0), IsStroke = true, StrokeWidth = 1, IsAntialias = true, PathEffect = SKPathEffect.CreateDash([4, 3], 0) };
        canvas.DrawRect(area, paint);
        using var text = new SKPaint { Color = Unknown, TextSize = Math.Min(12, area.Height * 0.8f), IsAntialias = true, Typeface = Core.Typefaces.Get("Segoe UI") };
        canvas.Save();
        canvas.ClipRect(area);
        canvas.DrawText(node.ClassName, 4, text.TextSize + 1, text);
        canvas.Restore();
    }

    // ---- brushes ----

    private void Brush(SKCanvas canvas, WidgetProps brush, SKRect area, Look look)
    {
        var how = brush.Enum("DrawAs", "Image");
        if (brush.Count == 0 || how == "NoDrawType" || area.Width <= 0 || area.Height <= 0) return;
        var tint = Multiply(look.Tint, brush.SlateColor("TintColor", look.Foreground));
        if (how == "RoundedBox") RoundedBox(canvas, brush, area, tint, look);
        if (tint.Alpha <= 0) return;

        var image = resources.Image(brush);
        if (image != null) tint = Multiply(tint, image.Tint);
        if (image is { Image: null, Note: not null })
        {
            Missing(canvas, area, tint);
            return;
        }
        using var paint = new SKPaint { IsAntialias = true, FilterQuality = SKFilterQuality.Medium };
        if (image?.Image == null)
        {
            if (how == "RoundedBox") return; // already drawn
            paint.Color = ToScreen(tint);
            canvas.DrawRect(area, paint);
            return;
        }

        paint.ColorFilter = Tint(tint);
        paint.Color = SKColors.White.WithAlpha((byte) MathF.Round(Math.Clamp(tint.Alpha, 0, 1) * 255));
        if (how is "Box" or "Border") NineSlice(canvas, image, brush.Margin("Margin"), area, paint, how == "Border");
        else Tiled(canvas, image, brush, area, paint);
    }

    private static void Tiled(SKCanvas canvas, WidgetImage image, WidgetProps brush, SKRect area, SKPaint paint)
    {
        var source = image.Region;
        var uv = brush.Struct("UVRegion");
        if (uv.Bool("bIsValid"))
        {
            var (min, max) = (uv.Vector("Min"), uv.Vector("Max", 1, 1));
            source = new SKRect(source.Left + min.X * source.Width, source.Top + min.Y * source.Height, source.Left + max.X * source.Width, source.Top + max.Y * source.Height);
        }
        var tiling = brush.Enum("Tiling", "NoTile");
        var size = brush.Vector("ImageSize", image.Size.Width, image.Size.Height);
        var width = tiling is "Horizontal" or "Both" && size.X >= 1 ? size.X : area.Width;
        var height = tiling is "Vertical" or "Both" && size.Y >= 1 ? size.Y : area.Height;
        var mirroring = brush.Enum("Mirroring", "NoMirror");
        canvas.Save();
        if (tiling is "Horizontal" or "Vertical" or "Both")
        {
            canvas.ClipRect(area);
            paint.IsAntialias = false; // no seams between the tiles
        }
        if (mirroring is "Horizontal" or "Vertical" or "Both")
            canvas.Scale(mirroring == "Vertical" ? 1 : -1, mirroring == "Horizontal" ? 1 : -1, area.MidX, area.MidY);
        for (var y = area.Top; y < area.Bottom; y += height)
        for (var x = area.Left; x < area.Right; x += width)
            canvas.DrawImage(image.Image, source, SKRect.Create(x, y, width, height), paint);
        canvas.Restore();
    }

    /// <summary>Corners keep the size they have in the texture, edges and middle stretch. Margins are parts of the texture.</summary>
    private static void NineSlice(SKCanvas canvas, WidgetImage image, SKRect margin, SKRect area, SKPaint paint, bool hollow)
    {
        static float[] Cuts(float start, float length, float before, float after)
        {
            // Too small for both corners: half each.
            if (before + after > length) (before, after) = (Math.Min(before, length / 2), Math.Min(after, length / 2));
            return [start, start + before, start + length - after, start + length];
        }
        var region = image.Region;
        float[] sourceX = [region.Left, region.Left + region.Width * margin.Left, region.Right - region.Width * margin.Right, region.Right];
        float[] sourceY = [region.Top, region.Top + region.Height * margin.Top, region.Bottom - region.Height * margin.Bottom, region.Bottom];
        var targetX = Cuts(area.Left, area.Width, image.Size.Width * margin.Left, image.Size.Width * margin.Right);
        var targetY = Cuts(area.Top, area.Height, image.Size.Height * margin.Top, image.Size.Height * margin.Bottom);
        paint.IsAntialias = false;
        for (var row = 0; row < 3; row++)
        for (var column = 0; column < 3; column++)
        {
            if (hollow && row == 1 && column == 1) continue;
            var target = new SKRect(targetX[column], targetY[row], targetX[column + 1], targetY[row + 1]);
            if (target.Width <= 0 || target.Height <= 0) continue;
            // Margins of a half each leave nothing between them: the stretched part is the texture's middle line.
            var (left, right) = Middle(sourceX[column], sourceX[column + 1], region.Left, region.Right);
            var (top, bottom) = Middle(sourceY[row], sourceY[row + 1], region.Top, region.Bottom);
            canvas.DrawImage(image.Image, new SKRect(left, top, right, bottom), target, paint);
        }

        static (float, float) Middle(float from, float to, float least, float most)
        {
            if (to - from >= 0.5f) return (from, to);
            var middle = (from + to) / 2;
            return (Math.Max(least, middle - 0.25f), Math.Min(most, middle + 0.25f));
        }
    }

    private static void RoundedBox(SKCanvas canvas, WidgetProps brush, SKRect area, SKColorF tint, Look look)
    {
        var outline = brush.Struct("OutlineSettings");
        var width = outline.Number("Width");
        var corners = outline.Struct("CornerRadii");
        var half = outline.Enum("RoundingType") == "HalfHeightRadius";
        SKPoint Radius(string corner)
        {
            var radius = half ? area.Height / 2 : Math.Min(corners.Number(corner), Math.Min(area.Width, area.Height) / 2);
            return new SKPoint(radius, radius);
        }
        using var box = new SKRoundRect();
        box.SetRectRadii(area, [Radius("X"), Radius("Y"), Radius("Z"), Radius("W")]);
        using var paint = new SKPaint { IsAntialias = true, Color = ToScreen(tint) };
        canvas.DrawRoundRect(box, paint);
        if (width <= 0) return;
        var color = Multiply(look.Tint, outline.SlateColor("Color", look.Foreground));
        if (outline.Bool("bUseBrushTransparency")) color = color.WithAlpha(tint.Alpha);
        box.Deflate(width / 2, width / 2);
        paint.Color = ToScreen(color);
        paint.IsStroke = true;
        paint.StrokeWidth = width;
        canvas.DrawRoundRect(box, paint);
    }

    /// <summary>An image that can't be shown: crossed out, faint enough not to hide what's around it.</summary>
    private static void Missing(SKCanvas canvas, SKRect area, SKColorF tint)
    {
        using var paint = new SKPaint { IsAntialias = true, IsStroke = true, StrokeWidth = 1, Color = Unknown.WithAlpha((byte) (0x90 * Math.Clamp(tint.Alpha, 0.3f, 1))) };
        canvas.DrawRect(area, paint);
        canvas.DrawLine(area.Left, area.Top, area.Right, area.Bottom, paint);
        canvas.DrawLine(area.Right, area.Top, area.Left, area.Bottom, paint);
    }

    // ---- controls ----

    private void ProgressBar(SKCanvas canvas, WidgetProps props, SKRect area, Look look)
    {
        var style = props.Struct("WidgetStyle");
        Brush(canvas, style.Struct("BackgroundImage"), area, look);
        var percent = Math.Clamp(props.Number("Percent"), 0, 1);
        if (percent <= 0) return;
        var fill = props.Enum("BarFillType", "LeftToRight") switch
        {
            "RightToLeft" => new SKRect(area.Right - area.Width * percent, area.Top, area.Right, area.Bottom),
            "TopToBottom" => new SKRect(area.Left, area.Top, area.Right, area.Top + area.Height * percent),
            "BottomToTop" => new SKRect(area.Left, area.Bottom - area.Height * percent, area.Right, area.Bottom),
            "FillFromCenter" => new SKRect(area.MidX - area.Width * percent / 2, area.MidY - area.Height * percent / 2, area.MidX + area.Width * percent / 2, area.MidY + area.Height * percent / 2),
            "FillFromCenterHorizontal" => new SKRect(area.MidX - area.Width * percent / 2, area.Top, area.MidX + area.Width * percent / 2, area.Bottom),
            _ => new SKRect(area.Left, area.Top, area.Left + area.Width * percent, area.Bottom),
        };
        look = look.Tinted(props.Color("FillColorAndOpacity"));
        if (props.Enum("BarFillStyle", props.Struct("WidgetStyle").Enum("BarFillStyle", "Mask")) == "Scale")
        {
            Brush(canvas, style.Struct("FillImage"), fill, look);
            return;
        }
        canvas.Save();
        canvas.ClipRect(fill);
        Brush(canvas, style.Struct("FillImage"), area, look);
        canvas.Restore();
    }

    private void Slider(SKCanvas canvas, WidgetProps props, SKRect area, Look look)
    {
        var style = props.Struct("WidgetStyle");
        var thickness = Math.Max(style.Number("BarThickness", 2), 0);
        var (least, most) = (props.Number("MinValue"), props.Number("MaxValue", 1));
        var value = most > least ? Math.Clamp((props.Number("Value") - least) / (most - least), 0, 1) : 0;
        var size = style.Struct("NormalThumbImage").Vector("ImageSize", 16, 16);
        canvas.Save();
        if (props.Enum("Orientation") == "Orient_Vertical")
        {
            canvas.RotateDegrees(-90);
            canvas.Translate(-area.Height, 0);
            area = SKRect.Create(area.Height, area.Width);
        }
        var indent = props.Bool("IndentHandle", true) ? size.X / 2 : 0;
        Brush(canvas, style.Struct("NormalBarImage"), new SKRect(indent, area.MidY - thickness / 2, area.Width - indent, area.MidY + thickness / 2), look.Tinted(props.Color("SliderBarColor")));
        var at = indent + (area.Width - 2 * indent) * value;
        Brush(canvas, style.Struct("NormalThumbImage"), SKRect.Create(at - size.X / 2, area.MidY - size.Y / 2, size.X, size.Y), look.Tinted(props.Color("SliderHandleColor")));
        canvas.Restore();
    }

    // ---- text ----

    private void Text(SKCanvas canvas, WidgetNode node, SKRect area, Look look, SKColorF color, WidgetProps style)
    {
        var props = node.Props;
        var wrap = props.Number("WrapTextAt");
        if (props.Bool("AutoWrapText") || node.Kind.StartsWith("MultiLine", StringComparison.Ordinal)) wrap = wrap > 0 ? Math.Min(wrap, area.Width) : area.Width;
        // A hair of tolerance: the width was measured with these very words.
        var text = resources.Layout(node, wrap > 0 ? wrap + 0.5f : 0);
        var margin = props.Margin("Margin");
        var y = area.Top + margin.Top + text.Ascent;
        if (node.Kind.StartsWith("Editable", StringComparison.Ordinal)) y = area.MidY - text.LineHeight / 2 + text.Ascent;

        var tint = Multiply(look.Tint, color);
        var (offset, shadow) = (style.Vector("ShadowOffset"), Multiply(look.Tint, style.Color("ShadowColorAndOpacity")));
        var outline = text.Font.Struct("OutlineSettings");
        var outlineSize = outline.Number("OutlineSize");
        foreach (var (line, width) in text.Lines)
        {
            var x = area.Left + props.Enum("Justification") switch
            {
                "Center" => (area.Width - width) / 2,
                "Right" => area.Width - width - margin.Right,
                _ => margin.Left,
            };
            if (offset != default && shadow.Alpha > 0) Line(canvas, text, line, x + offset.X, y + offset.Y, shadow, outlineSize);
            if (outlineSize > 0) Line(canvas, text, line, x, y, Multiply(look.Tint, outline.Color("OutlineColor")), outlineSize);
            Line(canvas, text, line, x, y, tint, 0);
            y += text.LineHeight;
        }
    }

    private static void Line(SKCanvas canvas, WidgetText text, string line, float x, float y, SKColorF color, float outline)
    {
        if (line.Length == 0 || color.Alpha <= 0) return;
        foreach (var (part, typeface) in WidgetResources.Runs(text.Typeface, line))
        {
            using var paint = WidgetResources.Paint(typeface, text.FontSize);
            paint.Color = ToScreen(color);
            if (outline > 0)
            {
                paint.Style = SKPaintStyle.StrokeAndFill;
                paint.StrokeWidth = outline * 2;
                paint.StrokeJoin = SKStrokeJoin.Round;
            }
            if (text.Spacing == 0)
            {
                canvas.DrawText(part, x, y, paint);
                x += paint.MeasureText(part);
                continue;
            }
            foreach (var letter in part)
            {
                canvas.DrawText(letter.ToString(), x, y, paint);
                x += paint.MeasureText(letter.ToString()) + text.Spacing * text.FontSize;
            }
        }
    }

    // ---- color: Unreal's are linear, the screen's sRGB ----

    private static SKColorF Multiply(SKColorF a, SKColorF b) => new(a.Red * b.Red, a.Green * b.Green, a.Blue * b.Blue, a.Alpha * b.Alpha);

    private static byte ToScreen(float linear)
    {
        linear = float.IsFinite(linear) ? Math.Clamp(linear, 0, 1) : 0;
        return (byte) MathF.Round(255 * (linear <= 0.0031308f ? linear * 12.92f : 1.055f * MathF.Pow(linear, 1 / 2.4f) - 0.055f));
    }

    public static SKColor ToScreen(SKColorF color) => new(ToScreen(color.Red), ToScreen(color.Green), ToScreen(color.Blue), (byte) MathF.Round(Math.Clamp(color.Alpha, 0, 1) * 255));

    private static SKColorFilter Tint(SKColorF tint)
    {
        var color = ToScreen(tint);
        return color is { Red: 255, Green: 255, Blue: 255 } ? null : SKColorFilter.CreateBlendMode(color.WithAlpha(255), SKBlendMode.Modulate);
    }
}
