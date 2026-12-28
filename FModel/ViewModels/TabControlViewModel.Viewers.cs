using System.IO;
using System.Windows;
using CUE4Parse.Utils;
using FModel.Settings;
using FModel.ViewModels.Viewers;
using ICSharpCode.AvalonEdit.Document;

namespace FModel.ViewModels;

/// <summary>A tab's viewer. In a file of its own to keep upstream's as it is; that one calls <see cref="ReleaseViewers"/> when a tab is reused or closed.</summary>
public partial class TabItem
{
    private ViewerViewModel _viewer;
    /// <summary>Visual viewer (curve, graph, ...) shown under the document, or filling the tab when <see cref="IsViewerOnly"/>.</summary>
    public ViewerViewModel Viewer
    {
        get => _viewer;
        private set
        {
            if (_viewer == value)
                return;

            SetProperty(ref _viewer, value);
            RaisePropertyChanged(nameof(HasViewer));
        }
    }

    public bool HasViewer => Viewer != null;

    private bool _isViewerOnly;
    /// <summary>The tab only shows its viewer (opened via "Open in Separate Tab").</summary>
    public bool IsViewerOnly
    {
        get => _isViewerOnly;
        set => SetProperty(ref _isViewerOnly, value);
    }

    private ViewerViewModel _closedViewer;
    /// <summary>A viewer the user closed that can be shown again from the tab's context menu.</summary>
    public bool HasClosedViewer => _closedViewer != null;
    public string ReopenViewerHeader => _closedViewer != null ? $"Show {_closedViewer.Title}" : "Show Viewer";

    /// <summary>Shows <paramref name="viewer"/> under the document. Safe to call from worker threads.</summary>
    public void SetViewer(ViewerViewModel viewer)
    {
        Application.Current.Dispatcher.Invoke(() =>
        {
            if (viewer != null) viewer.Owner = this;
            ReleaseViewers();
            Viewer = viewer;
        });
    }

    /// <summary>Removes the tab's viewer and the closed one, and frees what they hold.</summary>
    public void ReleaseViewers()
    {
        var (viewer, closed) = (Viewer, _closedViewer);
        SetClosedViewer(null);
        Viewer = null;
        viewer?.Release();
        if (closed != viewer) closed?.Release();
    }

    /// <summary>Hides the viewer; it can be shown again with <see cref="ReopenViewer"/>.</summary>
    public void CloseViewer()
    {
        if (Viewer == null)
            return;

        SetClosedViewer(Viewer);
        Viewer = null;
    }

    public void ReopenViewer()
    {
        if (_closedViewer == null)
            return;

        var viewer = _closedViewer;
        SetClosedViewer(null);
        viewer.Owner = this;
        Viewer = viewer;
    }

    /// <summary>Removes the viewer from this tab without keeping it for reopening (it moved elsewhere).</summary>
    public ViewerViewModel DetachViewer()
    {
        var viewer = Viewer;
        Viewer = null;
        return viewer;
    }

    private void SetClosedViewer(ViewerViewModel viewer)
    {
        _closedViewer = viewer;
        RaisePropertyChanged(nameof(HasClosedViewer));
        RaisePropertyChanged(nameof(ReopenViewerHeader));
    }

    public void SaveViewerImage(byte[] png, string suffix, bool updateUi)
    {
        var fileName = $"{Entry.NameWithoutExtension}_{suffix}.png";
        var path = Path.Combine(UserSettings.Default.TextureDirectory,
            UserSettings.Default.KeepDirectoryStructure ? Entry.Directory : "", fileName).Replace('\\', '/');

        Directory.CreateDirectory(path.SubstringBeforeLast('/'));
        File.WriteAllBytes(path, png);
        SaveCheck(path, fileName, updateUi);
    }
}

public partial class TabControlViewModel
{
    /// <summary>Moves <paramref name="source"/>'s viewer into a new tab that shows only the viewer.</summary>
    public void OpenViewerInNewTab(TabItem source)
    {
        if (source?.Viewer == null || !CanAddTabs)
            return;

        Application.Current.Dispatcher.Invoke(() =>
        {
            var viewer = source.DetachViewer();
            var tab = new TabItem(source.Entry)
            {
                TitleExtra = viewer.Title,
                IsViewerOnly = true,
                Document = new TextDocument()
            };
            tab.SetViewer(viewer);
            _tabItems.Add(tab);
            SelectedTab = tab;
        });
    }
}
