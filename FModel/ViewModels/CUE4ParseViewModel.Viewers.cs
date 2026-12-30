using System;
using System.Linq;
using System.Threading;
using System.Windows;
using CUE4Parse.FileProvider.Objects;
using CUE4Parse.UE4.Assets;
using CUE4Parse.UE4.Assets.Exports;
using CUE4Parse.UE4.Assets.Exports.Sound;
using CUE4Parse_Conversion.Sounds;
using FModel.Extensions;
using FModel.Services;
using FModel.Settings;
using FModel.ViewModels.Viewers;
using FModel.Viewers.BlueprintGraph;
using FModel.Viewers.Curves;
using FModel.Viewers.Tables;
using FModel.Views;
using FModel.Views.Resources.Controls;
using Serilog;

namespace FModel.ViewModels;

/// <summary>What our viewers need from here. In a file of its own to keep upstream's as it is; it calls <see cref="ShowCurves"/> and <see cref="ShowTable"/> from <see cref="CheckExport"/>.</summary>
public partial class CUE4ParseViewModel
{
    /// <summary>Local mappings file (.usmap/.jmap) currently applied, or null when mappings came from an endpoint or none.</summary>
    public string AppliedLocalMappingPath => _appliedLocalMappingPath;

    /// <summary>
    /// Opens <paramref name="entry"/> in a new tab and shows its package reference graph under the JSON. Also if there's no JSON (no mappings,
    /// damaged asset): the graph doesn't read the asset.
    /// </summary>
    public void ShowRefGraph(CancellationToken cancellationToken, GameFile entry)
    {
        try
        {
            Extract(cancellationToken, entry, true);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            Log.Error(e, "Ref-graph: no JSON for {Path}", entry.Path);
            FLogger.Append(ELog.Warning, () => FLogger.Text($"{entry.NameWithoutExtension} can't be shown as JSON, only its ref-graph: {e.GetBaseException().Message.Split('\n')[0]}", Constants.WHITE, true));
        }
        var tab = TabControl.SelectedTab;
        Application.Current.Dispatcher.Invoke(() => tab.SetViewer(new RefGraphViewerViewModel(entry)));
    }

    /// <summary>
    /// Opens <paramref name="entry"/> in a new tab and shows its Blueprint graph under the JSON. A Blueprint without any graph gets the list of its
    /// own members instead.
    /// </summary>
    /// <param name="function">Function or event to go to, coming <paramref name="from"/> another graph.</param>
    public void ShowBlueprintGraph(CancellationToken cancellationToken, GameFile entry, string function = null, BlueprintGraphViewerViewModel from = null)
    {
        Extract(cancellationToken, entry, true);
        var tab = TabControl.SelectedTab;
        // If this fails, the graph viewer says what's wrong.
        var withoutGraph = BlueprintDecompiler.Isolated(() => BlueprintMembers.ClassOf(Provider.LoadPackage(entry)) is { } type && !BlueprintMembers.HasGraphs(type) ? type : null,
            BlueprintDecompiler.DefaultTimeout, out _, out _);
        if (withoutGraph != null) FLogger.Append(ELog.Information, () => FLogger.Text($"{entry.NameWithoutExtension} has no graph (no events, no functions): showing its members instead", Constants.WHITE, true));
        Application.Current.Dispatcher.Invoke(() => tab.SetViewer(withoutGraph == null ? new BlueprintGraphViewerViewModel(entry, function, from)
            : new BlueprintMembersViewModel(entry, withoutGraph, "This Blueprint has no graph: here is what it adds and changes.")));
    }

    /// <summary>Opens <paramref name="entry"/> in a new tab and shows a picture of its widgets under the JSON.</summary>
    public void ShowWidgetPreview(CancellationToken cancellationToken, GameFile entry)
    {
        Extract(cancellationToken, entry, true);
        var tab = TabControl.SelectedTab;
        Application.Current.Dispatcher.Invoke(() => tab.SetViewer(new WidgetViewerViewModel(entry)));
    }

    /// <summary>
    /// Shows a curve under the JSON, with a list if the package has several (timelines of a Blueprint). A link to one of them opens that one.
    /// What can't be read is logged.
    /// </summary>
    private void ShowCurves(UObject curve, IPackage pkg)
    {
        var tab = TabControl.SelectedTab;
        try
        {
            var curves = CurveAsset.AllOf(pkg, curve);
            var shown = curves.FirstOrDefault(c => c.Name == tab.ScrollTrigger || c.ExportIndex.ToString() == tab.ScrollTrigger) ?? curves.FirstOrDefault(c => c.Name == curve.Name) ?? curves.FirstOrDefault();
            if (shown == null) throw new NotSupportedException($"unknown kind of curve ({curve.ExportType})");
            Application.Current.Dispatcher.Invoke(() => tab.SetViewer(new CurveViewerViewModel(curves, shown)));
            foreach (var unread in curves.Where(c => c.Problem != null))
                FLogger.Append(ELog.Warning, () => FLogger.Text($"Curve {unread.Name} couldn't be read completely: {unread.Problem}. The log file may say more", Constants.WHITE, true));
        }
        catch (Exception e)
        {
            Log.Error(e, "Curve: couldn't show {Curve}", curve.Name);
            FLogger.Append(ELog.Error, () => FLogger.Text($"Curve {curve.Name} can't be shown: {e.GetBaseException().Message.Split('\n')[0]}", Constants.WHITE, true));
        }
    }

    /// <summary>Shows a string table or data table under the JSON, or the layout of a Blueprint struct or enum over it. A problem is logged and leaves the JSON as it is.</summary>
    private void ShowTable(UObject table, IPackage pkg)
    {
        try
        {
            var packagePath = TableReference.Soft(pkg.Name).Path;
            var shown = TableModel.TryCreate(table, Provider.Versions.Game, Exists);
            if (shown != null) Application.Current.Dispatcher.Invoke(() => TabControl.SelectedTab.SetViewer(new TableViewerViewModel(shown, packagePath)));
            else if ((shown = TypeLayout.TryCreate(table, Provider.Versions.Game, Exists)) != null) Application.Current.Dispatcher.Invoke(() => TabControl.SelectedTab.SetViewer(new TypeLayoutViewModel(shown, packagePath)));
            if (shown?.Problem != null) FLogger.Append(ELog.Warning, () => FLogger.Text($"{table.Name} is incomplete: {shown.Problem}. Outdated mappings are the usual reason; the log file may say more", Constants.WHITE, true));
        }
        catch (Exception e)
        {
            Log.Error(e, "Table: couldn't show {Table}", table.Name);
            FLogger.Append(ELog.Error, () => FLogger.Text($"{table.Name} can't be shown as a table: {e.GetBaseException().Message.Split('\n')[0]}", Constants.WHITE, true));
        }

        bool Exists(string path) => Provider.TryGetGameFile(path, out _);
    }

    /// <summary>Plays a sound in the audio player, adding it to the playlist unless it's already there.</summary>
    public void PlaySound(CancellationToken cancellationToken, USoundWave sound)
    {
        sound.Decode(UserSettings.Default.CompressedAudioMode == ECompressedAudio.PlayDecompressed, out var format, out var data);
        if (data == null || string.IsNullOrEmpty(format))
        {
            FLogger.Append(ELog.Warning, () => FLogger.Text($"{sound.Name} can't be played: no sound data in these archives or an unsupported format ({format})", Constants.WHITE, true));
            return;
        }

        var player = ApplicationService.ApplicationView.AudioPlayer;
        // By content: depending on the settings the playlist only knows file names, which don't have to be unique.
        AudioFile Find() => player.AudioFilesView.Cast<AudioFile>().LastOrDefault(f => f.Data != null && f.Data.AsSpan().SequenceEqual(data));

        if (Application.Current.Dispatcher.Invoke(Find) == null)
            SaveAndPlaySound(cancellationToken, (sound.Owner?.Name ?? sound.Name).TrimStart('/'), format, data, false, true); // plays by itself only if the playlist was empty

        Application.Current.Dispatcher.Invoke(() =>
        {
            Helper.GetWindow<AudioPlayer>("Audio Player", () => new AudioPlayer().Show());
            if (Find() is not { } file) return;
            player.SelectedAudioFile = file;
            player.PlayPauseOnForce();
        });
    }
}
