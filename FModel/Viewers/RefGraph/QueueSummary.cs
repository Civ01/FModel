using System.Collections.Generic;

namespace FModel.Viewers.RefGraph;

/// <summary>What became of the assets that were to be added to the export queue.</summary>
public sealed class QueueSummary(int total)
{
    /// <summary>Failures listed one by one in the log pane; the log file has all of them.</summary>
    public const int MaxListed = 10;

    public int Total { get; } = total;
    public int Queued { get; set; }
    /// <summary>Not a kind of asset FModel can convert.</summary>
    public int NothingToConvert { get; set; }
    /// <summary>In the queue before; it knows an asset by its path, whether raw or converted.</summary>
    public int AlreadyQueued { get; set; }
    /// <summary>The user pressed Stop before every asset had its turn.</summary>
    public bool Stopped { get; set; }
    public List<(string Path, string Reason)> Failures { get; } = [];

    public bool HasProblems => Queued == 0 || Failures.Count > 0 || Stopped;

    public override string ToString()
    {
        var parts = new List<string>();
        if (NothingToConvert > 0) parts.Add($"{DependencyChain.Number(NothingToConvert)} {(NothingToConvert == 1 ? "has" : "have")} nothing to convert");
        if (AlreadyQueued > 0) parts.Add($"{DependencyChain.Number(AlreadyQueued)} {(AlreadyQueued == 1 ? "is" : "are")} already queued");
        if (Failures.Count > 0) parts.Add($"{DependencyChain.Number(Failures.Count)} failed");
        if (Stopped) parts.Add("stopped");
        var text = $"Queued {DependencyChain.Number(Queued)} of {DependencyChain.Number(Total)} asset{(Total == 1 ? "" : "s")} for export";
        return parts.Count == 0 ? text : $"{text}: {string.Join(", ", parts)}";
    }

    public IEnumerable<string> FailureLines()
    {
        for (var i = 0; i < Failures.Count && i < MaxListed; i++)
            yield return $"    {Failures[i].Path}: {Failures[i].Reason}";
        if (Failures.Count > MaxListed) yield return $"    … and {DependencyChain.Number(Failures.Count - MaxListed)} more, see the log file";
    }
}
