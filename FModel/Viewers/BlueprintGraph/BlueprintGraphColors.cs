using System;
using SkiaSharp;
using UEBlueprintGraphViewer.Nodes;
using static UEBlueprintGraphViewer.Engine.EngineBPData;

namespace FModel.Viewers.BlueprintGraph;

/// <summary>
/// Unreal Editor's default Blueprint colors. Pin and title colors are <c>UGraphEditorSettings</c> defaults
/// (Engine/Source/Editor/GraphEditor/Private/GraphEditorSettings.cpp), with the per-node rules from each
/// <c>UK2Node_*::GetNodeTitleColor</c> and <c>UEdGraphSchema_K2::GetPinTypeColor</c> (UE 5.8 source).
/// UE stores them as linear colors and Slate shows them sRGB-encoded, so they're converted with the sRGB curve.
/// </summary>
public static class BlueprintGraphColors
{
    // --- Pin types (UGraphEditorSettings constructor).
    public static readonly SKColor DefaultPin = Linear(0.75f, 0.6f, 0.4f);            // light brown (no defined color)
    public static readonly SKColor ExecPin = Linear(1f, 1f, 1f);                      // white
    public static readonly SKColor BoolPin = Linear(0.3f, 0f, 0f);                    // maroon
    public static readonly SKColor BytePin = Linear(0f, 0.16f, 0.13127f);             // dark green (byte and enum)
    public static readonly SKColor ClassPin = Linear(0.1f, 0f, 0.5f);                 // deep purple
    public static readonly SKColor IntPin = Linear(0.013575f, 0.77f, 0.429609f);      // green-blue
    public static readonly SKColor Int64Pin = Linear(0.413575f, 0.77f, 0.429609f);
    public static readonly SKColor RealPin = Linear(0.039216f, 0.666667f, 0f);        // float/double are PC_Real in UE5
    public static readonly SKColor NamePin = Linear(0.607717f, 0.224984f, 1f);        // lilac
    public static readonly SKColor DelegatePin = Linear(1f, 0.04f, 0.04f);            // bright red
    public static readonly SKColor ObjectPin = Linear(0f, 0.4f, 0.91f);               // sharp blue
    public static readonly SKColor SoftObjectPin = Linear(0.3f, 1f, 1f);
    public static readonly SKColor SoftClassPin = Linear(1f, 0.3f, 1f);
    public static readonly SKColor InterfacePin = Linear(0.8784f, 1f, 0.4f);          // pale green
    public static readonly SKColor StringPin = Linear(1f, 0f, 0.660537f);             // bright pink
    public static readonly SKColor TextPin = Linear(0.8f, 0.2f, 0.4f);                // salmon
    public static readonly SKColor StructPin = Linear(0f, 0.1f, 0.6f);                // deep blue
    public static readonly SKColor WildcardPin = Linear(0.22f, 0.1958f, 0.1958f);     // dark gray
    public static readonly SKColor VectorPin = Linear(1f, 0.591255f, 0.016512f);      // yellow
    public static readonly SKColor RotatorPin = Linear(0.353393f, 0.454175f, 1f);     // periwinkle
    public static readonly SKColor TransformPin = Linear(1f, 0.172585f, 0f);          // orange

    // --- Node titles.
    public static readonly SKColor EventTitle = Linear(1f, 0f, 0f);
    public static readonly SKColor FunctionCallTitle = Linear(0.190525f, 0.583898f, 1f);   // impure: blue
    public static readonly SKColor PureFunctionCallTitle = Linear(0.4f, 0.85f, 0.35f);     // pure: green
    public static readonly SKColor ParentFunctionCallTitle = Linear(1f, 0.17f, 0f);
    public static readonly SKColor FunctionTerminatorTitle = Linear(0.6f, 0f, 1f);         // function entry / return
    public static readonly SKColor ExecBranchTitle = Linear(1f, 1f, 1f);                   // Branch
    public static readonly SKColor SequenceTitle = Linear(1f, 1f, 1f);                     // UK2Node_ExecutionSequence: White
    public static readonly SKColor MacroTitle = Linear(1f, 1f, 1f);                        // standard macros: White
    public static readonly SKColor SwitchTitle = Linear(1f, 1f, 0f);                       // UK2Node_Switch: (255,255,0) clamped
    public static readonly SKColor DynamicCastTitle = Linear(0f, 0.55f, 0.62f);            // UK2Node_DynamicCast
    public static readonly SKColor TimelineTitle = Linear(1f, 0.51f, 0f);                  // UK2Node_Timeline

    // --- Wires (UGraphEditorSettings): thickness in graph units; spline tangents (ComputeSplineTangent).
    public const float ExecWireThickness = 2.5f;
    public const float DataWireThickness = 1.5f;
    public const float ForwardSplineDeltaRange = 1000f;   // horizontal and vertical
    public const float BackwardSplineHorizontalDeltaRange = 200f;
    public const float BackwardSplineVerticalDeltaRange = 200f;
    public const float BackwardSplineTangentFromHorizontalDelta = 2f;
    public const float BackwardSplineTangentFromVerticalDelta = 1.5f;

    /// <summary>Color of a pin and of wires leaving it, following <c>UEdGraphSchema_K2::GetPinTypeColor</c>.</summary>
    public static SKColor PinColor(PinType category) => category switch
    {
        PinType.exec => ExecPin,
        PinType.Bool => BoolPin,
        PinType.Byte or PinType.Enum => BytePin,
        PinType.Int => IntPin,
        PinType.Int64 => Int64Pin,
        PinType.Float or PinType.Double => RealPin,
        PinType.Name => NamePin,
        PinType.String => StringPin,
        PinType.Text => TextPin,
        PinType.Vector => VectorPin,
        PinType.Rotator => RotatorPin,
        PinType.Transform => TransformPin,
        PinType.Interface => InterfacePin,
        PinType.Object => ObjectPin,
        PinType.SoftObject => SoftObjectPin,
        PinType.Class => ClassPin,
        PinType.SoftClass => SoftClassPin,
        PinType.Delegate => DelegatePin,
        PinType.Struct => StructPin,
        PinType.Wildcard => WildcardPin,
        _ => DefaultPin,
    };

    public static SKColor PinColor(GraphPinType type) => type.PinCategory != PinType.Struct ? PinColor(type.PinCategory) : type.PinSubCategoryObject switch
    {
        "/Script/CoreUObject.Vector" or "/Script/CoreUObject.Vector3f" => VectorPin,
        "/Script/CoreUObject.Rotator" => RotatorPin,
        "/Script/CoreUObject.Transform" => TransformPin,
        _ => StructPin,
    };

    /// <summary>
    /// Title color of a node, following the <c>GetNodeTitleColor</c> override of the matching <c>UK2Node_*</c> class.
    /// Nodes without an override use <c>UK2Node::GetNodeTitleColor</c>: green when pure, blue when not.
    /// </summary>
    public static SKColor TitleColor(BPNode node) => ClassName(node) switch
    {
        "Event" or "CustomEvent" or "ComponentBoundEvent" or "InputAction" or "InputKey" or "InputAxisEvent"
            or "InputAxisKey" or "InputDebugKey" or "InputTouch" or "EnhancedInputAction" or "WidgetAnimationEvent" => EventTitle,
        "FunctionEntry" or "FunctionResult" => FunctionTerminatorTitle,
        "IfThenElse" => ExecBranchTitle,
        "ExecutionSequence" or "MultiGate" => SequenceTitle,
        "MacroInstance" => MacroTitle,
        "Switch" or "SwitchEnum" or "SwitchInteger" or "SwitchName" or "SwitchString" => SwitchTitle,
        "DynamicCast" => DynamicCastTitle,
        "ClassDynamicCast" => ClassPin,
        "Timeline" => TimelineTitle,
        "CallParentFunction" => ParentFunctionCallTitle,
        "VariableGet" or "VariableSet" when node.TintPin != null => PinColor(node.TintPin.PinType),
        _ => node.Pure ? PureFunctionCallTitle : FunctionCallTitle,
    };

    /// <summary>"K2Node_CallFunction" → "CallFunction".</summary>
    public static string ClassName(BPNode node)
    {
        var type = node.NodeType ?? string.Empty;
        return type.StartsWith("K2Node_", StringComparison.Ordinal) ? type[7..] : type;
    }

    /// <summary>A linear color as UE shows it (sRGB-encoded, like <c>FLinearColor::ToFColor(true)</c>).</summary>
    public static SKColor Linear(float r, float g, float b, float a = 1f) =>
        new(ToSrgb(r), ToSrgb(g), ToSrgb(b), (byte) MathF.Round(Math.Clamp(a, 0f, 1f) * 255f));

    private static byte ToSrgb(float c)
    {
        c = Math.Clamp(c, 0f, 1f);
        var s = c <= 0.0031308f ? c * 12.92f : 1.055f * MathF.Pow(c, 1f / 2.4f) - 0.055f;
        return (byte) MathF.Round(s * 255f);
    }
}
