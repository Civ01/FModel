using System.Collections.Generic;
using System.Linq;
using CUE4Parse.UE4.Assets.Exports;
using CUE4Parse.UE4.Assets.Objects;
using CUE4Parse.UE4.Assets.Objects.Properties;
using CUE4Parse.UE4.Objects.Engine;
using CUE4Parse.UE4.Objects.UObject;
using CUE4Parse.UE4.Versions;
using FModel.Viewers.Tables;
using Xunit;

namespace FModel.Tests;

/// <summary>Layout of Blueprint structs and enums, without game files.</summary>
public class TypeLayoutTests
{
    private const string Guid = "1B798FB04B4171F6E1871FBB1224DC14";

    private static TableModel Layout(UObject type) => TypeLayout.TryCreate(type, EGame.GAME_UE5_6, _ => true);
    private static string[] Read(TableModel layout) => layout.Rows.Select(r => string.Join(" | ", new[] { r.Name }.Concat(Enumerable.Range(0, layout.Columns.Count).Select(i => r[i].Text)))).ToArray();

    [Fact]
    public void Struct_ShowsNameTypeAndDefault()
    {
        var type = new UUserDefinedStruct
        {
            Name = "BP_Stats",
            ChildProperties =
            [
                new FIntProperty { Name = new FName($"Damage_1_{Guid}") },
                new FArrayProperty { Name = new FName($"Tags_2_{Guid}"), Inner = new FNameProperty() },
                new FMapProperty { Name = new FName($"MemberVar_3_{Guid}"), KeyProp = new FStrProperty(), ValueProp = new FDoubleProperty() },
            ],
            DefaultProperties = [new FPropertyTag { Name = new FName($"Damage_1_{Guid}"), Tag = new IntProperty(5) }],
        };
        var layout = Layout(type);
        Assert.Equal(("BP_Stats", "Blueprint struct · 3 members", false), (layout.Name, layout.Description, layout.HasCsv));
        Assert.Equal(["Damage | Integer | 5", "Tags | Array of Name | ", "MemberVar_3 | Map of String to Float | "], Read(layout));
        Assert.All(layout.Rows, r => Assert.Equal((TableValueKind.Text, null), (r[0].Kind, r[0].TypeName)));
    }

    [Fact]
    public void Struct_WithoutMemberTypes_StillShowsDefaults()
    {
        var type = new UUserDefinedStruct { Name = "S", DefaultProperties = [new FPropertyTag { Name = new FName($"A_1_{Guid}"), Tag = new BoolProperty(true) }] };
        Assert.Equal(["A |  | True"], Read(Layout(type)));
        Assert.Empty(Layout(new UUserDefinedStruct { Name = "Empty" }).Rows);
    }

    [Fact]
    public void Enum_ShowsEditorNamesAndLeavesOutTheCompilersMax()
    {
        var names = new UScriptMap(new Dictionary<FPropertyTagType, FPropertyTagType>
        {
            [new NameProperty(new FName("NewEnumerator0"))] = new TextProperty(new CUE4Parse.UE4.Objects.Core.i18N.FText("Carnivore")),
        });
        var type = new UUserDefinedEnum { Name = "E_Diet", Names = [(new FName("E_Diet::NewEnumerator0"), 0), (new FName("E_Diet::NewEnumerator3"), 1), (new FName("E_Diet::E_MAX"), 2)] };
        type.Properties.Add(new FPropertyTag { Name = new FName("DisplayNameMap"), Tag = new MapProperty(names) });
        Assert.Equal(["Carnivore | 0 | NewEnumerator0", "NewEnumerator3 | 1 | NewEnumerator3"], Read(Layout(type)));
    }

    [Fact]
    public void TypesWithALayout_LoadItOnlyWhenOpened()
    {
        var loads = 0;
        var inner = Layout(new UUserDefinedStruct { Name = "BP_Inner" });
        var link = new TableLink("Array of BP_Inner", new TableReference("/Script/CoreUObject.UserDefinedStruct", "/Game/BP_Inner.BP_Inner", false), () => { loads++; return inner; });
        var value = new TableValue(link, new TableFormat(EGame.GAME_UE5_6) { PackageExists = _ => true });
        Assert.Equal((TableValueKind.Details, "BP_Inner", "Array of BP_Inner", true, 0), (value.Kind, value.TypeName, value.Text, value.CanOpen, loads));
        Assert.Same(inner, value.Details("x"));
        Assert.Equal(1, loads);

        // Without a layout: a class that can be opened, or just text for native ones.
        var format = new TableFormat(EGame.GAME_UE5_6) { PackageExists = _ => true };
        Assert.Equal(TableValueKind.Reference, new TableValue(link with { Load = null }, format).Kind);
        Assert.Equal(TableValueKind.Text, new TableValue(new TableLink("Actor Object Reference", new TableReference("/Script/CoreUObject.Class", "/Script/Engine.Actor", false), null), format).Kind);
    }

    [Fact]
    public void OtherAssets_HaveNoLayout() => Assert.Null(Layout(new UObject()));
}
