using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using CUE4Parse.FileProvider;
using CUE4Parse.UE4.Assets.Exports;
using CUE4Parse.UE4.Assets.Exports.Engine;
using CUE4Parse.UE4.Assets.Exports.Engine.Font;
using CUE4Parse.UE4.Assets.Exports.Material;
using CUE4Parse.UE4.Assets.Exports.Paper2D;
using CUE4Parse.UE4.Assets.Exports.Texture;
using CUE4Parse.UE4.Assets.Objects;
using CUE4Parse.UE4.Objects.UObject;
using FModel.Viewers.Core;
using SkiaSharp;
using Svg.Skia;

namespace FModel.Viewers.Widgets;

/// <summary>An image a brush uses.</summary>
/// <param name="Region">Part of the image, in its pixels.</param>
/// <param name="Size">Size of the part in the original texture: the image can be a smaller mip.</param>
public sealed record WidgetImage(SKImage Image, SKRect Region, SKSize Size, SKColorF Tint, string Note);

public sealed record WidgetText(IReadOnlyList<(string Text, float Width)> Lines, SKSize Size, float LineHeight, float Ascent, SKTypeface Typeface, float FontSize, WidgetProps Font, float Spacing);

/// <summary>An image or font that can't be shown, why, and the widgets that want it.</summary>
public sealed record MissingResource(string Name, string Reason, IReadOnlyCollection<string> Widgets)
{
    private const int MaxWidgets = 3;

    public override string ToString() => Widgets.Count == 0 ? $"{Name}: {Reason}"
        : $"{Name}: {Reason} (widget {string.Join(", ", Widgets.Take(MaxWidgets))}{(Widgets.Count > MaxWidgets ? $" and {Widgets.Count - MaxWidgets} more" : "")})";
}

/// <summary>Images and fonts of a widget preview, loaded once each. Everything missing is reported, nothing throws.</summary>
/// <param name="decode">Decodes a texture; the last parameter is the largest side needed.</param>
public sealed partial class WidgetResources(IFileProvider provider, Func<UTexture, int, SKBitmap> decode) : IDisposable
{
    public const int MaxTexture = 2048;
    /// <summary>Font sizes are points at 96 dpi.</summary>
    private const float PixelsPerPoint = 96f / 72f;

    private readonly Dictionary<string, WidgetImage> _images = new();
    private readonly Dictionary<string, SKTypeface> _typefaces = new();
    private readonly Dictionary<string, MissingResource> _missing = new();

    public const string NotInArchives = "not in the loaded archives";

    /// <summary>What couldn't be found or read, for the viewer's status and the log.</summary>
    public IReadOnlyCollection<MissingResource> Missing => _missing.Values;

    /// <summary>The widget being laid out or drawn, to say who wants what's missing.</summary>
    public string Widget { get; set; }

    private void Miss(string name, string reason)
    {
        if (!_missing.TryGetValue(name, out var missing)) _missing[name] = missing = new MissingResource(name, reason, new HashSet<string>());
        if (Widget != null) ((HashSet<string>) missing.Widgets).Add(Widget);
    }

    /// <summary>Why an asset didn't load. A package that's there but fails is another problem than one that isn't.</summary>
    private string WhyNot(string path)
    {
        var package = path[..(path.LastIndexOf('.') is > 0 and var dot ? dot : path.Length)];
        return provider?.TryGetGameFile(package, out _) == true ? "it's in the archives, but couldn't be read" : NotInArchives;
    }

    // ---- images ----

    /// <summary>Whether a brush shows an image, not only its color.</summary>
    public static bool HasImage(WidgetProps brush) => KeyOf(brush) != null;

    /// <summary>The image of a brush, or null if it's a plain color. <see cref="WidgetImage.Image"/> is null if it couldn't be read.</summary>
    public WidgetImage Image(WidgetProps brush)
    {
        var key = KeyOf(brush);
        if (key == null) return null;
        if (!_images.TryGetValue(key, out var image))
        {
            try
            {
                image = key.StartsWith("file:", StringComparison.Ordinal) ? FromFile(brush.Text("ResourceName"))
                    : Load(brush.GetValueOrDefault("ResourceObject")) is { } resource ? From(resource) : new WidgetImage(null, default, default, White, WhyNot(key));
            }
            catch (Exception e)
            {
                image = new WidgetImage(null, default, default, White, e.Message);
            }
            _images[key] = image;
        }
        if (image is { Image: null, Note: not null }) Miss(key, image.Note);
        return image;
    }

    private static string KeyOf(WidgetProps brush) => brush.GetValueOrDefault("ResourceObject") switch
    {
        FPackageIndex { IsNull: false } index => PathOf(index),
        string { Length: > 0 } path and not "None" => path,
        _ => brush.Enum("ResourceName") is { Length: > 0 } name and not "None" ? "file:" + name : null,
    };

    /// <summary>Up to UE 5.2 a package doesn't know the names of imports that aren't in the archives.</summary>
    private static string PathOf(FPackageIndex index) => index.ResolvedObject?.GetPathName() ?? $"import {-index.Index} of {index.Owner?.Name} (its name isn't known)";

    private static readonly SKColorF White = new(1, 1, 1);

    private UObject Load(object reference) => reference switch
    {
        FPackageIndex index => index.Load(),
        string path => provider?.TryLoadPackageObject(path, out var export) == true ? export : null,
        _ => null,
    };

    private WidgetImage From(UObject resource)
    {
        switch (resource)
        {
            case null: return new WidgetImage(null, default, default, White, NotInArchives);
            case UTexture texture:
            {
                var size = new SKSize(texture.PlatformData.SizeX, texture.PlatformData.SizeY);
                using var bitmap = decode(texture, MaxTexture);
                if (bitmap == null) return new WidgetImage(null, default, size, White, "the texture has no pixels in these archives");
                var image = SKImage.FromBitmap(bitmap);
                return new WidgetImage(image, SKRect.Create(image.Width, image.Height), size, White, null);
            }
            case UPaperSprite sprite:
            {
                if (From(sprite.BakedSourceTexture?.Load()) is not { Image: { } atlas } source) return new WidgetImage(null, default, default, White, "its texture can't be read");
                var scale = atlas.Width / source.Size.Width;
                var part = SKRect.Create(sprite.BakedSourceUV.X * scale, sprite.BakedSourceUV.Y * scale, sprite.BakedSourceDimension.X * scale, sprite.BakedSourceDimension.Y * scale);
                return new WidgetImage(atlas, part, new SKSize(sprite.BakedSourceDimension.X, sprite.BakedSourceDimension.Y), White, null);
            }
            case UMaterialInterface material: return From(material);
            default: return new WidgetImage(null, default, default, White, $"can't show {resource.ExportType}");
        }
    }

    /// <summary>Shaders can't be run: a material shows its most likely texture, tinted by its most likely color, or just the color.</summary>
    private WidgetImage From(UMaterialInterface material)
    {
        const string note = "Material: only its main texture or color is shown.";
        // What this very instance sets says most about it.
        var own = material as UMaterialInstanceConstant;
        var ownTexture = own?.TextureParameterValues.Select(t => t.ParameterValue is { IsNull: false } index ? index.Load<UTexture2D>() : null).FirstOrDefault(t => t != null);
        var ownColor = own?.VectorParameterValues.Select(v => v.ParameterValue is { } c ? new SKColorF(c.R, c.G, c.B, 1) : (SKColorF?) null).FirstOrDefault(c => c != null);
        if (ownTexture != null && From(ownTexture) is { Image: not null } icon) return icon with { Tint = ownColor ?? White, Note = note };

        var parameters = new CMaterialParams2();
        material.GetParams(parameters, CUE4Parse.UE4.Assets.Exports.Material.EMaterialDepth.AllLayers);
        var tint = parameters.Colors.OrderBy(c => c.Key.Contains("Color", StringComparison.OrdinalIgnoreCase) || c.Key.Contains("Tint", StringComparison.OrdinalIgnoreCase) ? 0 : 1)
            .Select(c => (SKColorF?) new SKColorF(c.Value.R, c.Value.G, c.Value.B, 1)).Prepend(ownColor).FirstOrDefault(c => c != null);
        // Normal maps, noise and masks only if there's nothing better.
        var texture = parameters.Textures.Select(t => (t.Key, Texture: t.Value.Load() as UTexture2D)).Where(t => t.Texture != null)
            .OrderBy(t => Regex.IsMatch($"{t.Key} {t.Texture.Name}", "normal|noise|mask|rough|_N$", RegexOptions.IgnoreCase) ? 1 : 0).Select(t => t.Texture).FirstOrDefault();
        var image = texture == null ? null : From(texture);
        if (texture == null && Video(material) is { } video) return new WidgetImage(null, default, default, White, $"a material that plays a video ({video}), which only the game can");
        if (image is { Image: not null }) return image with { Tint = tint ?? White, Note = note };
        return tint is { } color ? new WidgetImage(null, default, default, color, null) : new WidgetImage(null, default, default, White,
            image == null ? "a material without a texture or color to show" : $"a material whose texture {texture.Name} can't be shown: {image.Note}");
    }

    /// <summary>Name of the media texture a material shows, if any.</summary>
    private static string Video(UMaterialInterface material)
    {
        UObject current = material;
        for (var i = 0; i < 16 && current is UMaterialInstance { Parent: { IsNull: false } parent }; i++) current = parent.Load();
        return (current as UMaterial)?.ReferencedTextures.Select(t => t is { IsNull: false } ? t.Load() : null).FirstOrDefault(t => t is UMediaTexture or UBinkMediaTexture)?.Name;
    }

    /// <summary>Engine images are packed as files: "../../../Engine/Content/Slate/Common/Button.png".</summary>
    private WidgetImage FromFile(string name)
    {
        var path = name.Replace('\\', '/');
        var at = path.IndexOf("Engine/Content/", StringComparison.OrdinalIgnoreCase);
        path = at >= 0 ? path[at..] : path.TrimStart('.', '/');
        if (!provider.TrySaveAsset(path, out var data)) return new WidgetImage(null, default, default, White, NotInArchives);
        var image = path.EndsWith(".svg", StringComparison.OrdinalIgnoreCase) ? FromSvg(data) : SKImage.FromEncodedData(data);
        return image == null
            ? new WidgetImage(null, default, default, White, "not a readable image")
            : new WidgetImage(image, SKRect.Create(image.Width, image.Height), new SKSize(image.Width, image.Height), White, null);
    }

    /// <summary>Drawn large enough to stay sharp at any size a UI icon has.</summary>
    private static SKImage FromSvg(byte[] data)
    {
        const float target = 256;
        using var svg = new SKSvg();
        using var stream = new MemoryStream(data);
        if (svg.Load(stream) is not { CullRect: { Width: > 0, Height: > 0 } bounds } picture) return null;
        var scale = target / Math.Max(bounds.Width, bounds.Height);
        var matrix = SKMatrix.CreateScale(scale, scale).PreConcat(SKMatrix.CreateTranslation(-bounds.Left, -bounds.Top));
        return SKImage.FromPicture(picture, new SKSizeI(Math.Max(1, (int) (bounds.Width * scale)), Math.Max(1, (int) (bounds.Height * scale))), matrix);
    }

    // ---- text ----

    public WidgetText Layout(WidgetNode node, float wrapAt)
    {
        var (text, font) = TextOf(node);
        var (typeface, spacing) = (Typeface(font), font.Number("LetterSpacing") / 1000);
        var size = font.Number("Size", 24) * PixelsPerPoint;
        using var paint = Paint(typeface, size);
        var metrics = paint.FontMetrics;
        var height = MathF.Ceiling(metrics.Descent - metrics.Ascent + metrics.Leading);
        float Measure(string line) => line.Length == 0 ? 0 : MeasureText(paint, line) + spacing * size * line.Length;

        var lines = new List<(string, float)>();
        foreach (var paragraph in text.ReplaceLineEndings("\n").Split('\n'))
        {
            if (wrapAt <= 0 || Measure(paragraph) <= wrapAt)
            {
                lines.Add((paragraph, Measure(paragraph)));
                continue;
            }
            var line = "";
            foreach (var word in Regex.Split(paragraph, "(?<= )"))
            {
                if (line.Length > 0 && Measure((line + word).TrimEnd()) > wrapAt)
                {
                    lines.Add((line.TrimEnd(), Measure(line.TrimEnd())));
                    line = "";
                }
                line += word;
            }
            lines.Add((line.TrimEnd(), Measure(line.TrimEnd())));
        }

        var step = height * node.Props.Number("LineHeightPercentage", 1);
        var margin = node.Props.Margin("Margin");
        return new WidgetText(lines, new SKSize(lines.Max(l => l.Item2) + margin.Left + margin.Right, step * lines.Count + margin.Top + margin.Bottom),
            step, -metrics.Ascent, typeface, size, font, spacing);
    }

    private (string Text, WidgetProps Font) TextOf(WidgetNode node)
    {
        var props = node.Props;
        switch (node.Kind)
        {
            case "RichTextBlock":
            {
                var style = RichStyle(props);
                return (TagRegex().Replace(props.Text("Text") ?? "", ""), style.Struct("Font"));
            }
            case "ComboBox" or "ComboBoxString" or "ComboBoxKey":
                return (props.Text("SelectedOption") ?? "", props.Struct("Font"));
            case "EditableText" or "EditableTextBox" or "MultiLineEditableText" or "MultiLineEditableTextBox":
            {
                var style = props.Struct("WidgetStyle");
                var font = style.Struct("TextStyle").Struct("Font") is { Count: > 0 } own ? own : style.Struct("Font") is { Count: > 0 } older ? older : props.Struct("Font");
                return (props.Text("Text") is { Length: > 0 } text ? text : props.Text("HintText") ?? "", font);
            }
            default:
            {
                var text = props.Text("Text") ?? "";
                return (props.Enum("TextTransformPolicy") switch { "ToUpper" => text.ToUpperInvariant(), "ToLower" => text.ToLowerInvariant(), _ => text }, props.Struct("Font"));
            }
        }
    }

    [GeneratedRegex("<[^<>]*>")]
    private static partial Regex TagRegex();

    /// <summary>Default style of a rich text: an override or the first row of its style table.</summary>
    public WidgetProps RichStyle(WidgetProps props)
    {
        if (props.Bool("bOverrideDefaultStyle")) return props.Struct("DefaultTextStyleOverride");
        try
        {
            if (Load(props.GetValueOrDefault("TextStyleSet")) is UDataTable { RowMap: { Count: > 0 } rows })
            {
                var row = rows.FirstOrDefault(r => r.Key.Text.Equals("Default", StringComparison.OrdinalIgnoreCase)).Value ?? rows.First().Value;
                return props.Struct("DefaultTextStyle").With(WidgetProps.From(row.Properties).Struct("TextStyle"));
            }
        }
        catch (Exception e)
        {
            Miss("text styles", e.Message);
        }
        return props.Struct("DefaultTextStyleOverride");
    }

    public static SKPaint Paint(SKTypeface typeface, float size) => new() { Typeface = typeface, TextSize = size, IsAntialias = true, SubpixelText = true, IsLinearText = true, HintingLevel = SKPaintHinting.NoHinting };

    /// <summary>Characters the font doesn't have come from one that does, as in Slate.</summary>
    public static IEnumerable<(string Text, SKTypeface Typeface)> Runs(SKTypeface typeface, string text)
    {
        if (typeface.ContainsGlyphs(text)) return [(text, typeface)];
        var runs = new List<(string, SKTypeface)>();
        var (start, current) = (0, typeface);
        for (var i = 0; i < text.Length; i += char.IsSurrogatePair(text, i) ? 2 : 1)
        {
            var code = char.IsSurrogate(text[i]) && !char.IsSurrogatePair(text, i) ? '?' : char.ConvertToUtf32(text, i);
            var needed = typeface.ContainsGlyph(code) ? typeface : SKFontManager.Default.MatchCharacter(code) ?? typeface;
            if (needed != current && !(needed.FamilyName == current.FamilyName && current != typeface))
            {
                if (i > start) runs.Add((text[start..i], current));
                (start, current) = (i, needed);
            }
        }
        if (start < text.Length) runs.Add((text[start..], current));
        return runs;
    }

    private static float MeasureText(SKPaint paint, string text)
    {
        if (paint.Typeface.ContainsGlyphs(text)) return paint.MeasureText(text);
        var width = 0f;
        foreach (var (part, typeface) in Runs(paint.Typeface, text))
        {
            using var other = Paint(typeface, paint.TextSize);
            width += other.MeasureText(part);
        }
        return width;
    }

    private SKTypeface Typeface(WidgetProps font)
    {
        var name = font.Enum("TypefaceFontName", "None");
        var key = font.GetValueOrDefault("FontObject") switch
        {
            FPackageIndex { IsNull: false } index => PathOf(index),
            string path => path,
            _ => null,
        } + "|" + name;
        if (key[0] == '|') return Typefaces.Get("Segoe UI"); // no font asset: Slate's own default, nothing is missing
        if (_typefaces.TryGetValue(key, out var typeface))
        {
            if (_missing.ContainsKey(MissingName())) Miss(MissingName(), null);
            return typeface;
        }
        string MissingName() => $"font {key.TrimEnd('|')}";
        try
        {
            var loaded = Load(font.GetValueOrDefault("FontObject"));
            if (loaded is UFont asset)
            {
                var fonts = WidgetProps.From(asset).Struct("CompositeFont").Struct("DefaultTypeface").List("Fonts").OfType<WidgetProps>().ToList();
                var entry = fonts.FirstOrDefault(f => f.Enum("Name").Equals(name, StringComparison.OrdinalIgnoreCase)) ?? fonts.FirstOrDefault();
                typeface = FromEntry(entry?.Struct("Font"));
            }
            if (typeface == null) Miss(MissingName(), loaded == null ? WhyNot(key[..key.LastIndexOf('|')]) : "its font file wasn't found or can't be read");
        }
        catch (Exception e)
        {
            Miss(MissingName(), e.Message);
        }
        return _typefaces[key] = typeface ?? Typefaces.Get("Segoe UI");
    }

    private SKTypeface FromEntry(WidgetProps data)
    {
        if (data == null) return null;
        var face = Load(data.GetValueOrDefault("LocalFontFaceAsset") ?? data.GetValueOrDefault("FontFaceAsset")) as UFontFace;
        if (face?.FontFaceData?.Data is { Length: > 0 } inline) return FromData(inline);
        // The font itself is a file next to the asset.
        var paths = new List<string>();
        if (face?.Owner?.Name is { } package) paths.Add($"{package}.ufont");
        foreach (var source in new[] { face == null ? null : WidgetProps.From(face).Text("SourceFilename"), data.Text("FontFilename") })
        {
            if (string.IsNullOrEmpty(source)) continue;
            var path = source.Replace('\\', '/');
            var at = path.IndexOf("Engine/Content/", StringComparison.OrdinalIgnoreCase);
            path = at >= 0 ? path[at..] : path.TrimStart('.', '/');
            paths.Add(path);
            paths.Add(System.IO.Path.ChangeExtension(path, ".ufont"));
        }
        foreach (var path in paths)
            if (provider.TrySaveAsset(path, out var file) && FromData(file) is { } typeface) return typeface;
        return null;
    }

    private static SKTypeface FromData(byte[] data)
    {
        // A .ufont is a plain font file, in newer versions with its length in front.
        var isFont = data.Length > 4 && (data.AsSpan(0, 4).SequenceEqual(new byte[] { 0, 1, 0, 0 }) || data.AsSpan(0, 4) is var tag && (tag.SequenceEqual("OTTO"u8) || tag.SequenceEqual("true"u8) || tag.SequenceEqual("ttcf"u8)));
        var skip = isFont || data.Length <= 4 ? 0 : 4;
        using var copy = SKData.CreateCopy(data.AsSpan(skip));
        return SKTypeface.FromData(copy);
    }

    public void Dispose()
    {
        foreach (var image in _images.Values.Select(i => i?.Image).Where(i => i != null).Distinct()) image.Dispose();
        _images.Clear();
        foreach (var typeface in _typefaces.Values.Distinct().Where(t => t != Typefaces.Get("Segoe UI"))) typeface.Dispose();
        _typefaces.Clear();
    }
}
