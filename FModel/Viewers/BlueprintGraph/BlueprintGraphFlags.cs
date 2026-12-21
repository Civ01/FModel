using System;
using System.Collections.Generic;
using System.Linq;
using CUE4Parse.UE4.Objects.UObject;

namespace FModel.Viewers.BlueprintGraph;

/// <summary>
/// Function and property flags for the graph's hover text: a short list of the flags that tell something about this
/// function or variable (the ones every Blueprint function or variable gets are left out), or every flag by its
/// engine name for the "Verbose flags" toggle.
/// </summary>
public static class BlueprintGraphFlags
{
    public const int MaxNamesPerLine = 3;

    /// <summary>Readable words for the flags worth seeing, e.g. ["Exec", "Server, Reliable", "Static"].</summary>
    public static IReadOnlyList<string> Describe(EFunctionFlags flags)
    {
        var words = new List<string>();
        bool Has(EFunctionFlags f) => (flags & f) != 0;

        if (Has(EFunctionFlags.FUNC_Exec)) words.Add("Exec");

        var net = new List<string>();
        if (Has(EFunctionFlags.FUNC_NetServer)) net.Add("Server");
        if (Has(EFunctionFlags.FUNC_NetClient)) net.Add("Client");
        if (Has(EFunctionFlags.FUNC_NetMulticast)) net.Add("Multicast");
        if (net.Count == 0 && Has(EFunctionFlags.FUNC_Net)) net.Add("Replicated");
        if (net.Count > 0)
        {
            if (Has(EFunctionFlags.FUNC_NetReliable)) net.Add("Reliable");
            if (Has(EFunctionFlags.FUNC_NetValidate)) net.Add("With Validation");
            words.Add(string.Join(", ", net));
        }
        if (Has(EFunctionFlags.FUNC_NetRequest)) words.Add("Net Request");
        if (Has(EFunctionFlags.FUNC_NetResponse)) words.Add("Net Response");

        if (Has(EFunctionFlags.FUNC_BlueprintAuthorityOnly)) words.Add("Authority Only");
        if (Has(EFunctionFlags.FUNC_BlueprintCosmetic)) words.Add("Cosmetic");
        if (Has(EFunctionFlags.FUNC_Static)) words.Add("Static");
        if (Has(EFunctionFlags.FUNC_Const)) words.Add("Const");
        if (Has(EFunctionFlags.FUNC_Private)) words.Add("Private");
        else if (Has(EFunctionFlags.FUNC_Protected)) words.Add("Protected");
        if (Has(EFunctionFlags.FUNC_Native)) words.Add("Native");
        if (Has(EFunctionFlags.FUNC_EditorOnly)) words.Add("Editor Only");
        return words;
    }

    /// <summary>Readable words for a variable's flags worth seeing, e.g. ["Replicated (RepNotify)", "Save Game"].</summary>
    public static IReadOnlyList<string> Describe(EPropertyFlags flags)
    {
        var words = new List<string>();
        bool Has(EPropertyFlags f) => (flags & f) != 0;

        if (Has(EPropertyFlags.Net)) words.Add(Has(EPropertyFlags.RepNotify) ? "Replicated (RepNotify)" : "Replicated");
        if (Has(EPropertyFlags.Transient)) words.Add("Transient");
        if (Has(EPropertyFlags.SaveGame)) words.Add("Save Game");
        if (Has(EPropertyFlags.GlobalConfig)) words.Add("Global Config");
        else if (Has(EPropertyFlags.Config)) words.Add("Config");
        if (Has(EPropertyFlags.Edit) && !Has(EPropertyFlags.DisableEditOnInstance) && !Has(EPropertyFlags.Parm)) words.Add("Instance Editable");
        if (Has(EPropertyFlags.BlueprintReadOnly)) words.Add("Read Only");
        if (Has(EPropertyFlags.ExposeOnSpawn)) words.Add("Expose on Spawn");
        if (Has(EPropertyFlags.NativeAccessSpecifierPrivate)) words.Add("Private");
        else if (Has(EPropertyFlags.NativeAccessSpecifierProtected)) words.Add("Protected");
        if (Has(EPropertyFlags.Deprecated)) words.Add("Deprecated");
        return words;
    }

    /// <summary>Every set flag by its engine name (<c>FUNC_Exec</c>), lowest bit first.</summary>
    public static IReadOnlyList<string> Names(EFunctionFlags flags) =>
        SetBits((ulong) flags).Select(bit => Enum.IsDefined(typeof(EFunctionFlags), (uint) bit)
            ? ((EFunctionFlags) (uint) bit).ToString()
            : $"0x{bit:X8}").ToList();

    /// <summary>Every set flag by its engine name (<c>CPF_Net</c>), lowest bit first.</summary>
    public static IReadOnlyList<string> Names(EPropertyFlags flags) =>
        SetBits((ulong) flags).Select(bit => Enum.IsDefined(typeof(EPropertyFlags), bit)
            ? "CPF_" + (EPropertyFlags) bit
            : $"0x{bit:X16}").ToList();

    public static string Hex(EFunctionFlags flags) => $"0x{(uint) flags:X8}";
    public static string Hex(EPropertyFlags flags) => $"0x{(ulong) flags:X16}";

    /// <summary>Flag names joined with " | ", <see cref="MaxNamesPerLine"/> per line.</summary>
    public static IEnumerable<string> NameLines(IReadOnlyList<string> names)
    {
        for (var i = 0; i < names.Count; i += MaxNamesPerLine)
        {
            var line = string.Join(" | ", names.Skip(i).Take(MaxNamesPerLine));
            yield return i + MaxNamesPerLine < names.Count ? line + " |" : line;
        }
    }

    private static IEnumerable<ulong> SetBits(ulong value)
    {
        for (var i = 0; i < 64; i++)
        {
            var bit = 1UL << i;
            if ((value & bit) != 0) yield return bit;
        }
    }
}
