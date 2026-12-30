using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using FModel.Viewers.Tables;
using Serilog;

namespace FModel.ViewModels.Viewers;

/// <summary>
/// A string table or data table. Sorting and filtering run off the UI thread; cells are read from the parsed table as they're
/// shown. The popup looks into a cell: the inside of structs and containers, or a preview of a texture or sound.
/// </summary>
public class TableViewerViewModel : TableHostViewModel
{
    private CancellationTokenSource _update;

    public override string Title => "Table";

    public TableModel Table { get; }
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

    /// <summary>Asks the view to scroll to a row; <see cref="PendingRow"/> keeps it until a view exists.</summary>
    public event Action RowRequested;
    public TableRow PendingRow { get; set; }
    /// <summary>Where the view was scrolled to. Tabs share one view, so it has to be put back.</summary>
    public Point Scroll { get; set; }

    public TableViewerViewModel(TableModel table, string packagePath) : base(packagePath)
    {
        Table = table;
        _rows = table.Rows;
        if (table.Problem != null) Message = $"Incomplete: {table.Problem}";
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

    /// <summary>Shows a row by name. A filter that hides it is removed.</summary>
    public override async void GoToRow(string name)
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
