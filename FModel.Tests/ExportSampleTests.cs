using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using CUE4Parse.FileProvider;
using CUE4Parse.MappingsProvider.Jmap;
using CUE4Parse.UE4.Assets.Exports;
using CUE4Parse.UE4.Assets.Exports.Animation;
using CUE4Parse.UE4.Assets.Exports.Engine;
using CUE4Parse.UE4.Assets.Exports.Material;
using CUE4Parse.UE4.Assets.Exports.StaticMesh;
using CUE4Parse.UE4.Assets.Exports.Texture;
using CUE4Parse.UE4.Versions;
using CUE4Parse_Conversion;
using CUE4Parse_Conversion.Options;
using FModel.Viewers.RefGraph;
using Xunit;

namespace FModel.Tests;

/// <summary>
/// Opt-in: "Selected Only" with a real game. Exports meshes, materials, textures and animations with and without
/// <see cref="SelectedOnlyExporter"/>: only the selection may come out, with the same files as from FModel's normal export.
/// EXPORT_PAKS, EXPORT_JMAP, EXPORT_GAME (GAME_UE5_3).
/// </summary>
public class ExportSampleTests(ITestOutputHelper output)
{
    private const int PerKind = 25;

    [Theory]
    [InlineData(EMeshFormat.UEFormat)]
    [InlineData(EMeshFormat.ActorX)]
    [InlineData(EMeshFormat.Gltf2)]
    [InlineData(EMeshFormat.USD)]
    public async Task SelectedOnly_GivesTheSelection_AndTheSameFiles(EMeshFormat format)
    {
        var paks = Environment.GetEnvironmentVariable("EXPORT_PAKS");
        if (string.IsNullOrEmpty(paks)) Assert.Skip("Set EXPORT_PAKS, EXPORT_JMAP and EXPORT_GAME.");
        var provider = new DefaultFileProvider(paks, SearchOption.TopDirectoryOnly, new VersionContainer(Enum.Parse<EGame>(Environment.GetEnvironmentVariable("EXPORT_GAME")!)))
            { MappingsContainer = new JmapTypeMappingsProvider(Environment.GetEnvironmentVariable("EXPORT_JMAP")) };
        provider.Initialize();
        provider.Mount();
        provider.PostMount();

        var assets = new List<UObject>();
        foreach (var (prefix, type) in new[] { ("SM_", typeof(UStaticMesh)), ("SK_", typeof(USkinnedAsset)), ("M_", typeof(UMaterialInterface)), ("T_", typeof(UTexture)), ("A_", typeof(UAnimationAsset)) })
        {
            var found = provider.Files.Values.Where(f => f.Extension == "uasset" && f.Name.StartsWith(prefix) && !f.Path.StartsWith("Engine/")).OrderBy(f => f.Path)
                .Select(f => provider.LoadPackage(f).GetExports().FirstOrDefault(e => e.Name == f.NameWithoutExtension)).Where(e => type.IsInstanceOfType(e)).Take(PerKind).ToList();
            Assert.True(found.Count == PerKind, $"only {found.Count} assets called {prefix}… are of the right type");
            assets.AddRange(found);
        }

        var root = Path.Combine(AppContext.BaseDirectory, "TestResults", "exports", format.ToString());
        if (Directory.Exists(root)) Directory.Delete(root, true);
        try
        {
            var (only, onlyFiles) = await Export(assets, true, Path.Combine(root, "only"), format);
            var (normal, normalFiles) = await Export(assets, false, Path.Combine(root, "normal"), format);
            var failed = only.Where(r => !r.Success).Select(r => r.ObjectPath).ToHashSet();
            var different = onlyFiles.Where(f => !normalFiles.TryGetValue(f.Key, out var bytes) || !bytes.AsSpan().SequenceEqual(f.Value)).Select(f => f.Key).ToList();
            output.WriteLine($"{format}: {assets.Count} selected, {only.Count} exported ({failed.Count} failed), normally {normal.Count}; {onlyFiles.Count} files, {different.Count} different");
            foreach (var group in only.Where(r => !r.Success).GroupBy(r => r.Error?.Message.Split('\n')[0])) output.WriteLine($"  failed: {group.Count()} like {group.First().ObjectPath}: {group.Key}");
            foreach (var name in different.Take(10)) output.WriteLine($"  different: {name}");

            Assert.Equal(assets.Count, only.Count);
            // glTF can't hold animations by themselves; nothing else may fail.
            Assert.Equal(format == EMeshFormat.Gltf2 ? assets.OfType<UAnimationAsset>().Count() : 0, failed.Count);
            Assert.True(normal.Count > only.Count, "nothing was added normally, so this checks nothing");
            Assert.Equal(failed.Order(), normal.Where(r => !r.Success && only.Any(o => o.ObjectPath == r.ObjectPath)).Select(r => r.ObjectPath).Order());
            // A USD material leaves out links to textures that aren't exported with it; nothing else may differ.
            Assert.All(different, name =>
            {
                Assert.Equal((EMeshFormat.USD, ".usda"), (format, Path.GetExtension(name)));
                Assert.Empty(Lines(onlyFiles[name]).Except(Lines(normalFiles[name])));
            });
        }
        finally
        {
            if (Directory.Exists(root)) Directory.Delete(root, true);
        }
    }

    private static string[] Lines(byte[] file) => System.Text.Encoding.UTF8.GetString(file).Split('\n');

    private static async Task<(IReadOnlyList<ExportResult> Results, Dictionary<string, byte[]> Files)> Export(List<UObject> assets, bool selectedOnly, string folder, EMeshFormat format)
    {
        Directory.CreateDirectory(folder);
        var session = new ExportSession();
        foreach (var asset in assets)
        {
            if (selectedOnly && SelectedOnlyExporter.For(asset) is { } exporter) session.Add(exporter);
            else session.Add(asset);
        }
        var results = await session.RunAsync(folder, new ExportOptions(format), ct: TestContext.Current.CancellationToken);
        return (results, Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories).ToDictionary(f => Path.GetRelativePath(folder, f), File.ReadAllBytes));
    }
}
