using System.Linq;
using System.Windows;
using System.Windows.Controls;
using CUE4Parse.FileProvider.Objects;
using FModel.Services;
using FModel.ViewModels.Viewers;
using FModel.Viewers.Core;
using FModel.Viewers.RefGraph;

namespace FModel.Views.Resources.Controls.Viewers;

public partial class RefGraphViewerView : UserControl
{
    private RefNode _menuNode;

    public RefGraphViewerView()
    {
        InitializeComponent();
    }

    private RefGraphViewerViewModel ViewModel => DataContext as RefGraphViewerViewModel;

    private void OnCanvasContextMenuOpening(object sender, ContextMenuEventArgs e)
    {
        // A node under the pointer gets the node menu, empty space the canvas menu.
        _menuNode = GraphCanvas.ContextItem as RefNode;
        var menu = (ContextMenu) FindResource(_menuNode != null ? "NodeMenu" : "CanvasMenu");
        menu.DataContext = DataContext;
        GraphCanvas.ContextMenu = menu;
    }

    private void OnNodeActivated(object sender, object item)
    {
        if (item is RefNode node) OpenAsset(node);
    }

    private bool TryGetMenuFile(out GameFile file)
    {
        file = null;
        return _menuNode != null && ViewModel?.TryGetFile(_menuNode, out file) == true;
    }

    private void OpenAsset(RefNode node)
    {
        if (ViewModel?.TryGetFile(node, out var file) != true) return;
        _ = ApplicationService.ThreadWorkerView.Begin(token => ApplicationService.ApplicationView.CUE4Parse.Extract(token, file, true));
    }

    private void OnOpenAsset(object sender, RoutedEventArgs e)
    {
        if (_menuNode != null) OpenAsset(_menuNode);
    }

    private void OnReRoot(object sender, RoutedEventArgs e)
    {
        if (_menuNode != null) ViewModel?.ReRoot(_menuNode);
    }

    private void OnExpand(object sender, RoutedEventArgs e)
    {
        if (_menuNode != null) ViewModel?.Expand(_menuNode);
    }

    private void OnShowRefGraphInNewTab(object sender, RoutedEventArgs e)
    {
        if (!TryGetMenuFile(out var file)) return;
        _ = ApplicationService.ThreadWorkerView.Begin(token => ApplicationService.ApplicationView.CUE4Parse.ShowRefGraph(token, file));
    }

    private void OnFindReferences(object sender, RoutedEventArgs e)
    {
        if (!TryGetMenuFile(out var file)) return;
        _ = ApplicationService.ThreadWorkerView.Begin(_ => ApplicationService.ApplicationView.CUE4Parse.FindReferences(file));
    }

    private void OnCopyPath(object sender, RoutedEventArgs e)
    {
        if (_menuNode != null) Clipboard.SetText(_menuNode.Path);
    }

    private void OnCopyName(object sender, RoutedEventArgs e)
    {
        if (_menuNode != null) Clipboard.SetText(_menuNode.Name);
    }

    private void OnShowInExplorer(object sender, RoutedEventArgs e)
    {
        if (!TryGetMenuFile(out var file)) return;

        var folder = ApplicationService.ApplicationView.CustomDirectories.GoToCommand.JumpTo(file.Directory);
        if (folder == null) return;

        folder.SearchText = string.Empty;
        folder.SelectedCategory = EAssetCategory.All;

        var mainWindow = MainWindow.Instance;
        mainWindow.SelectFolder(folder);
        var asset = folder.AssetsList.Assets.FirstOrDefault(x => x.Asset == file);
        if (asset != null) mainWindow.SelectAsset(asset);
    }

    private void OnStopResolveClick(object sender, RoutedEventArgs e) => ViewModel?.StopTypeResolution();

    private void OnFitClick(object sender, RoutedEventArgs e) => GraphCanvas.FitToView();

    private void OnExportViewportClick(object sender, RoutedEventArgs e) => Export(SceneImageExporter.Area.Viewport);

    private void OnExportContentClick(object sender, RoutedEventArgs e) => Export(SceneImageExporter.Area.Content);

    private void Export(SceneImageExporter.Area area)
    {
        if (ViewModel is not { Owner: not null } viewer) return;
        var png = GraphCanvas.ExportPng(area);
        if (png != null) viewer.Owner.SaveViewerImage(png, viewer.Title, true);
    }
}
