using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using CUE4Parse.Encryption.Aes;
using CUE4Parse.FileProvider;
using CUE4Parse.MappingsProvider;
using CUE4Parse.MappingsProvider.Jmap;
using CUE4Parse.UE4.Assets.Exports;
using CUE4Parse.UE4.Objects.Core.Misc;
using CUE4Parse.UE4.Objects.Engine;
using CUE4Parse.UE4.Objects.UObject;
using CUE4Parse.UE4.Versions;
using FModel.Viewers.Tables;
using Xunit;

namespace FModel.Tests;

public class BlueprintMembersTests
{
    private const EPropertyFlags User = EPropertyFlags.Edit | EPropertyFlags.BlueprintVisible;

    private static string[] Read(BlueprintMemberList list) => list.Table.Rows
        .Select(r => string.Join(" | ", new[] { r.Name }.Concat(Enumerable.Range(0, list.Table.Columns.Count).Select(i => r[i].Text)))).ToArray();

    private static UBlueprintGeneratedClass Class(params FField[] properties) => new() { Name = "BP_Hero_C", ChildProperties = properties, SuperStruct = new FPackageIndex() };

    [Fact]
    public void Variables_WithoutStoredDefault_AreZero()
    {
        var members = BlueprintMembers.Read(Class(
            new FBoolProperty { Name = new FName("bDead"), PropertyFlags = User },
            new FIntProperty { Name = new FName("Lives"), PropertyFlags = User | EPropertyFlags.Net },
            new FDoubleProperty { Name = new FName("Health"), PropertyFlags = User | EPropertyFlags.DisableEditOnInstance },
            new FNameProperty { Name = new FName("Team"), PropertyFlags = User | EPropertyFlags.DisableEditOnInstance },
            new FStrProperty { Name = new FName("Title"), PropertyFlags = User | EPropertyFlags.DisableEditOnInstance }), EGame.GAME_UE5_6, null, _ => false);
        Assert.Equal(("BP_Hero", 3), (members.Name, members.Lists.Count));
        Assert.Equal(["bDead | Boolean | False | Instance Editable", "Lives | Integer | 0 | Replicated · Instance Editable", "Health | Float | 0.0 | ", "Team | Name | None | ", "Title | String |  | "],
            Read(members.Lists[0]));
        Assert.Equal("Own Properties (5)", members.Lists[0].Header);
        Assert.Empty(members.Problems);
    }

    [Fact]
    public void WhatTheCompilerAdds_IsAListOfItsOwn()
    {
        var members = BlueprintMembers.Read(Class(
            new FBoolProperty { Name = new FName("AnimGraphNode_MadeByTheUser"), PropertyFlags = User },
            new FMulticastInlineDelegateProperty { Name = new FName("OnDeath"), PropertyFlags = EPropertyFlags.BlueprintAssignable },
            new FIntProperty { Name = new FName("AnimGraphNode_Slot"), PropertyFlags = EPropertyFlags.None }), EGame.GAME_UE5_6, null, _ => false);
        Assert.Equal(["AnimGraphNode_MadeByTheUser", "OnDeath"], members.Lists[0].Table.Rows.Select(r => r.Name));
        Assert.Equal("Event Dispatcher", members.Lists[0].Table.Rows[1][0].Text);
        var generated = Assert.Single(members.Lists, l => l.Kind == BlueprintMemberKind.Generated);
        Assert.Equal(["AnimGraphNode_Slot"], generated.Table.Rows.Select(r => r.Name));
    }

    [Fact]
    public void ShowAll_KeepsTheOwnMembersFirst_AndSaysWhereTheyAreFrom()
    {
        var members = BlueprintMembers.Read(Class(new FBoolProperty { Name = new FName("bDead"), PropertyFlags = User }, new FIntProperty { Name = new FName("Frame") }),
            EGame.GAME_UE5_6, new TypeMappings(), _ => false);
        var (all, _) = members.ReadInherited();
        Assert.Equal(["All Properties (1)", "All Components (0)", "Changed Inherited (0)", "Generated (1)"], all.Select(l => l.Header));
        Assert.Equal(["bDead | Boolean | False | Instance Editable | BP_Hero"], Read(all[0]));
        Assert.False(all[0].Table.Rows[0].IsFaint);
        Assert.Equal("Own Properties (1)", members.Lists[0].Header); // unchanged, for switching back
    }

    [Theory]
    [InlineData("FloatProperty", null, "Float")]
    [InlineData("StructProperty", "Vector", "Vector")]
    [InlineData("ObjectProperty", null, "Object Reference")]
    [InlineData("MulticastSparseDelegateProperty", null, "Event Dispatcher")]
    [InlineData("NameProperty", null, "Name")]
    public void CppTypes_ReadLikeBlueprintOnes(string type, string structType, string expected)
    {
        Assert.Equal(expected, TypeLayout.Describe(new PropertyType(type, structType)));
        Assert.Equal($"Array of {expected}", TypeLayout.Describe(new PropertyType("ArrayProperty", innerType: new PropertyType(type, structType))));
    }

    [Fact]
    public void UnreadableParts_AreReported_AndDontThrow()
    {
        var broken = Class(new FBoolProperty { Name = new FName("bDead"), PropertyFlags = User });
        broken.FuncMap = null;
        broken.SuperStruct = null;
        Assert.Single(BlueprintMembers.Read(broken, EGame.GAME_UE4_27, null, _ => false).Lists[0].Table.Rows);
        Assert.Contains("4.25", Assert.Single(BlueprintMembers.Read(new UBlueprintGeneratedClass { Name = "Old_C" }, EGame.GAME_UE4_24, null, _ => false).Problems));
    }
}

/// <summary>Opt-in, with the variables of <see cref="BlueprintGraphGameTests"/>: the member lists of every Blueprint of a game.</summary>
public class BlueprintMembersGameTests(ITestOutputHelper output)
{
    [Fact]
    public void EveryBlueprint_ListsItsMembers()
    {
        var paks = Environment.GetEnvironmentVariable("BPGRAPH_PAKS");
        if (string.IsNullOrEmpty(paks)) Assert.Skip("Set BPGRAPH_PAKS and BPGRAPH_JMAP.");
        var game = Enum.Parse<EGame>(Environment.GetEnvironmentVariable("BPGRAPH_GAME") ?? "GAME_UE5_6");
        var provider = new DefaultFileProvider(paks, SearchOption.TopDirectoryOnly, new VersionContainer(game))
            { MappingsContainer = new JmapTypeMappingsProvider(Environment.GetEnvironmentVariable("BPGRAPH_JMAP")) };
        provider.Initialize();
        if (Environment.GetEnvironmentVariable("BPGRAPH_AES") is { Length: > 0 } aes) provider.SubmitKey(new FGuid(), new FAesKey(aes));
        else provider.Mount();
        provider.PostMount();

        var counts = new Dictionary<BlueprintMemberKind, int>();
        var problems = new List<string>();
        var (classes, withoutGraph, unreadable, structsWithoutDefault, componentsWithoutVariable) = (0, 0, 0, 0, 0);
        var allTimes = new List<double>();
        var inherited = (Properties: 0, Components: 0);
        var times = new List<(double Milliseconds, string Name)>();
        foreach (var file in provider.Files.Values.Where(f => f.Extension == "uasset" && !f.Path.StartsWith("Engine/") &&
                     (f.Name.StartsWith("BP") || f.Name.StartsWith("WBP_") || f.Name.StartsWith("ABP_") || f.Name.StartsWith("WGT_") || f.NameWithoutExtension.EndsWith("BP"))).OrderBy(f => f.Path))
        {
            if (BlueprintMembers.ClassOf(provider.LoadPackage(file)) is not { } type) continue;
            classes++;
            if (!BlueprintMembers.HasGraphs(type)) withoutGraph++;
            var time = Stopwatch.StartNew();
            var members = BlueprintMembers.Read(type, game, provider.MappingsForGame, path => provider.TryGetGameFile(path, out _));
            times.Add((time.Elapsed.TotalMilliseconds, file.NameWithoutExtension));
            time.Restart();
            var (all, inheritedProblems) = members.ReadInherited();
            allTimes.Add(time.Elapsed.TotalMilliseconds);
            inherited = (inherited.Properties + all[0].Table.Rows.Count(r => r.IsFaint), inherited.Components + all[1].Table.Rows.Count(r => r.IsFaint));
            problems.AddRange(members.Problems.Concat(inheritedProblems).Select(p => $"{file.Name}: {p}"));
            foreach (var list in members.Lists.Concat(all.Take(2)))
            {
                if (!list.IsAll) counts[list.Kind] = counts.GetValueOrDefault(list.Kind) + list.Table.Rows.Count;
                unreadable += list.Table.Rows.Sum(r => Enumerable.Range(0, list.Table.Columns.Count).Count(i => r[i].Text.Contains("can't be read")));
            }
            // What the split and the zero defaults rely on.
            var own = type.ChildProperties.OfType<FProperty>().ToDictionary(p => p.Name.Text, StringComparer.OrdinalIgnoreCase);
            componentsWithoutVariable += members.Lists[1].Table.Rows.Count(r => !own.ContainsKey(r.Name));
            structsWithoutDefault += members.Lists[0].Table.Rows.Count(r => own.GetValueOrDefault(r.Name) is FStructProperty && r[1].Text == "");
        }

        times.Sort();
        allTimes.Sort();
        output.WriteLine($"members: with \"Show all\" {inherited.Properties:N0} properties and {inherited.Components:N0} components more; {allTimes[allTimes.Count / 2]:0.0} ms each, slowest {allTimes[^1]:0} ms");
        output.WriteLine($"members: {classes} Blueprints, {withoutGraph} without graph; {string.Join(", ", counts.OrderBy(c => c.Key).Select(c => $"{c.Value:N0} {c.Key.ToString().ToLowerInvariant()}"))}; " +
                         $"{problems.Count} problems, {unreadable} unreadable cells; {times[times.Count / 2].Milliseconds:0.0} ms each, slowest {times[^1].Milliseconds:0} ms ({times[^1].Name})");
        foreach (var problem in problems.Take(10)) output.WriteLine($"  {problem}");
        Assert.Equal((0, 0, 0, 0), (problems.Count, unreadable, componentsWithoutVariable, structsWithoutDefault));
    }
}
