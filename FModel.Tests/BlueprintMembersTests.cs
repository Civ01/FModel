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

    private const string Jmap = """
        {
          "metadata": { "objects": 1 },
          "objects": {
            "/Script/Engine.Default__Skipped:Inner": { "property_values": { "Health": 1 } },
            "/Script/Engine.Hero": { "type": "Class" },
            "/Script/Engine.Default__Hero": { "class": "/Script/Engine.Hero", "property_values": {
              "Health": 0.1, "Lives": 3, "bDead": false, "Team": "None", "Mode": "EMode::Walking", "Title": "Größe \"1\"",
              "Owner": null, "Weapon": "/Script/Engine.Gun", "Speed": "Infinity",
              "Location": { "X": 0.0, "Y": 1.5 }, "Names": ["A", "B"], "Empty": [], "Slots": [1, 2],
              "Scores": [["A", 1], ["B", 2]], "NotWanted": 5 } },
            "/Game/BP.Default__BP_C": { "property_values": {} }
          },
          "vtables": { "/Script/Engine.Default__Other": {} }
        }
        """;

    [Theory]
    [InlineData(1 << 20)]
    [InlineData(16)] // has to grow and to carry on in the middle of everything
    public void CppDefaults_AreFoundInTheFile(int buffer)
    {
        var bytes = System.Text.Encoding.UTF8.GetBytes(Jmap);
        var (name, place) = Assert.Single(CppDefaults.Index(new MemoryStream(bytes), buffer));
        Assert.Equal("/Script/Engine.Default__Hero", name);
        var text = System.Text.Encoding.UTF8.GetString(bytes, (int) place.Start, place.Length);
        Assert.StartsWith("{ \"class\"", text);
        Assert.EndsWith("5 } }", text);
    }

    [Theory]
    [InlineData(".jmap")]
    [InlineData(".jmap.gz")]
    public void CppDefaults_ReadLikeStoredOnes(string extension)
    {
        var path = Path.Combine(Path.GetTempPath(), Guid.NewGuid() + extension);
        try
        {
            using (var file = File.Create(path))
            using (Stream stream = extension.EndsWith("gz") ? new System.IO.Compression.GZipStream(file, System.IO.Compression.CompressionLevel.Fastest) : file)
                stream.Write(System.Text.Encoding.UTF8.GetBytes(Jmap));
            var types = new Dictionary<string, PropertyType>(StringComparer.OrdinalIgnoreCase)
            {
                ["Health"] = new("FloatProperty"), ["Lives"] = new("IntProperty"), ["bDead"] = new("BoolProperty"), ["Team"] = new("NameProperty"), ["Mode"] = new("ByteProperty"),
                ["Title"] = new("StrProperty"), ["Owner"] = new("ObjectProperty"), ["Weapon"] = new("ClassProperty"), ["Speed"] = new("FloatProperty"), ["Location"] = new("StructProperty", "Vector2D"),
                ["Names"] = new("ArrayProperty", innerType: new PropertyType("NameProperty")), ["Empty"] = new("ArrayProperty", innerType: new PropertyType("IntProperty")), ["Slots"] = new("IntProperty"),
                ["Scores"] = new("MapProperty", innerType: new PropertyType("NameProperty"), valueType: new PropertyType("IntProperty")), ["NotInTheFile"] = new("TextProperty"),
            };
            var defaults = CppDefaults.Load(path);
            Assert.Null(defaults.Read("/Script/Engine.Villain", types, null));
            var values = defaults.Read("/Script/Engine.Hero", types, null);
            var format = new TableFormat(EGame.GAME_UE5_6);
            Assert.Equal("Health 0.1 | Lives 3 | bDead False | Team None | Mode Walking | Title Größe \"1\" | Owner None | Weapon /Script/Engine.Gun | Speed Infinity | Location (X=0.0,Y=1.5) | " +
                         "Names (\"A\",\"B\") | Empty  | Slots (1,2) | Scores ((\"A\", 1),(\"B\", 2))", string.Join(" | ", values.Select(v => $"{v.Key} {new TableValue(v.Value, format).Text}")));
            Assert.Equal(["Location", "Names", "Scores", "Slots", "Weapon"], values.Where(v => new TableValue(v.Value, format).Kind != TableValueKind.Text).Select(v => v.Key).Append("Location").Order());
            Assert.Equal(["A = 1", "B = 2"], new TableValue(values["Scores"], format).Details("Scores").Rows.Select(row => $"{row.Name} = {row[0].Text}"));
        }
        finally
        {
            File.Delete(path);
        }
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
        var parents = (Known: 0, Same: 0, Cpp: 0, Examples: new List<string>());
        provider.Initialize();
        if (Environment.GetEnvironmentVariable("BPGRAPH_AES") is { Length: > 0 } aes) provider.SubmitKey(new FGuid(), new FAesKey(aes));
        else provider.Mount();
        provider.PostMount();

        var counts = new Dictionary<BlueprintMemberKind, int>();
        var problems = new List<string>();
        var (classes, withoutGraph, unreadable, structsWithoutDefault, componentsWithoutVariable) = (0, 0, 0, 0, 0);
        var allTimes = new List<double>();
        var inherited = (Properties: 0, Components: 0);
        var filled = (Values: 0, Left: 0);
        var wrongRoots = new List<string>();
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
            if (members.NeedsCppDefaults) members.FillCppDefaults(CppDefaults.Load(Environment.GetEnvironmentVariable("BPGRAPH_JMAP")));
            // The parent has to have something else, or the value wouldn't be stored.
            foreach (var row in members.Lists[2].Table.Rows)
            {
                if (row[1].Text == "(C++ default)") { parents.Cpp++; continue; }
                parents.Known++;
                if (row[0].Text != row[1].Text) continue;
                parents.Same++;
                parents.Examples.Add($"{file.NameWithoutExtension}.{row.Name} = {(row[0].Text.Length > 60 ? row[0].Text[..60] + "…" : row[0].Text)}");
            }
            time.Restart();
            var (all, inheritedProblems) = members.ReadInherited();
            allTimes.Add(time.Elapsed.TotalMilliseconds);
            var unknown = all[0].Table.Rows.Count(r => r[1].Text == "(C++ default)");
            if (members.NeedsCppDefaults && members.FillCppDefaults(CppDefaults.Load(Environment.GetEnvironmentVariable("BPGRAPH_JMAP"))) is { } unfilled) problems.Add($"{file.Name}: {unfilled}");
            var left = all[0].Table.Rows.Count(r => r[1].Text == "(C++ default)");
            filled = (filled.Values + unknown - left, filled.Left + left);
            // Every actor has exactly one root, in one of the lists of components.
            if (all[1].Table.Rows.Count(r => r.IsRoot) is var roots && roots != (all[0].Table.Rows.Any(r => r.Name == "RootComponent") && all[1].Table.Rows.Count > 0 ? 1 : 0)) wrongRoots.Add($"{file.Name} ({roots})");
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
        output.WriteLine($"members: C++ defaults from the .jmap {filled.Values:N0}, not in it {filled.Left:N0}; {wrongRoots.Count} without exactly one root{(wrongRoots.Count > 0 ? ": " + string.Join(", ", wrongRoots.Take(12)) : "")}");
        output.WriteLine($"members: parent's value known for {parents.Known:N0}, C++ default without a value {parents.Cpp:N0}, same as the own one {parents.Same}{(parents.Same > 0 ? ": " + string.Join(", ", parents.Examples.Take(12)) : "")}");
        foreach (var problem in problems.Take(10)) output.WriteLine($"  {problem}");
        Assert.Equal((0, 0, 0, 0), (problems.Count, unreadable, componentsWithoutVariable, structsWithoutDefault));
    }
}
