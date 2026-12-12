using Avalonia.Controls;
using Avalonia.Threading;

namespace Tullivo.Prototype;

public sealed partial class MainWindow
{
    private readonly Button _analyse = new() { Content = "Analyse while away", IsEnabled = false };
    private readonly Button _pauseAnalysis = new() { Content = "Pause analysis", IsEnabled = false };
    private readonly Button _inspectAnalysis = new() { Content = "Inspect detections [I]", IsEnabled = false };
    private readonly TextBlock _analysisProgress = Label("Local analysis · navigation pauses analysis · decisions stay manual");
    private readonly TextBlock _analysisLabel = Label("Not analysed");
    private readonly TextBlock _analysisPercent = Label("");
    private readonly ProgressBar _analysisBar = new() { Minimum = 0, Maximum = 100, Width = 90, Height = 8, IsVisible = false };
    private readonly ComboBox _analysisFilter = new()
    {
        ItemsSource = new[] { "All captures", "Animals", "People", "Models differ", "No detections", "Not analysed / failed" },
        SelectedIndex = 0, Width = 180
    };
    private readonly Dictionary<string, AnalysisSummary> _analysisResults = [];
    private HashSet<int>? _analysisFilterIndices;
    private AnalysisJob? _analysisJob;
    private bool _analysisStarting;
    private bool _analysisInspecting;
    private string? _analysisDirectory;

    private Control BuildAnalysis()
    {
        _analyse.Click += async (_, _) => await StartAnalysis();
        _pauseAnalysis.Click += (_, _) => PauseAnalysisForReview();
        _inspectAnalysis.Click += async (_, _) => await InspectAnalysis();
        var panel = new StackPanel { Spacing = 4 };
        panel.Children.Add(Row(_analyse, _pauseAnalysis, _inspectAnalysis, _analysisFilter, Button("Apply filter", ApplyAnalysisFilter)));
        panel.Children.Add(Row(_analysisBar, _analysisPercent, _analysisLabel, _analysisProgress));
        ToolTip.SetTip(_analysisPercent, "Approximate progress weighted by sampled frames: one per photo; two per second plus the final frame for videos. Not an elapsed-time estimate. Failed captures are counted as attempted work.");
        return panel;
    }

    private async Task LoadAnalysis(string root, List<MediaItem> items)
    {
        _analysisResults.Clear(); _analysisFilterIndices = null; _analysisFilter.SelectedIndex = 0;
        _analysisDirectory = AnalysisStore.DirectoryFor(root);
        ResetAnalysisProgress();
        var directory = _analysisDirectory;
        _analyse.IsEnabled = false;
        _analysisProgress.Text = "Reading saved analysis…";
        var results = await Task.Run(() => items.Select(item => (item.Identity, Result: AnalysisStore.Read(directory, item.Identity)))
            .Where(x => x.Result is not null).ToDictionary(x => x.Identity, x => AnalysisStore.Summarize(x.Result!)));
        if (_closing || !ReferenceEquals(items, _items)) return;
        foreach (var pair in results) _analysisResults[pair.Key] = pair.Value;
        _analyse.IsEnabled = items.Count > 0;
        _analysisProgress.Text = $"{results.Count:N0} / {items.Count:N0} saved results · navigation pauses analysis · I inspects detections";
        RefreshAnalysis();
    }

    private async Task StartAnalysis()
    {
        if (_closing || _root is null || _items.Count == 0 || _analysisStarting) return;
        StopDiscardHold();
        if (_waitingPhoto || _waitingVideo)
        {
            _analysisProgress.Text = "Wait for the current capture to load, then start analysis.";
            return;
        }
        _player?.SetPause(true);
        if (_analysisJob is { Running: true } existing)
        {
            existing.Resume(); _analysisProgress.Text = "Resuming analysis…"; _pauseAnalysis.IsEnabled = true; return;
        }
        _analysisStarting = true; _analyse.IsEnabled = false;
        var items = _items; var root = _root; var version = _version;
        try
        {
            await StopAnalysis();
            if (!File.Exists(AnalysisJob.RuntimePath))
                throw new IOException("Analysis is not configured. Run setup-analysis.ps1 from the project folder once.");
            var job = new AnalysisJob(); _analysisJob = job;
            ResetAnalysisProgress();
            _analysisBar.IsVisible = true; _analysisBar.IsIndeterminate = true;
            job.ResultReady += (identity, summary) => Dispatcher.UIThread.Post(() =>
            {
                if (_closing || !ReferenceEquals(_analysisJob, job)) return;
                _analysisResults[identity] = summary;
                if (_items.ElementAtOrDefault(_index)?.Identity == identity) RefreshAnalysis();
            });
            job.Updated += update => Dispatcher.UIThread.Post(() =>
            {
                if (_closing || !ReferenceEquals(_analysisJob, job)) return;
                UpdateAnalysisProgress(update);
                if (update.Type == "progress") return;
                _analysisProgress.Text = update.Type == "result"
                    ? $"{update.Completed:N0} / {update.Total:N0} analysed · {_analysisResults.Values.Count(x => x.Error is not null)} failed · results saved"
                    : update.Message ?? "Analysing…";
                ToolTip.SetTip(_analysisProgress, _analysisProgress.Text);
                if (_analysisProgress.Text is { Length: > 220 } detail) _analysisProgress.Text = detail[..220] + "… (hover for details)";
                if (update.Type == "finished") _analysisProgress.Text = $"Analysis complete · {update.Total:N0} results saved · {_analysisResults.Values.Count(x => x.Error is not null)} failed (retry available)";
                if (update.Type is "error" or "finished") { _pauseAnalysis.IsEnabled = false; _analyse.Content = "Analyse / retry remaining"; }
                if (update.Type == "paused" && job.Paused) { _pauseAnalysis.IsEnabled = false; _analyse.Content = "Resume while away"; }
            });
            _analysisProgress.Text = "Starting local analysis…";
            await job.StartAsync(root, items);
            if (_closing || !ReferenceEquals(items, _items)) { await StopAnalysis(); return; }
            if (_version != version) PauseAnalysisForReview();
            _pauseAnalysis.IsEnabled = !job.Paused;
            _analyse.Content = "Resume while away";
        }
        catch (Exception ex) { _analysisBar.IsIndeterminate = false; _analysisProgress.Text = "Could not start analysis: " + ex.Message; await StopAnalysis(); }
        finally { _analysisStarting = false; _analyse.IsEnabled = !_closing && _items.Count > 0; }
    }

    private void PauseAnalysisForReview()
    {
        if (_analysisJob is not { Running: true, Paused: false } job) return;
        job.Pause();
        _analysisProgress.Text = "Pausing analysis after the current model/decode operation…";
        _pauseAnalysis.IsEnabled = false;
    }
    private async Task StopAnalysis()
    {
        var job = _analysisJob; _analysisJob = null;
        _pauseAnalysis.IsEnabled = false;
        if (job is not null) await job.DisposeAsync();
    }
    private void RefreshAnalysis()
    {
        var item = _items.ElementAtOrDefault(_index);
        var summary = item is null ? null : _analysisResults.GetValueOrDefault(item.Identity);
        _analysisLabel.Text = summary?.Label ?? "Not analysed";
        _inspectAnalysis.IsEnabled = summary is not null;
    }
    private void ResetAnalysisProgress()
    {
        _analysisBar.Value = 0; _analysisBar.IsIndeterminate = false; _analysisBar.IsVisible = false;
        _analysisPercent.Text = "";
    }
    private void UpdateAnalysisProgress(AnalysisUpdate update)
    {
        if (update.WorkDone is { } done && update.WorkTotal is > 0)
        {
            // Leave 100% for the completed job, including checkpoint writes.
            var percent = update.Type == "finished" ? 100 : Math.Min(99.9, 100d * done / update.WorkTotal.Value);
            _analysisBar.IsIndeterminate = false; _analysisBar.Value = percent;
            _analysisPercent.Text = update.Type == "finished" ? "100%" : $"≈ {percent:0.0}%";
        }
        if (update.Type is "paused" or "error") _analysisBar.IsIndeterminate = false;
        if (update.Type == "estimating") _analysisBar.IsIndeterminate = true;
    }
    private void ApplyAnalysisFilter()
    {
        PauseAnalysisForReview();
        int filter = _analysisFilter.SelectedIndex;
        // Snapshot the queue explicitly: incoming results never move the current selection.
        _analysisFilterIndices = filter == 0 ? null : _items.Select((item, index) => (item, index)).Where(x =>
        {
            var s = _analysisResults.GetValueOrDefault(x.item.Identity);
            return filter switch
            {
                1 => s is { Animal: true, Error: null }, 2 => s is { Person: true, Error: null },
                3 => s is { Disagreement: true, Error: null }, 4 => s is { Detected: false, Error: null },
                5 => s is null || s.Error is not null, _ => true
            };
        }).Select(x => x.index).ToHashSet();
        _analysisProgress.Text = $"Review filter: {_analysisFilterIndices?.Count ?? _items.Count:N0} captures · ← / → navigate · Apply again to include new results";
        Replan();
        _viewer.Focus();
    }
    private int FilteredTarget(int delta)
    {
        if (_analysisFilterIndices is null) return Math.Clamp(_index + delta, 0, _items.Count - 1);
        var candidates = _analysisFilterIndices.Where(i => delta > 0 ? i > _index : i < _index);
        var ordered = delta > 0 ? candidates.Order() : candidates.OrderDescending();
        return ordered.Take(Math.Abs(delta)).LastOrDefault(_index);
    }
    private async Task InspectAnalysis()
    {
        if (_analysisInspecting) return;
        if (_analysisDirectory is null || _items.ElementAtOrDefault(_index) is not { } item) return;
        _analysisInspecting = true;
        try
        {
        PauseAnalysisForReview(); StopDiscardHold(); _player?.SetPause(true);
        var directory = _analysisDirectory;
        var result = await Task.Run(() => AnalysisStore.Read(directory, item.Identity));
        if (_closing || _items.ElementAtOrDefault(_index) != item) return;
        if (result is null) { _analysisProgress.Text = "No saved analysis for this capture."; return; }
        var inspector = new DetectionWindow(item, result, Path.GetDirectoryName(AnalysisStore.ResultPath(directory, item.Identity))!);
        await inspector.ShowDialog(this);
        if (inspector.JumpTime is { } seconds && _items.ElementAtOrDefault(_index) == item)
        {
            SeekTo((long)(seconds * 1000), "detection_jump");
            _player?.SetPause(false);
        }
        _viewer.Focus();
        }
        catch (Exception ex) { _analysisProgress.Text = "Could not inspect detections: " + ex.Message; }
        finally { _analysisInspecting = false; }
    }
}
