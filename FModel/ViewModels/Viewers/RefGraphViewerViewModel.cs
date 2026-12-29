using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using AdonisUI.Controls;
using CUE4Parse.FileProvider.Objects;
using CUE4Parse.FileProvider.Vfs;
using CUE4Parse.UE4.IO.Objects;
using CUE4Parse.UE4.VirtualFileSystem;
using FModel.Framework;
using FModel.Services;
using FModel.Viewers.Core;
using FModel.Viewers.RefGraph;
using FModel.Views.Resources.Controls;
using Serilog;
using MessageBox = AdonisUI.Controls.MessageBox;
using MessageBoxImage = AdonisUI.Controls.MessageBoxImage;

namespace FModel.ViewModels.Viewers;

/// <summary>An asset class in the Type dropdown; without a name it's "All types".</summary>
public class RefGraphTypeItem(string className) : ViewModel
{
    public string ClassName { get; } = className;

    private int _count;
    public int Count
    {
        get => _count;
        set
        {
            if (SetProperty(ref _count, value)) RaisePropertyChanged(nameof(Label));
        }
    }

    public string Label => ClassName == null ? "All types" : $"{ClassName} ({Count})";
}

/// <summary>
/// Package reference graph around a root asset, built from the IoStore container headers
/// (<see cref="PackageRefIndex"/>). Asset types are resolved afterwards in the background.
/// </summary>
public class RefGraphViewerViewModel : ViewerViewModel
{
    /// <summary>
    /// Above this many uncached package header reads per graph build, the type pass logs a warning and shows a banner
    /// with Stop. Initial guess (≈1–5 ms per header); tune with the Information log written after each pass.
    /// </summary>
    public const int HeaderReadWarningThreshold = 500;

    private readonly RefGraphScene _scene = new();
    private readonly List<FPackageId> _expansions = new();
    private CancellationTokenSource _buildCts;
    private CancellationTokenSource _resolveCts;
    private PackageRefIndex _index;
    private GameFile _root;
    /// <summary>The graph with all its nodes; the scene shows fewer with <see cref="HideFiltered"/>.</summary>
    private RefGraphModel _full;

    public override string Title => "Ref-graph";
    public override IViewerScene Scene => _scene;
    public RefGraphScene GraphScene => _scene;

    public IReadOnlyList<RefDirection> Directions { get; } = [RefDirection.Referencers, RefDirection.Dependencies, RefDirection.Both];
    public IReadOnlyList<int> Depths { get; } = Enumerable.Range(1, RefGraphBuilder.MaxDepth).ToArray();

    private RefDirection _direction = RefDirection.Both;
    public RefDirection Direction
    {
        get => _direction;
        set
        {
            if (!SetProperty(ref _direction, value)) return;
            RaisePropertyChanged(nameof(CanUseRadialLayout));
            _expansions.Clear();
            Rebuild(fit: true);
        }
    }

    private bool _radialLayout;
    /// <summary>
    /// Spread a single-direction graph in rings around the root instead of columns on one side. Kept while Show is
    /// Both, but only applied in Referencers or Dependencies (see <see cref="CanUseRadialLayout"/>).
    /// </summary>
    public bool RadialLayout
    {
        get => _radialLayout;
        set
        {
            if (!SetProperty(ref _radialLayout, value)) return;
            if (CanUseRadialLayout) Rebuild(fit: true);
        }
    }

    /// <summary>Radial spread only makes sense for one direction; Both keeps referencers left and dependencies right.</summary>
    public bool CanUseRadialLayout => _direction != RefDirection.Both;

    private CircularMode _circularMode = CircularMode.None;
    /// <summary>
    /// Outline nodes that are circular with the root. Independent of direction and layout. Checked against the whole
    /// index, so it needs no rebuild: only the flags and the redraw change.
    /// </summary>
    public CircularMode CircularMode
    {
        get => _circularMode;
        set
        {
            if (!SetProperty(ref _circularMode, value)) return;
            ApplyCircular();
        }
    }

    private void ApplyCircular()
    {
        var graph = _scene.Graph;
        if (graph == null || _index == null) return;

        var timer = Stopwatch.StartNew();
        var circular = CircularReferences.Find(new PackageRefIndexSource(_index), graph.Root.Id, _circularMode);
        CircularReferences.Apply(graph, _circularMode, circular);
        if (_circularMode != CircularMode.None)
            Log.Debug("Ref-graph: {Mode} circular check -> {Total} packages ({Drawn} drawn) in {Elapsed} ms",
                _circularMode, graph.CircularTotal, graph.CircularDrawn, timer.Elapsed.TotalMilliseconds);
        _scene.NotifyNodesChanged();
        UpdateStatus();
    }

    /// <summary>Classes in the graph for the Type dropdown; the first entry is "All types". Grows while classes are being read.</summary>
    public ObservableCollection<RefGraphTypeItem> Types { get; } = [new RefGraphTypeItem(null)];

    private RefGraphTypeItem _selectedType;
    /// <summary>Dims or hides every node that isn't of this class. Stays through new depths, directions and roots; not saved.</summary>
    public RefGraphTypeItem SelectedType
    {
        get => _selectedType ??= Types[0];
        set
        {
            if (!SetProperty(ref _selectedType, value ?? Types[0])) return;
            RaisePropertyChanged(nameof(HasType));
            _scene.TypeFilter = _selectedType.ClassName;
            UpdateTypes();
            if (_hideFiltered) Rebuild(fit: true);
        }
    }

    public bool HasType => SelectedType.ClassName != null;

    private bool _hideFiltered;
    /// <summary>With a type picked: leaves the nodes out that would be dimmed and moves the rest together. Not saved.</summary>
    public bool HideFiltered
    {
        get => _hideFiltered;
        set
        {
            if (SetProperty(ref _hideFiltered, value) && HasType) Rebuild(fit: true);
        }
    }

    /// <summary>Updates the list in place, so that an open dropdown neither closes nor jumps.</summary>
    private void UpdateTypes()
    {
        var classes = RefGraphTypeFilter.Classes(_full);
        Types[0].Count = _full?.Nodes.Count ?? 0;
        var known = classes.Select(c => c.ClassName).ToHashSet();
        for (var i = Types.Count - 1; i > 0; i--)
        {
            if (known.Contains(Types[i].ClassName)) continue;
            // The selected one stays, or the filter would be gone while a new graph's classes are still being read.
            if (Types[i] == SelectedType) Types[i].Count = 0;
            else Types.RemoveAt(i);
        }
        foreach (var (name, count) in classes)
        {
            var at = 1;
            while (at < Types.Count && string.Compare(Types[at].ClassName, name, StringComparison.OrdinalIgnoreCase) < 0) at++;
            while (at < Types.Count && Types[at].ClassName != name && string.Equals(Types[at].ClassName, name, StringComparison.OrdinalIgnoreCase)) at++;
            if (at == Types.Count || Types[at].ClassName != name) Types.Insert(at, new RefGraphTypeItem(name));
            Types[at].Count = count;
        }
    }

    /// <summary>
    /// Classes were read in the background: list them, refresh the filter and redraw. What was hidden without its class being known
    /// comes in once they're all <paramref name="done"/>, or the graph would keep moving.
    /// </summary>
    private void OnTypesResolved(RefGraphModel graph, bool done) => Application.Current?.Dispatcher.BeginInvoke(() =>
    {
        if (!ReferenceEquals(graph, _full)) return;
        UpdateTypes();
        if (done) UpdateStatus();
        if (ReferenceEquals(graph, _scene.Graph)) _scene.RefreshFilter();
        else if (done && !IsBusy) Rebuild(fit: true, resolveTypes: false);
    });

    private int _depth = 1;
    public int Depth
    {
        get => _depth;
        set
        {
            if (!SetProperty(ref _depth, Math.Clamp(value, 1, RefGraphBuilder.MaxDepth))) return;
            _expansions.Clear();
            Rebuild(fit: true);
        }
    }

    /// <summary>Draw every edge of a dense graph (otherwise only each node's discovery edge; hover shows the rest).</summary>
    public bool ShowAllEdges
    {
        get => _scene.ShowAllEdges;
        set
        {
            if (_scene.ShowAllEdges == value) return;
            _scene.ShowAllEdges = value;
            RaisePropertyChanged(nameof(ShowAllEdges));
            UpdateStatus();
        }
    }

    private bool _isDense;
    /// <summary>The graph has more edges than <see cref="RefGraphScene.DenseEdgeThreshold"/>; the "All edges" toggle shows.</summary>
    public bool IsDense
    {
        get => _isDense;
        private set => SetProperty(ref _isDense, value);
    }

    private string _rootName;
    public string RootName
    {
        get => _rootName;
        private set => SetProperty(ref _rootName, value);
    }

    private string _status;
    public string Status
    {
        get => _status;
        private set => SetProperty(ref _status, value);
    }

    private int _selectedCount;
    public int SelectedCount
    {
        get => _selectedCount;
        private set
        {
            if (SetProperty(ref _selectedCount, value)) RaisePropertyChanged(nameof(HasSelection));
        }
    }

    public bool HasSelection => _selectedCount > 0;

    private IReadOnlyList<RefNode> _targets = [];
    private bool _targetsSelection;

    /// <summary>
    /// What the opened menu exports and copies: the selection, or only <paramref name="node"/> if that isn't part of it.
    /// </summary>
    public void SetMenuTargets(RefNode node)
    {
        _targetsSelection = node == null || _scene.IsSelected(node);
        _targets = _targetsSelection ? _scene.SelectedNodes : [node];
        CountChain();
        RaisePropertyChanged(nameof(HasTargets));
        RaisePropertyChanged(nameof(TargetsLabel));
        RaisePropertyChanged(nameof(TargetsOnlyLabel));
        RaisePropertyChanged(nameof(TargetsWithMaterialsLabel));
        RaisePropertyChanged(nameof(CopyPathLabel));
    }

    public bool HasTargets => _targets.Count > 0;
    public string TargetsLabel => LabelTargets("");
    public string TargetsOnlyLabel => LabelTargets(" Only");
    public string TargetsWithMaterialsLabel => LabelTargets(" + Materials and Textures");
    public string CopyPathLabel => _targets.Count > 1 ? $"Copy Paths ({_targets.Count})" : "Copy Path";

    private string LabelTargets(string extra) => _targetsSelection ? $"Selected{extra} ({_targets.Count})" : $"This Asset{extra}";

    private Task<DependencyChain> _chain;
    private int _chainCount;
    public string ChainLabel
    {
        get
        {
            var count = _chainCount > 0 ? DependencyChain.Number(_chainCount) : "…";
            return $"{(_targetsSelection ? "Selected" : "This Asset")} + Full Chain ({count})";
        }
    }

    /// <summary>Counts the targets and everything they depend on, in the background; the menu shows the number once it's there.</summary>
    private void CountChain()
    {
        _chain = null;
        _chainCount = 0;
        if (_index != null && _targets.Count > 0)
        {
            var source = new PackageRefIndexSource(_index);
            var ids = _targets.Select(n => n.Id).ToArray();
            var chain = _chain = Task.Run(() => DependencyChain.Build(source, ids));
            chain.ContinueWith(task => Application.Current?.Dispatcher.BeginInvoke(() =>
            {
                if (_chain != chain || !task.IsCompletedSuccessfully) return; // another menu was opened since
                _chainCount = task.Result.Packages.Count;
                RaisePropertyChanged(nameof(ChainLabel));
            }), TaskScheduler.Default);
        }
        RaisePropertyChanged(nameof(ChainLabel));
    }

    public string TargetPaths => string.Join(Environment.NewLine, _targets.Select(n => n.Path));
    public string SelectedPaths => string.Join(Environment.NewLine, _scene.SelectedNodes.Select(n => n.Path));

    /// <summary>Adds the menu's targets to FModel's export queue.</summary>
    public Task ExportTargets(AssetExport kind) => Queue(_index, _targets.Select(n => n.Id), kind);

    /// <summary>Adds the menu's targets and everything they depend on to FModel's export queue. Asks first if that's a lot.</summary>
    public async Task ExportTargetsWithChain(AssetExport kind)
    {
        if (_chain is not { } counting || _index is not { } index) return;
        try
        {
            var chain = await counting;
            var level = chain.Depth;
            if (chain.Packages.Count > DependencyChain.WarningThreshold)
            {
                var source = new PackageRefIndexSource(index);
                var start = chain.DownTo(0).ToArray();
                var largest = start.Length > 1 ? await Task.Run(() => DependencyChain.FindLargest(source, start)) : default;
                var name = index.TryGetFile(largest.Id, out var file) ? file.NameWithoutExtension : null;
                if (AskForLevel(chain, chain.Describe(name, largest.Count), kind) is not { } answer) return;
                level = answer;
            }
            await Queue(index, chain.DownTo(level), kind, level == chain.Depth ? chain.Missing : 0);
        }
        catch (Exception e)
        {
            Log.Error(e, "Ref-graph: exporting the full chain failed");
            FLogger.Append(ELog.Error, () => FLogger.Text($"Ref-graph: the full chain couldn't be exported ({e.GetBaseException().Message})", Constants.WHITE, true));
        }
    }

    private static Task Queue(PackageRefIndex index, IEnumerable<FPackageId> packages, AssetExport kind, int notLoaded = 0) =>
        index == null ? Task.CompletedTask : AssetQueue.Add(packages.Select(id => index.TryGetFile(id, out var file) ? file : null).Where(f => f != null).ToList(), kind, notLoaded);

    /// <summary>Down to which level the chain is to be exported; null = not at all.</summary>
    private static int? AskForLevel(DependencyChain chain, string text, AssetExport kind)
    {
        if (kind == AssetExport.Converted)
            text += "\n\nConverting loads all of them first, which can take a while and a few hundred MB of memory. Esc stops it.";

        var buttons = new List<IMessageBoxButtonModel> { MessageBoxButtons.Custom("Export all", chain.Depth) };
        if (chain.SuggestedLevel() is { } level)
            buttons.Add(MessageBoxButtons.Custom($"Only down to level {level} ({DependencyChain.Number(chain.CountDownTo(level))})", level));
        buttons.Add(MessageBoxButtons.Cancel());

        var question = new MessageBoxModel
        {
            Caption = "Full Chain",
            Text = text,
            Icon = MessageBoxImage.Warning,
            Buttons = buttons,
            IsSoundEnabled = false
        };
        MessageBox.Show(question);
        return question.Result == AdonisUI.Controls.MessageBoxResult.Custom && question.ButtonPressed?.Id is int answer ? answer : null;
    }

    private bool _isBusy;
    public bool IsBusy
    {
        get => _isBusy;
        private set => SetProperty(ref _isBusy, value);
    }

    private string _truncatedMessage;
    /// <summary>Shown when the node cap stopped the traversal; null hides the banner.</summary>
    public string TruncatedMessage
    {
        get => _truncatedMessage;
        private set => SetProperty(ref _truncatedMessage, value);
    }

    private string _resolveMessage;
    /// <summary>Shown while a large type pass runs (above the warning threshold); null hides the banner.</summary>
    public string ResolveMessage
    {
        get => _resolveMessage;
        private set => SetProperty(ref _resolveMessage, value);
    }

    public RefGraphViewerViewModel(GameFile root)
    {
        _root = root;
        RootName = root.NameWithoutExtension;
        _scene.SelectionChanged += () => SelectedCount = _scene.SelectedCount;
        _scene.ContainersOf = ContainersOf;
        Rebuild(fit: true);
    }

    private static AbstractVfsFileProvider Provider => ApplicationService.ApplicationView.CUE4Parse.Provider;

    private IReadOnlyList<(string, long)> ContainersOf(RefNode node)
    {
        if (!TryGetFile(node, out var file)) return null;
        var copies = _index.GetCopies(node.Id);
        return (copies.Count > 0 ? copies : [file]).OfType<VfsEntry>().Select(entry => (entry.Vfs.Name, entry.Size)).ToList();
    }

    public bool TryGetFile(RefNode node, out GameFile file)
    {
        file = null;
        return _index != null && _index.TryGetFile(node.Id, out file);
    }

    /// <summary>Makes <paramref name="node"/> the new root, keeping direction and depth.</summary>
    public void ReRoot(RefNode node)
    {
        if (node.IsRoot || !TryGetFile(node, out var file)) return;
        _root = file;
        RootName = file.NameWithoutExtension;
        _expansions.Clear();
        Rebuild(fit: true);
    }

    /// <summary>Adds one more level of references (current direction) around <paramref name="node"/>.</summary>
    public void Expand(RefNode node)
    {
        if (_expansions.Contains(node.Id)) return;
        _expansions.Add(node.Id);
        Rebuild(fit: false);
    }

    public void StopTypeResolution() => _resolveCts?.Cancel();

    private void Rebuild(bool fit, bool resolveTypes = true)
    {
        _buildCts?.Cancel();
        _resolveCts?.Cancel();
        var cts = _buildCts = new CancellationTokenSource();
        var token = cts.Token;
        var root = _root;
        var direction = _direction;
        var depth = _depth;
        var expansions = _expansions.ToArray();
        var radial = _radialLayout && CanUseRadialLayout;
        var only = _hideFiltered ? SelectedType.ClassName : null;

        IsBusy = true;
        Status = "Building graph…";
        ResolveMessage = null;

        Task.Run(() =>
        {
            var provider = Provider;
            var stopwatch = Stopwatch.StartNew();
            var phase = Stopwatch.StartNew();
            if (!PackageRefIndex.TryGetPackageId(root, out var rootId))
                throw new InvalidOperationException("The ref-graph needs an IoStore package (.uasset in a .utoc/.ucas container).");

            var index = provider.GetPackageRefIndex();
            var indexMs = phase.ElapsedMilliseconds;
            phase.Restart();
            var source = new PackageRefIndexSource(index);
            var full = RefGraphBuilder.Build(source, rootId, root.Path, direction, depth, cancellationToken: token);
            foreach (var id in expansions)
            {
                if (full.TryGetNode(id, out var node))
                    RefGraphBuilder.Expand(full, source, node, direction, token);
            }

            var traverseMs = phase.ElapsedMilliseconds;
            phase.Restart();

            foreach (var node in full.Nodes)
                ApplyCachedClass(provider, node);
            var graph = only == null ? full : RefGraphTypeFilter.Only(full, only);

            var font = SystemFonts.MessageFontFamily.Source;
            if (radial) RefGraphRadialLayout.Apply(graph, node => RefGraphScene.MeasureNodeWidth(node, font), token);
            else RefGraphLayout.Apply(graph, node => RefGraphScene.MeasureNodeWidth(node, font), token);
            var layoutMs = phase.ElapsedMilliseconds;

            Log.Information("Ref-graph: {Root} ({Direction}, depth {Depth}) -> {Nodes} nodes, {Edges} edges{Truncated}{Filtered} in {Elapsed} ms " +
                            "(index {IndexMs} ms for {Packages} packages, traverse {TraverseMs} ms, {Layout} layout {LayoutMs} ms)",
                root.Path, direction, depth, graph.Nodes.Count, graph.Edges.Count, graph.Truncated ? " (truncated)" : "", only == null ? "" : $" (only {only}, of {full.Nodes.Count} nodes)",
                stopwatch.ElapsedMilliseconds, indexMs, index.PackageCount, traverseMs, graph.LayoutKind.ToString().ToLowerInvariant(), layoutMs);
            return (full, graph, index);
        }, token).ContinueWith(task =>
        {
            if (token.IsCancellationRequested) return;
            Application.Current.Dispatcher.Invoke(() =>
            {
                if (token.IsCancellationRequested) return;
                IsBusy = false;
                try
                {
                    var (full, graph, index) = task.Result;
                    _index = index;
                    _full = full;
                    var sceneTimer = Stopwatch.StartNew();
                    _scene.SetGraph(graph);
                    UpdateTypes();
                    ApplyCircular();
                    Log.Debug("Ref-graph: scene geometry for {Edges} edges built in {Elapsed} ms", graph.Edges.Count, sceneTimer.ElapsedMilliseconds);
                    if (fit) View.RequestFit();

                    IsDense = _scene.IsDense;
                    UpdateStatus();
                    TruncatedMessage = graph.Truncated
                        ? $"Graph truncated at {graph.MaxNodes} nodes. Lower the depth or re-root on a node to see the rest."
                        : null;

                    LogSkippedContainers(index);
                    if (resolveTypes) ResolveTypes(full);
                }
                catch (Exception e)
                {
                    var error = e.GetBaseException();
                    Log.Error(error, "Ref-graph failed for {Root}", root.Path);
                    FLogger.Append(ELog.Error, () => FLogger.Text($"Ref-graph of {root.NameWithoutExtension} failed: {error.Message}", Constants.WHITE, true));
                    _full = null;
                    _scene.SetGraph(null);
                    Status = error.Message;
                }
            });
        }, TaskScheduler.Default);
    }

    private static WeakReference<PackageRefIndex> _logged = new(null);

    /// <summary>Names archives whose references are missing in every graph, once per index.</summary>
    private static void LogSkippedContainers(PackageRefIndex index)
    {
        if (index.SkippedContainers.Count == 0 || _logged.TryGetTarget(out var logged) && ReferenceEquals(logged, index)) return;
        _logged = new WeakReference<PackageRefIndex>(index);
        LogWarning(index.SkippedContainers.Select(c => $"    {c.Name}: {c.Reason.Split('\n')[0].Trim()}")
            .Prepend("Ref-graph: what the assets in these archives reference can't be read, so it's missing in the graph"));
    }

    private static void LogWarning(IEnumerable<string> text)
    {
        var lines = text.ToArray();
        Log.Warning("{Text:l}", string.Join(Environment.NewLine, lines));
        FLogger.Append(ELog.Warning, () =>
        {
            foreach (var line in lines) FLogger.Text(line, Constants.WHITE, true);
        });
    }

    private void UpdateStatus()
    {
        var graph = _scene.Graph;
        if (graph == null) return;
        var hidden = _full != null && _full.Nodes.Count > graph.Nodes.Count;
        var nodes = hidden ? $"{graph.Nodes.Count} of {_full.Nodes.Count} nodes" : $"{graph.Nodes.Count} node{(graph.Nodes.Count == 1 ? "" : "s")}";
        var status = _scene.DrawsAllEdges
            ? $"{nodes} · {graph.Edges.Count} edge{(graph.Edges.Count == 1 ? "" : "s")}"
            : $"{nodes} · showing {_scene.PrimaryEdgeCount} of {graph.Edges.Count} edges (hover a node for all of its edges)";
        if (graph.CircularMode != CircularMode.None)
        {
            status += $" · {graph.CircularTotal} circular";
            if (graph.CircularDrawn < graph.CircularTotal) status += $" ({graph.CircularTotal - graph.CircularDrawn} not drawn)";
        }
        // What may be missing.
        if (_full?.Nodes.Count(n => n.ClassError != null) is > 0 and var unknown) status += $" · {unknown} of unknown type";
        if (_index?.SkippedContainers.Count is > 0 and var skipped) status += $" · {Archives(skipped)} can't be read";
        if (UnloadedArchives().Count(name => name.EndsWith(".utoc", StringComparison.OrdinalIgnoreCase)) is > 0 and var unloaded) status += $" · {Archives(unloaded)} not loaded";
        Status = status;

        string Archives(int count) => $"{count} archive{(count == 1 ? "" : "s")}";
    }

    private static void ApplyCachedClass(AbstractVfsFileProvider provider, RefNode node)
    {
        if (!AssetClassResolver.TryGetCached(provider, node.Id, out var result)) return;
        Apply(node, result);
    }

    private static void Apply(RefNode node, AssetClassResolver.Result result)
    {
        node.ClassError = result.Error;
        if (result.Error != null) return;
        node.ClassName = result.ClassName;
        if (result.Kind != AssetKind.Other) node.Kind = result.Kind;
    }

    /// <summary>
    /// Reads package headers for nodes whose type isn't cached yet, recoloring as results arrive.
    /// This is the only .uasset reading the ref-graph does.
    /// </summary>
    private void ResolveTypes(RefGraphModel graph)
    {
        var provider = Provider;
        var pending = graph.Nodes.Where(n => n.ClassName == null && !AssetClassResolver.TryGetCached(provider, n.Id, out _)).ToList();
        if (pending.Count == 0) return;

        var cts = _resolveCts = new CancellationTokenSource();
        var token = cts.Token;
        var index = _index;

        if (pending.Count > HeaderReadWarningThreshold)
        {
            Log.Warning("Ref-graph: resolving types for {Count} packages ({Uncached} uncached header reads)", graph.Nodes.Count, pending.Count);
            ResolveMessage = $"Reading {pending.Count} package headers to resolve asset types…";
        }

        Task.Run(() =>
        {
            var stopwatch = Stopwatch.StartNew();
            var lastNotify = 0L;
            var reads = 0;
            var failures = new List<(string, string)>();
            foreach (var node in pending)
            {
                if (token.IsCancellationRequested) break;
                if (!index.TryGetFile(node.Id, out var file)) continue;

                Apply(node, AssetClassResolver.Resolve(provider, node.Id, file));
                reads++;
                if (node.ClassError != null) failures.Add((node.Path, node.ClassError));

                if (stopwatch.ElapsedMilliseconds - lastNotify > 150)
                {
                    lastNotify = stopwatch.ElapsedMilliseconds;
                    OnTypesResolved(graph, false);
                }
            }

            OnTypesResolved(graph, true);
            if (failures.Count > 0) LogWarning(AssetClassResolver.DescribeFailures(failures));
            Log.Information("Ref-graph: read {Reads} package headers ({Failed} failed) in {Elapsed} ms{Stopped}",
                reads, failures.Count, stopwatch.ElapsedMilliseconds, token.IsCancellationRequested ? " (stopped)" : "");
        }, token).ContinueWith(_ =>
        {
            Application.Current.Dispatcher.BeginInvoke(() =>
            {
                if (ReferenceEquals(_resolveCts, cts)) ResolveMessage = null;
            });
        }, TaskScheduler.Default);
    }
}
