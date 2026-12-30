using System;
using System.Collections.Generic;
using System.Linq;
using CUE4Parse.UE4;
using CUE4Parse.UE4.Assets.Objects;
using CUE4Parse.UE4.Assets.Objects.Properties;
using CUE4Parse.UE4.Objects.Core.Math;
using CUE4Parse.UE4.Objects.UObject;
using CUE4Parse.UE4.Versions;
using FModel.Viewers.Tables;
using Xunit;

namespace FModel.Tests;

/// <summary>Table viewer without game files: cell text, CSV rules, looking into structs, sorting and filtering.</summary>
public class TableModelTests
{
    private const string Guid = "1B798FB04B4171F6E1871FBB1224DC14";

    private static FStructFallback Struct(params (string Name, object Value)[] members) => new(members.Select(m => new FPropertyTag { Name = new FName(m.Name), Tag = Tag(m.Value) }).ToList());

    private static FPropertyTagType Tag(object value) => value switch
    {
        IUStruct data => new StructProperty(new FScriptStruct(data)),
        FPropertyTagType tag => tag,
        string text => new StrProperty(text),
        int number => new IntProperty(number),
        float number => new FloatProperty(number),
        double number => new DoubleProperty(number),
        bool flag => new BoolProperty(flag),
        _ => throw new NotSupportedException(value.GetType().Name),
    };

    private static ArrayProperty List(params object[] items) => new(new UScriptArray(items.Select(Tag).ToList(), "x"));
    private static SoftObjectProperty Soft(string path) => new(new FSoftObjectPath(new FName(path), ""));

    private static TableModel Table(params (string Name, TableValue[] Values)[] rows) =>
        new("T", null, "Row Name", Enumerable.Range(0, rows[0].Values.Length).Select(i => $"C{i}").ToArray(), rows.Select(r => new TableRow(r.Name, r.Values)).ToList(), new TableFormat(EGame.GAME_UE5_6)) { };

    [Theory]
    [InlineData(4f, "4.000000", "4.0")]
    [InlineData(0.66f, "0.660000", "0.66")]
    [InlineData(-0f, "-0.000000", "0.0")]
    [InlineData(1e-9, "0.000000", "1E-09")]
    [InlineData(true, "True", "True")]
    [InlineData("a \"b\"\nc", "a \"b\"\nc", "a \"b\"\nc")] // whole cells aren't escaped, only quoted by the CSV
    public void Scalars(object value, string export, string display)
    {
        var format = new TableFormat(EGame.GAME_UE4_27);
        Assert.Equal(export, format.Export(Tag(value)));
        Assert.Equal(display, format.Display(Tag(value)));
    }

    [Fact]
    public void Structs_UseMemberNames_AndQuoteInside()
    {
        var value = Struct(($"Damage_12_{Guid}", 1.5f), ($"MemberVar_0_{Guid}", "it's"), ("Tags", List()), ("Points", List(new FVector2D(1, 2))));
        var format = new TableFormat(EGame.GAME_UE4_27);
        Assert.Equal("(Damage=1.500000,MemberVar_0=\"it\\'s\",Tags=,Points=((X=1.000000,Y=2.000000)))", format.Export(Tag(value)));
        Assert.Equal("(Damage=1.5,MemberVar_0=\"it\\'s\",Tags=,Points=((X=1.0,Y=2.0)))", format.Display(Tag(value)));
    }

    [Theory]
    [InlineData(EGame.GAME_UE4_27, "(Asset=/Game/A.A,Empty=None)")]
    [InlineData(EGame.GAME_UE5_0, "(Asset=\"/Game/A.A\",Empty=None)")]
    public void SoftReferences_AreQuotedInStructsFrom50(EGame game, string expected)
    {
        var value = Tag(Struct(("Asset", Soft("/Game/A.A")), ("Empty", Soft("None"))));
        Assert.Equal(expected, new TableFormat(game).Export(value));
        Assert.Equal("/Game/A.A", new TableFormat(game).Export(Soft("/Game/A.A"))); // a whole cell never is
    }

    [Fact]
    public void Start_DoesNotWriteAllOfABigValue()
    {
        var format = new TableFormat(EGame.GAME_UE5_6);
        var big = List(Enumerable.Range(0, 100_000).Select(i => (object) i).ToArray());
        Assert.Equal("(0,1,2,3,4…", new TableValue(big, format).Start(10));
        Assert.True(format.Display(big, 10).Length < 30);
        Assert.Equal("(1,2)", new TableValue(List(1, 2), format).Start(10));
    }

    [Theory]
    [InlineData(EGame.GAME_UE5_0, "Texture2D'/Game/T.T'")]
    [InlineData(EGame.GAME_UE5_1, "/Script/Engine.Texture2D'/Game/T.T'")]
    public void HardReferences_NameTheirClass(EGame game, string expected)
    {
        var reference = new TableReference("/Script/Engine.Texture2D", "/Game/T.T", false);
        Assert.Equal(expected, new TableFormat(game).Export(reference));
        Assert.Equal(("Texture2D", "/Game/T", "T"), (reference.ClassName, reference.PackagePath, reference.ObjectName));
    }

    [Fact]
    public void Enums_ShowTheEditorsName_AndExportTheInternalOne()
    {
        var format = new TableFormat(EGame.GAME_UE5_6);
        format.EnumDisplayNames["E_Diet"] = new Dictionary<string, string> { ["NewEnumerator1"] = "Carnivore" };
        var value = new TableValue(new EnumProperty(new FName("E_Diet::NewEnumerator1")), format);
        Assert.Equal(("Carnivore", "NewEnumerator1", "NewEnumerator1"), (value.Text, value.ExportText, value.Note));
        var other = new TableValue(new EnumProperty(new FName("ECollisionChannel::ECC_Pawn")), format);
        Assert.Equal(("ECC_Pawn", "ECC_Pawn", null), (other.Text, other.ExportText, other.Note));
    }

    [Fact]
    public void Kinds_DecideTheButton()
    {
        var format = new TableFormat(EGame.GAME_UE5_6) { PackageExists = path => path == "/Game/A" };
        TableValue Value(object value) => new(Tag(value), format);
        Assert.Equal(TableValueKind.Text, Value(new FVector(1, 2, 3)).Kind);
        Assert.Equal(TableValueKind.Details, Value(Struct(("X", 1))).Kind);
        Assert.Equal(TableValueKind.Details, Value(List(1, 2)).Kind);
        Assert.Equal(TableValueKind.Text, Value(List()).Kind); // nothing to look into
        Assert.Equal(TableValueKind.Reference, Value(Soft("/Game/A.A")).Kind);
        Assert.Equal(TableValueKind.Text, Value(Soft("None")).Kind);
        Assert.True(Value(Soft("/Game/A.A")).CanOpen);
        Assert.False(Value(Soft("/Game/B.B")).CanOpen);       // not in the archives
        Assert.False(Value(Soft("/Script/Engine.Actor")).CanOpen);
        Assert.Equal((TableValueKind.Text, "", false), (default(TableValue).Kind, default(TableValue).Text, default(TableValue).CanOpen)); // a row without this property
    }

    [Fact]
    public void Details_GoDownThroughStructsAndLists()
    {
        var format = new TableFormat(EGame.GAME_UE5_6);
        var value = new TableValue(Tag(Struct(("Stats", Struct(($"Damage_1_{Guid}", List(3, 5)))))), format);
        var outer = value.Details("Row_1");
        Assert.Equal(("Row_1", "Member", "Stats"), (outer.Name, outer.NameHeader, outer.Rows.Single().Name));
        var stats = outer.Rows[0][0].Details("Stats");
        Assert.Equal("Damage", stats.Rows.Single().Name);
        var list = stats.Rows[0][0].Details("Damage");
        Assert.Equal(("Index", "[0]=3 [1]=5"), (list.NameHeader, string.Join(" ", list.Rows.Select(r => $"{r.Name}={r[0].Text}"))));
        Assert.False(list.HasCsv);
    }

    [Fact]
    public void StaticArrays_AreAMemberPerElement()
    {
        FPropertyTag Element(int index, int value) => new() { Name = new FName("Slots"), ArrayIndex = index, Tag = new IntProperty(value) };
        var data = new FStructFallback([Element(0, 7), Element(1, 8), new FPropertyTag { Name = new FName("After"), Tag = new IntProperty(9) }]);
        Assert.Equal("(Slots[0]=7,Slots[1]=8,After=9)", new TableFormat(EGame.GAME_UE5_6).Export(Tag(data)));
    }

    [Fact]
    public void Map_WritesPairs()
    {
        var map = new MapProperty(new UScriptMap(new Dictionary<FPropertyTagType, FPropertyTagType> { [Tag("a")] = Tag(1), [Tag("b")] = Tag(2) }));
        var value = new TableValue(map, new TableFormat(EGame.GAME_UE5_6));
        Assert.Equal("((\"a\", 1),(\"b\", 2))", value.ExportText);
        Assert.Equal(["a", "b"], value.Details("m").Rows.Select(r => r.Name));
        Assert.Equal("()", new TableFormat(EGame.GAME_UE5_6).Export(new MapProperty(new UScriptMap())));
    }

    [Fact]
    public void Csv_QuotesValuesButNotTheRowName()
    {
        var format = new TableFormat(EGame.GAME_UE5_6);
        var table = Table(("Row_1", [new TableValue("say \"hi\", ok", format), new TableValue(2, format)]));
        Assert.Equal("---,C0,C1", table.CsvHeader);
        Assert.Equal("Row_1,\"say \"\"hi\"\", ok\",\"2\"", table.ToCsv(table.Rows[0]));
    }

    [Fact]
    public void Sorting_IsNumericForNumbers_AndNaturalForNames()
    {
        var format = new TableFormat(EGame.GAME_UE5_6);
        TableValue Value(object value) => new(value, format);
        var table = Table(("Row_10", [Value(9)]), ("Row_2", [Value(100)]), ("row_1", [Value(-5)]), ("Row_02b", [Value(9)]));
        string Names(IReadOnlyList<TableRow> rows) => string.Join(" ", rows.Select(r => r.Name));

        Assert.Same(table.Rows, table.Select("", null, false));
        Assert.Equal("row_1 Row_2 Row_02b Row_10", Names(table.Select(null, -1, false)));
        Assert.Equal("Row_10 Row_02b Row_2 row_1", Names(table.Select(null, -1, true)));
        Assert.Equal("row_1 Row_10 Row_02b Row_2", Names(table.Select(null, 0, false))); // equal values keep the table's order
        Assert.Equal("Row_2 Row_10 Row_02b row_1", Names(table.Select(null, 0, true)));
    }

    [Fact]
    public void Filter_LooksInNamesAndShownText()
    {
        var format = new TableFormat(EGame.GAME_UE5_6);
        var table = Table(("Apple", [new TableValue("red", format)]), ("Pear", [new TableValue("Green apple", format)]), ("Plum", [new TableValue("blue", format)]));
        Assert.Equal(["Apple", "Pear"], table.Select(" APPLE ", null, false).Select(r => r.Name));
        Assert.Empty(table.Select("melon", 0, true));
        using var cancelled = new System.Threading.CancellationTokenSource();
        cancelled.Cancel();
        Assert.Throws<OperationCanceledException>(() => table.Select("a", null, false, cancelled.Token));
    }
}
