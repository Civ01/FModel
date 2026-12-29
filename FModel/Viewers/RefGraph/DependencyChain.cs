using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Threading;
using CUE4Parse.UE4.IO.Objects;

namespace FModel.Viewers.RefGraph;

/// <summary>
/// Everything a set of packages hard-imports, down to the last one. Each package once, so circular references end by
/// themselves. Only walks the index in memory; reads no files and isn't limited to what the graph draws.
/// </summary>
public sealed class DependencyChain
{
    /// <summary>Above this many assets the user is asked before anything is loaded.</summary>
    public const int WarningThreshold = 1000;

    private readonly List<FPackageId> _packages = [];
    private readonly List<int> _levelEnds = [];

    /// <summary>Level by level: the starting packages (level 0), what they import (level 1), …</summary>
    public IReadOnlyList<FPackageId> Packages => _packages;

    /// <summary>The deepest level that has packages; 0 if nothing is imported.</summary>
    public int Depth => Math.Max(0, _levelEnds.Count - 1);

    /// <summary>Packages that something in the chain imports but that aren't in a loaded archive.</summary>
    public int Missing { get; private set; }

    public int CountAt(int level) => level < 0 || level >= _levelEnds.Count ? 0 : _levelEnds[level] - (level == 0 ? 0 : _levelEnds[level - 1]);

    /// <summary>Packages from the start down to <paramref name="level"/>.</summary>
    public int CountDownTo(int level) => _levelEnds.Count == 0 || level < 0 ? 0 : _levelEnds[Math.Min(level, _levelEnds.Count - 1)];

    public IEnumerable<FPackageId> DownTo(int level) => _packages.Take(CountDownTo(level));

    public static DependencyChain Build(IPackageRefSource source, IEnumerable<FPackageId> start, CancellationToken token = default)
    {
        var chain = new DependencyChain();
        var seen = new HashSet<FPackageId>();
        foreach (var id in start)
            if (seen.Add(id) && source.TryGetPath(id, out _)) chain._packages.Add(id);

        var from = 0;
        while (from < chain._packages.Count)
        {
            var to = chain._packages.Count;
            chain._levelEnds.Add(to);
            for (; from < to; from++)
            {
                if ((from & 255) == 0) token.ThrowIfCancellationRequested();
                foreach (var id in source.GetDependencies(chain._packages[from]))
                {
                    if (!seen.Add(id)) continue;
                    if (source.TryGetPath(id, out _)) chain._packages.Add(id);
                    else chain.Missing++;
                }
            }
        }
        return chain;
    }

    /// <summary>
    /// The starting package whose own chain is the longest. Tries those with the most imports first and stops after
    /// <paramref name="budgetMs"/>, as every one of them needs a walk of its own.
    /// </summary>
    public static (FPackageId Id, int Count) FindLargest(IPackageRefSource source, IEnumerable<FPackageId> start, int budgetMs = 300, CancellationToken token = default)
    {
        var timer = Stopwatch.StartNew();
        (FPackageId Id, int Count) largest = default;
        foreach (var id in start.OrderByDescending(id => source.GetDependencies(id).Count))
        {
            var count = Build(source, [id], token).Packages.Count;
            if (count > largest.Count) largest = (id, count);
            if (timer.ElapsedMilliseconds > budgetMs) break;
        }
        return largest;
    }

    /// <summary>
    /// The level to offer instead of the whole chain: the deepest that stays within the threshold, at least 1.
    /// Null if that leaves nothing out.
    /// </summary>
    public int? SuggestedLevel()
    {
        var level = 1;
        while (CountDownTo(level + 1) <= WarningThreshold && level < Depth) level++;
        return level < Depth ? level : null;
    }

    /// <summary>What the question says about the chain's size.</summary>
    public string Describe(string largestName, int largestCount)
    {
        const int maxLevels = 5;
        var selected = CountAt(0);
        var text = new StringBuilder($"{Number(_packages.Count)} assets: {Number(selected)} selected, the rest is everything {(selected == 1 ? "it depends" : "they depend")} on.");
        if (selected > 1 && largestName != null) text.Append($"\nThe longest chain is that of {largestName}, {Number(largestCount)} assets by itself.");
        if (Missing > 0) text.Append($"\n{Number(Missing)} more {(Missing == 1 ? "isn't" : "aren't")} in the loaded archives.");
        text.Append("\n\n");
        var levels = Enumerable.Range(1, Math.Min(Depth, maxLevels)).Select(level => $"Level {level}: {Number(CountAt(level))}").ToList();
        if (Depth > maxLevels) levels.Add($"deeper: {Number(_packages.Count - CountDownTo(maxLevels))}");
        return text.Append(string.Join("  ·  ", levels)).ToString();
    }

    public static string Number(int value) => value.ToString("N0", CultureInfo.InvariantCulture);
}
