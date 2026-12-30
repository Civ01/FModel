using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using CUE4Parse.UE4;
using CUE4Parse.UE4.Assets.Exports;
using CUE4Parse.UE4.Assets.Exports.Engine;
using CUE4Parse.UE4.Assets.Exports.Internationalization;
using CUE4Parse.UE4.Assets.Objects;
using CUE4Parse.UE4.Objects.Core.i18N;
using CUE4Parse.UE4.Objects.Core.Misc;
using CUE4Parse.UE4.Objects.Engine;
using CUE4Parse.UE4.Objects.UObject;
using CUE4Parse.UE4.Versions;

namespace FModel.Viewers.Tables;

/// <summary>What a cell holds, which decides the button in front of its text.</summary>
public enum TableValueKind
{
    Text,
    /// <summary>An asset or class: can be opened.</summary>
    Reference,
    /// <summary>A struct, array, set or map: has members to look into.</summary>
    Details,
}

/// <summary>One value of a table. Made on demand and not kept: it only points at the parsed property.</summary>
public readonly struct TableValue(object raw, TableFormat format)
{
    private readonly object _value = Read(raw);

    // Looking up what a reference points at can fail.
    private static object Read(object raw)
    {
        try
        {
            return TableFormat.Unwrap(raw);
        }
        catch (Exception e)
        {
            Serilog.Log.Warning(e, "Table: a value can't be read");
            return new UnreadValue(e.Message);
        }
    }

    // What a partial value has can be looked into like a whole one.
    private object Inner => _value is PartialValue part ? TableFormat.Unwrap(part.Stored) : _value;

    public TableValueKind Kind => Inner switch
    {
        TableLink link => link.Load != null ? TableValueKind.Details : CanOpen ? TableValueKind.Reference : TableValueKind.Text,
        TableReference reference => reference.IsNone ? TableValueKind.Text : TableValueKind.Reference,
        StaticArray => TableValueKind.Details,
        UScriptArray array => DetailsIf(array.Properties.Count > 0),
        UScriptSet set => DetailsIf(set.Properties.Count > 0),
        ValueSet set => DetailsIf(set.Items.Length > 0),
        UScriptMap map => DetailsIf(map.Properties.Count > 0),
        Array array => DetailsIf(array.Length > 0),
        FStructFallback fallback => DetailsIf(fallback.Properties.Count > 0),
        JmapMap map => DetailsIf(map.Pairs.Length > 0),
        JmapStruct { Members.Length: > 4 } => TableValueKind.Details,
        FText or FGuid or FDateTime => TableValueKind.Text,
        // Vectors, colors, … are short enough to read as text.
        IUStruct => DetailsIf(TableFormat.Members(Inner).Any(m => TableFormat.Unwrap(m.Value) is TableReference { IsNone: false } or IUStruct and not FText or Array { Length: > 0 })),
        _ => TableValueKind.Text,
    };

    private static TableValueKind DetailsIf(bool condition) => condition ? TableValueKind.Details : TableValueKind.Text;

    /// <summary>What the cell shows.</summary>
    public string Text => format?.Display(_value) ?? "";
    /// <summary>The start of <see cref="Text"/>, without writing out all of a big struct.</summary>
    public string Start(int length) => format?.Display(_value, length) is { } text ? text.Length > length ? text[..length] + "…" : text : "";
    /// <summary>The editor's CSV text.</summary>
    public string ExportText => format?.Export(_value) ?? "";
    /// <summary>Something the cell doesn't show: the internal name of a Blueprint enum's entry.</summary>
    public string Note => _value is EnumValue entry && format.EnumDisplayName(entry) != entry.Entry ? entry.Entry : null;

    public TableReference Reference => ((_value as TableLink)?.Target ?? _value as TableReference) is { IsNone: false } reference ? reference : null;
    public bool CanOpen => Reference is { IsScript: false } reference && format.PackageExists(reference.PackagePath);

    /// <summary>For a DataTableRowHandle: its table and row.</summary>
    public (TableReference Table, string Row)? RowHandle
    {
        get
        {
            if (Inner is not (FStructFallback { Properties.Count: 2 } or JmapStruct { Members.Length: 2 })) return null;
            var members = TableFormat.Members(Inner).ToLookup(m => m.Name, m => new TableValue(m.Value, null)._value);
            return members["DataTable"].FirstOrDefault() is TableReference { IsNone: false } table && members["RowName"].FirstOrDefault() is FName { IsNone: false } row
                ? (table, row.Text) : null;
        }
    }

    /// <summary>For a Blueprint struct or enum type: its name. Then <see cref="Details"/> loads it, so better not on the UI thread.</summary>
    public string TypeName => _value is TableLink { Load: not null } link ? link.Target.ObjectName : null;

    /// <summary>Members of a struct or elements of a container, as a table with one value column. For a type: its layout.</summary>
    public TableModel Details(string name)
    {
        if (_value is TableLink { Load: { } load }) return load();
        var value = Inner;
        var f = format;
        TableRow Row(string key, object item) => new(key, [new TableValue(item, f)]);
        var (header, rows) = value switch
        {
            StaticArray array => ("Index", array.Values.Select((item, i) => Row($"[{array.Indices[i]}]", item)).ToList()),
            UScriptArray array => ("Index", List(array.Properties)),
            UScriptSet set => ("Index", List(set.Properties)),
            ValueSet set => ("Index", List(set.Items)),
            Array array => ("Index", List(array.Cast<object>())),
            UScriptMap map => ("Key", map.Properties.Select(p => Row(f.Display(p.Key), p.Value)).ToList()),
            JmapMap map => ("Key", map.Pairs.Select(p => Row(f.Display(p.Key), p.Value)).ToList()),
            IUStruct => ("Member", TableFormat.Members(value).Select(m => Row(m.Name, m.Value)).ToList()),
            _ => ("Value", [Row("", value)]),
        };
        return new TableModel(name, null, header, ["Value"], rows, f);

        List<TableRow> List(IEnumerable<object> items) => items.Select((item, i) => Row($"[{i}]", item)).ToList();
    }

    /// <summary>Numbers sort as numbers, everything else as shown.</summary>
    internal (double? Number, decimal Whole, string Text) SortKey => _value switch
    {
        bool b => (null, 0, b ? "True" : "False"),
        // Those of 64 bits don't fit into a double.
        long or ulong => (((IConvertible) _value).ToDouble(CultureInfo.InvariantCulture), ((IConvertible) _value).ToDecimal(CultureInfo.InvariantCulture), null),
        IConvertible number and not (string or char) => (number.ToDouble(CultureInfo.InvariantCulture), 0, null),
        _ => (null, 0, Text),
    };
}

/// <summary>A row: its name and either the parsed row struct or ready values.</summary>
public sealed class TableRow
{
    private readonly FStructFallback _data;
    private readonly TableValue[] _values;
    private readonly TableModel _model;

    public string Name { get; }
    /// <summary>How far to indent the name, for rows that form a tree.</summary>
    public int Depth { get; init; }
    /// <summary>Drawn fainter: a member that's only inherited.</summary>
    public bool IsFaint { get; init; }
    /// <summary>Its name has a color of its own: the component that is the actor's root.</summary>
    public bool IsRoot { get; init; }
    /// <summary>The member's own name, if <see cref="Name"/> says more: "Mesh" for "Mesh (CharacterMesh0)".</summary>
    public string Member { get => field ?? Name; init; }

    public TableRow(string name, TableValue[] values)
    {
        Name = name;
        _values = values;
    }

    internal TableRow(string name, FStructFallback data, TableModel model)
    {
        Name = name;
        _data = data;
        _model = model;
    }

    /// <summary>Only for rows made of ready values.</summary>
    internal TableValue[] Values => _values;

    public TableValue this[int column] => _values != null
        ? column < _values.Length ? _values[column] : default
        : _model.Find(_data, column);
}

/// <summary>A string table, data table, or the inside of a struct or container, as columns and rows.</summary>
public sealed class TableModel
{
    private readonly TableFormat _format;
    private readonly string[] _properties; // full property names behind the columns of a data table

    public string Name { get; }
    /// <summary>"Data table · BP_Row", for the toolbar.</summary>
    public string Description { get; }
    /// <summary>Title of the first column, which holds the row names.</summary>
    public string NameHeader { get; }
    public IReadOnlyList<string> Columns { get; }
    public IReadOnlyList<TableRow> Rows { get; private set; }
    /// <summary>Rows have an editor CSV form (not the inside of a struct).</summary>
    public bool HasCsv { get; private init; }
    private bool IsStringTable { get; init; }
    /// <summary>What couldn't be read, or null: the table shows the rest.</summary>
    public string Problem { get; internal init; }

    internal TableModel(string name, string description, string nameHeader, IReadOnlyList<string> columns, IReadOnlyList<TableRow> rows, TableFormat format, string[] properties = null)
    {
        (Name, Description, NameHeader, Columns, Rows, _format, _properties) = (name, description, nameHeader, columns, rows, format, properties);
    }

    /// <summary>The table in an export, or null if it isn't one (or couldn't be read). May load the enums its row struct uses.</summary>
    public static TableModel TryCreate(UObject export, EGame game, Func<string, bool> packageExists) => export switch
    {
        UStringTable { StringTable.KeysToEntries: not null } table => FromStringTable(table, new TableFormat(game)),
        UDataTable { RowMap: not null } table => FromDataTable(table, new TableFormat(game) { PackageExists = packageExists }),
        UStringTable or UDataTable => throw new InvalidOperationException(export.ReadError?.GetBaseException().Message.Split('\n')[0].Trim() ?? "the type of its rows is unknown"),
        _ => null,
    };

    private static string ReadProblem(UObject table, int rows) => table.ReadError is { } error
        ? $"only {rows} {(rows == 1 ? "row" : "rows")} could be read, then: {error.GetBaseException().Message.Split('\n')[0].Trim()}" : null;

    private static TableModel FromStringTable(UStringTable table, TableFormat format)
    {
        var strings = table.StringTable;
        var extra = strings.KeysToMetaData?.Values.SelectMany(m => m.Keys).Select(k => k.Text).Distinct().ToArray() ?? [];
        var rows = strings.KeysToEntries.Select(entry =>
        {
            Dictionary<FName, string> notes = null;
            strings.KeysToMetaData?.TryGetValue(entry.Key, out notes);
            var values = new TableValue[1 + extra.Length];
            values[0] = new TableValue(entry.Value, format);
            for (var i = 0; i < extra.Length; i++)
                values[i + 1] = new TableValue(notes?.FirstOrDefault(n => n.Key.Text == extra[i]).Value ?? "", format);
            return new TableRow(entry.Key, values);
        }).ToList();
        return new TableModel(table.Name, $"String table · {strings.TableNamespace}", "Key", ["Source String", ..extra], rows, format)
            { HasCsv = true, IsStringTable = true, Problem = ReadProblem(table, rows.Count) };
    }

    private static TableModel FromDataTable(UDataTable table, TableFormat format)
    {
        // All rows normally have the same properties, but tagged ones may leave some out.
        var properties = new List<string>();
        var known = new HashSet<string>();
        foreach (var row in table.RowMap.Values)
        {
            var at = 0;
            foreach (var property in row.Properties)
            {
                var name = property.Name.Text;
                if (known.Add(name)) properties.Insert(at, name);
                var index = at < properties.Count && properties[at] == name ? at : properties.IndexOf(name);
                at = index + 1;
            }
        }
        var columns = properties.Select(TableFormat.MemberName).ToArray();
        var kind = table is UCompositeDataTable ? "Composite data table" : "Data table";
        var model = new TableModel(table.Name, $"{kind} · {table.RowStructName}", "Row Name", columns, null, format, properties.ToArray())
        {
            HasCsv = true,
            Problem = ReadProblem(table, table.RowMap.Count) ?? (table.RowMap.Values.SelectMany(r => r.Properties).Where(p => p.Tag == null).ToList() is { Count: > 0 } unread
                ? $"{unread.Count} {(unread.Count == 1 ? "value" : "values")} can't be read ({string.Join(", ", unread.Select(p => p.Name.Text).Distinct().Take(5))})" : null),
        };
        model.Rows = table.RowMap.Select(r => new TableRow(r.Key.Text, r.Value, model)).ToList();
        try
        {
            if (table.GetOrDefault<FPackageIndex>("RowStruct") is { IsNull: false } index && index.TryLoad<UUserDefinedStruct>(out var type)) ReadEnumNames(type, format);
        }
        catch (Exception e)
        {
            Serilog.Log.Warning(e, "Table: couldn't read the row struct of {Table}", table.Name);
        }
        return model;
    }

    /// <summary>
    /// Collects the display names of a Blueprint enum, or of those a Blueprint struct or class uses, also in nested structs. Only those
    /// structs can use them, and only there does the property say which enum it is. Best effort: without them the internal names show.
    /// </summary>
    internal static void ReadEnumNames(UObject root, TableFormat format)
    {
        var seen = new HashSet<UStruct>();
        var queue = new Queue<UStruct>();
        void Add(FPackageIndex index)
        {
            if (index is { IsNull: false } && index.TryLoad<UUserDefinedStruct>(out var type) && seen.Add(type)) queue.Enqueue(type);
        }

        try
        {
            if (root is UUserDefinedEnum single) AddNames(single.Name, single);
            if (root is UStruct first && seen.Add(first)) queue.Enqueue(first);
            while (queue.TryDequeue(out var type))
                foreach (var field in type.ChildProperties ?? [])
                    Visit(field);
        }
        catch (Exception e)
        {
            Serilog.Log.Warning(e, "Table: couldn't read the enums of {Type}", root.Name);
        }

        void Visit(FField field)
        {
            switch (field)
            {
                case FStructProperty property: Add(property.Struct); break;
                case FEnumProperty property: ReadEnum(property.Enum); break;
                case FByteProperty property: ReadEnum(property.Enum); break;
                case FArrayProperty property: Visit(property.Inner); break;
                case FSetProperty property: Visit(property.ElementProp); break;
                case FMapProperty property:
                    Visit(property.KeyProp);
                    Visit(property.ValueProp);
                    break;
            }
        }

        void ReadEnum(FPackageIndex index)
        {
            if (index is not { IsNull: false } || format.EnumDisplayNames.ContainsKey(index.Name) || !index.TryLoad<UUserDefinedEnum>(out var type)) return;
            AddNames(index.Name, type);
        }

        void AddNames(string name, UUserDefinedEnum type)
        {
            var names = new Dictionary<string, string>();
            if (type.GetOrDefault<UScriptMap>("DisplayNameMap") is { } map)
                foreach (var (key, value) in map.Properties)
                    if (key.GenericValue is FName entry && value?.GenericValue is FText text) names[entry.Text] = text.Text;
            format.EnumDisplayNames[name] = names;
        }
    }

    internal TableValue Find(FStructFallback row, int column)
    {
        var name = _properties[column];
        var properties = row.Properties;
        // Usually at the column's own position.
        var at = column < properties.Count && properties[column].Name.Text == name ? column : properties.FindIndex(p => p.Name.Text == name);
        return at < 0 ? default : new TableValue(TableFormat.ValueAt(properties, ref at), _format);
    }

    // ---- CSV ----

    /// <summary>The first line of the editor's CSV export.</summary>
    public string CsvHeader => IsStringTable ? string.Join(",", ["Key", "SourceString", ..Columns.Skip(1)]) : string.Join(",", ["---", ..Columns]);

    /// <summary>A row as the editor's CSV export writes it.</summary>
    public string ToCsv(TableRow row)
    {
        var sb = new StringBuilder();
        if (IsStringTable) sb.Append(Quoted(TableFormat.Escape(row.Name)));
        else sb.Append(row.Name);
        for (var i = 0; i < Columns.Count; i++)
        {
            var text = row[i].ExportText;
            sb.Append(',').Append(Quoted(IsStringTable && i == 0 ? TableFormat.Escape(text) : text));
        }
        return sb.ToString();

        static string Quoted(string text) => $"\"{text.Replace("\"", "\"\"")}\"";
    }

    // ---- sorting and filtering ----

    /// <summary>
    /// The rows whose name or shown text contains <paramref name="filter"/>, sorted by a column (-1 = the row name) or, without one,
    /// in the table's own order.
    /// </summary>
    public IReadOnlyList<TableRow> Select(string filter, int? sortColumn, bool descending, System.Threading.CancellationToken token = default)
    {
        IEnumerable<TableRow> rows = Rows;
        if (!string.IsNullOrWhiteSpace(filter))
        {
            var term = filter.Trim();
            rows = rows.Where(row =>
            {
                token.ThrowIfCancellationRequested();
                if (row.Name.Contains(term, StringComparison.OrdinalIgnoreCase)) return true;
                for (var i = 0; i < Columns.Count; i++)
                    if (row[i].Text.Contains(term, StringComparison.OrdinalIgnoreCase)) return true;
                return false;
            });
        }
        if (sortColumn is not { } column) return rows as IReadOnlyList<TableRow> ?? rows.ToList();

        var keyed = rows.Select(row =>
        {
            token.ThrowIfCancellationRequested();
            return (Row: row, Key: column < 0 ? (null, 0, row.Name) : row[column].SortKey);
        }).ToList();
        var order = descending ? keyed.OrderByDescending(x => x.Key, KeyComparer.Instance) : keyed.OrderBy(x => x.Key, KeyComparer.Instance);
        return order.Select(x => x.Row).ToList(); // both are stable
    }

    /// <summary>Numbers first, then text; digits inside text compare as numbers ("Row_2" before "Row_10").</summary>
    private sealed class KeyComparer : IComparer<(double? Number, decimal Whole, string Text)>
    {
        public static readonly KeyComparer Instance = new();

        public int Compare((double? Number, decimal Whole, string Text) a, (double? Number, decimal Whole, string Text) b)
        {
            if (a.Number is { } x && b.Number is { } y) return x != y ? x.CompareTo(y) : a.Whole.CompareTo(b.Whole);
            if (a.Number != null || b.Number != null) return a.Number != null ? -1 : 1;
            return Natural(a.Text ?? "", b.Text ?? "");
        }

        private static int Natural(string a, string b)
        {
            int i = 0, j = 0;
            while (i < a.Length && j < b.Length)
            {
                if (char.IsAsciiDigit(a[i]) && char.IsAsciiDigit(b[j]))
                {
                    var (startA, startB) = (i, j);
                    while (i < a.Length && char.IsAsciiDigit(a[i])) i++;
                    while (j < b.Length && char.IsAsciiDigit(b[j])) j++;
                    var x = a.AsSpan(startA, i - startA).TrimStart('0');
                    var y = b.AsSpan(startB, j - startB).TrimStart('0');
                    var digits = x.Length != y.Length ? x.Length.CompareTo(y.Length) : x.SequenceCompareTo(y);
                    if (digits != 0) return digits;
                    continue;
                }
                var c = char.ToUpperInvariant(a[i]).CompareTo(char.ToUpperInvariant(b[j]));
                if (c != 0) return c;
                i++;
                j++;
            }
            return (a.Length - i).CompareTo(b.Length - j);
        }
    }
}
