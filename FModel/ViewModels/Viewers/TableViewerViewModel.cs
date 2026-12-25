using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using FModel.Framework;
using FModel.Services;
using FModel.Viewers.Core;
using FModel.Viewers.Tables;
using Serilog;

namespace FModel.ViewModels.Viewers;

/// <summary>
/// A string table or data table. Sorting and filtering run off the UI thread; cells are read from the parsed table as they're
/// shown. The popup looks into a cell: the inside of structs and containers, or a preview of a texture or sound.
/// </summary>
public class TableViewerViewModel : ViewerViewModel
{
    private CancellationTokenSource _update;

    public override string Title => "Table";
    public override IViewerScene Scene => null; // drawn by WPF, not on a canvas

    public TableModel Table { get; }
    /// <summary>Package of the table ("/Game/Data/DT_Items"), to recognize references to itself.</summary>
    public string PackagePath { get; }

    private IReadOnlyList<TableRow> _rows;
    /// <summary>Rows that pass the filter, in the chosen order.</summary>
    public IReadOnlyList<TableRow> Rows
    {
        get => _rows;
        private set
        {
            if (!SetProperty(ref _rows, value)) return;
            RaisePropertyChanged(nameof(Status));
        }
    }

    public string Status => Rows.Count == Table.Rows.Count
        ? $"{Count(Table.Rows.Count, "row")} · {Count(Table.Columns.Count, "column")}"
        : $"{Rows.Count} of {Count(Table.Rows.Count, "row")}";

    private static string Count(int count, string what) => $"{count} {what}{(count == 1 ? "" : "s")}";

    private string _filter = "";
    public string Filter
    {
        get => _filter;
        set
        {
            if (SetProperty(ref _filter, value ?? "")) Update(delay: true);
        }
    }

    /// <summary>Sorted column (-1 = row name), or null for the table's own order.</summary>
    public int? SortColumn { get; private set; }
    public bool SortDescending { get; private set; }

    private string _message;
    /// <summary>Result of the last copy or a problem, next to the row count.</summary>
    public string Message
    {
        get => _message;
        private set => SetProperty(ref _message, value);
    }

    public TablePopupViewModel Popup { get; }

    /// <summary>Asks the view to scroll to a row; <see cref="PendingRow"/> keeps it until a view exists.</summary>
    public event Action RowRequested;
    public TableRow PendingRow { get; set; }
    /// <summary>Where the view was scrolled to. Tabs share one view, so it has to be put back.</summary>
    public Point Scroll { get; set; }

    public TableViewerViewModel(TableModel table, string packagePath)
    {
        Table = table;
        PackagePath = packagePath;
        _rows = table.Rows;
        Popup = new TablePopupViewModel(this);
    }

    /// <summary>Ascending, descending, then back to the table's own order.</summary>
    public void SortBy(int column)
    {
        if (SortColumn != column) (SortColumn, SortDescending) = (column, false);
        else if (!SortDescending) SortDescending = true;
        else (SortColumn, SortDescending) = (null, false);
        Update(delay: false);
    }

    private async void Update(bool delay)
    {
        _update?.Cancel();
        var update = _update = new CancellationTokenSource();
        var (filter, column, descending) = (Filter, SortColumn, SortDescending);
        try
        {
            if (delay) await Task.Delay(150, update.Token); // while typing
            var rows = await Task.Run(() => Table.Select(filter, column, descending, update.Token), update.Token);
            if (!update.IsCancellationRequested) Rows = rows;
        }
        catch (OperationCanceledException) { }
        catch (Exception e)
        {
            Log.Error(e, "Table: sorting or filtering {Table} failed", Table.Name);
            Message = $"Couldn't sort or filter: {e.Message}";
        }
    }

    // ---- actions on cells ----

    public void Copy(TableValue value) => Copy(value.Text);

    public void Copy(string text)
    {
        if (string.IsNullOrEmpty(text))
        {
            Message = "Nothing to copy: the cell is empty";
            return;
        }
        if (!SetClipboard(text)) return;
        var line = text.ReplaceLineEndings(" ");
        Message = $"Copied: {(line.Length > 60 ? line[..60] + "…" : line)}";
    }

    public void CopyRow(TableRow row)
    {
        try
        {
            if (SetClipboard(Table.ToCsv(row))) Message = $"Copied row {row.Name} as CSV";
        }
        catch (Exception e)
        {
            Log.Error(e, "Table: writing row {Row} of {Table} as CSV failed", row.Name, Table.Name);
            Message = $"Couldn't write this row as CSV: {e.Message}";
        }
    }

    private bool SetClipboard(string text)
    {
        try
        {
            Clipboard.SetText(text);
            return true;
        }
        catch (Exception e)
        {
            // Another app can hold the clipboard.
            Log.Warning(e, "Table: clipboard access failed");
            Message = $"Couldn't copy: {e.Message}";
            return false;
        }
    }

    /// <summary>Opens a referenced asset in a new tab, like clicking its path in the JSON.</summary>
    public async void GoTo(TableReference reference, string row = null)
    {
        if (row != null && string.Equals(reference.PackagePath, PackagePath, StringComparison.OrdinalIgnoreCase))
        {
            GoToRow(row);
            return;
        }

        var cue4Parse = ApplicationService.ApplicationView.CUE4Parse;
        try
        {
            var path = cue4Parse.Provider.FixPath(reference.PackagePath);
            await ApplicationService.ThreadWorkerView.Begin(token => cue4Parse.ExtractAndScroll(token, path, reference.ObjectName));
            if (row != null && cue4Parse.TabControl.SelectedTab?.Viewer is TableViewerViewModel other && other != this) other.GoToRow(row);
        }
        catch (Exception e)
        {
            Log.Error(e, "Table: couldn't open {Path}", reference.Path);
            Message = $"Couldn't open {reference.ObjectName}: {e.Message}";
        }
    }

    /// <summary>Shows a row by name. A filter that hides it is removed.</summary>
    public async void GoToRow(string name)
    {
        // Row names are FNames: case doesn't matter.
        var row = Table.Rows.FirstOrDefault(r => string.Equals(r.Name, name, StringComparison.OrdinalIgnoreCase));
        if (row == null)
        {
            Message = $"There's no row \"{name}\" in {Table.Name}";
            return;
        }
        if (!Rows.Contains(row))
        {
            Filter = "";
            _update?.Cancel();
            var (column, descending) = (SortColumn, SortDescending);
            Rows = await Task.Run(() => Table.Select(null, column, descending));
        }
        Popup.Close(); // it belongs to another row
        PendingRow = row;
        RowRequested?.Invoke();
    }
}

/// <summary>The popup over the table: a path of pages, of which the last is shown.</summary>
public class TablePopupViewModel(TableViewerViewModel owner) : ViewModel
{
    public TableViewerViewModel Owner { get; } = owner;
    public ObservableCollection<TablePopupPage> Pages { get; } = [];
    public TablePopupPage Page => Pages.LastOrDefault();
    public bool IsOpen => Pages.Count > 0;
    public bool CanGoBack => Pages.Count > 1;

    /// <summary>Starts over with one page (clicked in the table).</summary>
    public void Open(TablePopupPage page) => Show(0, page);

    /// <summary>Goes one level deeper (clicked in the popup).</summary>
    public void Push(TablePopupPage page) => Show(Pages.Count, page);

    public void Back()
    {
        if (CanGoBack) Show(Pages.Count - 1, null);
    }

    public void GoTo(TablePopupPage page)
    {
        var index = Pages.IndexOf(page);
        if (index >= 0) Show(index + 1, null);
    }

    public void Close() => Show(0, null);

    /// <summary>Keeps the first pages and adds one. Removed pages let go of what they loaded.</summary>
    private void Show(int keep, TablePopupPage page)
    {
        while (Pages.Count > keep)
        {
            var removed = Pages[^1];
            Pages.RemoveAt(Pages.Count - 1);
            removed.Dispose();
        }
        if (page != null) Pages.Add(page);
        for (var i = 0; i < Pages.Count; i++) Pages[i].IsLast = i == Pages.Count - 1;
        RaisePropertyChanged(nameof(Page));
        RaisePropertyChanged(nameof(IsOpen));
        RaisePropertyChanged(nameof(CanGoBack));
    }
}

public abstract class TablePopupPage(string title) : ViewModel, IDisposable
{
    public string Title { get; } = title;

    private bool _isLast;
    public bool IsLast
    {
        get => _isLast;
        set => SetProperty(ref _isLast, value);
    }

    public virtual void Dispose() { }
}

/// <summary>The inside of a struct, array, set or map.</summary>
public class TableDetailsPage(string title, TableModel table) : TablePopupPage(title)
{
    public TableModel Table { get; } = table;
}
