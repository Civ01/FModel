using System;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using FModel.Framework;
using FModel.Services;
using FModel.Viewers.Core;
using FModel.Viewers.Tables;
using Serilog;

namespace FModel.ViewModels.Viewers;

/// <summary>Base for viewers made of <see cref="TableModel"/>s: what can be done with a cell, and the popup.</summary>
public abstract class TableHostViewModel : ViewerViewModel
{
    public override IViewerScene Scene => null; // drawn by WPF, not on a canvas

    /// <summary>Package of the table ("/Game/Data/DT_Items"), to recognize references to itself.</summary>
    public string PackagePath { get; }

    private string _message;
    /// <summary>Result of the last copy or a problem, next to the row count.</summary>
    public string Message
    {
        get => _message;
        protected set
        {
            if (SetProperty(ref _message, value)) RaisePropertyChanged(nameof(PopupMessage));
        }
    }

    /// <summary>The same inside the popup, if that's all there is to see.</summary>
    public string PopupMessage => IsOverlay ? Message : null;

    public TablePopupViewModel Popup { get; }

    protected TableHostViewModel(string packagePath)
    {
        PackagePath = packagePath;
        Popup = new TablePopupViewModel(this);
    }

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

    public void CopyRow(TableModel table, TableRow row)
    {
        try
        {
            if (SetClipboard(table.ToCsv(row))) Message = $"Copied row {row.Name} as CSV";
        }
        catch (Exception e)
        {
            Log.Error(e, "Table: writing row {Row} of {Table} as CSV failed", row.Name, table.Name);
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
            if (row != null && cue4Parse.TabControl.SelectedTab?.Viewer is TableHostViewModel other && other != this) other.GoToRow(row);
        }
        catch (Exception e)
        {
            Log.Error(e, "Table: couldn't open {Path}", reference.Path);
            Message = $"Couldn't open {reference.ObjectName}: {e.Message}";
        }
    }

    /// <summary>Closes the popup, or the whole viewer if that's all it is. An overlay keeps its pages for "Show Layout".</summary>
    public virtual void ClosePopup()
    {
        if (IsOverlay) Owner?.CloseViewer();
        else Popup.Clear();
    }

    /// <summary>Lets go of a texture or sound that's shown.</summary>
    public override void Release() => Popup.Clear();

    /// <summary>Whether the rows of a table are members that can be looked for in an open Blueprint graph.</summary>
    public virtual bool CanFind(TableModel table) => false;
    public virtual void FindInGraph(TableRow row) { }

    /// <summary>Shows a row by name, in viewers that have rows to go to.</summary>
    public virtual void GoToRow(string name) { }

    /// <summary>Looks into a value in the popup: a new path, or one level deeper.</summary>
    public async void ShowDetails(string title, TableValue value, bool deeper)
    {
        try
        {
            var page = Popup.Page;
            var table = value.TypeName == null ? value.Details(title) : await Task.Run(() => value.Details(title));
            if (Popup.Page != page) return; // something else was opened meanwhile
            ShowPage(new TableDetailsPage(value.TypeName ?? title, table), deeper);
        }
        catch (Exception e)
        {
            Log.Error(e, "Table: couldn't show {Title}", title);
            Message = $"Couldn't show {title}: {e.Message}";
        }
    }

    public void ShowPage(TablePopupPage page, bool deeper)
    {
        if (deeper) Popup.Push(page);
        else Popup.Open(page);
    }
}

/// <summary>Layout of a Blueprint struct or enum, over the bottom right corner of its JSON.</summary>
public class TypeLayoutViewModel : TableHostViewModel
{
    public override string Title => "Layout";
    public override bool IsOverlay => true;

    public TypeLayoutViewModel(TableModel layout, string packagePath) : base(packagePath)
    {
        Popup.Open(new TableDetailsPage($"{layout.Name} · {layout.Description}", layout));
        if (layout.Problem != null) Message = $"Incomplete: {layout.Problem}";
    }
}

/// <summary>The popup over the table: a path of pages, of which the last is shown.</summary>
public class TablePopupViewModel(TableHostViewModel owner) : ViewModel
{
    public TableHostViewModel Owner { get; } = owner;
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

    public void Close() => Owner.ClosePopup();
    public void Clear() => Show(0, null);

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
    private string _title = title;
    public string Title
    {
        get => _title;
        protected set => SetProperty(ref _title, value);
    }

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
