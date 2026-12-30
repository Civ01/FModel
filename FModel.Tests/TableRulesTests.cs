using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using CUE4Parse.UE4;
using CUE4Parse.UE4.Assets;
using CUE4Parse.UE4.Assets.Exports;
using CUE4Parse.UE4.Assets.Exports.Engine;
using CUE4Parse.UE4.Assets.Exports.Internationalization;
using CUE4Parse.UE4.Assets.Objects;
using CUE4Parse.UE4.Assets.Objects.Properties;
using CUE4Parse.UE4.Objects.Core.i18N;
using CUE4Parse.UE4.Objects.Engine;
using CUE4Parse.UE4.Objects.UObject;
using CUE4Parse.UE4.Versions;
using FModel.Viewers.Tables;
using Xunit;

namespace FModel.Tests;

/// <summary>Rules for any table, on made-up ones: every kind of value reads as in the editor, all columns are there, and what can't be read says so.</summary>
public class TableRulesTests
{
    private static FPropertyTag Tag(string name, FPropertyTagType value, int index = 0) => new() { Name = new FName(name), Tag = value, ArrayIndex = index };
    private static StructProperty Struct(params FPropertyTag[] members) => new(new FScriptStruct(new FStructFallback(members.ToList())));
    private static FTextHistory Entry(string table, string key)
    {
        var entry = (FTextHistory.StringTableEntry) RuntimeHelpers.GetUninitializedObject(typeof(FTextHistory.StringTableEntry));
        foreach (var (name, value) in new (string, object)[] { ("TableId", new FName(table)), ("Key", key) }) typeof(FTextHistory.StringTableEntry).GetField(name)!.SetValue(entry, value);
        return entry;
    }
    private static readonly TableFormat Format = new(EGame.GAME_UE5_6);

    /// <summary>kind, value, what the cell shows (null: the same), the editor's CSV text</summary>
    public static readonly (string Kind, FPropertyTagType Value, string Shown, string Csv)[] Kinds =
    [
        ("int64", new Int64Property(long.MinValue), null, "-9223372036854775808"),
        ("uint64", new UInt64Property(ulong.MaxValue), null, "18446744073709551615"),
        ("float", new FloatProperty(1650.4578f), "1650.4578", "1650.457764"),
        ("big float", new FloatProperty(16777216f), "16777216.0", "16777216.000000"),
        ("double", new DoubleProperty(-0.123456), "-0.123456", "-0.123456"),
        ("C++ default -5", new IntProperty((int) (long) CppDefaults.Convert(System.Text.Json.JsonDocument.Parse("-5").RootElement, new CUE4Parse.MappingsProvider.PropertyType("IntProperty"), null, 0)), null, "-5"),
        ("byte", new ByteProperty(200), null, "200"),
        ("name None in a struct", Struct(Tag("A", new NameProperty(new FName("None")))), null, "(A=\"\")"),
        ("set", new SetProperty(new UScriptSet([new StrProperty("a"), new StrProperty("b")])), null, "(\"a\",\"b\")"),
        ("map with struct keys", new MapProperty(new UScriptMap(new Dictionary<FPropertyTagType, FPropertyTagType> { [Struct(Tag("A", new IntProperty(1)))] = new IntProperty(2) })), null, "(((A=1), 2))"),
        ("sub path", new SoftObjectProperty(new FSoftObjectPath(new FName("/Game/M.M"), "Level.Lamp")), null, "/Game/M.M:Level.Lamp"),
        ("text", new TextProperty(new FText("ns", "key", "Hello", "Bonjour")), "Bonjour", "NSLOCTEXT(\"ns\", \"key\", \"Hello\")"),
        ("static array in a struct", Struct(Tag("A", new IntProperty(7)), Tag("A", new IntProperty(8), 1)), null, "(A[0]=7,A[1]=8)"),
        ("only element 2 of a static array", Struct(Tag("A", new IntProperty(7), 2)), null, "(A[2]=7)"),
        ("element 0 and 3 as a column", new StructProperty(new FScriptStruct(new FStructFallback([Tag("A", new IntProperty(7)), Tag("A", new IntProperty(8), 3)]))), null, "(A[0]=7,A[3]=8)"),
        ("string table that isn't loaded", new TextProperty(new FText(0, ETextHistoryType.StringTableEntry, Entry("/Game/ST.ST", "Key"))), null, "LOCTABLE(\"/Game/ST.ST\", \"Key\")"),
        ("unbound event", new DelegateProperty(new FScriptDelegate(new FPackageIndex(), new FName("None"))), "None", "(null).None"),
        ("interface", new InterfaceProperty(new FScriptInterface(new FPackageIndex())), null, "None"),
        ("field path", new FieldPathProperty(new FFieldPath { Path = [new FName("Inner"), new FName("Health")] }), null, "Health:Inner"),
    ];
    public static TheoryData<int> Indices => new(Enumerable.Range(0, Kinds.Length));

    [Theory, MemberData(nameof(Indices))]
    public void EveryKind_ReadsLikeInTheEditor(int i)
    {
        var (kind, value, shown, csv) = Kinds[i];
        var cell = new TableValue(value, Format);
        Assert.Equal((kind, shown ?? csv, csv), (kind, cell.Text, cell.ExportText));
        // Its popup has as many rows as the value has elements or members.
        var count = value.GenericValue switch { UScriptSet s => s.Properties.Count, UScriptMap m => m.Properties.Count, _ => 0 };
        if (count > 0) Assert.Equal(count, cell.Details("x").Rows.Count);
    }

    private static TableModel Table(params (string Name, FPropertyTag[] Values)[] rows)
    {
        var table = new UDataTable { Name = "T" };
        typeof(UDataTable).GetProperty("RowMap")!.SetValue(table, rows.ToDictionary(r => new FName(r.Name), r => new FStructFallback(r.Values.ToList())));
        return TableModel.TryCreate(table, EGame.GAME_UE5_6, _ => true);
    }

    [Fact]
    public void ATable_HasAllColumns_AndSortsAndFiltersAnyOfThem()
    {
        var numbers = new[] { -3, 12, -40, 0, 7 };
        var table = Table(numbers.Select((n, i) => ($"R{i}", Enumerable.Range(0, 8).Select(c => Tag($"C{c}", new IntProperty(n + c * 1000))).Concat(i == 1 ? [Tag("Late", new StrProperty("x")), Tag("Two", new IntProperty(5)), Tag("Two", new IntProperty(6), 1)] : []).ToArray())).ToArray());
        Assert.Equal(["C0", "C1", "C2", "C3", "C4", "C5", "C6", "C7", "Late", "Two"], table.Columns);
        Assert.Equal("(5,6)", table.Rows[1][9].Text);
        Assert.Equal(["R2", "R0", "R3", "R4", "R1"], table.Select("", 0, false).Select(r => r.Name));
        Assert.Equal(["R1"], table.Select("7012", null, false).Select(r => r.Name));
        // Rows without a value come after the ones with.
        var mixed = Table(("A", [Tag("N", new IntProperty(1)), Tag("M", new IntProperty(1))]), ("B", [Tag("M", new IntProperty(1))]), ("C", [Tag("N", new IntProperty(-1)), Tag("M", new IntProperty(1))]));
        Assert.Equal(["C", "A", "B"], mixed.Select("", 0, false).Select(r => r.Name));
    }

    /// <summary>Never an empty cell, never an exception.</summary>
    [Theory]
    [InlineData("a property CUE4Parse skipped")]
    [InlineData("a reference that fails")]
    [InlineData("a reference in a struct that fails")]
    [InlineData("a default object that fails")]
    public void WhatCantBeRead_SaysSo(string what)
    {
        var reference = new FPackageIndex(new BrokenPackage(), 1);
        var text = what switch
        {
            "a property CUE4Parse skipped" => Table(("R", [Tag("Map", null)])).Rows[0][0].Text,
            "a reference that fails" => new TableValue(new ObjectProperty(reference), Format).Text,
            "a reference in a struct that fails" => new TableValue(Struct(Tag("A", new ObjectProperty(reference))), Format).Text,
            _ => string.Join("; ", BlueprintMembers.Read(new UBlueprintGeneratedClass { Name = "BP_C", SuperStruct = new FPackageIndex(), ClassDefaultObject = reference }, EGame.GAME_UE5_6, null, _ => false).Problems),
        };
        Assert.Contains("can't be read", text);
    }

    private sealed class BrokenPackage : AbstractUePackage
    {
        public BrokenPackage() : base("Broken", null, null) { }
        public override FPackageFileSummary Summary => throw new InvalidOperationException("broken");
        public override FNameEntrySerialized[] NameMap => [];
        public override int ImportMapLength => 0;
        public override int ExportMapLength => 1;
        public override int GetExportIndex(string name, StringComparison comparisonType = StringComparison.Ordinal) => -1;
        public override ResolvedObject ResolvePackageIndex(FPackageIndex index) => throw new InvalidOperationException("broken");
    }

    [Fact]
    public void StringTable_CsvIsEscaped()
    {
        var strings = (FStringTable) RuntimeHelpers.GetUninitializedObject(typeof(FStringTable));
        strings.TableNamespace = "ns";
        strings.KeysToEntries = new Dictionary<string, string> { ["A"] = "one\n\"two\"", ["B"] = "" };
        var table = new UStringTable { Name = "ST" };
        typeof(UStringTable).GetProperty("StringTable")!.SetValue(table, strings);
        var model = TableModel.TryCreate(table, EGame.GAME_UE5_6, _ => true);
        Assert.Equal(["\"A\",\"one\\n\\\"\"two\\\"\"\"", "\"B\",\"\""], model.Rows.Select(model.ToCsv)); // FStringTable::ExportStrings
    }

    [Fact]
    public void ATableCutShort_SaysSo()
    {
        var table = new UDataTable { Name = "T" };
        Assert.Throws<InvalidOperationException>(() => TableModel.TryCreate(table, EGame.GAME_UE5_6, _ => true)); // no rows at all: the log says why
        typeof(UDataTable).GetProperty("RowMap")!.SetValue(table, new Dictionary<FName, FStructFallback> { [new FName("R")] = new([Tag("A", new IntProperty(1))]) });
        Assert.Null(TableModel.TryCreate(table, EGame.GAME_UE5_6, _ => true).Problem);
        typeof(UObject).GetProperty("ReadError")!.SetValue(table, new InvalidOperationException("no mappings for B"));
        Assert.Equal("only 1 row could be read, then: no mappings for B", TableModel.TryCreate(table, EGame.GAME_UE5_6, _ => true).Problem);
        Assert.Equal("1 value can't be read (Map)", Table(("R", [Tag("Map", null)])).Problem);
    }

    [Fact]
    public void NumbersOf64Bits_SortExactly()
    {
        var table = Table(new[] { long.MaxValue, long.MaxValue - 1, -5, long.MinValue }.Select((n, i) => ($"R{i}", new[] { Tag("N", new Int64Property(n)) })).ToArray());
        Assert.Equal(["R3", "R2", "R1", "R0"], table.Select("", 0, false).Select(r => r.Name));
    }

    /// <summary>A class stores only what it changes, also inside structs, sets and maps. The viewer shows the whole value.</summary>
    [Fact]
    public void StoredDifferences_ArePutOnTopOfTheParents()
    {
        FPropertyTagType Text(string s) => new StrProperty(s);
        SetProperty Set(string[] items, params string[] removed) => new(new UScriptSet(items.Select(Text).ToList()) { RemovedElements = removed.Select(Text).ToList() });
        MapProperty Map((string Key, int Value)[] items, params string[] removed) => new(new UScriptMap(items.ToDictionary(i => Text(i.Key), i => (FPropertyTagType) new IntProperty(i.Value))) { RemovedKeys = removed.Select(Text).ToList() });
        string Whole(object stored, object parent) => Format.Display(StoredDifference.Apply(stored, parent, Format));

        Assert.Equal("(\"a\",\"c\")", Whole(Set([], "b"), Set(["a", "b", "c"])));
        Assert.Equal("(\"a\",\"c\")", Whole(Set([], "b"), new object[] { "a", "b", "c" })); // from a .jmap
        Assert.Equal("()", Whole(Set([], "a"), Set(["a"])));
        Assert.Equal("((\"a\", 5),(\"c\", 3),(\"d\", 4))", Whole(Map([("a", 5), ("d", 4)], "b"), Map([("a", 1), ("b", 2), ("c", 3)])));
        Assert.Equal("(X=1,Y=9,Z=(\"b\"))", Whole(Struct(Tag("Y", new IntProperty(9)), Tag("Z", Set([], "a"))), Struct(Tag("X", new IntProperty(1)), Tag("Y", new IntProperty(2)), Tag("Z", Set(["a", "b"])))));
        Assert.Equal("(A[0]=1,A[1]=9)", Whole(Struct(Tag("A", new IntProperty(9), 1)), Struct(Tag("A", new IntProperty(1)), Tag("A", new IntProperty(2), 1))));
        Assert.Equal("(\"x\")", Whole(new ArrayProperty(new UScriptArray([Text("x")], "StrProperty")), new ArrayProperty(new UScriptArray([Text("y"), Text("z")], "StrProperty")))); // arrays are stored whole
    }
}
