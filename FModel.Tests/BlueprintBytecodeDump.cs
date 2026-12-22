using System;
using System.Collections;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using CUE4Parse.Encryption.Aes;
using CUE4Parse.FileProvider;
using CUE4Parse.MappingsProvider.Jmap;
using CUE4Parse.UE4.Assets.Exports;
using CUE4Parse.UE4.Kismet;
using CUE4Parse.UE4.Objects.Core.Misc;
using CUE4Parse.UE4.Objects.Engine;
using CUE4Parse.UE4.Objects.UObject;
using CUE4Parse.UE4.Versions;
using Xunit;

namespace FModel.Tests;

/// <summary>
/// Not a test: writes a Blueprint's bytecode as text, one statement per line with its offset (the "@123" of the decompiler's
/// problem reports). Opt-in: BPDUMP_ASSET = end of the package path, BPDUMP_PAKS, BPDUMP_JMAP, BPDUMP_OUT = file to write,
/// BPDUMP_GAME (default GAME_UE5_6), BPDUMP_AES.
/// </summary>
public class BlueprintBytecodeDump
{
    [Fact]
    public void Dump()
    {
        static string Env(string name) => Environment.GetEnvironmentVariable("BPDUMP_" + name);
        var asset = Env("ASSET");
        if (string.IsNullOrEmpty(asset)) Assert.Skip("Set BPDUMP_ASSET, BPDUMP_PAKS, BPDUMP_JMAP and BPDUMP_OUT.");

        var provider = new DefaultFileProvider(Env("PAKS"), SearchOption.TopDirectoryOnly, new VersionContainer(Enum.Parse<EGame>(Env("GAME") ?? "GAME_UE5_6")));
        provider.MappingsContainer = new JmapTypeMappingsProvider(Env("JMAP"));
        provider.Initialize();
        provider.SubmitKey(new FGuid(), Env("AES") is { Length: > 0 } key ? new FAesKey(key) : new FAesKey(new byte[32]));
        provider.Mount();
        provider.ReadScriptData = true;

        var file = provider.Files.Values.First(f => f.Path.EndsWith(asset, StringComparison.OrdinalIgnoreCase));
        var sb = new StringBuilder();
        foreach (var function in provider.LoadPackage(file).GetExports().OfType<UFunction>())
        {
            sb.AppendLine($"#### {function.Name}");
            foreach (var statement in function.ScriptBytecode ?? []) sb.AppendLine($"{statement.StatementIndex}: {Text(statement)}");
        }
        File.WriteAllText(Env("OUT"), sb.ToString());
    }

    private static readonly string[] Noise = ["StatementIndex", "Token", "ContextSkip", "Offset", "RValuePointer"];

    private static string Text(object value, int depth = 0)
    {
        if (depth > 12) return "…";
        switch (value)
        {
            case null: return "null";
            case KismetExpression expression:
                var fields = Fields(expression).Where(f => !Noise.Contains(f.Name))
                    .Select(f => (f.Name.Contains("CodeOffset") || f.Name.Contains("PushingAddress") ? f.Name + "=" : "") + Text(f.GetValue(expression), depth + 1));
                return $"{expression.GetType().Name["EX_".Length..]}({string.Join(", ", fields.Where(x => x is not "null" and not ""))})";
            case string text: return $"'{text}'";
            case FKismetPropertyPointer pointer: return pointer.New?.Path is { Length: > 0 } path ? path[^1].Text : pointer.Old?.Name ?? "?";
            case FPackageIndex index: return index.Name;
            case IEnumerable list: return $"[{string.Join(", ", list.Cast<object>().Select(x => Text(x, depth + 1)))}]";
        }
        return value.GetType().Name.StartsWith("FKismetSwitchCase") || value is FScriptText
            ? $"{{{string.Join(", ", Fields(value).Select(f => $"{f.Name}:{Text(f.GetValue(value), depth + 1)}"))}}}"
            : value.ToString();
    }

    private static FieldInfo[] Fields(object value) => value.GetType().GetFields(BindingFlags.Public | BindingFlags.Instance);
}
