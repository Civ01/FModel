using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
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
        if (ViewModel?.ProblemsReport is { Length: > 0 } report) Clipboard.SetText(report);
    }

    private void OnCopyGraphClick(object sender, RoutedEventArgs e) => ViewModel?.CopyOpenedGraph();

    private void OnCopySelectionClick(object sender, RoutedEventArgs e) => ViewModel?.CopySelection();

    private void OnClearSelectionClick(object sender, RoutedEventArgs e)
    {
        if (ViewModel?.GraphScene.ClearSelection() == true) GraphCanvas.InvalidateVisual();
    }

    private void OnCanvasKeyDown(object sender, KeyEventArgs e)
    {
        if (ViewModel == null || Keyboard.Modifiers != ModifierKeys.Control) return;
        switch (e.Key)
        {
            case Key.C when ViewModel.HasSelection:
                ViewModel.CopySelection();
                e.Handled = true;
                break;
            case Key.A when ViewModel.HasGraph:
                ViewModel.GraphScene.SelectAll();
                GraphCanvas.InvalidateVisual();
                e.Handled = true;
                break;
        }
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
