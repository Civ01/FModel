using FModel.Framework;
using FModel.Viewers.Core;

namespace FModel.ViewModels.Viewers;

/// <summary>
/// Base for visual viewers shown under (or instead of) a tab's JSON. Holds the camera so it survives
/// moving the viewer to a separate tab.
/// </summary>
public abstract class ViewerViewModel : ViewModel
{
    /// <summary>Short name used as the tab title suffix and in file names, e.g. "Curve".</summary>
    public abstract string Title { get; }

    public abstract IViewerScene Scene { get; }

    /// <summary>Lies over a corner of the document instead of taking space below it.</summary>
    public virtual bool IsOverlay => false;

    public ViewTransform View { get; } = new();

    /// <summary>
    /// Frees what the garbage collector wouldn't free soon (images). Called on the UI thread when no tab shows or keeps the viewer anymore.
    /// </summary>
    public virtual void Release() { }

    private TabItem _owner;
    /// <summary>Tab currently showing this viewer.</summary>
    public TabItem Owner
    {
        get => _owner;
        set => SetProperty(ref _owner, value);
    }
}
