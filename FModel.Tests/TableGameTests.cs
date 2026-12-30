using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using CUE4Parse.Encryption.Aes;
using CUE4Parse.FileProvider;
using CUE4Parse.MappingsProvider.Jmap;
using CUE4Parse.UE4;
using CUE4Parse.UE4.Assets.Exports;
using CUE4Parse.UE4.Assets.Exports.Engine;
using CUE4Parse.UE4.Assets.Exports.Internationalization;
using CUE4Parse.UE4.Assets.Objects;
using CUE4Parse.UE4.Assets.Objects.Properties;
using CUE4Parse.UE4.Objects.Core.Misc;
using CUE4Parse.UE4.Objects.Engine;
using CUE4Parse.UE4.Objects.UObject;
using CUE4Parse.UE4.Versions;
using FModel.Viewers.Tables;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using Xunit;

namespace FModel.Tests;

/// <summary>
/// Opt-in, with the variables of <see cref="BlueprintGraphGameTests"/>: every table, struct, enum and Blueprint of a game, compared with the JSON
/// FModel shows for it. Everything that's in the asset has to be in the viewer.
/// </summary>
public class TableGameTests(ITestOutputHelper output)
{
    private readonly Dictionary<string, (int Count, string First)> _problems = [];
    private readonly Dictionary<string, Dictionary<string, string>> _enums = new(StringComparer.OrdinalIgnoreCase); // enum → entry → name in the editor
    private int _values, _unread;
    private void Problem(string rule, string where) => _problems[rule] = _problems.TryGetValue(rule, out var p) ? (p.Count + 1, p.First) : (1, where.Length > 400 ? where[..400] : where);
    private static JToken Json(object value) => JToken.Parse(JsonConvert.SerializeObject(value));

    [Fact]
    public void EverythingInTheAsset_IsInTheViewer()
    {
        if (Environment.GetEnvironmentVariable("BPGRAPH_PAKS") is not { Length: > 0 } paks) { Assert.Skip("Set BPGRAPH_PAKS."); return; }
        var game = Enum.Parse<EGame>(Environment.GetEnvironmentVariable("BPGRAPH_GAME") ?? "GAME_UE5_6");
        var provider = new DefaultFileProvider(paks, SearchOption.AllDirectories, new VersionContainer(game));
        if (Environment.GetEnvironmentVariable("BPGRAPH_JMAP") is { Length: > 0 } jmap && jmap != "none") provider.MappingsContainer = new JmapTypeMappingsProvider(jmap);
        provider.Initialize();
        provider.SubmitKey(new FGuid(), new FAesKey(Environment.GetEnvironmentVariable("BPGRAPH_AES") is { Length: > 0 } aes ? aes : "0x" + new string('0', 64)));
        provider.Mount();
        provider.PostMount();
        bool Exists(string path) => provider.TryGetGameFile(path, out _);

        var (tables, blueprints) = (0, 0);
        foreach (var type in Exports("UserDefinedEnum").OfType<UUserDefinedEnum>())
            _enums[type.Name] = type.GetOrDefault<UScriptMap>("DisplayNameMap")?.Properties.ToDictionary(p => p.Key.GenericValue.ToString(), p => p.Value.GenericValue.ToString()) ?? [];
        foreach (var export in Exports("DataTable", "CompositeDataTable", "StringTable", "UserDefinedStruct", "UserDefinedEnum", "BlueprintGeneratedClass"))
        {
            if (export is UBlueprintGeneratedClass blueprint)
            {
                blueprints++;
                Members(blueprint, BlueprintMembers.Read(blueprint, game, provider.MappingsForGame, Exists));
                continue;
            }
            tables++;
            if (TableModel.TryCreate(export, game, Exists) is { } table) Table(export, table);
            else if (TypeLayout.TryCreate(export, game, Exists) is { } layout) Layout(export, layout, game, Exists);
            else Problem("no viewer", export.Name);
        }

        // By class, not by file name, and one at a time: a game doesn't fit into memory.
        IEnumerable<UObject> Exports(params string[] kinds)
        {
            foreach (var file in provider.Files.Values.Where(f => f.Extension is "uasset" or "umap").OrderBy(f => f.Path))
            {
                if (!provider.TryLoadPackage(file, out var package)) { Problem("package doesn't load", file.Path); continue; }
                for (var i = 0; i < package.ExportMapLength; i++)
                {
                    var export = new FPackageIndex(package, i + 1).ResolvedObject;
                    if (export?.Class?.Name.Text is not { } kind || !kinds.Any(k => k == kind || k == "BlueprintGeneratedClass" && kind.EndsWith(k))) continue;
                    UObject loaded = null;
                    try { loaded = export.Load(); }
                    catch (Exception e) { Problem("asset can't be read", $"{file.Path}: {e.GetBaseException().Message.Split('\n')[0]}"); }
                    if (loaded?.ReadError is { } error) Problem("asset read only in part", $"{file.Path}: {error.GetBaseException().Message.Split('\n')[0]}");
                    if (loaded != null) yield return loaded;
                }
            }
        }
        output.WriteLine($"viewer: {tables} tables, structs and enums, {blueprints} Blueprints, {_values:N0} values; {_unread} that CUE4Parse can't read; {_problems.Values.Sum(p => p.Count)} problems");
        foreach (var (rule, p) in _problems.OrderBy(p => p.Key)) output.WriteLine($"  WRONG {p.Count}x {rule}: {p.First}");
        Assert.True(blueprints > 0);
        Assert.Empty(_problems);
    }

    // ---- the rules ----

    private void Table(UObject export, TableModel table)
    {
        if (export is UStringTable strings)
        {
            Same("rows of a string table", table.Name, strings.StringTable.KeysToEntries.Select(e => e.Key + "=" + e.Value), table.Rows.Select(r => r.Name + "=" + r[0].Text));
            foreach (var row in table.Rows) Same("CSV of a string table reads back", table.Name, [row.Name, row[0].Text], Unescaped(Split(table.ToCsv(row)).Take(2)));
        }
        else
        {
            var json = (JObject) Json(((UDataTable) export).RowMap);
            Same("rows", table.Name, json.Properties().Select(p => p.Name), table.Rows.Select(r => r.Name));
            foreach (var (row, data) in table.Rows.Zip(json.Properties()))
            {
                var members = ((JObject) data.Value).Properties().GroupBy(p => TableFormat.MemberName(Bare(p.Name))).ToList();
                foreach (var member in members)
                    if (table.Columns.ToList().IndexOf(member.Key) is >= 0 and var column) Value(row[column], member, $"{table.Name}.{row.Name}.{member.Key}");
                    else Problem("no column", $"{table.Name}.{member.Key}");
                Same("CSV has the cells", table.Name, Enumerable.Range(0, table.Columns.Count).Select(i => row[i].ExportText).Prepend(row.Name), Split(table.ToCsv(row)));
            }
        }
        SortAndFilter(table);
    }

    private void Layout(UObject export, TableModel layout, EGame game, Func<string, bool> exists)
    {
        if (export is UUserDefinedEnum type)
        {
            Same("entries", layout.Name, type.Names.SkipLast(1).Select(n => $"{Display(n.Item1.Text)}={n.Item2}"), layout.Rows.Select(r => $"{r.Name}={r[0].Text}"));
            return;
        }
        var members = ((UUserDefinedStruct) export).ChildProperties;
        Same("members of a struct", layout.Name, members.Select(m => TableFormat.MemberName(m.Name.Text)), layout.Rows.Select(r => r.Name));
        var defaults = ((JObject) Json(new FStructFallback(((UUserDefinedStruct) export).DefaultProperties ?? []))).Properties().GroupBy(p => TableFormat.MemberName(Bare(p.Name))).ToDictionary(g => g.Key);
        foreach (var (member, row) in members.Zip(layout.Rows))
        {
            if (row[0].Text == "") Problem("member without type", $"{layout.Name}.{row.Name}");
            if (defaults.TryGetValue(row.Name, out var stored)) Value(row[1], stored, $"{layout.Name}.{row.Name}");
            // A Blueprint type opens as its own layout.
            if (TypeLayout.Describe((FProperty) member).Type is { IsNull: false } index && index.TryLoad(out var inner) && TypeLayout.TryCreate(inner, game, exists) is { } own && exists(TableReference.To(index).PackagePath))
                Same("layout of a member's type", $"{layout.Name}.{row.Name}", own.Rows.Select(r => r.Name), row[0].Kind == TableValueKind.Details ? row[0].Details("x").Rows.Select(r => r.Name) : []);
        }
    }

    private void Members(UBlueprintGeneratedClass type, BlueprintMembers members)
    {
        // Reported, and the cell says so too.
        foreach (var problem in members.Problems.Where(p => !p.Contains("Property) in"))) Problem("member list incomplete", $"{type.Name}: {problem}");
        var lists = members.Lists.ToDictionary(l => l.Kind, l => l.Table);
        var own = (type.ChildProperties ?? []).OfType<FProperty>().Select(p => p.Name.Text).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var nodes = ((type.SimpleConstructionScript?.Load() as USimpleConstructionScript)?.AllNodes ?? []).Select(n => n.Load() as USCS_Node).Where(n => n != null).ToList();
        var parentOf = nodes.SelectMany(n => n.ChildNodes.Select(c => (Child: c.Name, Parent: n.InternalVariableName.Text))).ToLookup(c => c.Child, c => c.Parent);
        var components = lists[BlueprintMemberKind.Components].Rows.ToLookup(r => r.Name, StringComparer.OrdinalIgnoreCase);
        foreach (var node in nodes)
            if (components[node.InternalVariableName.Text].Count() != 1) Problem("component not listed once", $"{type.Name}.{node.InternalVariableName.Text}");
            else if (parentOf[node.Name].FirstOrDefault() is { } parent && !components[node.InternalVariableName.Text].First()[1].Text.StartsWith(parent)) Problem("component without its parent", $"{type.Name}.{node.InternalVariableName.Text} in {parent}");

        var defaults = type.ClassDefaultObject?.Load();
        var parents = new List<JObject>();
        var above = new List<UObject>();
        for (var index = type.SuperStruct; index is { IsNull: false } && index.TryLoad<UBlueprintGeneratedClass>(out var parent); index = parent.SuperStruct)
        {
            above.Add(parent.ClassDefaultObject?.Load());
            parents.Add((JObject) Json(new FStructFallback(above[^1]?.Properties ?? [])));
        }
        if (defaults?.SerializedSparseClassData is { } sparse)
            Same("sparse class data", type.Name, TableFormat.Group(sparse.Properties).Select(p => TableFormat.MemberName(p.Name)), (lists.GetValueOrDefault(BlueprintMemberKind.Generated)?.Rows ?? []).Where(r => r[2].Text == "Sparse Class Data").Select(r => r.Name));
        foreach (var group in ((JObject) Json(new FStructFallback(defaults?.Properties ?? []))).Properties().GroupBy(p => Bare(p.Name)))
        {
            var (name, where) = (TableFormat.MemberName(group.Key), $"{type.Name}.{group.Key}");
            if (components.Contains(name) && own.Contains(group.Key)) continue;
            if (defaults.Properties.First(p => p.Name.Text == group.Key).Tag?.GenericValue is FPackageIndex { IsExport: true }) continue; // objects inside: what's in them is shown
            var isOwn = own.Contains(group.Key);
            var rows = (isOwn ? members.Lists.Where(l => l.Kind is BlueprintMemberKind.Variables or BlueprintMemberKind.Generated).SelectMany(l => l.Table.Rows) : lists[BlueprintMemberKind.Inherited].Rows)
                .Where(r => r.Name.Equals(name, StringComparison.OrdinalIgnoreCase) && (!isOwn || r[2].Text != "Sparse Class Data")).ToList();
            if (rows.Count != 1) { Problem("value not listed once", $"{where}: {rows.Count}"); continue; }
            Value(rows[0][isOwn ? 1 : 0], group, where);
            if (!isOwn && parents.Select(p => p.Properties().Where(x => Bare(x.Name) == group.Key).ToList()).FirstOrDefault(p => p.Count > 0) is { } before) Value(rows[0][1], before, where + " (parent)");
            // Only the difference is stored: the rest of the parent's struct, set or map has to be there too.
            if (!isOwn && Parts(defaults).Names is { } mine && above.Select(Parts).FirstOrDefault(p => p.Names != null).Names is { } theirs)
                foreach (var part in theirs.Except(mine).Except(Parts(defaults).Removed ?? []))
                    if (!rows[0][0].Text.Contains(part)) Problem("parent's part of a value lost", $"{where}: {part}");

            (List<string> Names, List<string> Removed) Parts(UObject owner) => TableFormat.Unwrap(owner?.Properties.FirstOrDefault(p => p.Name.Text == group.Key)?.Tag) switch
            {
                FStructFallback data => (data.Properties.Select(p => TableFormat.MemberName(p.Name.Text)).ToList(), null),
                UScriptSet set => (Shown(set.Properties), Shown(set.RemovedElements)),
                UScriptMap map => (Shown(map.Properties.Keys), Shown(map.RemovedKeys)),
                _ => default,
            };
            static List<string> Shown(IEnumerable<FPropertyTagType> items) => items?.Select(i => new TableFormat(EGame.GAME_UE5_6).Display(i)).ToList();
        }
    }

    /// <summary>Everything the JSON says about a value is in the cell and, if it has one, in its popup.</summary>
    private void Value(TableValue cell, IEnumerable<JProperty> json, string where)
    {
        var text = cell.Text;
        _values++;
        if (text.StartsWith("(can't be read") && json.All(p => p.Value.Type == JTokenType.Null))
        {
            _unread++;
            return;
        }
        if (text.Contains("can't be read") || text.Contains("CUE4Parse.") || json.Any(p => p.Value.Type == JTokenType.Null) && text == "") Problem("unreadable value", $"{where}: {text}");
        foreach (var property in json)
        {
            var leaves = Leaves(property.Value).ToList();
            Check(text, leaves, "value not in the cell");
            if (cell.Kind == TableValueKind.Details)
                Check(string.Join("\n", cell.Details("x").Rows.Select(r => r.Name + " " + r[0].Text)), leaves, "value not in the popup");
            var at = Bare(property.Name) == property.Name ? 0 : property.Name.LastIndexOf('[');
            if (at > 0 && !text.Contains(property.Name[at..])) Problem("array index lost", $"{where}: {property.Name}");
            foreach (var handle in property.Value is JObject o ? new[] { o } : [])
                if (handle.Count == 2 && handle["DataTable"] is JObject { } table && handle["RowName"] is { } row && (string) row != "None" && cell.RowHandle?.Row != (string) row) Problem("row handle", where);
        }
        void Check(string shown, List<string[]> leaves, string rule)
        {
            if (leaves.Find(l => !l.Any(w => shown.Contains(w, StringComparison.Ordinal))) is { } lost) Problem(rule, $"{where}: {lost[0]} | {(shown.Length > 200 ? shown[..200] : shown)}");
        }
    }

    /// <summary>Texts of which one has to be there, per value and member name.</summary>
    private IEnumerable<string[]> Leaves(JToken token)
    {
        switch (token)
        {
            case JObject o when o["ObjectName"] != null && o["ObjectPath"] != null: return [[((string) o["ObjectName"]).Split('\'')[^2].Split('.', ':')[^1]]];
            case JObject o when o["AssetPathName"] != null: return new[] { (string) o["AssetPathName"], (string) o["SubPathString"] }.Where(s => s is not (null or "" or "None")).Select(s => new[] { s });
            case JObject o when o["LocalizedString"] != null || o["CultureInvariantString"] != null || o["SourceString"] != null: return ((string) (o["LocalizedString"] ?? o["CultureInvariantString"] ?? o["SourceString"])) is { Length: > 0 } s ? [[s, TableFormat.Escape(s)]] : [];
            case JObject o when o["Path"] is JArray path && o.ContainsKey("ResolvedOwner"): return path.Count == 0 ? [] : [[(string) path[0]], .. Leaves(o["ResolvedOwner"])];
            case JObject { Count: 1 } o when o["Ticks"] is { } ticks: return [[new DateTime((long) ticks).ToString("yyyy.MM.dd-HH.mm.ss", CultureInfo.InvariantCulture)]];
            // Computed by the JSON, not in the asset: the color's hex code and what quaternions add.
            case JObject o: return o.Properties().Where(p => p.Name is not ("Hex" or "bCooked" or "IsNormalized" or "Size" or "SizeSquared" or "InvocationList" or "Object" or "FunctionName")).SelectMany(p => Leaves(p.Value).Prepend([TableFormat.MemberName(Bare(p.Name))]));
            case JArray { Count: > 0 } a when a[0] is JObject { Count: 2 } first && first["Key"] != null && first["Value"] != null:
                return a.SelectMany(p => (p["Key"] is JValue { Type: JTokenType.String } key ? (string) key is "None" or "" ? [] : [Text((string) key).Append(((string) key).Split('\'').LastOrDefault(x => x.Length > 0)!.Split('.')[^1]).ToArray()] : Leaves(p["Key"])).Concat(Leaves(p["Value"])));
            case JArray a: return a.SelectMany(Leaves);
            case JValue { Type: JTokenType.Null }: return [];
            case JValue { Type: JTokenType.Boolean } b: return [[(bool) b ? "True" : "False", (bool) b ? "1" : "0"]];
            case JValue { Type: JTokenType.Float } f:
                var number = (double) f;
                return [[((decimal) Math.Clamp(number, -1e27, 1e27)).ToString("0.0#####", CultureInfo.InvariantCulture), Math.Abs(number) is >= 1e15 or < 1e-6 ? ((float) number).ToString(CultureInfo.InvariantCulture) : "\0", Math.Abs(number) is >= 1e15 or < 1e-6 ? number.ToString(CultureInfo.InvariantCulture) : "\0", number == 0 ? "0.0" : "\0"]];
            case JValue { Type: JTokenType.String } v: return (string) v is "" or "None" ? [] : Guid.TryParse(((string) v).Replace("-", ""), out _) ? [[((string) v).Replace("-", "")]] : [Text((string) v)];
            default: return [[token.ToString()]];
        }
    }
    /// <summary>The JSON calls later elements of a static array "Name[2]".</summary>
    private static string Bare(string name) => System.Text.RegularExpressions.Regex.Replace(name, @"\[\d+\]$", "");
    private string[] Text(string s) => [s, TableFormat.Escape(s), Display(s)];
    private string Display(string entry)
    {
        var at = entry.LastIndexOf("::", StringComparison.Ordinal);
        if (at < 0) return entry;
        return _enums.TryGetValue(entry[..at], out var names) && names.TryGetValue(entry[(at + 2)..], out var name) && name.Length > 0 ? name : entry[(at + 2)..];
    }

    /// <summary>Sorting keeps all rows and orders them; every row is found by what any of its cells shows.</summary>
    private void SortAndFilter(TableModel table)
    {
        for (var c = 0; c < table.Columns.Count; c++)
        {
            var sorted = table.Select(null, c, false);
            if (sorted.Count != table.Rows.Count || sorted.Except(table.Rows).Any()) Problem("sorting loses rows", table.Name);
            var numbers = sorted.Select(r => decimal.TryParse(r[c].Text, NumberStyles.Float, CultureInfo.InvariantCulture, out var n) ? n : (decimal?) null).ToList();
            if (numbers.Count(n => n != null) == sorted.Count && !numbers.SequenceEqual(numbers.Order())) Problem("numbers out of order", $"{table.Name}.{table.Columns[c]}");
            var row = table.Rows.FirstOrDefault(r => !string.IsNullOrWhiteSpace(r[c].Text) && r[c].Text.Length < 100);
            if (row != null && !table.Select(row[c].Text, null, false).Contains(row)) Problem("filter misses a row", $"{table.Name}.{table.Columns[c]}");
        }
    }

    private void Same(string rule, string where, IEnumerable<string> expected, IEnumerable<string> shown)
    {
        var (a, b) = (expected.ToList(), shown.ToList());
        if (!a.SequenceEqual(b)) Problem(rule, $"{where}: {a.Except(b).FirstOrDefault() ?? "order or number"}");
    }

    private static List<string> Split(string line) // of a CSV
    {
        var (cells, cell, quoted) = (new List<string>(), new System.Text.StringBuilder(), false);
        for (var i = 0; i < line.Length; i++)
            if (line[i] == '"' && quoted && i + 1 < line.Length && line[i + 1] == '"') { cell.Append('"'); i++; }
            else if (line[i] == '"') quoted = !quoted;
            else if (line[i] == ',' && !quoted) { cells.Add(cell.ToString()); cell.Clear(); }
            else cell.Append(line[i]);
        return [.. cells, cell.ToString()];
    }
    private static IEnumerable<string> Unescaped(IEnumerable<string> cells) => cells.Select(c => System.Text.RegularExpressions.Regex.Replace(c, @"\\(.)", m => m.Groups[1].Value switch { "n" => "\n", "r" => "\r", "t" => "\t", var x => x }));
}
