using System;
using SkiaSharp;

namespace FModel.Viewers.RefGraph;

public enum AssetKind
{
    Other,
    Blueprint,
    WidgetBlueprint,
    AnimBlueprint,
    Texture,
    Material,
    MaterialInstance,
    StaticMesh,
    SkeletalMesh,
    Animation,
    Audio,
    Data,
    Level,
    Effect,
    Font,
}

/// <summary>Asset kind from naming conventions (instant) or from the main export class (needs a package header read).</summary>
public static class AssetKinds
{
    public static AssetKind FromName(string name, string directory)
    {
        if (string.IsNullOrEmpty(name)) return AssetKind.Other;

        var prefix = name.IndexOf('_') is var underscore and > 0 and <= 5 ? name[..underscore].ToUpperInvariant() : string.Empty;
        switch (prefix)
        {
            case "BP" or "B" or "BPI" or "GA" or "GE" or "BTT" or "BTS" or "BTD" or "AC":
                return AssetKind.Blueprint;
            case "WBP" or "W" or "UI" or "WB":
                return AssetKind.WidgetBlueprint;
            case "ABP":
                return AssetKind.AnimBlueprint;
            case "T" or "TX" or "TEX" or "RT":
                return AssetKind.Texture;
            case "M" or "MAT" or "MF" or "MPC" or "PM":
                return AssetKind.Material;
            case "MI" or "MIC" or "MID":
                return AssetKind.MaterialInstance;
            case "SM" or "S":
                return AssetKind.StaticMesh;
            case "SK" or "SKM" or "SKEL" or "PHYS" or "PA":
                return AssetKind.SkeletalMesh;
            case "A" or "AM" or "AS" or "ANIM" or "BS" or "MONT":
                return AssetKind.Animation;
            case "SFX" or "SC" or "SW" or "SND" or "MS" or "ATT" or "CUE":
                return AssetKind.Audio;
            case "DT" or "DA" or "CT" or "CF" or "CV" or "CC" or "CURVE" or "E" or "ENUM" or "F" or "STR":
                return AssetKind.Data;
            case "NS" or "NE" or "P" or "PS" or "FX" or "VFX":
                return AssetKind.Effect;
            case "MAP" or "L" or "LVL":
                return AssetKind.Level;
            case "FONT":
                return AssetKind.Font;
        }

        if (directory.Contains("/Maps", StringComparison.OrdinalIgnoreCase)) return AssetKind.Level;
        return AssetKind.Other;
    }

    public static AssetKind FromClass(string className)
    {
        if (string.IsNullOrEmpty(className)) return AssetKind.Other;
        var c = className;

        if (c.Contains("WidgetBlueprint", StringComparison.Ordinal)) return AssetKind.WidgetBlueprint;
        if (c.Contains("AnimBlueprint", StringComparison.Ordinal)) return AssetKind.AnimBlueprint;
        if (c.Contains("BlueprintGeneratedClass", StringComparison.Ordinal) || c == "Blueprint") return AssetKind.Blueprint;
        if (c.StartsWith("MaterialInstance", StringComparison.Ordinal)) return AssetKind.MaterialInstance;
        if (c.StartsWith("Material", StringComparison.Ordinal)) return AssetKind.Material;
        if (c.StartsWith("Texture", StringComparison.Ordinal) || c.Contains("RenderTarget", StringComparison.Ordinal)) return AssetKind.Texture;
        if (c == "StaticMesh") return AssetKind.StaticMesh;
        if (c is "SkeletalMesh" or "Skeleton" or "PhysicsAsset") return AssetKind.SkeletalMesh;
        if (c.StartsWith("Anim", StringComparison.Ordinal) || c.StartsWith("BlendSpace", StringComparison.Ordinal) || c == "PoseAsset") return AssetKind.Animation;
        if (c.StartsWith("Sound", StringComparison.Ordinal) || c.StartsWith("Ak", StringComparison.Ordinal) || c.StartsWith("Metasound", StringComparison.Ordinal) || c.StartsWith("Atom", StringComparison.Ordinal)) return AssetKind.Audio;
        if (c is "World" or "Level" or "MapBuildDataRegistry") return AssetKind.Level;
        if (c.StartsWith("Niagara", StringComparison.Ordinal) || c == "ParticleSystem") return AssetKind.Effect;
        if (c.StartsWith("Font", StringComparison.Ordinal)) return AssetKind.Font;
        if (c is "DataTable" or "CompositeDataTable" or "CurveTable" or "UserDefinedEnum" or "UserDefinedStruct" or "StringTable"
            || c.StartsWith("Curve", StringComparison.Ordinal) || c.EndsWith("DataAsset", StringComparison.Ordinal) || c.EndsWith("Data", StringComparison.Ordinal))
            return AssetKind.Data;

        return AssetKind.Other;
    }

    public static SKColor Color(AssetKind kind) => kind switch
    {
        AssetKind.Blueprint => new SKColor(0x4F, 0x9B, 0xF5),
        AssetKind.WidgetBlueprint => new SKColor(0x3F, 0xC1, 0xC9),
        AssetKind.AnimBlueprint => new SKColor(0xE0, 0x7B, 0x39),
        AssetKind.Texture => new SKColor(0xD9, 0x5B, 0x5B),
        AssetKind.Material => new SKColor(0x6C, 0xCB, 0x5F),
        AssetKind.MaterialInstance => new SKColor(0x3E, 0x9E, 0x4F),
        AssetKind.StaticMesh => new SKColor(0x2F, 0xB5, 0xA0),
        AssetKind.SkeletalMesh => new SKColor(0xE3, 0xA3, 0x3B),
        AssetKind.Animation => new SKColor(0x7F, 0xC1, 0x4B),
        AssetKind.Audio => new SKColor(0xB7, 0x9A, 0xF4),
        AssetKind.Data => new SKColor(0xD9, 0xC4, 0x4A),
        AssetKind.Level => new SKColor(0xE5, 0x6E, 0xB8),
        AssetKind.Effect => new SKColor(0xF0, 0x8A, 0x5D),
        AssetKind.Font => new SKColor(0x9A, 0x9A, 0x9F),
        _ => new SKColor(0x80, 0x82, 0x8A),
    };

    public static string Label(AssetKind kind) => kind switch
    {
        AssetKind.WidgetBlueprint => "Widget",
        AssetKind.AnimBlueprint => "Anim BP",
        AssetKind.MaterialInstance => "Mat. Instance",
        AssetKind.StaticMesh => "Static Mesh",
        AssetKind.SkeletalMesh => "Skeletal Mesh",
        _ => kind.ToString()
    };
}
