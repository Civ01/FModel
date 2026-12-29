using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using CUE4Parse.Encryption.Aes;
using CUE4Parse.FileProvider;
using CUE4Parse.MappingsProvider.Jmap;
using CUE4Parse.UE4.Assets;
using CUE4Parse.UE4.Assets.Exports;
using CUE4Parse.UE4.Assets.Objects;
using CUE4Parse.UE4.Objects.Core.Misc;
using CUE4Parse.UE4.Objects.Engine.Curves;
using CUE4Parse.UE4.Objects.UObject;
using CUE4Parse.UE4.Versions;
using FModel.Viewers.Curves;
using Xunit;

namespace FModel.Tests;

/// <summary>Opt-in: every curve asset of a game, also those inside Blueprints. CURVES_PAKS, CURVES_JMAP (or "none"), CURVES_GAME, CURVES_AES.</summary>
public class CurveGameTests(ITestOutputHelper output)
{
    [Fact]
    public void EveryCurve_IsShownAsItIs()
    {
        var paks = Environment.GetEnvironmentVariable("CURVES_PAKS");
        if (string.IsNullOrEmpty(paks)) Assert.Skip("Set CURVES_PAKS, CURVES_JMAP and CURVES_GAME.");
        using var provider = new DefaultFileProvider(paks, SearchOption.TopDirectoryOnly, new VersionContainer(Enum.Parse<EGame>(Environment.GetEnvironmentVariable("CURVES_GAME")!)));
        if (Environment.GetEnvironmentVariable("CURVES_JMAP") is { Length: > 0 } jmap && jmap != "none") provider.MappingsContainer = new JmapTypeMappingsProvider(jmap);
        provider.Initialize();
        provider.SubmitKey(new FGuid(), new FAesKey(Environment.GetEnvironmentVariable("CURVES_AES") is { Length: > 0 } aes ? aes : "0x" + new string('0', 64)));
        provider.Mount();
        provider.PostMount();

        var problems = new List<string>();
        var (packages, curves, several, channels, keys, adjusted) = (0, 0, 0, 0, 0, 0);
        foreach (var file in provider.Files.Values.Where(f => f.Extension is "uasset" or "umap").OrderBy(f => f.Path))
        {
            try
            {
                var package = provider.LoadPackage(file);
                var stored = Stored(package).ToList();
                if (stored.Count == 0) continue;
                packages++;
                if (stored.Count > 1) several++;
                var shown = CurveAsset.AllOf(package, stored[0]);
                if (!shown.Select(c => c.Name).SequenceEqual(stored.Select(c => c.Name))) problems.Add($"{file.Path}: {shown.Count} of {stored.Count} curves are shown");
                foreach (var (curve, asset) in shown.Zip(stored))
                {
                    curves++;
                    channels += curve.Channels.Count;
                    keys += curve.Channels.Sum(c => c.Keys.Count);
                    if (curve.Adjustments != null) adjusted++;
                    if (curve.Problem != null) problems.Add($"{file.Path}: {curve.Name} couldn't be read: {curve.Problem}");
                    // The keys as CUE4Parse has them, channel by channel.
                    foreach (var property in asset.Properties.Where(p => p.Name.Text is "FloatCurve" or "FloatCurves"))
                        if (property.Tag?.GenericValue is FScriptStruct { StructType: FStructFallback data } && !data.GetOrDefault("Keys", Array.Empty<FRichCurveKey>()).Select(k => (k.Time, k.Value))
                                .SequenceEqual(curve.Channels[property.ArrayIndex].Keys.Select(k => (k.Time, k.Value)))) problems.Add($"{file.Path}: {curve.Name} has other keys in {curve.Channels[property.ArrayIndex].Name}");
                    problems.AddRange(CurveChecks.All(curve).Select(p => $"{file.Path}: {p}"));
                }
            }
            catch (Exception e)
            {
                problems.Add($"UNREADABLE {file.Path}: {e.GetBaseException().Message.Split('\n')[0]}");
            }
        }

        output.WriteLine($"curves: {curves} in {packages} assets ({several} with several), {channels} channels, {keys} keys, {adjusted} with color adjustments; {problems.Count} problems");
        foreach (var problem in problems.Take(20)) output.WriteLine($"  WRONG {problem}");
        Assert.True(curves > 0);
        Assert.Empty(problems);
    }

    /// <summary>All exports whose class CUE4Parse reads as a curve, also of classes a game made itself.</summary>
    private static IEnumerable<UObject> Stored(IPackage package)
    {
        for (var i = 0; i < package.ExportMapLength; i++)
            if (new FPackageIndex(package, i + 1).ResolvedObject is { Object: { } loader } export && export.Class?.Name.Text.Contains("Curve") == true && loader.Value is UCurveBase curve)
                yield return curve;
    }
}
