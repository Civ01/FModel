using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using FModel.Extensions;
using FModel.Settings;
using FModel.Views.Resources.Controls;
using FModel.Views.Resources.Controls.Viewers;

namespace FModel;

/// <summary>
/// Ctrl+` hides the side panel with the archives, folders and packages, and brings it back. In a file of its own to keep upstream's
/// files as they are. Not saved: the panel has the Load button, so FModel always starts with it.
/// </summary>
public partial class MainWindow
{
    private (GridLength Width, double MinWidth)? _hiddenSidePanel;
    private bool _sidePanelHintShown;

    // Before the window's own handler, which is attached when its XAML loads.
    private void InitSidePanel() => PreviewKeyDown += OnSidePanelKeyDown;

    private void OnSidePanelKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.OemTilde && Keyboard.Modifiers == ModifierKeys.Control)
        {
            if (!e.IsRepeat) ToggleSidePanel();
            e.Handled = true;
        }
        // The keys for the panel's tabs show it first; the window's handler then switches the tab.
        else if (_hiddenSidePanel != null && e.OriginalSource is not TextBox && (IsPressed(UserSettings.Default.DirLeftTab) || IsPressed(UserSettings.Default.DirRightTab)))
            ToggleSidePanel();

        bool IsPressed(Hotkey hotkey) => hotkey.IsTriggered(e.Key) && Keyboard.Modifiers == hotkey.Modifiers;
    }

    /// <summary>Ctrl+A in a graph selects its nodes. The window takes any A for "previous tab", with or without Ctrl.</summary>
    private static bool IsForGraph(KeyEventArgs e) => e.OriginalSource is SkiaCanvasView && e.Key == Key.A && Keyboard.Modifiers == ModifierKeys.Control;

    private void ToggleSidePanel()
    {
        var column = RootGrid.ColumnDefinitions[0];
        if (_hiddenSidePanel is var (width, minWidth))
        {
            _hiddenSidePanel = null;
            (column.Width, column.MinWidth) = (width, minWidth);
            SetVisibility(Visibility.Visible);
            // The folder may have been changed on the right side or by a "Go To".
            UpdateLayout();
            if (LeftTabControl.SelectedIndex == 1 && AssetsFolderName.SelectedItem is { } folder) AssetsFolderName.RevealItem(folder);
            return;
        }

        var hadFocus = LeftTabControl.IsKeyboardFocusWithin;
        _hiddenSidePanel = (column.Width, column.MinWidth);
        SetVisibility(Visibility.Collapsed);
        (column.MinWidth, column.Width) = (0, new GridLength(0));
        // Without the focus in the window, its hotkeys would be dead.
        if (hadFocus && !(_applicationView.IsAssetsExplorerVisible && (UserSettings.Default.ExplorerViewMode == EExplorerViewMode.List ? AssetsListExplorer : AssetsExplorer).Focus())) Focus();

        if (_sidePanelHintShown) return;
        _sidePanelHintShown = true;
        FLogger.Append(ELog.Information, () => FLogger.Text("Side panel hidden, Ctrl+` brings it back", Constants.WHITE, true));

        // The panel and the splitter beside it.
        void SetVisibility(Visibility visibility)
        {
            foreach (UIElement child in RootGrid.Children)
                if (Grid.GetColumn(child) < 2) child.Visibility = visibility;
        }
    }
}
