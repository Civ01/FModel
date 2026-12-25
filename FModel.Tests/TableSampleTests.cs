using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using CUE4Parse.Encryption.Aes;
using CUE4Parse.FileProvider;
using CUE4Parse.MappingsProvider.Jmap;
using CUE4Parse.UE4.Objects.Core.Misc;
using CUE4Parse.UE4.Versions;
using FModel.Viewers.Tables;
using Xunit;

namespace FModel.Tests;

/// <summary>
/// Opt-in: reads the user's cooked data and string tables, builds everything the viewer shows, and compares the CSV of
/// DT_With_Struct with the editor's own export (DT_with_struct.csv, from 4.27). Writes TestResults/tables/&lt;version&gt;.txt.
/// </summary>
public class TableSampleTests(ITestOutputHelper output)
{
    [Fact]
    public void Tables_ReadAndMatchTheEditorsCsv()
    {
        var root = Environment.GetEnvironmentVariable("BPSAMPLES");
        if (string.IsNullOrEmpty(root)) Assert.Skip("Set BPSAMPLES, BPSAMPLES_VERSION and BPSAMPLES_JMAP.");
        var version = Environment.GetEnvironmentVariable("BPSAMPLES_VERSION") ?? "4.27";
        var game = Enum.Parse<EGame>("GAME_UE" + version.Replace('.', '_'));

        var provider = new DefaultFileProvider(Path.Combine(root, version, "Paks"), SearchOption.TopDirectoryOnly, new VersionContainer(game));
        provider.MappingsContainer = new JmapTypeMappingsProvider(Environment.GetEnvironmentVariable("BPSAMPLES_JMAP"));
        provider.Initialize();
        provider.SubmitKey(new FGuid(), new FAesKey(new byte[32]));
        provider.Mount();

        var report = new StringBuilder();
        TableModel sample = null;
        foreach (var file in provider.Files.Values.Where(f => f.Extension == "uasset").OrderBy(f => f.Path))
        foreach (var export in provider.LoadPackage(file).GetExports())
        {
            if (TypeLayout.TryCreate(export, game, path => provider.TryGetGameFile(path, out _)) is { } layout)
            {
                var (inside, depth) = Walk(layout, 0);
                Assert.All(layout.Rows, r => Assert.NotEqual("", r[0].Text)); // every member has a type, every entry a value
                output.WriteLine($"{layout.Name} ({layout.Description}): {inside} nested tables and layouts up to {depth} deep");
                report.AppendLine($"== {layout.Name} ({layout.Description})");
                foreach (var row in layout.Rows) report.AppendLine($"    {row.Name} | {string.Join(" | ", layout.Columns.Select((_, i) => $"{row[i].Text} [{row[i].Kind}{(row[i].CanOpen ? ", opens" : "")}]"))}");
            }
            if (TableModel.TryCreate(export, game, path => provider.TryGetGameFile(path, out _)) is not { } table) continue;
            var (details, deepest) = Walk(table, 0);
            var line = $"{table.Name} ({table.Description}): {table.Rows.Count} rows, {table.Columns.Count} columns, {details} nested tables up to {deepest} deep";
            output.WriteLine(line);
            report.AppendLine($"== {line}").AppendLine(table.CsvHeader);
            foreach (var row in table.Rows.Take(3))
            {
                report.AppendLine(table.ToCsv(row));
                for (var i = 0; i < table.Columns.Count; i++)
                    report.AppendLine($"    {table.Columns[i]} [{row[i].Kind}{(row[i].CanOpen ? ", opens" : "")}{(row[i].Note is { } note ? $", note {note}" : "")}] {row[i].Text}");
            }
            if (table.Name == "DT_With_Struct") sample = table;
        }

        var csv = Path.Combine(root, "DT_with_struct.csv");
        if (sample != null && File.Exists(csv))
        {
            var lines = File.ReadAllLines(csv);
            var (cells, same) = (0, 0);
            var differences = new Dictionary<string, int>();
            Assert.Equal(lines[0], sample.CsvHeader);
            Assert.Equal(lines.Length - 1, sample.Rows.Count);
            foreach (var (row, line) in sample.Rows.Zip(lines.Skip(1)))
            {
                var (ours, theirs) = (Split(sample.ToCsv(row)), Split(line));
                Assert.Equal(theirs.Count, ours.Count);
                for (var i = 0; i < ours.Count; i++)
                {
                    cells++;
                    if (Known(ours[i], game) == Known(theirs[i], EGame.GAME_UE4_27)) same++;
                    else
                    {
                        var key = $"{(i == 0 ? "row name" : sample.Columns[i - 1])}\n   editor {theirs[i]}\n   ours   {ours[i]}";
                        differences[key] = differences.GetValueOrDefault(key) + 1;
                    }
                }
            }
            output.WriteLine($"TOTAL: {same}/{cells} cells as in the editor's CSV");
            report.AppendLine().AppendLine($"TOTAL: {same}/{cells} cells as in the editor's CSV");
            foreach (var (key, count) in differences) report.AppendLine($"{count}x {key}");
        }

        var dir = Path.Combine(AppContext.BaseDirectory, "TestResults", "tables");
        Directory.CreateDirectory(dir);
        File.WriteAllText(Path.Combine(dir, version + ".txt"), report.ToString());
    }

    /// <summary>All tables of The Isle (same variables as <see cref="BlueprintGraphGameTests"/>), found by their names.</summary>
    [Fact]
    public void Tables_OfAGame_Read()
    {
        var paks = Environment.GetEnvironmentVariable("BPGRAPH_PAKS");
        if (string.IsNullOrEmpty(paks)) Assert.Skip("Set BPGRAPH_PAKS, BPGRAPH_JMAP and BPGRAPH_AES.");
        const EGame game = EGame.GAME_UE5_6;
        var provider = new DefaultFileProvider(paks, SearchOption.TopDirectoryOnly, new VersionContainer(game));
        provider.MappingsContainer = new JmapTypeMappingsProvider(Environment.GetEnvironmentVariable("BPGRAPH_JMAP"));
        provider.Initialize();
        provider.SubmitKey(new FGuid(), new FAesKey(Environment.GetEnvironmentVariable("BPGRAPH_AES")));
        provider.Mount();

        var (tables, rows, unreadable) = (0, 0, 0);
        var layouts = 0;
        var types = new SortedSet<string>();
        var (enums, slowest) = (new HashSet<string>(), (Name: "", Milliseconds: 0L));
        foreach (var file in provider.Files.Values.Where(f => f.Extension == "uasset" && Regex.IsMatch(f.Name, "DT_|ST_|Table", RegexOptions.IgnoreCase)))
        foreach (var export in provider.LoadPackage(file).GetExports())
        {
            var time = System.Diagnostics.Stopwatch.StartNew();
            if (TableModel.TryCreate(export, game, path => provider.TryGetGameFile(path, out _)) is not { } table) continue;
            Walk(table, 0);
            foreach (var row in table.Rows) table.ToCsv(row);
            if (time.ElapsedMilliseconds > slowest.Milliseconds) slowest = (table.Name, time.ElapsedMilliseconds);
            tables++;
            rows += table.Rows.Count;
            foreach (var row in table.Rows)
            for (var i = 0; i < table.Columns.Count; i++)
            {
                if (row[i].Text.Contains("can't be read")) unreadable++;
                if (row[i].Note is { } note) enums.Add($"{table.Name}.{table.Columns[i]}: {row[i].Text} = {note}");
            }
        }
        foreach (var file in provider.Files.Values.Where(f => f.Extension == "uasset" && Regex.IsMatch(f.Name, "^(E_|S_|F_|ST_|Struct|Enum|BP_?S|E[A-Z])|Struct|Enum|Data|Info", RegexOptions.None)))
        {
            if (!provider.TryLoadPackage(file, out var package)) continue;
            foreach (var export in package.GetExports())
            {
                if (TypeLayout.TryCreate(export, game, path => provider.TryGetGameFile(path, out _)) is not { } layout) continue;
                layouts++;
                Walk(layout, 0);
                foreach (var row in layout.Rows)
                {
                    if (layout.Columns[0] == "Type") types.Add(row[0].Text);
                    Assert.NotEqual("", row[0].Text);
                }
            }
        }
        output.WriteLine($"layouts: {layouts} structs and enums, {types.Count} different member types");
        output.WriteLine($"  Types: {string.Join(", ", types)}");
        output.WriteLine($"tables: {tables} with {rows} rows, {unreadable} unreadable cells, {enums.Count} renamed enum entries, everything of the slowest read in {slowest.Milliseconds} ms ({slowest.Name})");
        foreach (var name in enums.Take(5)) output.WriteLine($"  {name}");
        Assert.Equal(0, unreadable);
    }

    /// <summary>Everything a user could open or see in a table; must not throw.</summary>
    internal static (int Tables, int Depth) Walk(TableModel table, int depth)
    {
        var (count, deepest) = (0, depth);
        foreach (var row in table.Rows)
        for (var i = 0; i < table.Columns.Count; i++)
        {
            var value = row[i];
            _ = (value.Text, value.ExportText, value.Note, value.CanOpen, value.RowHandle);
            if (value.Kind != TableValueKind.Details || depth > 12) continue;
            var (inner, innerDepth) = Walk(value.Details("x"), depth + 1);
            count += 1 + inner;
            deepest = Math.Max(deepest, innerDepth);
        }
        return (count, deepest);
    }

    // Differences that don't come from us: cooking drops the "[…]" package namespace, 5.x writes references its own way and has
    // a -0 in the default rotation, and the 5.6 sample's global.utoc lacks the plugin of the enum in MemberVar_39.
    private static string Known(string cell, EGame game)
    {
        cell = Regex.Replace(cell, @"NSLOCTEXT\(""\[[0-9A-F]{32}\]""", "NSLOCTEXT(\"\"");
        if (game >= EGame.GAME_UE5_0) cell = Regex.Replace(cell, @"""/Script/\w+\.(\w+)'([^']*)'""", "$1'\"$2\"'");
        cell = cell.Replace("-0.000000", "0.000000");
        cell = Regex.Replace(cell, @"MemberVar_39=\w+", "MemberVar_39=");
        if (game >= EGame.GAME_UE5_0) cell = Regex.Replace(cell, @"^/Script/\w+\.(\w+)'", "$1'");
        if (game >= EGame.GAME_UE5_0) cell = Regex.Replace(cell, @"(Soft\w+)=""([^""]*)""", "$1=$2");
        return cell;
    }

    private static List<string> Split(string line)
    {
        var cells = new List<string>();
        var sb = new StringBuilder();
        var quoted = false;
        for (var i = 0; i < line.Length; i++)
        {
            var c = line[i];
            if (c == '"' && quoted && i + 1 < line.Length && line[i + 1] == '"') { sb.Append('"'); i++; }
            else if (c == '"') quoted = !quoted;
            else if (c == ',' && !quoted) { cells.Add(sb.ToString()); sb.Clear(); }
            else sb.Append(c);
        }
        cells.Add(sb.ToString());
        return cells;
    }
}
