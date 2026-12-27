using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Threading;
using FModel.ViewModels.Viewers;

namespace FModel.Views.Resources.Controls.Viewers;

/// <summary>
/// The popup of the table viewer, also used by itself for the layout of Blueprint structs and enums and for a Blueprint's members. Lies over its parent and
/// takes a part of the width.
/// </summary>
public partial class TablePopup : UserControl
{
    private FrameworkElement _area;

    public TablePopup()
    {
        InitializeComponent();
        Loaded += (_, _) =>
        {
            if (_area != null) _area.SizeChanged -= OnAreaSizeChanged;
            _area = VisualParentOf(this);
            if (_area == null) return;
            _area.SizeChanged += OnAreaSizeChanged;
            PlaceGrips();
            Fit();
        };
        Unloaded += (_, _) =>
        {
            if (_area != null) _area.SizeChanged -= OnAreaSizeChanged;
            _area = null;
        };
        DataContextChanged += (_, e) =>
        {
            if (e.OldValue is TablePopupViewModel old) old.PropertyChanged -= OnPageChanged;
            if (e.NewValue is TablePopupViewModel popup) popup.PropertyChanged += OnPageChanged;
        };
    }

    // The focused cell goes away with its page. Without the focus, Backspace and Esc would end up in FModel's file list.
    private void OnPageChanged(object sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(TablePopupViewModel.Page) && ViewModel is { CanGoBack: true }) TakeFocus(); // came from a click in here
    }

    private void TakeFocus() => Dispatcher.BeginInvoke(DispatcherPriority.Input, () => Focus());

    private static FrameworkElement VisualParentOf(DependencyObject element) => System.Windows.Media.VisualTreeHelper.GetParent(element) as FrameworkElement;

    private void OnAreaSizeChanged(object sender, SizeChangedEventArgs e) => Fit();

    /// <summary>Part of the parent's width to take, at most.</summary>
    public double WidthShare { get; set; } = 0.5;

    // ---- size ----

    private const double SmallestWidth = 300, SmallestHeight = 120, AutomaticHeight = 460;

    // What the user dragged, until FModel is closed: the next Blueprint's list opens as big as this one. By width share, as lists of members and
    // details of a cell are different things. NaN = automatic.
    private static readonly Dictionary<double, Size> Sizes = [];

    private Size UserSize
    {
        get => Sizes.GetValueOrDefault(WidthShare, new Size(double.NaN, double.NaN));
        set => Sizes[WidthShare] = value;
    }

    /// <summary>The user's size as far as it fits; else a part of the width and as high as the content.</summary>
    private void Fit()
    {
        if (_area == null) return;
        var (width, height) = (UserSize.Width, UserSize.Height);
        var (freeWidth, freeHeight) = (Math.Max(SmallestWidth, _area.ActualWidth - Margin.Left - Margin.Right), Math.Max(SmallestHeight, _area.ActualHeight - Margin.Top - Margin.Bottom));
        Width = double.IsNaN(width) ? Math.Clamp(_area.ActualWidth * WidthShare, SmallestWidth, 1240 * WidthShare) : Math.Clamp(width, SmallestWidth, freeWidth);
        Height = double.IsNaN(height) ? double.NaN : Math.Clamp(height, SmallestHeight, freeHeight);
        MaxHeight = double.IsNaN(height) ? AutomaticHeight : double.PositiveInfinity;
    }

    private bool GripOnLeft => HorizontalAlignment != HorizontalAlignment.Left;
    private bool GripOnTop => VerticalAlignment == VerticalAlignment.Bottom;

    /// <summary>The sides away from the ones the popup is aligned to.</summary>
    public void PlaceGrips()
    {
        SideGrip.HorizontalAlignment = CornerGrip.HorizontalAlignment = GripOnLeft ? HorizontalAlignment.Left : HorizontalAlignment.Right;
        EdgeGrip.VerticalAlignment = CornerGrip.VerticalAlignment = GripOnTop ? VerticalAlignment.Top : VerticalAlignment.Bottom;
        CornerGrip.Cursor = GripOnLeft == GripOnTop ? Cursors.SizeNWSE : Cursors.SizeNESW;
    }

    private void OnGripDrag(object sender, DragDeltaEventArgs e)
    {
        // The deltas are relative to the grip, which moves along.
        var size = UserSize;
        if (sender != EdgeGrip) size.Width = Math.Max(SmallestWidth, ActualWidth + (GripOnLeft ? -e.HorizontalChange : e.HorizontalChange));
        if (sender != SideGrip) size.Height = Math.Max(SmallestHeight, ActualHeight + (GripOnTop ? -e.VerticalChange : e.VerticalChange));
        UserSize = size;
        Fit();
    }

    private void OnGripDoubleClick(object sender, MouseButtonEventArgs e)
    {
        UserSize = new Size(sender == EdgeGrip ? UserSize.Width : double.NaN, sender == SideGrip ? UserSize.Height : double.NaN);
        Fit();
    }

    private TablePopupViewModel ViewModel => DataContext as TablePopupViewModel;

    private void OnCloseClick(object sender, RoutedEventArgs e) => ViewModel?.Close();

    private void OnBackClick(object sender, RoutedEventArgs e) 
    {
        ViewModel?.Back();
        TakeFocus();
    }

    private void OnCrumbClick(object sender, MouseButtonEventArgs e)
    {
        if (((FrameworkElement) sender).DataContext is not TablePopupPage page) return;
        ViewModel?.GoTo(page);
        TakeFocus();
    }

    // C++ defaults come in after the list is on screen.
    private void OnMembersGridLoaded(object sender, RoutedEventArgs e)
    {
        if (sender is not TableGrid { DataContext: BlueprintMembersPage page } grid) return;
        page.ValuesChanged = () =>
        {
            grid.Reload();
            grid.ShowSort(page.SortColumn, page.SortDescending);
        };
    }

    private void OnPlayClick(object sender, RoutedEventArgs e) => (ViewModel?.Page as TablePreviewPage)?.Play();

    private void OnMembersHeaderClicked(object sender, int column)
    {
        if (ViewModel?.Page is not BlueprintMembersPage page || sender is not TableGrid grid) return;
        page.SortBy(column);
        grid.ShowSort(page.SortColumn, page.SortDescending);
    }

    private static TextBox FindFilter(DependencyObject element)
    {
        for (var i = 0; i < System.Windows.Media.VisualTreeHelper.GetChildrenCount(element); i++)
        {
            var child = System.Windows.Media.VisualTreeHelper.GetChild(element, i);
            if ((child is TextBox { Tag: "Filter" } found ? found : FindFilter(child)) is { } box) return box;
        }
        return null;
    }

    private void OnPreviewPopupKeyDown(object sender, KeyEventArgs e)
    {
        var filter = e.OriginalSource as TextBox;
        if (e.Key == Key.F && Keyboard.Modifiers == ModifierKeys.Control)
        {
            if (FindFilter(this) is not { } box) return;
            box.Focus();
            box.SelectAll();
        }
        else if (filter != null)
        {
            if (e.Key != Key.Escape) return; // Backspace is for the text
            if (filter.Text.Length > 0) filter.Clear();
            else ViewModel?.Close();
        }
        else if (e.Key == Key.Escape) ViewModel?.Close();
        else if (e.Key == Key.Back) OnBackClick(sender, null);
        else return;
        e.Handled = true;
    }
}
