using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using CUE4Parse.FileProvider.Objects;
using CUE4Parse_Conversion.Textures;
using FModel.Services;
using FModel.Settings;
using FModel.Viewers.BlueprintGraph;
using FModel.Viewers.Core;
using FModel.Viewers.Widgets;
using FModel.Views.Resources.Controls;
using Serilog;
using SkiaSharp;

namespace FModel.ViewModels.Viewers;

/// <summary>
/// Picture of a widget Blueprint as its assets describe it. Scripts don't run, so what they fill in is missing. Loading and
/// layout run in the background one after the other; every failure ends up in <see cref="ErrorMessage"/>.
/// </summary>
public class WidgetViewerViewModel : ViewerViewModel
{
    private static readonly TimeSpan _timeout = TimeSpan.FromSeconds(60);

    private readonly WidgetScene _scene = new();
    private readonly GameFile _entry;
    private WidgetPreview _preview;
    private Task _work = Task.CompletedTask; // the layout writes to the widgets: never two at once
    private int _generation;
    private bool _released;

    public override string Title => "Widget";
    public override IViewerScene Scene => _scene;
    public string PackageName => _entry.NameWithoutExtension;

    private bool _showHidden;
    /// <summary>Also shows widgets that are Hidden or Collapsed until a script shows them. Not saved, like all options here.</summary>
    public bool ShowHidden
    {
        get => _showHidden;
        set
        {
            if (SetProperty(ref _showHidden, value)) Refresh();
        }
    }

    private bool _fillScreen;
    /// <summary>Laid out for the whole screen, or at the size it asks for itself.</summary>
    public bool FillScreen
    {
        get => _fillScreen;
        set
        {
            if (!SetProperty(ref _fillScreen, value)) return;
            View.RequestFit();
            Refresh();
        }
    }

    public bool ShowOutlines
    {
        get => _scene.ShowOutlines;
        set
        {
            _scene.ShowOutlines = value;
            RaisePropertyChanged(nameof(ShowOutlines));
        }
    }

    private bool _hasContent;
    public bool HasContent
    {
        get => _hasContent;
        private set => SetProperty(ref _hasContent, value);
    }

    private bool _isBusy;
    public bool IsBusy
    {
        get => _isBusy;
        private set => SetProperty(ref _isBusy, value);
    }

    private string _status;
    public string Status
    {
        get => _status;
        private set => SetProperty(ref _status, value);
    }

    private string _errorMessage;
    /// <summary>Why nothing is shown; null hides the banner.</summary>
    public string ErrorMessage
    {
        get => _errorMessage;
        private set => SetProperty(ref _errorMessage, value);
    }

    private string _message;
    /// <summary>What's missing in the picture; null hides the banner.</summary>
    public string Message
    {
        get => _message;
        private set => SetProperty(ref _message, value);
    }

    private string _messageDetail;
    public string MessageDetail
    {
        get => _messageDetail;
        private set => SetProperty(ref _messageDetail, value);
    }

    public WidgetViewerViewModel(GameFile entry)
    {
        _entry = entry;
        IsBusy = true;
        Status = "Loading widgets…";

        var cue4Parse = ApplicationService.ApplicationView.CUE4Parse;
        var (provider, mappings) = (cue4Parse.Provider, cue4Parse.AppliedLocalMappingPath);
        var options = UserSettings.GetExportOptions();
        Run(() =>
        {
            if (!BlueprintDecompiler.IsJmapPath(mappings))
                throw new WidgetPreviewException("The widget preview needs a .jmap as the mappings file (Settings → mappings, local file): widgets only store what differs from the engine's defaults, and those are in there.");
            var defaults = WidgetDefaults.Load(mappings);
            var preview = WidgetPreview.Load(provider.LoadPackage(entry), provider, defaults, (texture, size) => texture.Decode(size, options)?.ToSkBitmap());
            return (preview, preview.FillsScreen);
        });
    }

    private void Refresh()
    {
        if (_preview is not { } preview || _released) return;
        var fill = _fillScreen;
        IsBusy = true;
        Run(() => (preview, fill));
    }

    /// <summary>Gets a preview, lays it out and records it in the background, then shows it.</summary>
    private void Run(Func<(WidgetPreview Preview, bool FillScreen)> source)
    {
        var generation = ++_generation;
        var showHidden = _showHidden;
        _scene.Suspend();
        _work = _work.ContinueWith(_ =>
        {
            var timer = Stopwatch.StartNew();
            WidgetPreview loaded = null;
            var result = BlueprintDecompiler.Isolated(() =>
            {
                var (preview, fill) = source();
                loaded = preview;
                var (picture, layout) = WidgetScene.Record(preview, showHidden, ref fill);
                return new Recording(preview, picture, layout, fill, [.. preview.Resources.Missing.Select(m => m with { Widgets = [.. m.Widgets] }).OrderBy(m => m.Name, StringComparer.OrdinalIgnoreCase)]);
            }, _timeout, out var error, out var exception);
            Application.Current?.Dispatcher.Invoke(() => Show(generation, result, loaded, error, exception, timer.ElapsedMilliseconds));
        }, TaskScheduler.Default);
    }

    private sealed record Recording(WidgetPreview Preview, SKPicture Picture, WidgetLayout Layout, bool FillScreen, IReadOnlyList<MissingResource> Missing);

    private void Show(int generation, Recording result, WidgetPreview loaded, string error, Exception exception, long elapsed)
    {
        if (_released || generation != _generation)
        {
            // Closed or changed in the meantime. A changed one is drawn again right after this.
            result?.Picture.Dispose();
            if (_released) loaded?.Resources.Dispose();
            else _preview ??= loaded;
            return;
        }
        IsBusy = false;
        // After a timeout the thread may still be at it: leave that preview to the garbage collector.
        if (result != null || exception != null) _preview ??= loaded;

        if (result == null)
        {
            _scene.Clear();
            HasContent = false;
            Status = null;
            if (exception is WidgetPreviewException or InvalidOperationException) Log.Warning("Widget preview: {Package}: {Message}", _entry.Path, exception.Message);
            else Log.Error(exception, "Widget preview failed for {Package}: {Error}", _entry.Path, error);
            ErrorMessage = exception is WidgetPreviewException or InvalidOperationException ? exception.Message : $"Couldn't make the preview ({error}).";
            FLogger.Append(ELog.Error, () => FLogger.Text($"Widget preview {PackageName}: {ErrorMessage}", Constants.WHITE, true));
            return;
        }

        var preview = result.Preview;
        SetProperty(ref _fillScreen, result.FillScreen, nameof(FillScreen));
        _scene.Show(preview, result.Picture, result.Layout, result.FillScreen);
        HasContent = true;
        Status = $"{preview.Count:N0} widget{(preview.Count == 1 ? "" : "s")} · {_scene.Size.Width:0} × {_scene.Size.Height:0} px{(preview.Scale == 1 ? "" : $" · UI scale {preview.Scale:0.##}")}";
        var missing = result.Missing;
        var messages = new List<string>();
        if (preview.Root.Children.Count == 0) messages.Add(preview.Root.Note);
        if (missing.Count > 0) messages.Add($"{missing.Count} image{(missing.Count == 1 ? "" : "s")} or font{(missing.Count == 1 ? "" : "s")} can't be shown, see the log");
        var curtains = WidgetPreview.All(preview.Root).Where(n => n.IsCurtain).Select(n => n.Name).ToList();
        if (curtains.Count > 0) messages.Add($"Left out {string.Join(", ", curtains)}: covers everything until the game takes it away");
        Message = messages.Count == 0 ? null : string.Join("  ·  ", messages);
        MessageDetail = missing.Count == 0 ? null : string.Join('\n', missing.Take(40));
        LogMissing(missing);
        Log.Information("Widget preview: {Package}: {Count} widgets in {Elapsed} ms, {Missing} resources missing", _entry.Path, preview.Count, elapsed, missing.Count);
    }

    private const int MaxLogLines = 10;
    private readonly HashSet<string> _logged = [];

    /// <summary>What's missing and why, to the log pane and the log file. Each once per viewer, not again for every toggle.</summary>
    private void LogMissing(IReadOnlyList<MissingResource> missing)
    {
        var added = missing.Where(m => _logged.Add(m.Name)).ToList();
        if (added.Count == 0) return;
        var lines = added.Take(MaxLogLines).Select(m => $"    {m}").ToList();
        if (added.Count > MaxLogLines) lines.Add($"    … and {added.Count - MaxLogLines} more, all in the log file");
        if (added.Any(m => m.Reason.Contains(WidgetResources.NotInArchives)) && UnloadedArchives() is { } archives) lines.Add($"    {archives}");

        Log.Warning("Widget preview: {Count} image(s) or font(s) missing in {Package}:\n{Missing:l}", added.Count, _entry.Path, string.Join('\n', added.Select(m => $"    {m}")));
        FLogger.Append(ELog.Warning, () =>
        {
            FLogger.Text($"Widget preview {PackageName}: {added.Count} image{(added.Count == 1 ? "" : "s")} or font{(added.Count == 1 ? "" : "s")} can't be shown", Constants.WHITE, true);
            foreach (var line in lines) FLogger.Text(line, Constants.WHITE, true);
        });
    }

    /// <summary>Archives FModel found but couldn't open: what's missing may be in there.</summary>
    private static string UnloadedArchives()
    {
        var names = ApplicationService.ApplicationView.CUE4Parse.Provider.UnloadedVfs.Select(a => a.Name).Order(StringComparer.OrdinalIgnoreCase).ToList();
        if (names.Count == 0) return null;
        return $"{names.Count} archive{(names.Count == 1 ? " isn't" : "s aren't")} loaded, usually for lack of an AES key: {string.Join(", ", names.Take(5))}{(names.Count > 5 ? ", …" : "")}";
    }

    public byte[] ExportWidget() => _scene.ExportWidget();

    /// <summary>Opens another package in a new tab, widget Blueprints with their preview.</summary>
    public async void GoTo(string package, string name, bool isWidget)
    {
        var cue4Parse = ApplicationService.ApplicationView.CUE4Parse;
        try
        {
            var path = cue4Parse.Provider.FixPath(package);
            await ApplicationService.ThreadWorkerView.Begin(token =>
            {
                if (isWidget) cue4Parse.ShowWidgetPreview(token, cue4Parse.Provider[path]);
                else cue4Parse.ExtractAndScroll(token, path, name);
            });
        }
        catch (Exception e)
        {
            Log.Error(e, "Widget preview: couldn't open {Package}", package);
            Message = $"Couldn't open {name}: {e.Message}";
        }
    }

    public override void Release()
    {
        _released = true;
        _scene.Clear();
        HasContent = false;
        var preview = _preview;
        _preview = null;
        // Not while a layout still uses them.
        _work.ContinueWith(_ => preview?.Resources.Dispose(), TaskScheduler.Default);
    }

    private sealed class WidgetPreviewException(string message) : Exception(message);
}
