using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using FModel.ViewModels.Viewers;

namespace FModel.Views.Resources.Controls.Viewers;

public partial class TableViewerView : UserControl
{
    public TableViewerView()
    {
        InitializeComponent();
        DataContextChanged += OnDataContextChanged;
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

    // On the other side of the clicked cell, so that it stays visible.
    private void OnPopupOpening()
    {
        Popup.HorizontalAlignment = Mouse.GetPosition(Area).X > Area.ActualWidth / 2 ? HorizontalAlignment.Left : HorizontalAlignment.Right;
        Popup.PlaceGrips();
    }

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
