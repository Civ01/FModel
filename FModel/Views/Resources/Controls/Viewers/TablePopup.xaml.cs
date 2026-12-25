using System;
using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using FModel.ViewModels.Viewers;

namespace FModel.Views.Resources.Controls.Viewers;

/// <summary>
/// The popup of the table viewer, also used by itself for the layout of Blueprint structs and enums. Lies over its parent and
/// takes at most half of the width.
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
            FitWidth();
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

    private void OnAreaSizeChanged(object sender, SizeChangedEventArgs e) => FitWidth();
    private void FitWidth() => Width = Math.Clamp(_area.ActualWidth * 0.5, 300, 620);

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

    private void OnPlayClick(object sender, RoutedEventArgs e) => (ViewModel?.Page as TablePreviewPage)?.Play();

    private void OnPreviewPopupKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape) ViewModel?.Close();
        else if (e.Key == Key.Back) OnBackClick(sender, null);
        else return;
        e.Handled = true;
    }
}
