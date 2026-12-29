using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using CUE4Parse.Encryption.Aes;
using CUE4Parse.FileProvider;
using CUE4Parse.FileProvider.Vfs;
using CUE4Parse.MappingsProvider.Jmap;
using CUE4Parse.UE4.IO;
using CUE4Parse.UE4.IO.Objects;
using CUE4Parse.UE4.Objects.Core.Misc;
using CUE4Parse.UE4.Objects.UObject;
using CUE4Parse.UE4.Readers;
using CUE4Parse.UE4.Versions;
using CUE4Parse.UE4.VirtualFileSystem;
using FModel.Viewers.RefGraph;
using Xunit;

namespace FModel.Tests;

/// <summary>
/// Opt-in: the ref-graph's data against the packages themselves, for a whole game. The index comes from the archives' headers; each
/// package also lists its imports by name (UE 5.3+). REFS_PAKS, REFS_JMAP, REFS_GAME (GAME_UE5_3), REFS_AES.
/// </summary>
public class RefIndexGameTests(ITestOutputHelper output)
{
    private static DefaultFileProvider Open(string paks)
    {
        var provider = new DefaultFileProvider(paks, SearchOption.TopDirectoryOnly, new VersionContainer(Enum.Parse<EGame>(Environment.GetEnvironmentVariable("REFS_GAME")!)))
            { MappingsContainer = new JmapTypeMappingsProvider(Environment.GetEnvironmentVariable("REFS_JMAP")) };
        provider.Initialize();
        if (Environment.GetEnvironmentVariable("REFS_AES") is { Length: > 0 } aes) provider.SubmitKey(new FGuid(), new FAesKey(aes));
        provider.Mount();
        provider.PostMount();
        return provider;
    }

    private static string Paks
    {
        get
        {
            var paks = Environment.GetEnvironmentVariable("REFS_PAKS");
            if (string.IsNullOrEmpty(paks)) Assert.Skip("Set REFS_PAKS, REFS_JMAP and REFS_GAME.");
            return paks;
        }
    }

    [Fact]
    public void Index_IsWhatThePackagesImport()
    {
        using var provider = Open(Paks);
        var index = provider.GetPackageRefIndex();
        var source = new PackageRefIndexSource(index);
        var problems = new List<string>();
        var seen = new HashSet<FPackageId>();
        var (packages, imports, converted) = (0, 0, new Dictionary<AssetKind, int>());
        var notLoaded = new Dictionary<string, int>();

        foreach (var file in provider.Files.Values.Where(f => f.Extension is "uasset" or "umap"))
        {
            if (!PackageRefIndex.TryGetPackageId(file, out var id) || !seen.Add(id)) continue; // in a .pak, or a copy in another archive
            packages++;
            if (!index.Contains(id)) problems.Add($"not in the index: {file.Path}");
            if (!source.TryGetPath(id, out var path) || !string.Equals(path, file.Path, StringComparison.OrdinalIgnoreCase)) problems.Add($"another file: {file.Path}, {path}");
            try
            {
                var names = ReadImports(index.GetCopies(id) is [var first, ..] ? first.Read() : file.Read(), provider.Versions);
                imports += names.Count;
                var ids = names.Select(FPackageId.FromName).ToHashSet();
                if (!ids.SetEquals(source.GetDependencies(id))) problems.Add($"other imports: {file.Path}");
                foreach (var name in names)
                {
                    var imported = FPackageId.FromName(name);
                    if (!source.GetReferencers(imported).Contains(id)) problems.Add($"not a referencer: {file.Path} of {name}");
                    if (!source.TryGetPath(imported, out _)) notLoaded[name] = notLoaded.GetValueOrDefault(name) + 1;
                }

                var result = AssetClassResolver.Resolve(provider, id, file);
                if (result.Error != null) problems.Add($"no class: {file.Path}: {result.Error}");
                if (result.ClassName is "Texture2D" or "StaticMesh" or "SkeletalMesh" or "Material" or "MaterialInstanceConstant" or "AnimSequence" or "AnimMontage" && converted.GetValueOrDefault(result.Kind) < 200)
                {
                    converted[result.Kind] = converted.GetValueOrDefault(result.Kind) + 1;
                    if (ConvertibleAsset.Load(provider, file, false) == null) problems.Add($"nothing to convert: {file.Path} ({result.ClassName})");
                }
            }
            catch (Exception e)
            {
                problems.Add($"unreadable: {file.Path}: {e.GetBaseException().Message.Split('\n')[0]}");
            }
        }

        output.WriteLine($"references: {packages} packages, {index.PackageCount} in the index, {imports} imports, {problems.Count} problems; {notLoaded.Count} imported packages aren't in the archives: {string.Join(", ", notLoaded.OrderByDescending(n => n.Value).Take(3).Select(n => $"{n.Key} ({n.Value}×)"))}");
        output.WriteLine($"references: convertible {string.Join(", ", converted.Select(c => $"{c.Key} {c.Value}"))}");
        foreach (var problem in problems.Take(20)) output.WriteLine($"  WRONG {problem}");
        Assert.True(imports > 0);
        Assert.Equal(packages, index.PackageCount);
        Assert.Empty(index.SkippedContainers);
        Assert.Empty(problems);
    }

    private static List<string> ReadImports(byte[] package, VersionContainer versions)
    {
        var archive = new FByteArchive("package", package, versions);
        archive.Position = new FZenPackageSummary(archive).ImportedPackageNamesOffset;
        return FNameEntrySerialized.LoadNameBatch(archive).Select(name => archive.Read<int>() is > 0 and var number ? $"{name.Name}_{number - 1}" : name.Name).ToList();
    }

    /// <summary>A small cook three times: as it is, a second archive with the same packages, and one whose data is all zeros.</summary>
    [Fact]
    public void SecondAndDamagedArchives_DontHideAnything()
    {
        var paks = Paks;
        using var original = Open(paks);
        var folder = Directory.CreateTempSubdirectory("refs").FullName;
        try
        {
            foreach (var file in Directory.EnumerateFiles(paks))
            {
                var name = Path.GetFileName(file);
                File.Copy(file, Path.Combine(folder, name));
                if (name.StartsWith("global") || file.EndsWith(".pak")) continue;
                File.Copy(file, Path.Combine(folder, "b_same" + Path.GetExtension(file)));
                File.Copy(file, Path.Combine(folder, "a_damaged" + Path.GetExtension(file)));
            }
            File.WriteAllBytes(Path.Combine(folder, "a_damaged.ucas"), new byte[new FileInfo(Path.Combine(folder, "b_same.ucas")).Length]);

            using var provider = Open(folder);
            var (expected, index) = (original.GetPackageRefIndex(), provider.GetPackageRefIndex());
            Assert.Equal("a_damaged.utoc", Assert.Single(index.SkippedContainers).Name);
            Assert.False(string.IsNullOrEmpty(index.SkippedContainers[0].Reason));
            Assert.Equal(expected.PackageCount, index.PackageCount);
            foreach (var id in original.FilesById.Keys)
            {
                Assert.Equal(expected.GetDependencies(id), index.GetDependencies(id));
                Assert.Equal(expected.GetReferencers(id).ToHashSet(), index.GetReferencers(id).ToHashSet());
                Assert.True(index.TryGetFile(id, out var file));
                Assert.Equal("b_same.utoc", ((VfsEntry) file).Vfs.Name); // the first name wins, but not without data
                Assert.Equal(2, index.GetCopies(id).Count);
            }
            output.WriteLine($"references: {index.PackageCount} packages in two archives, a damaged third one: {index.SkippedContainers[0].Reason.Split('\n')[0]}");
        }
        finally
        {
            Directory.Delete(folder, true);
        }
    }
}
