using System;
using System.Collections.Generic;
using System.Linq;
using SkiaSharp;

namespace FModel.Viewers.Core;

/// <summary>One line of a hover card. <see cref="Swatch"/> draws a small color dot before the text (pin/node color).</summary>
public readonly record struct TooltipLine(string Text, TooltipLineKind Kind = TooltipLineKind.Normal, SKColor? Swatch = null);

public enum TooltipLineKind { Title, Normal, Dim }

/// <summary>The card with text next to the pointer. Drawn over the scene, in screen coordinates (DIPs).</summary>
public static class HoverCard
{
    private const float Pad = 7f;
    private const float Swatch = 10f;

    /// <summary>Widest text a card can show in this viewport.</summary>
    public static float TextWidth(SKSize viewport) => Math.Max(120, viewport.Width - 8) - Pad * 2;

    /// <summary>Below right of the pointer, or on the other side where there's no room.</summary>
    /// <param name="fontSize">Instead of the theme's. If the card wouldn't fit the viewport it's smaller, but never below the theme's.</param>
    public static void Draw(SKCanvas canvas, SKSize viewport, ViewerTheme theme, SKTypeface typeface, IReadOnlyList<TooltipLine> lines, SKPoint pointer, float? fontSize = null)
    {
        if (lines.Count == 0) return;

        using var paint = new SKPaint { IsAntialias = true, TextSize = fontSize ?? theme.FontSize, Typeface = typeface };
        if (paint.TextSize > theme.FontSize)
        {
            var (fullWidth, fullHeight) = Measure();
            var fit = Math.Min((TextWidth(viewport) + Pad * 2) / fullWidth, (viewport.Height - 8) / fullHeight);
            if (fit < 1) paint.TextSize = Math.Max(theme.FontSize, MathF.Floor(paint.TextSize * fit));
        }

        var metrics = paint.FontMetrics;
        var lineHeight = LineHeight();
        var (width, height) = Measure();
        width = Math.Min(width, TextWidth(viewport) + Pad * 2);

        float LineHeight() => paint.FontMetrics.Descent - paint.FontMetrics.Ascent + 2;

        float LineWidth(TooltipLine line)
        {
            paint.FakeBoldText = line.Kind == TooltipLineKind.Title;
            return paint.MeasureText(line.Text) + (line.Swatch != null ? Swatch + 6 : 0);
        }

        (float Width, float Height) Measure() => (lines.Max(LineWidth) + Pad * 2, LineHeight() * lines.Count + Pad * 2 - 2);

        var x = pointer.X + 16;
        var y = pointer.Y + 18;
        if (x + width > viewport.Width - 4) x = pointer.X - 12 - width;
        if (y + height > viewport.Height - 4) y = pointer.Y - 12 - height;
        x = Math.Max(4, x);
        y = Math.Max(4, y);

        var rect = SKRect.Create(x, y, width, height);
        using (var bg = new SKPaint { IsAntialias = true, Color = theme.CardBackground })
            canvas.DrawRoundRect(rect, 4, 4, bg);
        using (var border = new SKPaint { IsAntialias = true, Style = SKPaintStyle.Stroke, StrokeWidth = 1, Color = theme.CardBorder })
            canvas.DrawRoundRect(rect, 4, 4, border);

        canvas.Save();
        canvas.ClipRect(SKRect.Inflate(rect, -2, -2));
        using var dot = new SKPaint { IsAntialias = true };
        var baseline = y + Pad - metrics.Ascent;
        foreach (var line in lines)
        {
            var tx = x + Pad;
            if (line.Swatch is { } color)
            {
                dot.Color = color;
                canvas.DrawCircle(tx + Swatch / 2, baseline - (metrics.CapHeight > 0 ? metrics.CapHeight : -metrics.Ascent * 0.7f) / 2, Swatch / 2, dot);
                tx += Swatch + 6;
            }
            paint.FakeBoldText = line.Kind == TooltipLineKind.Title;
            paint.Color = line.Kind == TooltipLineKind.Dim ? theme.TextDim : theme.Text;
            canvas.DrawText(line.Text, tx, baseline, paint);
            baseline += lineHeight;
        }
        canvas.Restore();
    }

    /// <summary>Breaks a path after a slash where it gets too wide, and inside a name only if the name alone is too wide.</summary>
    public static IReadOnlyList<string> WrapPath(string path, float maxWidth, Func<string, float> measure)
    {
        var lines = new List<string>();
        var start = 0;
        while (start < path.Length)
        {
            var end = path.Length;
            while (end > start + 1 && measure(path[start..end]) > maxWidth)
            {
                var slash = end - 2 > start ? path.LastIndexOf('/', end - 2, end - 2 - start) : -1;
                end = slash > start ? slash + 1 : end - 1;
                if (slash > start) continue;
                // A single name that doesn't fit: as many characters as there's room for.
                while (end > start + 1 && measure(path[start..end]) > maxWidth) end--;
            }
            lines.Add(path[start..end]);
            start = end;
        }
        return lines;
    }
}
