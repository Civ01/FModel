using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using CUE4Parse.GameTypes.Nascar.Assets.Exports;
using CUE4Parse.UE4.Assets.Exports;
using CUE4Parse.UE4.Assets.Exports.GeometryCollection;
using CUE4Parse.UE4.Assets.Exports.Houdini;
using CUE4Parse.UE4.Assets.Exports.Material;
using CUE4Parse.UE4.Assets.Exports.SkeletalMesh;
using CUE4Parse.UE4.Assets.Exports.StaticMesh;
using CUE4Parse.UE4.Assets.Exports.Texture;
using CUE4Parse_Conversion;
using CUE4Parse_Conversion.Exporters;
using CUE4Parse_Conversion.Options;
using FModel.Viewers.RefGraph;
using Xunit;

namespace FModel.Tests;

/// <summary>"Selected Only": an asset is exported without the ones its exporter adds to the queue. With real assets: <see cref="ExportSampleTests"/>.</summary>
public class SelectedOnlyExporterTests
{
    /// <summary>Adds another asset while it runs, as CUE4Parse's mesh and material exporters do.</summary>
    private sealed class AddingExporter(UObject asset, UObject other) : ExporterBase(asset)
    {
        protected override IReadOnlyList<ExportFile> BuildExportFiles(CancellationToken ct = default)
        {
            Session.Add(other);
            Session.Add(new AddingExporter(new UObject { Name = "Third" }, other));
            return [new ExportFile("txt", [1, 2, 3])];
        }
    }

    [Fact]
    public async Task SelectedOnly_ExportsWithoutWhatTheExporterAdds()
    {
        var folder = Directory.CreateTempSubdirectory("selected-only").FullName;
        try
        {
            var mesh = new UObject { Name = "Mesh" };
            var texture = new UTexture2D { Name = "Added" }; // can't be decoded, but is tried
            async Task<string[]> Run(ExporterBase exporter)
            {
                var session = new ExportSession();
                session.Add(exporter);
                Assert.Equal(1, session.TotalQueued);
                var results = await session.RunAsync(folder, new ExportOptions(), ct: TestContext.Current.CancellationToken);
                Assert.True(results.Single(r => r.ObjectPath.EndsWith(".Mesh")).Success);
                return results.Select(r => r.ObjectPath.Split('.')[^1]).Order().ToArray();
            }

            Assert.Equal(["Added", "Mesh", "Third"], await Run(new AddingExporter(mesh, texture)));
            Assert.Equal(["Mesh"], await Run(new SelectedOnlyExporter(mesh, new AddingExporter(mesh, texture))));
        }
        finally
        {
            Directory.Delete(folder, true);
        }
    }

    [Fact]
    public void SelectedOnly_IsForMeshesAndMaterials()
    {
        Assert.NotNull(SelectedOnlyExporter.For(new UStaticMesh { Name = "SM" }));
        Assert.NotNull(SelectedOnlyExporter.For(new USkeletalMesh { Name = "SK" }));
        Assert.NotNull(SelectedOnlyExporter.For(new UMaterialInstanceConstant { Name = "MI" }));
        Assert.NotNull(SelectedOnlyExporter.For(new UGeometryCollection { Name = "GC" }));
        Assert.NotNull(SelectedOnlyExporter.For(new UHoudiniStaticMesh { Name = "HSM" }));
        Assert.NotNull(SelectedOnlyExporter.For(new UIRMesh { Name = "IR" }));
        Assert.Null(SelectedOnlyExporter.For(new UTexture2D { Name = "T" })); // the queue exports textures first and has to recognise them
    }
}
