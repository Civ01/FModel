using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using CUE4Parse.FileProvider.Objects;
using CUE4Parse.UE4.Objects.Engine;
using FModel.Services;
using FModel.Viewers.BlueprintGraph;
using FModel.Viewers.Tables;
using FModel.Views.Resources.Controls;
using Serilog;

namespace FModel.ViewModels.Viewers;

/// <summary>
/// A Blueprint's own variables, components and changed inherited values. Lies over the Blueprint graph, or over the JSON of a
/// Blueprint that has no graph.
/// </summary>
public class BlueprintMembersViewModel : TableHostViewModel
{
    private readonly GameFile _entry;
    private readonly BlueprintMembersPage _page;

    public override string Title => "Members";
    public override bool IsOverlay => true;

    /// <summary>Set by the graph this lies over: closes the popup there, and finds a member in the graph.</summary>
    public Action Closed { get; init; }
    public Action<string, BlueprintSearchKind> Find { get; init; }
    public Func<bool> HasGraph { get; init; }

    /// <param name="type">The class if it's already loaded; else it's read from <paramref name="entry"/>.</param>
    public BlueprintMembersViewModel(GameFile entry, UBlueprintGeneratedClass type, string message = null) : base(TableReference.Soft(entry.PathWithoutExtension).Path)
    {
        _entry = entry;
        _page = new BlueprintMembersPage(entry.NameWithoutExtension, e => Message = $"Couldn't sort or filter: {e.Message}", ShowAll);
        Popup.Open(_page);
        Load(type, message);
    }

    private async void Load(UBlueprintGeneratedClass type, string message)
    {
        Message = "Reading the class…";
        var provider = ApplicationService.ApplicationView.CUE4Parse.Provider;
        string error = null;
        Exception exception = null;
        var members = await Task.Run(() => BlueprintDecompiler.Isolated(() =>
        {
            type ??= BlueprintMembers.ClassOf(provider.LoadPackage(_entry)) ?? throw new BlueprintGraphException("this package has no Blueprint class");
            return BlueprintMembers.Read(type, provider.Versions.Game, provider.MappingsForGame, path => provider.TryGetGameFile(path, out _));
        }, BlueprintDecompiler.DefaultTimeout, out error, out exception));

        if (members == null)
        {
            Message = $"Couldn't read the members: {exception?.Message ?? error}";
            Log.Error(exception, "Blueprint members of {Package} failed: {Error}", _entry.Path, error);
            FLogger.Append(ELog.Error, () => FLogger.Text($"{_entry.NameWithoutExtension}: {Message}", Constants.WHITE, true));
            return;
        }

        _page.Show(members, message != null);
        Message = message;
        Report(members.Problems);
        // The parent's values that no Blueprint stores.
        if (await FillCppDefaults(members) is { } problem) Report([problem]);
        else _page.ValuesChanged?.Invoke();
    }

    /// <summary>Adds the inherited members, read the first time they're asked for.</summary>
    private async void ShowAll(BlueprintMembers members)
    {
        Message = "Reading the parents…";
        string error = null;
        Exception exception = null;
        var all = await Task.Run(() => BlueprintDecompiler.Isolated(() => Tuple.Create(members.ReadInherited()), BlueprintDecompiler.DefaultTimeout, out error, out exception));
        if (all == null)
        {
            _page.ShowInherited(null);
            Message = $"Couldn't read the inherited members: {exception?.Message ?? error}";
            Log.Error(exception, "Inherited members of {Package} failed: {Error}", _entry.Path, error);
            FLogger.Append(ELog.Error, () => FLogger.Text($"{_entry.NameWithoutExtension}: {Message}", Constants.WHITE, true));
            return;
        }
        var filling = FillCppDefaults(members);
        // Usually there right away; only the first time the whole file has to be gone through.
        await Task.WhenAny(filling, Task.Delay(100));
        var waited = !filling.IsCompleted;
        _page.ShowInherited(all.Item1.Lists);
        Message = waited ? "Reading the C++ defaults from the .jmap…" : null;
        var problem = await filling;
        if (waited)
        {
            Message = null;
            _page.ValuesChanged?.Invoke();
        }
        Report(problem == null ? all.Item1.Problems : [..all.Item1.Problems, problem]);
    }

    /// <summary>Needs a .jmap; without one they stay "(C++ default)". Returns what went wrong.</summary>
    private async Task<string> FillCppDefaults(BlueprintMembers members)
    {
        var mappings = ApplicationService.ApplicationView.CUE4Parse.AppliedLocalMappingPath;
        if (!members.NeedsCppDefaults || !BlueprintDecompiler.IsJmapPath(mappings)) return null;
        string error = null;
        Exception exception = null;
        var result = await Task.Run(() => BlueprintDecompiler.Isolated(() => Tuple.Create(members.FillCppDefaults(CppDefaults.Load(mappings))), BlueprintDecompiler.DefaultTimeout * 4, out error, out exception));
        if (result != null) return result.Item1;
        Log.Error(exception, "C++ defaults of {Package} failed: {Error}", _entry.Path, error);
        return $"C++ defaults couldn't be read from the .jmap: {exception?.Message ?? error}";
    }

    private void Report(IReadOnlyList<string> problems)
    {
        if (problems.Count == 0) return;
        Message = $"{problems[0]}{(problems.Count > 1 ? $" (+{problems.Count - 1} more in the log)" : "")}";
        FLogger.Append(ELog.Warning, () => FLogger.Text($"Members of {_entry.NameWithoutExtension} are incomplete: {string.Join("; ", problems.Take(5))}" +
                                                        (problems.Count > 5 ? $"; {problems.Count - 5} more in the log file" : ""), Constants.WHITE, true));
    }

    public override void ClosePopup()
    {
        if (Closed != null) Closed();
        else base.ClosePopup();
    }

    public override bool CanFind(TableModel table) => HasGraph?.Invoke() == true && _page.Lists.Any(l => l.Table == table);

    public override void FindInGraph(TableRow row)
    {
        if (_page.Selected is not { } list) return;
        Find?.Invoke(row.Member, list.Kind == BlueprintMemberKind.Components ? BlueprintSearchKind.Components
            : row[0].Text == "Event Dispatcher" ? BlueprintSearchKind.Events : BlueprintSearchKind.Variables);
    }
}

/// <summary>The lists, one of which is shown, with a filter that stays when another is picked.</summary>
public class BlueprintMembersPage(string title, Action<Exception> onError, Action<BlueprintMembers> readInherited) : TablePopupPage(title)
{
    /// <summary>Set by the view: rows that are on screen got other values.</summary>
    public Action ValuesChanged { get; set; }

    private BlueprintMembers _members;
    private IReadOnlyList<BlueprintMemberList> _all;
    private bool _isReading;

    private bool _showAll;
    /// <summary>Also lists inherited properties and components. Off for each new viewer, not saved.</summary>
    public bool ShowAll
    {
        get => _showAll;
        set
        {
            if (!SetProperty(ref _showAll, value) || _members == null) return;
            if (!value || _all != null) SetLists(value ? _all : _members.Lists);
            else if (!_isReading)
            {
                _isReading = true;
                readInherited(_members);
            }
        }
    }

    /// <summary>Null if they couldn't be read.</summary>
    public void ShowInherited(IReadOnlyList<BlueprintMemberList> all)
    {
        _isReading = false;
        _all = all;
        if (all == null) ShowAll = false;
        else if (ShowAll) SetLists(all);
    }

    // Stays on the same list.
    private void SetLists(IReadOnlyList<BlueprintMemberList> lists)
    {
        var kind = Selected?.Kind;
        Lists = lists;
        Selected = lists.FirstOrDefault(l => l.Kind == kind) ?? lists[0];
    }

    private CancellationTokenSource _update;

    private IReadOnlyList<BlueprintMemberList> _lists = [];
    public IReadOnlyList<BlueprintMemberList> Lists
    {
        get => _lists;
        private set => SetProperty(ref _lists, value);
    }

    private BlueprintMemberList _selected;
    public BlueprintMemberList Selected
    {
        get => _selected;
        set
        {
            if (value == null || !SetProperty(ref _selected, value)) return;
            (SortColumn, SortDescending) = (null, false); // other columns
            _update?.Cancel(); // it's about the list shown before
            Rows = value.Table.Rows;
            if (Filter.Length > 0) Update(delay: false);
        }
    }

    private IReadOnlyList<TableRow> _rows;
    public IReadOnlyList<TableRow> Rows
    {
        get => _rows;
        private set => SetProperty(ref _rows, value);
    }

    private string _filter = "";
    public string Filter
    {
        get => _filter;
        set
        {
            if (SetProperty(ref _filter, value ?? "")) Update(delay: true);
        }
    }

    public int? SortColumn { get; private set; }
    public bool SortDescending { get; private set; }

    /// <summary>Starts with the first list that has something in it.</summary>
    /// <param name="hasNoGraph">Shown in place of the graph that was asked for: the title says so.</param>
    public void Show(BlueprintMembers members, bool hasNoGraph)
    {
        _members = members;
        Title = $"{members.Name}{(hasNoGraph ? " has no graph" : "")} · Parent: {members.Parent}";
        Lists = members.Lists;
        Selected = members.Lists.FirstOrDefault(l => l.Table.Rows.Count > 0 && l.Kind != BlueprintMemberKind.Generated) ?? members.Lists[0];
        if (ShowAll) readInherited(members); // ticked while the class was being read
    }

    /// <summary>Ascending, descending, then back to the list's own order.</summary>
    public void SortBy(int column)
    {
        (SortColumn, SortDescending) = SortColumn != column ? (column, false) : !SortDescending ? (column, true) : ((int?) null, false);
        Update(delay: false);
    }

    private async void Update(bool delay)
    {
        _update?.Cancel();
        var update = _update = new CancellationTokenSource();
        if (Selected is not { } list) return;
        var (filter, column, descending) = (Filter, SortColumn, SortDescending);
        try
        {
            if (delay) await Task.Delay(150, update.Token); // while typing
            var rows = await Task.Run(() => list.Table.Select(filter, column, descending, update.Token), update.Token);
            if (!update.IsCancellationRequested) Rows = rows;
        }
        catch (OperationCanceledException) { }
        catch (Exception e)
        {
            Log.Error(e, "Blueprint members: sorting or filtering {List} failed", list.Title);
            onError(e);
        }
    }
}
