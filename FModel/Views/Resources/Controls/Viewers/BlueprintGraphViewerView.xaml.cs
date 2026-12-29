using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using CUE4Parse.FileProvider.Objects;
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
        MembersArea.IsVisibleChanged += OnMembersVisibleChanged;
        DataContextChanged += (_, _) => TakeFocus();
        Loaded += (_, _) => TakeFocus();
        // Alt+Left and the mouse's back button. Without anything to go back to, the window's own handler gets it (FModel's explorer).
        CommandBindings.Add(new CommandBinding(NavigationCommands.BrowseBack, (_, _) => ViewModel?.GoBack(), (_, e) =>
        {
            e.CanExecute = ViewModel?.CanGoBack == true;
            e.ContinueRouting = !e.CanExecute;
        }));
    }

    private BlueprintGraphViewerViewModel ViewModel => DataContext as BlueprintGraphViewerViewModel;

    private void OnCanvasContextMenuOpening(object sender, ContextMenuEventArgs e)
    {
        _menuNode = GraphCanvas.ContextItem as BPNode;
        if (_menuNode != null) ViewModel?.SetMenuNode(_menuNode);
        var menu = (ContextMenu) FindResource(_menuNode != null ? "NodeMenu" : "CanvasMenu");
        menu.DataContext = DataContext;
        GraphCanvas.ContextMenu = menu;
    }

    private void OnNodeActivated(object sender, object item)
    {
        if (item is BPNode node) ViewModel?.GoToDefinition(node, Choose);
    }

    private void OnGoToDefinitionClick(object sender, RoutedEventArgs e)
    {
        if (_menuNode != null) ViewModel?.GoToDefinition(_menuNode, Choose);
    }

    /// <summary>Lists Blueprints at the pointer, with their folders.</summary>
    private void Choose(string title, IReadOnlyList<GameFile> files, Action<GameFile> picked)
    {
        if (!IsVisible) return; // another tab was opened meanwhile
        var menu = (ContextMenu) FindResource("ChoiceMenu");
        menu.PlacementTarget = GraphCanvas;
        menu.Items.Add(new MenuItem { Header = new TextBlock { Text = title }, IsEnabled = false });
        menu.Items.Add(new Separator());
        foreach (var file in files)
        {
            // A TextBlock, as a plain text would lose its first underscore (access keys).
            var item = new MenuItem { Header = new TextBlock { Text = file.NameWithoutExtension }, InputGestureText = file.Directory, ToolTip = file.Path };
            item.Click += (_, _) => picked(file);
            menu.Items.Add(item);
        }
        menu.IsOpen = true;
    }

    private void OnBackClick(object sender, RoutedEventArgs e) => ViewModel?.GoBack();

    /// <summary>After a jump from another tab the keyboard belongs to the graph, or Alt+Left would be the window's.</summary>
    private void TakeFocus()
    {
        if (!IsLoaded || ViewModel is not { TakesFocus: true } viewer) return;
        viewer.TakesFocus = false;
        Dispatcher.BeginInvoke(DispatcherPriority.Input, () => GraphCanvas.Focus());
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

    /// <summary>Whether an element is part of a Blueprint viewer. The main window leaves F3 to the viewer then.</summary>
    public static bool Contains(object element)
    {
        var current = element as Visual as DependencyObject;
        while (current is not null and not BlueprintGraphViewerView) current = VisualTreeHelper.GetParent(current);
        return current != null;
    }

    private void OnPreviewViewerKeyDown(object sender, KeyEventArgs e)
    {
        if (ViewModel is not { HasGraph: true } viewer || MembersPopup.IsKeyboardFocusWithin) return;
        switch (e.Key)
        {
            case Key.F when Keyboard.Modifiers == ModifierKeys.Control:
                OpenFind();
                break;
            case Key.F3 when Keyboard.Modifiers is ModifierKeys.None or ModifierKeys.Shift:
                if (viewer.IsSearchOpen && !string.IsNullOrWhiteSpace(viewer.SearchText)) viewer.FindNext(Keyboard.Modifiers == ModifierKeys.Shift);
                else OpenFind();
                break;
            default:
                return;
        }
        e.Handled = true;
    }

    private void OnFindBoxKeyDown(object sender, KeyEventArgs e)
    {
        switch (e.Key)
        {
            case Key.Enter:
                ViewModel?.FindNext(Keyboard.Modifiers == ModifierKeys.Shift);
                break;
            case Key.Escape:
                CloseFind();
                break;
            default:
                return;
        }
        e.Handled = true;
    }

    private void OnHoverFontSizeKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key is not (Key.Enter or Key.Escape)) return;
        // Leaving the box applies what's in it.
        if (e.Key == Key.Escape) ((TextBox) sender).GetBindingExpression(TextBox.TextProperty)?.UpdateTarget();
        GraphCanvas.Focus();
        e.Handled = true;
    }

    private void OnHoverFontSizeWheel(object sender, MouseWheelEventArgs e)
    {
        if (ViewModel is { } viewer) viewer.HoverFontSize = (BlueprintGraphScene.HoverFontSize + (e.Delta > 0 ? 1 : -1)).ToString();
        e.Handled = true;
    }

    private void OpenFind()
    {
        if (ViewModel == null) return;
        ViewModel.IsSearchOpen = true;
        // The box can take focus only after it has become visible.
        Dispatcher.BeginInvoke(DispatcherPriority.Input, () =>
        {
            FindBox.Focus();
            FindBox.SelectAll();
        });
    }

    private void CloseFind()
    {
        if (ViewModel != null) ViewModel.IsSearchOpen = false;
        GraphCanvas.Focus();
    }

    private void OnMembersClick(object sender, RoutedEventArgs e)
    {
        if (ViewModel is not { } viewer) return;
        viewer.IsMembersOpen = !viewer.IsMembersOpen;
        UpdateCoveredWidth();
        if (!viewer.IsMembersOpen) GraphCanvas.Focus();
    }

    private void OnMembersSizeChanged(object sender, SizeChangedEventArgs e) => UpdateCoveredWidth();
    private void OnMembersVisibleChanged(object sender, DependencyPropertyChangedEventArgs e) => UpdateCoveredWidth();

    private void UpdateCoveredWidth()
    {
        if (ViewModel is { } viewer) viewer.GraphScene.CoveredWidth = MembersArea.IsVisible ? (float) (MembersPopup.ActualWidth + MembersPopup.Margin.Right) : 0;
    }

    private void OnFindClick(object sender, RoutedEventArgs e) => OpenFind();

    private void OnFindNextClick(object sender, RoutedEventArgs e) => ViewModel?.FindNext();

    private void OnFindPreviousClick(object sender, RoutedEventArgs e) => ViewModel?.FindNext(true);

    private void OnFindCloseClick(object sender, RoutedEventArgs e) => CloseFind();

    private void OnCanvasKeyDown(object sender, KeyEventArgs e)
    {
        // The canvas handles Esc itself while something is selected; the next Esc gets here.
        if (e.Key == Key.Escape && ViewModel is { IsSearchOpen: true })
        {
            CloseFind();
            e.Handled = true;
            return;
        }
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
