using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using CUE4Parse.Encryption.Aes;
using CUE4Parse.FileProvider;
using CUE4Parse.MappingsProvider.Jmap;
using CUE4Parse.UE4.Objects.Core.Misc;
using CUE4Parse.UE4.Versions;
using CUE4Parse_Conversion.Options;
using CUE4Parse_Conversion.Textures;
using FModel.Viewers.Core;
using FModel.Viewers.Widgets;
using SkiaSharp;
using Xunit;

namespace FModel.Tests;

/// <summary>
/// Opt-in: loads, lays out and draws every widget Blueprint of a game and writes them as PNGs, to compare with screenshots.
/// WIDGETS_PAKS, WIDGETS_JMAP, WIDGETS_GAME (GAME_UE4_27), optional WIDGETS_AES, WIDGETS_ONLY (part of a name)
/// WIDGETS_HIDDEN=1 (also draws hidden widgets), WIDGETS_SCREEN (1280x720), WIDGETS_ANIMATIONS=1 (two pictures more per animation) and WIDGETS_HOVER (x,y in pixels: a second picture with outlines and the hover text).
/// </summary>
public class WidgetSampleTests(ITestOutputHelper output)
{
    [Fact]
    public void AllWidgets_OfAGame_Draw()
    {
        var paks = Environment.GetEnvironmentVariable("WIDGETS_PAKS");
        if (string.IsNullOrEmpty(paks)) Assert.Skip("Set WIDGETS_PAKS, WIDGETS_JMAP and WIDGETS_GAME.");
        var jmap = Environment.GetEnvironmentVariable("WIDGETS_JMAP");
        var only = Environment.GetEnvironmentVariable("WIDGETS_ONLY");
        var provider = new DefaultFileProvider(paks, SearchOption.TopDirectoryOnly, new VersionContainer(Enum.Parse<EGame>(Environment.GetEnvironmentVariable("WIDGETS_GAME")!)))
            { MappingsContainer = new JmapTypeMappingsProvider(jmap) };
        provider.Initialize();
        provider.SubmitKey(new FGuid(), new FAesKey(Environment.GetEnvironmentVariable("WIDGETS_AES") is { Length: > 0 } key ? key : "0x" + new string('0', 64)));
        provider.Mount();
        provider.PostMount();

        var time = System.Diagnostics.Stopwatch.StartNew();
        var defaults = WidgetDefaults.Load(jmap);
        output.WriteLine($"defaults of {defaults.Count} classes in {time.ElapsedMilliseconds} ms");
        var folder = Path.Combine(AppContext.BaseDirectory, "TestResults", "widgets", provider.ProjectName);
        Directory.CreateDirectory(folder);

        var (drawn, failed, widgets, slowest, slowestFrame) = (0, new List<string>(), 0, (Name: "", Ms: 0L), (Name: "", Ms: 0L));
        var kinds = new Dictionary<string, int>();
        var (animations, animated) = (0, new List<string>());
        var screen = Environment.GetEnvironmentVariable("WIDGETS_SCREEN")?.Split('x').Select(int.Parse).ToArray() is [var width, var height] ? new SKSizeI(width, height) : WidgetView.FullHd;
        var missing = new HashSet<string>();
        foreach (var file in provider.Files.Values.Where(f => f.Extension == "uasset" && (only == null || f.Name.Contains(only, StringComparison.OrdinalIgnoreCase))).OrderBy(f => f.Path))
        {
            var package = provider.LoadPackage(file);
            if (!package.GetExports().Any(WidgetPreview.IsWidgetBlueprint)) continue;
            time.Restart();
            try
            {
                var preview = WidgetPreview.Load(package, provider, defaults, (texture, size) => texture.Decode(size, new ExportOptions())?.ToSkBitmap());
                using var scene = new WidgetScene();
                var how = new WidgetView(screen, null, Environment.GetEnvironmentVariable("WIDGETS_HIDDEN") == "1");
                scene.Show(preview, WidgetScene.Record(preview, how));
                var size = new SKSize(Math.Clamp(scene.Size.Width, 1, 4000), Math.Clamp(scene.Size.Height, 1, 4000));
                var view = new ViewTransform { Plot = SKRect.Create(size) };
                using var surface = SKSurface.Create(new SKImageInfo((int) size.Width, (int) size.Height));
                var frame = System.Diagnostics.Stopwatch.StartNew();
                scene.Render(surface.Canvas, size, view, ViewerTheme.Dark);
                if (frame.ElapsedMilliseconds > slowestFrame.Ms) slowestFrame = (file.Name, frame.ElapsedMilliseconds);
                using var image = surface.Snapshot();
                using var data = image.Encode();
                File.WriteAllBytes(Path.Combine(folder, file.NameWithoutExtension + ".png"), data.ToArray());
                if (Environment.GetEnvironmentVariable("WIDGETS_HOVER")?.Split(',').Select(float.Parse).ToArray() is [var x, var y])
                {
                    scene.ShowOutlines = true;
                    scene.UpdateHover(new SKPoint(x, y), view);
                    scene.Render(surface.Canvas, size, view, ViewerTheme.Dark);
                    using var hovered = surface.Snapshot();
                    using var png = hovered.Encode();
                    File.WriteAllBytes(Path.Combine(folder, file.NameWithoutExtension + ".hover.png"), png.ToArray());
                }
                foreach (var node in WidgetPreview.All(preview.Root).Where(n => n.IsCurtain)) output.WriteLine($"left out: {file.NameWithoutExtension} / {node.Name}");
                // The hover text of every widget can be made.
                foreach (var node in WidgetPreview.All(preview.Root)) Assert.NotEmpty(WidgetDescription.Lines(node, preview.ScaleOn(screen)));
                foreach (var node in WidgetPreview.All(preview.Root))
                {
                    var name = node.Kind == "Widget" ? $"?{node.ClassName}" : node.Kind;
                    kinds[name] = kinds.GetValueOrDefault(name) + 1;
                }
                Assert.Empty(preview.Problems);
                // Every animation at both ends. Afterwards the widgets have their own values again.
                foreach (var (animation, end) in preview.Animations.SelectMany(a => new[] { (a, false), (a, true) }))
                {
                    var recording = WidgetScene.Record(preview, how with { Animation = animation, AtEnd = end });
                    animated.AddRange(WidgetPreview.All(preview.Root).SelectMany(n => n.Animated));
                    if (!end) animations++;
                    foreach (var skipped in recording.Skipped) output.WriteLine($"not shown: {file.NameWithoutExtension} / {animation.Name}: {skipped}");
                    scene.Show(preview, recording);
                    if (Environment.GetEnvironmentVariable("WIDGETS_ANIMATIONS") != "1" || scene.ExportWidget() is not { } exported) continue;
                    using var transparent = SKBitmap.Decode(exported);
                    using var solid = new SKBitmap(transparent.Width, transparent.Height);
                    using (var canvas = new SKCanvas(solid))
                    {
                        canvas.Clear(new SKColor(0x40, 0x48, 0x50));
                        canvas.DrawBitmap(transparent, 0, 0);
                    }
                    using var encoded = solid.Encode(SKEncodedImageFormat.Png, 90);
                    File.WriteAllBytes(Path.Combine(folder, $"{file.NameWithoutExtension}.{string.Concat(animation.Name.Split(Path.GetInvalidFileNameChars()))}.{(end ? "end" : "start")}.png"), encoded.ToArray());
                }
                using (WidgetScene.Record(preview, how).Picture) Assert.All(WidgetPreview.All(preview.Root), n => Assert.Empty(n.Animated));
                missing.UnionWith(preview.Resources.Missing.Select(m => m.ToString()));
                widgets += preview.Count;
                drawn++;
                preview.Resources.Dispose();
            }
            catch (Exception e)
            {
                failed.Add($"{file.Name}: {e}");
            }
            if (time.ElapsedMilliseconds > slowest.Ms) slowest = (file.Name, time.ElapsedMilliseconds);
        }
        output.WriteLine($"{drawn} widget Blueprints drawn with {widgets} widgets, {failed.Count} failed, slowest {slowest.Ms} ms ({slowest.Name}), slowest frame {slowestFrame.Ms} ms ({slowestFrame.Name})");
        output.WriteLine($"kinds: {string.Join(", ", kinds.OrderByDescending(k => k.Value).Select(k => $"{k.Key} {k.Value}"))}");
        output.WriteLine($"animations: {animations}; {string.Join(", ", animated.GroupBy(a => a).OrderByDescending(a => a.Count()).Select(a => $"{a.Key} {a.Count()}"))}");
        output.WriteLine($"missing: {missing.Count}");
        foreach (var name in missing.Take(40)) output.WriteLine($"  {name}");
        foreach (var name in failed) output.WriteLine($"FAILED {name}");
        Assert.Empty(failed);
    }
}
