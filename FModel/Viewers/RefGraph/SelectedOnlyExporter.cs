using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using CUE4Parse.GameTypes.Nascar.Assets.Exports;
using CUE4Parse.UE4.Assets.Exports;
using CUE4Parse.UE4.Assets.Exports.Engine;
using CUE4Parse.UE4.Assets.Exports.GeometryCollection;
using CUE4Parse.UE4.Assets.Exports.Houdini;
using CUE4Parse.UE4.Assets.Exports.Material;
using CUE4Parse.UE4.Assets.Exports.StaticMesh;
using CUE4Parse_Conversion;
using CUE4Parse_Conversion.Dto;
using CUE4Parse_Conversion.Exporters;
using CUE4Parse_Conversion.Exporters.Custom;
using CUE4Parse_Conversion.Options;

namespace FModel.Viewers.RefGraph;

/// <summary>
/// Exports one asset as CUE4Parse's own exporter does, but without the other assets that one adds to the queue while it
/// runs (a mesh its materials and DNA, a material its textures). Works from the outside, so CUE4Parse stays unchanged:
/// the real exporter gets a stand-in session whose Add does nothing, and the queue sees no dependencies on this one.
/// </summary>
public sealed class SelectedOnlyExporter(UObject asset, ExporterBase exporter) : ExporterBase(asset, exporter.ClassName)
{
    /// <summary>Null for assets whose exporter never adds any; those can be queued as usual.</summary>
    public static SelectedOnlyExporter For(UObject asset)
    {
        ExporterBase exporter = asset switch
        {
            UMaterialInterface material => new MaterialExporter(material),
            USkinnedAsset mesh => new SkinnedAssetExporter(mesh),
            UStaticMesh mesh => new StaticMeshExporter(mesh),
            UHoudiniStaticMesh mesh => new HoudiniStaticMeshExporter(mesh),
            UIRMesh mesh => new IRMeshExporter(mesh),
            UGeometryCollection mesh => new GeometryCollectionExporter(mesh),
            _ => null
        };
        return exporter == null ? null : new SelectedOnlyExporter(asset, exporter);
    }

    public override Task<ExportResult> ExportAsync(CancellationToken ct = default)
    {
        exporter.Attach(new ClosedSession(Session));
        return exporter.ExportAsync(ct);
    }

    protected override IReadOnlyList<ExportFile> BuildExportFiles(CancellationToken ct = default) =>
        throw new NotSupportedException("The wrapped exporter builds the files.");

    /// <summary>The running session, except that nothing can be added to it.</summary>
    private sealed class ClosedSession(IExportSession session) : IExportSession
    {
        public IExportSession Add(UObject export) => this;
        public IExportSession Add(ExporterBase exporter) => this;

        public ExportOptions Options => session.Options;
        public ExportSessionCache Cache => session.Cache;
        public bool AttachMaterials => session.AttachMaterials;
        public DirectoryInfo BaseDirectory => session.BaseDirectory;
        public Action<StreamingLevelFilterArgs, CancellationToken> StreamingLevelFilter => session.StreamingLevelFilter;
        public SemaphoreSlim StreamingLevelFilterLock => session.StreamingLevelFilterLock;
        public PbrMaterialDto ResolveMaterial(UMaterialInterface material, EMaterialDepth? depth = null) => session.ResolveMaterial(material, depth);
        public string ResolveOutputPath(IExporter exporter, string savePath, string ext, string nameSuffix = null) => session.ResolveOutputPath(exporter, savePath, ext, nameSuffix);
        [Obsolete("Replaced by the one above, but still part of the interface.")]
        public string ResolveOutputPath(string savePath, string ext, string nameSuffix = null) => session.ResolveOutputPath(savePath, ext, nameSuffix);
    }
}
