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
        _page = new BlueprintMembersPage(entry.NameWithoutExtension, e => Message = $"Couldn't sort or filter: {e.Message}");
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

        _page.Show(members);
        Message = message;
        if (members.Problems.Count == 0) return;
        Message = $"{members.Problems[0]}{(members.Problems.Count > 1 ? $" (+{members.Problems.Count - 1} more in the log)" : "")}";
        FLogger.Append(ELog.Warning, () => FLogger.Text($"Members of {_entry.NameWithoutExtension} are incomplete: {string.Join("; ", members.Problems.Take(5))}" +
                                                        (members.Problems.Count > 5 ? $"; {members.Problems.Count - 5} more in the log file" : ""), Constants.WHITE, true));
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
        Find?.Invoke(row.Name, list.Kind == BlueprintMemberKind.Components ? BlueprintSearchKind.Components
            : row[0].Text == "Event Dispatcher" ? BlueprintSearchKind.Events : BlueprintSearchKind.Variables);
    }
}

/// <summary>The lists, one of which is shown, with a filter that stays when another is picked.</summary>
public class BlueprintMembersPage(string title, Action<Exception> onError) : TablePopupPage(title)
{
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
    public void Show(BlueprintMembers members)
    {
        Title = $"{members.Name} · Parent: {members.Parent}";
        Lists = members.Lists;
        Selected = members.Lists.FirstOrDefault(l => l.Table.Rows.Count > 0 && l.Kind != BlueprintMemberKind.Generated) ?? members.Lists[0];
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
