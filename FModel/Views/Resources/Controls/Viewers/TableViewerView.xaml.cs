using System;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using FModel.ViewModels.Viewers;
using FModel.Viewers.Tables;

namespace FModel.Views.Resources.Controls.Viewers;

public partial class TableViewerView : UserControl
{
    private TableGrid _menuGrid;

    public TableViewerView()
    {
        InitializeComponent();
        DataContextChanged += OnDataContextChanged;
        Area.SizeChanged += (_, _) => PopupBorder.Width = Math.Clamp(Area.ActualWidth * 0.5, 300, 620);
        Loaded += (_, _) => ShowPendingRow();
        Unloaded += (_, _) => { if (ViewModel is { } viewer) viewer.Scroll = MainGrid.Scroll; };
    }

    private TableViewerViewModel ViewModel => DataContext as TableViewerViewModel;

    private void OnDataContextChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (e.OldValue is TableViewerViewModel old)
        {
            old.RowRequested -= ShowPendingRow;
            old.Scroll = MainGrid.Scroll;
        }
        if (e.NewValue is not TableViewerViewModel viewer) return;
        viewer.RowRequested += ShowPendingRow;
        Dispatcher.BeginInvoke(DispatcherPriority.Loaded, () =>
        {
            if (ViewModel != viewer) return;
            MainGrid.ShowSort(viewer.SortColumn, viewer.SortDescending);
            MainGrid.Scroll = viewer.Scroll;
        });
        ShowPendingRow();
    }

    private void ShowPendingRow()
    {
        if (ViewModel is not { PendingRow: { } row } viewer || !IsLoaded) return;
        viewer.PendingRow = null;
        Dispatcher.BeginInvoke(DispatcherPriority.Loaded, () => MainGrid.ShowRow(row));
    }

    private void OnHeaderClicked(object sender, int column)
    {
        if (ViewModel is not { } viewer) return;
        viewer.SortBy(column);
        MainGrid.ShowSort(viewer.SortColumn, viewer.SortDescending);
    }

    // ---- cells of the table and of the popup ----

    private void OnPopupGridLoaded(object sender, RoutedEventArgs e)
    {
        var grid = (TableGrid) sender;
        // Loaded can come more than once for the same grid.
        grid.CellClicked -= OnCellClicked;
        grid.CellClicked += OnCellClicked;
        grid.ContextMenuOpening -= OnMenuOpening;
        grid.ContextMenuOpening += OnMenuOpening;
    }

    private void OnCellClicked(object sender, TableCellEventArgs cell)
    {
        if (!cell.OnButton) ViewModel?.Copy(cell.Text);
        else if (cell.Value.Kind == TableValueKind.Details) ShowDetails((TableGrid) sender, cell);
        else if (cell.Value.CanOpen) ViewModel?.GoTo(cell.Value.Reference);
    }

    private void OnMenuOpening(object sender, ContextMenuEventArgs e)
    {
        _menuGrid = (TableGrid) sender;
        if (e.Handled || _menuGrid.MenuCell is not { } cell || _menuGrid.ContextMenu is not { } menu) return;
        var value = cell.Value;
        var row = value.RowHandle;
        var canGo = value.CanOpen || row != null;
        Item(menu, "GoToItem").Header = row is { } handle ? $"Go To Row {handle.Row.Replace("_", "__")}" : "Go To";
        Show(menu, "GoToItem", canGo);
        Show(menu, "DetailsItem", value.Kind == TableValueKind.Details);
        var canPreview = value.CanOpen && TablePreviewPage.Supports(value.Reference);
        Show(menu, "PreviewItem", canPreview);
        Show(menu, "CopySeparator", canGo || canPreview || value.Kind == TableValueKind.Details);
        Show(menu, "CopyRowItem", _menuGrid.Table.HasCsv);

        static MenuItem Item(ContextMenu menu, string name) => menu.Items.OfType<MenuItem>().First(i => i.Name == name);
        static void Show(ContextMenu menu, string name, bool visible) =>
            menu.Items.OfType<FrameworkElement>().First(i => i.Name == name).Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
    }

    private void OnGoToClick(object sender, RoutedEventArgs e)
    {
        if (_menuGrid?.MenuCell is not { } cell) return;
        if (cell.Value.RowHandle is { } handle) ViewModel?.GoTo(handle.Table, handle.Row);
        else ViewModel?.GoTo(cell.Value.Reference);
    }

    private void OnDetailsClick(object sender, RoutedEventArgs e)
    {
        if (_menuGrid?.MenuCell is { } cell) ShowDetails(_menuGrid, cell);
    }

    private void OnPreviewClick(object sender, RoutedEventArgs e)
    {
        if (_menuGrid?.MenuCell is { } cell) ShowPage(_menuGrid, cell, new TablePreviewPage(cell.Value.Reference));
    }

    private void OnCopyClick(object sender, RoutedEventArgs e)
    {
        if (_menuGrid?.MenuCell is { } cell) ViewModel?.Copy(cell.Text);
    }

    private void OnCopyRowClick(object sender, RoutedEventArgs e)
    {
        if (_menuGrid?.MenuCell is { } cell) ViewModel?.CopyRow(cell.Row);
    }

    // ---- popup ----

    private void ShowDetails(TableGrid grid, TableCellEventArgs cell)
    {
        // From the table: "Row_1 · Stats". Inside the popup the path already says where we are.
        var title = grid != MainGrid ? cell.Row.Name : grid.Table.Columns[cell.Column];
        ShowPage(grid, cell, new TableDetailsPage(grid == MainGrid ? $"{cell.Row.Name} · {title}" : title, cell.Value.Details(title)));
    }

    private void ShowPage(TableGrid grid, TableCellEventArgs cell, TablePopupPage page)
    {
        if (ViewModel is not { } viewer) return;
        if (grid != MainGrid)
        {
            viewer.Popup.Push(page);
            return;
        }
        // On the other side of the clicked cell, so that it stays visible.
        PopupBorder.HorizontalAlignment = Mouse.GetPosition(Area).X > Area.ActualWidth / 2 ? HorizontalAlignment.Left : HorizontalAlignment.Right;
        viewer.Popup.Open(page);
    }

    private void OnPopupCloseClick(object sender, RoutedEventArgs e) => ViewModel?.Popup.Close();

    private void OnPopupBackClick(object sender, RoutedEventArgs e) => ViewModel?.Popup.Back();

    private void OnCrumbClick(object sender, MouseButtonEventArgs e)
    {
        if (((FrameworkElement) sender).DataContext is TablePopupPage page) ViewModel?.Popup.GoTo(page);
    }

    private void OnPlayClick(object sender, RoutedEventArgs e) => (ViewModel?.Popup.Page as TablePreviewPage)?.Play();

    // ---- keys ----

    private void OnPreviewViewerKeyDown(object sender, KeyEventArgs e)
    {
        if (ViewModel is not { } viewer) return;
        switch (e.Key)
        {
            case Key.F when Keyboard.Modifiers == ModifierKeys.Control:
                FilterBox.Focus();
                FilterBox.SelectAll();
                break;
            case Key.Escape when viewer.Popup.IsOpen:
                viewer.Popup.Close();
                MainGrid.Focus();
                break;
            case Key.Back when viewer.Popup.CanGoBack && !FilterBox.IsKeyboardFocusWithin:
                viewer.Popup.Back();
                break;
            default:
                return;
        }
        e.Handled = true;
    }

    private void OnFilterKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Escape || ViewModel is not { } viewer) return;
        viewer.Filter = "";
        MainGrid.Focus();
        e.Handled = true;
    }
}
