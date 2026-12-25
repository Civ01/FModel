using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using FModel.ViewModels.Viewers;
using FModel.Viewers.Core;
using FModel.Viewers.Widgets;

namespace FModel.Views.Resources.Controls.Viewers;

public partial class WidgetViewerView : UserControl
{
    public WidgetViewerView()
    {
        InitializeComponent();
    }

    private WidgetViewerViewModel ViewModel => DataContext as WidgetViewerViewModel;

    /// <summary>The widget Blueprints a widget is in, outermost first, without the open one.</summary>
    private static List<WidgetNode> Blueprints(WidgetNode node)
    {
        var found = new List<WidgetNode>();
        for (; node?.Parent != null; node = node.Parent)
            if (node.BlueprintPath != null) found.Insert(0, node);
        return found;
    }

    private void OnItemActivated(object sender, object item)
    {
        if (Blueprints(item as WidgetNode) is [var outer, ..]) ViewModel?.GoTo(outer.BlueprintPath, outer.ClassName, true);
        else WidgetCanvas.FitToView();
    }

    private void OnCanvasContextMenuOpening(object sender, ContextMenuEventArgs e)
    {
        if (ViewModel is not { } viewer) return;
        var menu = new ContextMenu { DataContext = viewer };
        if (WidgetCanvas.ContextItem is WidgetNode node)
        {
            var seen = new HashSet<string>();
            foreach (var blueprint in Blueprints(node))
                if (seen.Add(blueprint.BlueprintPath)) Add(menu, $"Go To {blueprint.ClassName}", () => viewer.GoTo(blueprint.BlueprintPath, blueprint.ClassName, true));
            if (WidgetDescription.Image(node) is { } image) Add(menu, $"Go To {image.Name}", () => viewer.GoTo(image.Package, image.Name, false));
            Separate(menu);
            Add(menu, "Copy Widget Name", () => Clipboard.SetText(node.Name));
            Add(menu, "Copy Widget Class", () => Clipboard.SetText(node.ClassName));
            if (node.Props.Text("Text") is { Length: > 0 } text) Add(menu, "Copy Text", () => Clipboard.SetText(text));
            Separate(menu);
        }
        Add(menu, "Fit to View", WidgetCanvas.FitToView, "F");
        if (viewer.HasContent)
        {
            Separate(menu);
            Add(menu, "Export Visible Area as PNG", ExportViewport);
            Add(menu, "Export Widget as PNG", ExportWidget);
        }
        Separate(menu);
        if (viewer.Owner is { } tab)
        {
            if (!tab.IsViewerOnly) menu.Items.Add(new MenuItem { Header = "Open in Separate Tab", Command = tab.TabCommand, CommandParameter = "Viewer_OpenInNewTab" });
            menu.Items.Add(new MenuItem { Header = "Close Viewer", Command = tab.TabCommand, CommandParameter = "Viewer_Close" });
        }
        WidgetCanvas.ContextMenu = menu;
    }

    private static void Add(ContextMenu menu, string header, System.Action action, string gesture = null)
    {
        var item = new MenuItem { Header = header.Replace("_", "__"), InputGestureText = gesture ?? "" };
        item.Click += (_, _) =>
        {
            try { action(); }
            catch (System.Runtime.InteropServices.ExternalException) { } // another app holds the clipboard
        };
        menu.Items.Add(item);
    }

    private static void Separate(ContextMenu menu)
    {
        if (menu.Items.Count > 0 && menu.Items[^1] is not Separator) menu.Items.Add(new Separator());
    }

    private void OnFitClick(object sender, RoutedEventArgs e) => WidgetCanvas.FitToView();

    private void OnExportWidgetClick(object sender, RoutedEventArgs e) => ExportWidget();

    private void ExportWidget() => Save(ViewModel?.ExportWidget());

    private void ExportViewport() => Save(WidgetCanvas.ExportPng(SceneImageExporter.Area.Viewport));

    private void Save(byte[] png)
    {
        if (png != null) ViewModel?.Owner?.SaveViewerImage(png, ViewModel.Title, true);
    }
}
