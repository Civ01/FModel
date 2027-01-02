using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Threading;
using CUE4Parse.FileProvider.Objects;
using CUE4Parse.UE4.Assets;
using CUE4Parse.UE4.Assets.Exports;
using CUE4Parse.UE4.Objects.UObject;
using FModel.Views.Resources.Controls;
using FModel.Services;
using FModel.Settings;
using FModel.Viewers.BlueprintGraph;
using FModel.Viewers.Core;
using Serilog;
using UEBlueprintGraphViewer;
using UEBlueprintGraphViewer.Nodes;

namespace FModel.ViewModels.Viewers;

/// <summary>
/// Blueprint graph of one package, decompiled from its script bytecode with UEBlueprintGraphViewer's decompiler.
/// One page (event graph or function) at a time; results are cached per page. Every failure ends up in
/// <see cref="ErrorMessage"/>: the decompiler runs isolated (<see cref="BlueprintDecompiler"/>) and can't take FModel down.
/// </summary>
public class BlueprintGraphViewerViewModel : ViewerViewModel
{
    private readonly BlueprintGraphScene _scene = new();
    private readonly Dictionary<BlueprintPage, BlueprintPageResult> _results = new();
    private readonly GameFile _entry;
    private BlueprintDocument _document;
    private JmapData _jmap;
    private int _generation;

    public override string Title => "Blueprint";
    public override IViewerScene Scene => _scene;
    public BlueprintGraphScene GraphScene => _scene;

    public string PackageName { get; }

    private IReadOnlyList<BlueprintPage> _pages = [];
    public IReadOnlyList<BlueprintPage> Pages
    {
        get => _pages;
        private set
        {
            if (SetProperty(ref _pages, value)) RaisePropertyChanged(nameof(HasPages));
        }
    }

    public bool HasPages => _pages.Count > 0;

    private BlueprintPage _selectedPage;
    public BlueprintPage SelectedPage
    {
        get => _selectedPage;
        set
        {
            var from = _selectedPage;
            if (!SetProperty(ref _selectedPage, value) || value == null) return;
            if (from != null && !_isGoingBack) Remember(new Place(from, View.Clone()));
            ShowPage(value);
        }
    }

    private bool _verboseFlags;
    /// <summary>Hover text shows every function/property flag by its engine name. Not saved: off for each new viewer.</summary>
    public bool VerboseFlags
    {
        get => _verboseFlags;
        set
        {
            if (!SetProperty(ref _verboseFlags, value)) return;
            _scene.VerboseFlags = value;
        }
    }

    /// <summary>Text size of the hover card, as typed. Anything that isn't a number is ignored.</summary>
    public string HoverFontSize
    {
        get => BlueprintGraphScene.HoverFontSize.ToString();
        set
        {
            if (int.TryParse(value, out var size)) BlueprintGraphScene.HoverFontSize = size;
            RaisePropertyChanged(nameof(HoverFontSize));
        }
    }

    private string _status;
    public string Status
    {
        get => _status;
        private set => SetProperty(ref _status, value);
    }

    private bool _isBusy;
    public bool IsBusy
    {
        get => _isBusy;
        private set => SetProperty(ref _isBusy, value);
    }

    private string _errorMessage;
    /// <summary>Why nothing (or not everything) is shown; null hides the banner.</summary>
    public string ErrorMessage
    {
        get => _errorMessage;
        private set => SetProperty(ref _errorMessage, value);
    }

    private bool _canEnableScriptData;
    /// <summary>The error is "bytecode isn't loaded": the banner offers to turn on Serialize Script Bytecode.</summary>
    public bool CanEnableScriptData
    {
        get => _canEnableScriptData;
        private set => SetProperty(ref _canEnableScriptData, value);
    }

    private bool _isWithoutJmap;
    /// <summary>Other mappings are used, which know no functions: the toolbar says what that costs.</summary>
    public bool IsWithoutJmap
    {
        get => _isWithoutJmap;
        private set => SetProperty(ref _isWithoutJmap, value);
    }

    private string _problemsMessage;
    /// <summary>Decompiler warnings for the current page, summarized; null hides the banner.</summary>
    public string ProblemsMessage
    {
        get => _problemsMessage;
        private set => SetProperty(ref _problemsMessage, value);
    }

    private string _problemsDetail;
    /// <summary>All warnings of the current page, one per line (banner tooltip / copy).</summary>
    public string ProblemsDetail
    {
        get => _problemsDetail;
        private set => SetProperty(ref _problemsDetail, value);
    }

    private int _selectedCount;
    /// <summary>Nodes selected with Ctrl+drag / Ctrl+click.</summary>
    public int SelectedCount
    {
        get => _selectedCount;
        private set
        {
            if (SetProperty(ref _selectedCount, value)) RaisePropertyChanged(nameof(HasSelection));
        }
    }

    public bool HasSelection => _selectedCount > 0;
    public bool HasGraph => _scene.Graph != null;

    /// <param name="function">Function or event to show first; null for the first page.</param>
    /// <param name="from">The graph it's opened from, which Back returns to.</param>
    public BlueprintGraphViewerViewModel(GameFile entry, string function = null, BlueprintGraphViewerViewModel from = null)
    {
        _entry = entry;
        _startFunction = function;
        if (from != null)
        {
            Remember(new Place(null, null, new WeakReference<BlueprintGraphViewerViewModel>(from)));
            TakesFocus = true;
        }
        PackageName = entry.NameWithoutExtension;
        _scene.SelectionChanged += () => SelectedCount = _scene.SelectedCount;
        _scene.Changed += () => RaisePropertyChanged(nameof(HasGraph));
        _noticeTimer.Tick += (_, _) => Notice = null;
        Load();
    }

    // ---- going to definitions, and back ----

    /// <summary>Below this zoom nodes have no text: a function's graph is then shown at its start instead of as a whole.</summary>
    private const double ReadableScale = 0.35;
    private const int MaxHistory = 50;

    /// <summary>A place in this Blueprint, or the graph in another tab that led here (which may be closed by now).</summary>
    private sealed record Place(BlueprintPage Page, ViewTransform View, WeakReference<BlueprintGraphViewerViewModel> Viewer = null);

    private readonly List<Place> _history = [];
    private string _startFunction;
    private bool _isGoingBack;
    private (BlueprintPage Page, Action Action) _arrival; // what to do once that page is shown

    public bool CanGoBack => _history.Count > 0;
    /// <summary>The graph gets the keyboard as soon as it's on screen, then this is off again.</summary>
    public bool TakesFocus { get; set; }

    private void Remember(Place place)
    {
        _history.Add(place);
        if (_history.Count > MaxHistory) _history.RemoveAt(0);
        RaisePropertyChanged(nameof(CanGoBack));
    }

    /// <summary>Returns to the graph and position before the last jump or change of page, also in another tab.</summary>
    public void GoBack()
    {
        while (_history.Count > 0)
        {
            var place = _history[^1];
            _history.RemoveAt(_history.Count - 1);
            RaisePropertyChanged(nameof(CanGoBack));
            if (place.Viewer != null)
            {
                if (place.Viewer.TryGetTarget(out var viewer) && viewer.SelectTab()) return;
                continue; // closed since
            }

            _isGoingBack = true;
            try
            {
                GoTo(place.Page, () =>
                {
                    View.RequestFit(() => View.Restore(place.View));
                    _scene.Redraw();
                });
            }
            finally { _isGoingBack = false; }
            return;
        }
        Notice = "The graph this was opened from is closed";
    }

    /// <summary>Brings this viewer's tab to the front, if it still has one.</summary>
    private bool SelectTab()
    {
        var tabs = ApplicationService.ApplicationView.CUE4Parse.TabControl;
        if (Owner == null || !tabs.TabsItems.Contains(Owner) || Owner.Viewer != this) return false;
        TakesFocus = true;
        tabs.SelectedTab = Owner;
        return true;
    }

    /// <summary>Shows a page and then does something in it, right away if it's shown already.</summary>
    private void GoTo(BlueprintPage page, Action arrival)
    {
        if (ReferenceEquals(page, _selectedPage) && _scene.Graph != null) arrival();
        else
        {
            _arrival = (page, arrival);
            SelectedPage = page;
        }
    }

    /// <summary>Goes to a function's graph, or to an event's node in the event graph. False if this Blueprint doesn't have it.</summary>
    private bool TryGoTo(string function)
    {
        if (_document == null || BlueprintNavigation.PageOf(_document, function) is not { } page) return false;
        var isShown = ReferenceEquals(page, _selectedPage) && _scene.Graph != null;
        if (isShown) Remember(new Place(page, View.Clone())); // otherwise the change of page does it
        GoTo(page, () =>
        {
            if (BlueprintNavigation.NodeOf(_scene.Graph, function) is not { } node)
            {
                if (!isShown) View.RequestFit();
                Notice = $"{function} is in this graph, but its node wasn't found";
                return;
            }
            _scene.Select(node);
            if (isShown) _scene.Focus(node, View);
            else View.RequestFit(() =>
            {
                if (page.Kind == BlueprintPageKind.EventGraph || View.ScaleX < ReadableScale) _scene.Focus(node, View);
            });
        });
        return true;
    }

    /// <summary>What the opened menu's node uses, for Go to Definition.</summary>
    public void SetMenuNode(BPNode node)
    {
        var link = BlueprintNavigation.LinkOf(node, _document);
        HasDefinition = link is { IsBlueprint: true };
        DefinitionHint = link == null ? "This node doesn't call a function" : WhyNoGraph(link) ?? $"Opens the graph of {link.Function}. Alt+Left goes back.";
        RaisePropertyChanged(nameof(HasDefinition));
        RaisePropertyChanged(nameof(DefinitionHint));
    }

    public bool HasDefinition { get; private set; }
    public string DefinitionHint { get; private set; }

    private string WhyNoGraph(BlueprintLink link) =>
        link.IsCpp ? $"{link.Function} is C++ code of {BlueprintGraphTooltips.Owner(link.ClassPath, _document).Replace("  ", " ")}: there's no graph" :
        link.ClassPath == null ? $"{link.Function}: its class isn't in the loaded archives" : null;

    /// <summary>
    /// Goes to where a node's function is defined, as a double-click in the editor does: in this Blueprint, or in another one's graph in its own tab.
    /// A function of an interface has a graph in each Blueprint that implements it: straight to the only one, else <paramref name="choose"/> asks which.
    /// </summary>
    /// <param name="choose">Gets a title, the Blueprints, and what to do with the picked one.</param>
    public async void GoToDefinition(BPNode node, Action<string, IReadOnlyList<GameFile>, Action<GameFile>> choose)
    {
        if (BlueprintNavigation.LinkOf(node, _document) is not { } link) return;
        if (WhyNoGraph(link) is { } reason)
        {
            Notice = reason;
            return;
        }
        if (BlueprintNavigation.IsOwn(link, _document) && TryGoTo(link.Function)) return;

        var cue4Parse = ApplicationService.ApplicationView.CUE4Parse;
        var (provider, own) = (cue4Parse.Provider, BlueprintNavigation.IsOwn(link, _document) ? _document.Asset.GeneratedClass : null);
        try
        {
            string error = null;
            Exception exception = null;
            var (entry, isInterface, implementers) = await Task.Run(() => BlueprintDecompiler.Isolated(() =>
            {
                UStruct start = own;
                if (start == null)
                {
                    var (package, name) = (link.ClassPath[..link.ClassPath.LastIndexOf('.')], link.ClassPath[(link.ClassPath.LastIndexOf('.') + 1)..]);
                    if (!provider.TryGetGameFile(provider.FixPath(package), out var file)) return default;
                    start = provider.LoadPackage(file).GetExports().OfType<UClass>().FirstOrDefault(c => c.Name == name);
                }
                if (BlueprintNavigation.Declaring(start, link.Function) is not { Owner: { } declaring } type) return default;
                if (!provider.TryGetGameFile(provider.FixPath(declaring.Name), out var found)) return default;
                return type.ClassFlags.HasFlag(EClassFlags.CLASS_Interface) ? (found, true, BlueprintNavigation.Implementers(provider, found, type, link.Function, ImplementersBudget)) : (found, false, null);
            }, BlueprintDecompiler.DefaultTimeout, out error, out exception));

            if (error != null) throw exception ?? new TimeoutException(error);
            if (entry == null) Notice = $"{link.Function} isn't in the loaded archives, or it's C++ code of a parent class";
            else if (isInterface) await GoToImplementer(entry, implementers, link.Function, node is K2Node_FunctionEntry, choose);
            else await Open(entry, link.Function);
        }
        catch (Exception e)
        {
            Log.Error(e, "Blueprint graph: couldn't go to {Function} of {Class}", link.Function, link.ClassPath);
            Notice = $"Couldn't open {link.Function}: {e.Message}";
            FLogger.Append(ELog.Error, () => FLogger.Text($"Blueprint graph: couldn't go to {link.Function} of {link.ClassPath} ({e.Message})", Constants.WHITE, true));
        }
    }

    /// <summary>Reading the Blueprints that use an interface takes well below a second; this is for games where a great many do.</summary>
    private static readonly TimeSpan ImplementersBudget = TimeSpan.FromSeconds(10);

    /// <param name="others">Leave this Blueprint out: the double-clicked node is its own implementation.</param>
    private async Task GoToImplementer(GameFile interfaceFile, InterfaceImplementers implementers, string function, bool others, Action<string, IReadOnlyList<GameFile>, Action<GameFile>> choose)
    {
        var name = interfaceFile.NameWithoutExtension;
        if (implementers == null)
        {
            Notice = $"{function} belongs to the interface {name}. Which Blueprints implement it can only be looked up in games with .utoc archives";
            return;
        }

        var files = others ? implementers.Files.Where(f => f.Path != _entry.Path).ToList() : implementers.Files;
        var unread = implementers.Unread > 0 ? $" ({implementers.Unread} couldn't be checked)" : "";
        if (files.Count == 0)
        {
            Notice = others ? $"No other Blueprint implements {function} of the interface {name}{unread}" :
                implementers.Without > 0 ? $"{implementers.Without} Blueprint{(implementers.Without == 1 ? " implements" : "s implement")} the interface {name}, but none has {function}{unread}" :
                $"No Blueprint in the loaded archives implements the interface {name}{unread}";
        }
        else if (files.Count == 1 && !others && implementers.Unread == 0) await GoToFile(files[0]);
        else choose($"{(others ? "Also implemented" : "Implemented")} in {files.Count} Blueprint{(files.Count == 1 ? "" : "s")}{unread}", files, async file =>
        {
            try { await GoToFile(file); }
            catch (Exception e)
            {
                Log.Error(e, "Blueprint graph: couldn't go to {Function} in {File}", function, file.Path);
                Notice = $"Couldn't open {file.NameWithoutExtension}: {e.Message}";
            }
        });

        async Task GoToFile(GameFile file)
        {
            if (file.Path != _entry.Path) await Open(file, function);
            else if (!TryGoTo(function)) Notice = $"{function} wasn't found in this Blueprint";
        }
    }

    /// <summary>Another Blueprint's graph: in the tab that has it already, or in a new one.</summary>
    private async Task Open(GameFile entry, string function)
    {
        var cue4Parse = ApplicationService.ApplicationView.CUE4Parse;
        var opened = cue4Parse.TabControl.TabsItems.Select(t => t.Viewer).OfType<BlueprintGraphViewerViewModel>().FirstOrDefault(v => v != this && v._entry.Path == entry.Path);
        if (opened != null && opened.SelectTab())
        {
            opened.OpenFrom(this, function);
            return;
        }
        if (!cue4Parse.TabControl.CanAddTabs)
        {
            Notice = $"Too many tabs are open: close one to go to {function} in {entry.NameWithoutExtension}";
            return;
        }
        await ApplicationService.ThreadWorkerView.Begin(token => cue4Parse.ShowBlueprintGraph(token, entry, function, this));
    }

    private void OpenFrom(BlueprintGraphViewerViewModel from, string function)
    {
        if (_document == null) _startFunction = function; // still loading
        else if (!TryGoTo(function)) Notice = $"{function} wasn't found in this Blueprint";
        Remember(new Place(null, null, new WeakReference<BlueprintGraphViewerViewModel>(from)));
    }

    private readonly DispatcherTimer _noticeTimer = new() { Interval = TimeSpan.FromSeconds(5) };

    private string _notice;
    /// <summary>A short message over the graph that goes away by itself; it doesn't move the graph as a banner would.</summary>
    public string Notice
    {
        get => _notice;
        private set
        {
            SetProperty(ref _notice, value);
            _noticeTimer.Stop();
            if (value != null) _noticeTimer.Start();
        }
    }

    // ---- the Blueprint's own members ----

    private BlueprintMembersViewModel _members;
    /// <summary>Variables, components and changed values; read when first opened.</summary>
    public BlueprintMembersViewModel Members
    {
        get => _members;
        private set => SetProperty(ref _members, value);
    }

    private bool _isMembersOpen;
    /// <summary>Also works without a graph, for example if there's no jmap.</summary>
    public bool IsMembersOpen
    {
        get => _isMembersOpen;
        set
        {
            if (value) Members ??= new BlueprintMembersViewModel(_entry, _document?.Asset.GeneratedClass) { Owner = Owner, Closed = () => IsMembersOpen = false, Find = FindMember, HasGraph = () => HasGraph };
            SetProperty(ref _isMembersOpen, value);
        }
    }

    private void FindMember(string name, BlueprintSearchKind kind)
    {
        IsSearchOpen = true;
        SearchKind = kind;
        SearchText = $"\"{name}\"";
        FindNext();
        if (_searchMatches.Count == 0) SearchStatus = "Not in this graph";
    }

    // ---- search in the open graph ----

    public IReadOnlyList<BlueprintSearchKind> SearchKinds { get; } = Enum.GetValues<BlueprintSearchKind>();

    private BlueprintGraphSearch _search; // index of the shown graph, made on the first search
    private IReadOnlyList<BPNode> _searchMatches = [];
    private int _searchIndex = -1;

    private bool _isSearchOpen;
    /// <summary>Closing the search bar removes the outlines; the text stays for the next time.</summary>
    public bool IsSearchOpen
    {
        get => _isSearchOpen;
        set
        {
            if (SetProperty(ref _isSearchOpen, value)) UpdateSearch();
        }
    }

    private string _searchText = "";
    public string SearchText
    {
        get => _searchText;
        set
        {
            if (SetProperty(ref _searchText, value ?? "")) UpdateSearch();
        }
    }

    private BlueprintSearchKind _searchKind;
    public BlueprintSearchKind SearchKind
    {
        get => _searchKind;
        set
        {
            if (SetProperty(ref _searchKind, value)) UpdateSearch();
        }
    }

    private string _searchStatus;
    /// <summary>"17 found", "3 of 17" or "No matches"; null without a search text.</summary>
    public string SearchStatus
    {
        get => _searchStatus;
        private set => SetProperty(ref _searchStatus, value);
    }

    /// <summary>Moves the view to the next (or previous) match, starting at the top and wrapping around.</summary>
    public void FindNext(bool backwards = false)
    {
        var count = _searchMatches.Count;
        if (!IsSearchOpen || count == 0) return;
        _searchIndex = _searchIndex < 0 ? (backwards ? count - 1 : 0) : (_searchIndex + (backwards ? count - 1 : 1)) % count;
        var node = _searchMatches[_searchIndex];
        _scene.SetMatches(_searchMatches, node);
        _scene.Focus(node, View);
        SearchStatus = $"{_searchIndex + 1} of {count}";
    }

    /// <summary>Finds and outlines the matches without moving the view.</summary>
    private void UpdateSearch()
    {
        _searchIndex = -1;
        var searching = IsSearchOpen && !string.IsNullOrWhiteSpace(SearchText) && _scene.Graph != null;
        if (searching) _search ??= new BlueprintGraphSearch(_scene.Graph.Nodes);
        _searchMatches = searching ? _search.Find(SearchText, SearchKind) : [];
        _scene.SetMatches(_searchMatches, null);
        SearchStatus = !searching ? null : _searchMatches.Count == 0 ? "No matches" : $"{_searchMatches.Count} found";
    }

    /// <summary>Shows a graph (or nothing) and repeats an open search in it.</summary>
    private void SetGraph(BPGraph graph)
    {
        _scene.SetGraph(graph);
        _search = null;
        UpdateSearch();
    }

    /// <summary>Copies the whole open graph to the clipboard in the Unreal Editor's node format.</summary>
    public void CopyOpenedGraph()
    {
        if (_scene.Graph != null) CopyToClipboard(_scene.Graph.Nodes, "graph");
    }

    /// <summary>Copies the selected nodes (links to unselected nodes are dropped, as in the editor).</summary>
    public void CopySelection()
    {
        if (_scene.SelectedCount > 0) CopyToClipboard(_scene.SelectedNodes, "selection");
    }

    private void CopyToClipboard(IEnumerable<BPNode> nodes, string what)
    {
        if (_document == null || _selectedPage == null) return;
        try
        {
            var game = ApplicationService.ApplicationView.CUE4Parse.Provider.Versions.Game;
            var context = _document.ClipboardContext(_selectedPage, new BlueprintClipboardFormat(game), _jmap);
            var result = BlueprintClipboardExporter.Export(nodes, context);
            if (result.NodeCount == 0)
            {
                CopyMessage = $"Nothing copied: none of the {result.Skipped.Count} nodes can be exported yet.";
                return;
            }

            Clipboard.SetText(result.Text);
            var skipped = result.Skipped.Count == 0 ? "" : $", {result.Skipped.Count} skipped as the editor wouldn't take them (names in FModel's log file)";
            CopyMessage = $"Copied {result.NodeCount} node{(result.NodeCount == 1 ? "" : "s")} for {game}{skipped}. Paste into a Blueprint graph in the editor." +
                          (_jmap.HasFunctions ? "" : " Without a .jmap, wires to inputs called \"Param 1\" and so on have to be connected again.") +
                          (result.WithoutTemplate == 0 ? "" : $" {result.WithoutTemplate} added component{(result.WithoutTemplate == 1 ? " has" : "s have")} default settings: the game's are in the asset's JSON and have to be set again in the Details panel.");
            Log.Information("Blueprint graph: copied {What} of {Package}.{Page}: {Nodes} nodes, {Links} links, format {Game}; skipped: {Skipped}",
                what, _entry.Path, _selectedPage.Name, result.NodeCount, result.LinkCount, game, string.Join(", ", result.Skipped));
            FLogger.Append(ELog.Information, () => FLogger.Text(CopyMessage, Constants.WHITE, true));
        }
        catch (Exception e)
        {
            // Clipboard access can fail when another app holds it; never let that escape.
            Log.Error(e, "Blueprint graph: copying to the clipboard failed");
            CopyMessage = $"Couldn't copy: {e.Message}";
        }
    }

    private string _copyMessage;
    /// <summary>Result of the last copy, shown under the toolbar until the next page change.</summary>
    public string CopyMessage
    {
        get => _copyMessage;
        private set => SetProperty(ref _copyMessage, value);
    }

    /// <summary>Turns on Settings → Serialize Script Bytecode (saved) and reloads the package.</summary>
    public void EnableScriptData()
    {
        UserSettings.Default.ReadScriptData = true;
        ApplicationService.ApplicationView.CUE4Parse.Provider.ReadScriptData = true;
        Load();
    }

    public void Reload() => Load();

    /// <summary>The member list can have a preview open.</summary>
    public override void Release() => Members?.Release();

    private void Load()
    {
        var generation = ++_generation;
        _results.Clear();
        _document = null;
        Release();
        Members = null;
        IsMembersOpen = false;
        SetGraph(null);
        Pages = [];
        _selectedPage = null;
        _arrival = default;
        _history.RemoveAll(p => p.Page != null); // of the pages as they were
        RaisePropertyChanged(nameof(CanGoBack));
        RaisePropertyChanged(nameof(SelectedPage));
        ErrorMessage = null;
        ProblemsMessage = null;
        CanEnableScriptData = false;
        IsBusy = true;
        Status = "Loading Blueprint…";

        var cue4Parse = ApplicationService.ApplicationView.CUE4Parse;
        var provider = cue4Parse.Provider;
        var mappingPath = cue4Parse.AppliedLocalMappingPath;
        var entry = _entry;

        Task.Run(() =>
        {
            if (!provider.ReadScriptData)
                throw new ScriptDataDisabledException();

            var jmap = BlueprintDecompiler.GetClassData(mappingPath, provider.MappingsForGame, provider.GlobalData, out var jmapTime);
            if (jmapTime > TimeSpan.Zero) Log.Information("Blueprint graph: loaded C++ classes from {Path} in {Elapsed} ms", mappingPath ?? "the loaded mappings", (long) jmapTime.TotalMilliseconds);

            var package = BlueprintDecompiler.Isolated(() => provider.LoadPackage(entry), BlueprintDecompiler.DefaultTimeout, out var error, out var exception);
            if (package == null)
                throw new BlueprintGraphException($"Couldn't load the package ({error ?? "no package"})", exception);

            return (jmap, document: BlueprintDecompiler.Open(package, entry.NameWithoutExtension));
        }).ContinueWith(task => Application.Current.Dispatcher.Invoke(() =>
        {
            if (generation != _generation) return;
            IsBusy = false;

            if (task.IsFaulted)
            {
                var error = task.Exception?.GetBaseException();
                CanEnableScriptData = error is ScriptDataDisabledException;
                var isExpected = error is NoBlueprintGraphException or ScriptDataDisabledException;
                if (isExpected) Log.Warning("Blueprint graph: {Package}: {Message}", entry.Path, error.Message);
                else Log.Error(error, "Blueprint graph failed for {Package}", entry.Path);
                ErrorMessage = error?.Message ?? "Couldn't open the Blueprint.";
                LogLine(isExpected ? ELog.Warning : ELog.Error, $"Blueprint graph {entry.NameWithoutExtension}: {ErrorMessage}{(isExpected ? "" : "; details in the log file")}");
                Status = null;
                return;
            }

            (_jmap, _document) = task.Result;
            IsWithoutJmap = !_jmap.HasFunctions;
            _scene.Document = _document;
            Pages = _document.Pages;
            var start = _startFunction;
            _startFunction = null;
            if (start != null && TryGoTo(start)) return;
            if (start != null) Notice = $"{start} wasn't found in this Blueprint";
            SelectedPage = _document.Pages[0];
        }), TaskScheduler.Default);
    }

    private void ShowPage(BlueprintPage page)
    {
        CopyMessage = null;
        Notice = null;
        if (_document == null) return;
        if (_results.TryGetValue(page, out var cached))
        {
            Apply(page, cached, fit: true);
            return;
        }

        var generation = _generation;
        var document = _document;
        var jmap = _jmap;
        IsBusy = true;
        Status = $"Decompiling {page}…";

        // Decompile never throws; the Task wrapper is just to stay off the UI thread.
        Task.Run(() => BlueprintDecompiler.Decompile(document, page, jmap)).ContinueWith(task => Application.Current.Dispatcher.Invoke(() =>
        {
            if (generation != _generation) return;
            var result = task.IsFaulted
                ? new BlueprintPageResult { Error = task.Exception?.GetBaseException().Message ?? "failed", Exception = task.Exception?.GetBaseException() }
                : task.Result;
            _results[page] = result;
            LogProblems(page, result);
            if (!ReferenceEquals(_selectedPage, page)) return;
            IsBusy = false;
            Apply(page, result, fit: true);
        }), TaskScheduler.Default);
    }

    private string _problemsReport;
    /// <summary>Text for the banner's Copy button: where the problems are, and every detail the log has.</summary>
    public string ProblemsReport => ProblemsDetail == null ? null : _problemsReport;

    private string Report(BlueprintPage page, BlueprintPageResult result) =>
        $"{_entry.Path} / {page} ({ApplicationService.ApplicationView.CUE4Parse.Provider.Versions.Game})\n" +
        string.Join("\n", result.Problems.Select(p => p.ToReport()));

    /// <summary>Once per decompile (not when a cached graph is shown again): full detail to the log file, one line to FModel's log pane.</summary>
    private void LogProblems(BlueprintPage page, BlueprintPageResult result)
    {
        var name = $"Blueprint graph {_entry.NameWithoutExtension} / {page}";
        if (result.Error != null)
        {
            Log.Error(result.Exception, "Blueprint graph: decompiling {Package}.{Page} failed: {Error}", _entry.Path, page.Name, result.Error);
            LogLine(ELog.Error, $"{name} couldn't be decompiled: {result.Error}; details in the log file");
            return;
        }
        if (result.Problems.Count == 0) return;
        var count = result.Problems.Count;
        Log.Warning("Blueprint graph: {Count} problem(s) in {Report:l}", count, Report(page, result));
        LogLine(result.HasCritical ? ELog.Error : ELog.Warning, 
            $"{name}: {(result.Problems.FirstOrDefault(p => p.IsCritical) ?? result.Problems[0]).Message}{(count == 1 ? "" : $" (+{count - 1} more)")}; details in the log file");
    }

    private static void LogLine(ELog type, string text) => FLogger.Append(type, () => FLogger.Text(text, Constants.WHITE, true));

    private void Apply(BlueprintPage page, BlueprintPageResult result, bool fit)
    {
        IsBusy = false;
        if (result.Error != null)
        {
            SetGraph(null);
            ErrorMessage = $"Couldn't decompile {page}: {result.Error}";
            ProblemsMessage = null;
            Status = null;
            return;
        }

        ErrorMessage = null;
        SetGraph(result.Graph);
        var arrival = ReferenceEquals(_arrival.Page, page) ? _arrival.Action : null;
        _arrival = default;
        if (arrival != null) arrival();
        else if (fit) View.RequestFit();

        var problems = result.Problems;
        if (problems.Count > 0)
        {
            var critical = problems.Count(p => p.IsCritical);
            ProblemsMessage = (critical > 0 ? $"{critical} error{(critical == 1 ? "" : "s")}" : $"{problems.Count} warning{(problems.Count == 1 ? "" : "s")}") +
                              $" while decompiling: {problems[0].Message}" + (problems.Count > 1 ? $" (+{problems.Count - 1} more, hover for all)" : "");
            ProblemsDetail = string.Join(Environment.NewLine, problems);
            _problemsReport = Report(page, result);
        }
        else
        {
            ProblemsMessage = null;
            ProblemsDetail = null;
        }

        Status = $"{_scene.NodeCount} node{(_scene.NodeCount == 1 ? "" : "s")} · {_scene.WireCount} wire{(_scene.WireCount == 1 ? "" : "s")} · " +
                 $"decompiled in {result.DecompileTime.TotalMilliseconds:0} ms, layout {result.LayoutTime.TotalMilliseconds:0} ms";
    }

    /// <summary>Text for the node under the pointer: its title and class, for the status tooltip.</summary>
    public static string Describe(BPNode node) => node == null ? null : $"{node.Name}  ({node.NodeType}{(node.Pure ? ", pure" : "")})";

    private sealed class ScriptDataDisabledException() : Exception(
        "Blueprint bytecode isn't loaded: turn on Settings → Serialize Script Bytecode, then reopen the package.");
}
