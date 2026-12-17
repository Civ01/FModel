using System.Windows;
using System.Windows.Controls;
using FModel.ViewModels.Viewers;
using FModel.Viewers.BlueprintGraph;
using FModel.Viewers.Core;
using UEBlueprintGraphViewer.Nodes;

namespace FModel.Views.Resources.Controls.Viewers;

public partial class BlueprintGraphViewerView : UserControl
{
    private BPNode _menuNode;

    public BlueprintGraphViewerView()
    {
        InitializeComponent();
    }

    private BlueprintGraphViewerViewModel ViewModel => DataContext as BlueprintGraphViewerViewModel;

    private void OnCanvasContextMenuOpening(object sender, ContextMenuEventArgs e)
    {
        _menuNode = GraphCanvas.ContextItem as BPNode;
        var menu = (ContextMenu) FindResource(_menuNode != null ? "NodeMenu" : "CanvasMenu");
        menu.DataContext = DataContext;
        GraphCanvas.ContextMenu = menu;
    }

    private void OnCopyNodeName(object sender, RoutedEventArgs e)
    {
        if (_menuNode?.Name is { Length: > 0 } name) Clipboard.SetText(name);
    }

    private void OnCopyNodeClass(object sender, RoutedEventArgs e)
    {
        if (_menuNode != null) Clipboard.SetText(_menuNode.NodeType ?? BlueprintGraphColors.ClassName(_menuNode));
    }

    private void OnCopyProblemsClick(object sender, RoutedEventArgs e)
    {
        if (ViewModel?.ProblemsDetail is { Length: > 0 } detail) Clipboard.SetText(detail);
    }

    private void OnEnableScriptDataClick(object sender, RoutedEventArgs e) => ViewModel?.EnableScriptData();

    private void OnReloadClick(object sender, RoutedEventArgs e) => ViewModel?.Reload();

    private void OnFitClick(object sender, RoutedEventArgs e) => GraphCanvas.FitToView();

    private void OnExportViewportClick(object sender, RoutedEventArgs e) => Export(SceneImageExporter.Area.Viewport);

    private void OnExportContentClick(object sender, RoutedEventArgs e) => Export(SceneImageExporter.Area.Content);

    private void Export(SceneImageExporter.Area area)
    {
        if (ViewModel is not { Owner: not null } viewer) return;
        var png = GraphCanvas.ExportPng(area);
        if (png != null) viewer.Owner.SaveViewerImage(png, $"{viewer.Title} {viewer.SelectedPage}", true);
    }
}
