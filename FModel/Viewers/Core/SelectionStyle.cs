using System;
using SkiaSharp;

namespace FModel.Viewers.Core;

/// <summary>How selected nodes and the selection box look in every graph, and which area the box covers.</summary>
public static class SelectionStyle
{
    /// <summary>The Unreal Editor's selection outline (orange).</summary>
    public static readonly SKColor Border = new(241, 176, 0);
    private static readonly SKColor MarqueeFill = new(255, 255, 255, 24);
    private static readonly SKColor MarqueeBorder = new(255, 255, 255, 150);

    /// <summary>Outline around a node, at least <paramref name="thickness"/> screen pixels wide when zoomed out.</summary>
    public static void DrawOutline(SKCanvas canvas, SKRect rect, float cornerRadius, float scale, SKPaint stroke, SKColor color, float thickness = 2f)
    {
        var width = Math.Max(thickness, thickness / scale);
        stroke.Color = color;
        stroke.StrokeWidth = width;
        var outer = SKRect.Inflate(rect, width, width);
        canvas.DrawRoundRect(outer, cornerRadius + width, cornerRadius + width, stroke);
        stroke.StrokeWidth = 1f;
    }

    /// <summary>The box being dragged, in screen coordinates.</summary>
    public static void DrawMarquee(SKCanvas canvas, SKRect marquee)
    {
        using var fill = new SKPaint { Color = MarqueeFill, Style = SKPaintStyle.Fill };
        using var dash = SKPathEffect.CreateDash([4, 3], 0);
        using var border = new SKPaint { Color = MarqueeBorder, Style = SKPaintStyle.Stroke, StrokeWidth = 1, PathEffect = dash };
        canvas.DrawRect(marquee, fill);
        canvas.DrawRect(marquee, border);
    }

    public static SKRect ToWorld(SKRect screenRect, ViewTransform view)
    {
        var world = new SKRect((float) view.ToWorldX(screenRect.Left), (float) view.ToWorldY(screenRect.Top),
            (float) view.ToWorldX(screenRect.Right), (float) view.ToWorldY(screenRect.Bottom));
        return SKRect.Create(Math.Min(world.Left, world.Right), Math.Min(world.Top, world.Bottom), Math.Abs(world.Width), Math.Abs(world.Height));
    }
}
