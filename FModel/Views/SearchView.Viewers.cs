using System.Windows;
using CUE4Parse.FileProvider.Objects;

namespace FModel.Views;

/// <summary>The menu items of our viewers.</summary>
public partial class SearchView
{
    private async void OnShowBlueprintGraph(object sender, RoutedEventArgs e)
    {
        if (CurrentListView?.SelectedItem is not GameFile entry)
            return;

        WindowState = WindowState.Minimized;
        await _threadWorkerView.Begin(cancellationToken => _applicationView.CUE4Parse.ShowBlueprintGraph(cancellationToken, entry));
        MainWindow.Instance.Activate();
    }

    private async void OnShowWidgetPreview(object sender, RoutedEventArgs e)
    {
        if (CurrentListView?.SelectedItem is not GameFile entry)
            return;

        WindowState = WindowState.Minimized;
        await _threadWorkerView.Begin(cancellationToken => _applicationView.CUE4Parse.ShowWidgetPreview(cancellationToken, entry));
        MainWindow.Instance.Activate();
    }

    private async void OnShowRefGraph(object sender, RoutedEventArgs e)
    {
        if (CurrentListView?.SelectedItem is not GameFile entry)
            return;

        WindowState = WindowState.Minimized;
        await _threadWorkerView.Begin(cancellationToken => _applicationView.CUE4Parse.ShowRefGraph(cancellationToken, entry));
        MainWindow.Instance.Activate();
    }
}
