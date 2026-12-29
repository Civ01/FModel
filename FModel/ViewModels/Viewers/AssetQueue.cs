using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using CUE4Parse.FileProvider;
using CUE4Parse.FileProvider.Objects;
using CUE4Parse_Conversion;
using CUE4Parse_Conversion.Exporters;
using FModel.Services;
using FModel.Settings;
using FModel.Viewers.RefGraph;
using FModel.Views.Resources.Controls;
using Serilog;

namespace FModel.ViewModels.Viewers;

public enum AssetExport
{
    /// <summary>The package's files as they are.</summary>
    Raw,
    /// <summary>The package's main asset in the formats of FModel's export settings, with what FModel's exporters add to it.</summary>
    Converted,
    /// <summary>The same without anything added.</summary>
    ConvertedOnly
}

/// <summary>
/// Adds assets to FModel's export queue without opening them: <see cref="CUE4ParseViewModel.Extract"/> would reset the
/// current tab for each one and close the viewer they were picked in.
/// </summary>
public static class AssetQueue
{
    /// <param name="notLoaded">Assets that belong to these but aren't in a loaded archive, for the summary.</param>
    public static async Task Add(IReadOnlyList<GameFile> files, AssetExport kind, int notLoaded = 0)
    {
        if (files.Count == 0) return;

        var exports = ExportSessionViewModel.Instance;
        QueueSummary summary = null;
        await ApplicationService.ThreadWorkerView.Begin(token =>
        {
            // The queue is emptied when an export ends, so anything added meanwhile could get lost.
            if (exports.IsRunning || exports.Session.IsRunning)
            {
                FLogger.Append(ELog.Warning, () => FLogger.Text("Nothing was queued: an export is running. Try again when it's done.", Constants.WHITE, true));
                return;
            }

            summary = Add(ApplicationService.ApplicationView.CUE4Parse.Provider, exports.Session, files, kind, notLoaded, token);
            LogSummary(summary);
            token.ThrowIfCancellationRequested(); // so the status bar says it was stopped
        });

        if (summary is { Queued: > 0, Stopped: false })
            await exports.ExportAutomaticallyAsync();
    }

    private static QueueSummary Add(IFileProvider provider, ExportSession session, IReadOnlyList<GameFile> files, AssetExport kind, int notLoaded, CancellationToken token)
    {
        var summary = new QueueSummary(files.Count) { NotLoaded = notLoaded };
        var timer = Stopwatch.StartNew();
        var done = 0;
        foreach (var file in files)
        {
            done++;
            if (timer.ElapsedMilliseconds > 250)
            {
                ApplicationService.ApplicationView.Status.UpdateStatusLabel($"{DependencyChain.Number(done)} of {DependencyChain.Number(files.Count)} assets", "Queueing");
                timer.Restart();
            }

            if (token.IsCancellationRequested)
            {
                summary.Stopped = true;
                break;
            }

            try
            {
                var before = session.TotalQueued;
                if (kind == AssetExport.Raw)
                {
                    session.Add(new RawDataExporter(file, provider));
                }
                else if (ConvertibleAsset.Load(provider, file, UserSettings.Default.SaveSkeletonAsMesh) is { } asset)
                {
                    if (kind == AssetExport.ConvertedOnly && SelectedOnlyExporter.For(asset) is { } exporter) session.Add(exporter);
                    else session.Add(asset);
                }
                else
                {
                    summary.NothingToConvert++;
                    continue;
                }

                // The queue silently refuses a path it has already.
                if (session.TotalQueued > before) summary.Queued++;
                else summary.AlreadyQueued++;
            }
            catch (Exception e)
            {
                Log.Error(e, "Export queue: couldn't add {Path}", file.Path);
                summary.Failures.Add((file.Path, e.GetBaseException().Message.Split('\n')[0].Trim())); // the rest is about the reader's state
            }
        }
        return summary;
    }

    private static void LogSummary(QueueSummary summary)
    {
        Log.Information("Export queue: {Summary}", summary);
        var lines = summary.FailureLines().ToArray();
        FLogger.Append(summary.HasProblems ? ELog.Warning : ELog.Information, () =>
        {
            FLogger.Text(summary.ToString(), Constants.WHITE, true);
            foreach (var line in lines) FLogger.Text(line, Constants.WHITE, true);
        });
    }
}
