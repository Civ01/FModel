using CUE4Parse.FileProvider;
using CUE4Parse.FileProvider.Objects;
using CUE4Parse.GameTypes.Nascar.Assets.Exports;
using CUE4Parse.UE4.Assets;
using CUE4Parse.UE4.Assets.Exports;
using CUE4Parse.UE4.Assets.Exports.Animation;
using CUE4Parse.UE4.Assets.Exports.Engine;
using CUE4Parse.UE4.Assets.Exports.GeometryCollection;
using CUE4Parse.UE4.Assets.Exports.HairStrands;
using CUE4Parse.UE4.Assets.Exports.Houdini;
using CUE4Parse.UE4.Assets.Exports.Material;
using CUE4Parse.UE4.Assets.Exports.Paper2D;
using CUE4Parse.UE4.Assets.Exports.StaticMesh;
using CUE4Parse.UE4.Assets.Exports.Texture;
using CUE4Parse.UE4.Objects.UObject;

namespace FModel.Viewers.RefGraph;

/// <summary>What Convert exports of a package.</summary>
public static class ConvertibleAsset
{
    /// <summary>
    /// The package's main asset if FModel can convert it, else null. Other packages aren't read beyond their header. Throws if it can't be read.
    /// </summary>
    public static UObject Load(IFileProvider provider, GameFile file, bool skeletonsAsMeshes)
    {
        var package = provider.LoadPackage(file);
        var pointer = new FPackageIndex(package, AssetClassResolver.FindMainExport(package, file) + 1).ResolvedObject;
        if (pointer?.Object == null || package is not AbstractUePackage uePackage) return null;
        return CanConvert(uePackage.ConstructObject(pointer.Class, package), skeletonsAsMeshes) ? pointer.Object.Value : null;
    }

    /// <summary>What FModel's own menus save as textures, models and animations, plus materials. No levels and Blueprints: one can add hundreds of assets.</summary>
    private static bool CanConvert(UObject asset, bool skeletonsAsMeshes) => asset switch
    {
        USkeleton => skeletonsAsMeshes,
        UTexture or UPaperSprite or UPaperFlipbook => true,
        UStaticMesh or USkinnedAsset or UIRMesh or UHoudiniStaticMesh or UGeometryCollection or UGroomAsset => true,
        UAnimationAsset or UMaterialInterface => true,
        _ => false
    };
}
