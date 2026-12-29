using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;
using FModel.Viewers.Core;
using FModel.Viewers.Curves;
using SkiaSharp;

namespace FModel.Tests;

/// <summary>What has to hold for any curve. Used on made-up ones (<see cref="CurveRulesTests"/>) and on all of a game (<see cref="CurveGameTests"/>).</summary>
internal static class CurveChecks
{
    private const int Width = 900, Height = 380;

    public static IEnumerable<string> All(CurveAsset asset) =>
        Drawing(asset, 1).Concat(Drawing(asset, 0.4)).Concat(Drawing(asset, 30)).Concat(Hover(asset)).Concat(Framing(asset)).Select(problem => $"{asset.Name}: {problem}");

    /// <summary>What the engine gives: alpha is 1 without keys.</summary>
    private static float Value(CurveChannel channel, double time) => channel is { Name: "A", HasKeys: false } ? 1 : channel.Curve.Eval((float) time);

    private static ViewTransform Fit(CurveScene scene)
    {
        var view = new ViewTransform { FlipY = true, Plot = scene.GetPlotRect(new SKSize(Width, Height)) };
        view.Fit(scene.GetContentBounds()!.Value, false);
        return view;
    }

    private static SKColor[] Render(CurveScene scene, ViewTransform view)
    {
        using var bitmap = new SKBitmap(Width, Height);
        using (var canvas = new SKCanvas(bitmap)) scene.Render(canvas, new SKSize(Width, Height), view, ViewerTheme.Dark);
        return bitmap.Pixels;
    }

    /// <summary>Each channel by itself: there's a line wherever the curve is and nowhere else, and a dot on every key. At <paramref name="zoom"/> times the size that fits.</summary>
    public static IEnumerable<string> Drawing(CurveAsset asset, double zoom)
    {
        foreach (var channel in asset.Channels)
        {
            foreach (var other in asset.Channels) other.IsVisible = other == channel;
            var scene = new CurveScene(asset);
            var view = Fit(scene);
            var plot = view.Plot;
            if (zoom != 1)
            {
                var center = channel.HasKeys ? view.ToScreen(channel.Keys[channel.Keys.Count / 2].Time, channel.Keys[channel.Keys.Count / 2].Value) : new SKPoint(plot.MidX, plot.MidY);
                if (float.IsFinite(center.Y)) view.ZoomAt(center.X, center.Y, zoom, zoom, scene.MinZoom, scene.MaxZoom);
            }
            var pixels = Render(scene, view);
            // Grid and background are nearly black. Without keys there's a hint at the top.
            bool IsDrawn(int x, int y) => pixels[y * Width + x] is var p && Math.Max(p.Red, Math.Max(p.Green, p.Blue)) > 95 && (channel.HasKeys || y > plot.Top + 24);

            var keys = channel.Keys.Select(k => view.ToScreen(k.Time, k.Value)).ToList();
            var (missing, stray) = (0, 0);
            for (var x = (int) plot.Left + 14; x < plot.Right - 14; x++)
            {
                var atKey = keys.Where(k => Math.Abs(k.X - x) < 6).ToList();
                var line = Enumerable.Range(-2, 6).Select(i => x + i + 0f).Concat(atKey.Select(k => k.X)).Select(at => view.ToScreenY(Value(channel, view.ToWorldX(at)))).ToList();
                if (line.Any(y => !float.IsFinite(y))) continue;
                var (top, bottom) = (line.Concat(atKey.Select(k => k.Y)).Min(), line.Concat(atKey.Select(k => k.Y)).Max());
                var gap = keys.Count > 0 && x >= keys[0].X && x <= keys[^1].X ? 0 : 8; // dashed outside of the keys
                var found = false;
                for (var y = (int) plot.Top + 1; y < plot.Bottom - 1; y++)
                {
                    if (y > top - 3 && y < bottom + 3 && !found) found = Enumerable.Range(-gap, 2 * gap + 1).Any(i => IsDrawn(x + i, y));
                    if ((y < top - 7 || y > bottom + 7) && IsDrawn(x, y)) stray++;
                }
                if (!found && atKey.Count == 0 && line.All(y => y > plot.Top + 3 && y < plot.Bottom - 3)) missing++;
            }
            if (missing > 0) yield return $"{channel.Name} has no line in {missing} columns at zoom {zoom}";
            if (stray > 4) yield return $"{channel.Name} has {stray} pixels where the curve isn't at zoom {zoom}";
            for (var i = 0; i < keys.Count; i++)
                if (!keys.Where((k, other) => other != i && SKPoint.Distance(k, keys[i]) < 6).Any() && keys[i].X > plot.Left + 1 && keys[i].X < plot.Right - 1 && keys[i].Y > plot.Top + 1 && keys[i].Y < plot.Bottom - 1 && !IsDrawn((int) keys[i].X, (int) keys[i].Y))
                    yield return $"{channel.Name} has no dot on key {i + 1} at zoom {zoom}";
        }
        foreach (var channel in asset.Channels) channel.IsVisible = true;
        if (zoom != 1) yield break;

        // All together: dots are drawn last, so each has its channel's color unless another channel's covers it.
        var all = new CurveScene(asset);
        var fit = Fit(all);
        var together = Render(all, fit);
        var dots = asset.Channels.SelectMany(c => c.Keys.Where(k => float.IsFinite(k.Value)), (c, k) => (Channel: c, At: fit.ToScreen(k.Time, k.Value))).ToList();
        foreach (var (channel, at) in dots.Where(d => !dots.Any(o => o.Channel != d.Channel && SKPoint.Distance(o.At, d.At) < 10)))
            if (together[(int) at.Y * Width + (int) at.X] != channel.Color) yield return $"{channel.Name} has a dot missing when all channels are shown";
        // Without a channel, more than its dots is gone. Unless it's the same as another one.
        foreach (var channel in asset.Channels.Where(c => c.HasKeys && !asset.Channels.Any(o => o != c && o.Keys.Select(k => (k.Time, k.Value)).SequenceEqual(c.Keys.Select(k => (k.Time, k.Value))))))
        {
            channel.IsVisible = false;
            var without = Render(all, fit);
            channel.IsVisible = true;
            var own = dots.Where(d => d.Channel == channel).ToList();
            if (!Enumerable.Range(0, together.Length).Any(i => together[i] != without[i] && own.All(d => SKPoint.Distance(d.At, new SKPoint(i % Width, i / Width)) > 8)))
                yield return $"{channel.Name} has no line when all channels are shown";
        }
    }

    /// <summary>The card of each key names its channel and has its numbers; between the keys it has the value of every channel.</summary>
    public static IEnumerable<string> Hover(CurveAsset asset)
    {
        var scene = new CurveScene(asset);
        var view = Fit(scene);
        foreach (var channel in asset.Channels)
        foreach (var key in channel.Keys.Where(k => float.IsFinite(k.Value)))
        {
            scene.UpdateHover(view.ToScreen(key.Time, key.Value), view);
            var card = Card();
            var text = string.Join(" / ", card);
            if (asset.Channels.Count > 1 && !card.Any(l => l.StartsWith($"{channel.Name}  ·  key "))) yield return $"key {key.Index + 1} of {channel.Name} can't be hovered: {text}";
            else if (!card.Any(l => l.StartsWith("Time") && IsNear(l, key.Time)) || !card.Any(l => l.StartsWith("Value  ") && IsNear(l, key.Value))) yield return $"key {key.Index + 1} of {channel.Name} at {key.Time}, {key.Value}: {text}";
            if (Regex.IsMatch(text, @"Interp \d|\(\d")) yield return $"a mode without a name: {text}";
        }

        // Close to the lower edge, where no key is.
        var at = new SKPoint(view.Plot.MidX + 0.3f, view.Plot.Bottom - 2);
        scene.UpdateHover(at, view);
        var time = view.ToWorldX(at.X);
        var values = Card();
        if (values.Any(l => l.Contains("key "))) yield break;
        if (values.Count != asset.Channels.Count + 1) yield return $"the card has {values.Count - 1} channels: {string.Join(" / ", values)}";
        else
            for (var i = 0; i < asset.Channels.Count; i++)
                if (Value(asset.Channels[i], time) is var value && float.IsFinite(value) && !IsNear(values[i + 1], value)) yield return $"{asset.Channels[i].Name} is {value} at {time}: {values[i + 1]}";

        List<string> Card() => scene.HoverLines(view, ViewerTheme.Dark).Select(l => l.Text).ToList();
        bool IsNear(string line, double value) => double.TryParse(line.Split(' ')[^1], NumberStyles.Float, CultureInfo.InvariantCulture, out var shown) && Math.Abs(shown - value) <= Math.Abs(value) * 0.005;
    }

    /// <summary>Fit shows every channel with keys as a whole, and uses the height for it.</summary>
    public static IEnumerable<string> Framing(CurveAsset asset)
    {
        var channels = asset.Channels.Where(c => c.HasKeys).ToList();
        if (channels.Count == 0) yield break;
        var view = Fit(new CurveScene(asset));
        var (from, to) = ((double) channels.Min(c => c.FirstKeyTime), (double) channels.Max(c => c.LastKeyTime));
        var values = channels.SelectMany(c => c.Keys.Select(k => k.Value).Concat(Enumerable.Range(0, 201).Select(i => Value(c, from + (to - from) * i / 200)))).Where(float.IsFinite).ToList();
        var (low, high) = (values.Min(), values.Max());
        if (view.VisibleMinY > low || view.VisibleMaxY < high || view.VisibleMinX > from || view.VisibleMaxX < to)
            yield return $"Fit shows {view.VisibleMinY} to {view.VisibleMaxY}, the curve goes from {low} to {high}";
        else if (high - low > Math.Max(Math.Abs(low), Math.Abs(high)) * 1e-4 && (high - low) / (view.VisibleMaxY - view.VisibleMinY) < 0.5)
            yield return $"{low} to {high} fills only {(high - low) / (view.VisibleMaxY - view.VisibleMinY):P0} of the height";
    }
}
