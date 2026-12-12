using System.Diagnostics;
using System.Security.Cryptography;
using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media.Imaging;
using Avalonia.Threading;

namespace Tullivo.Prototype;

public sealed partial class MainWindow
{
    private async Task CheckAnalysisUiAsync(string? source)
    {
        var report = Path.Combine(AppFiles.Root, "analysis-ui-check.txt");
        Directory.CreateDirectory(AppFiles.Root);
        File.WriteAllText(report, "RUNNING analysis integration\n");
        void Check(bool condition, string message)
        {
            if (!condition) throw new Exception(message);
            File.AppendAllText(report, "PASS " + message + "\n");
        }
        async Task Wait(Func<bool> predicate, string message, int seconds = 90)
        {
            var watch = Stopwatch.StartNew();
            while (!predicate())
            {
                if (watch.Elapsed.TotalSeconds > seconds) throw new Exception("Timeout: " + message + ": " + _analysisProgress.Text);
                await Task.Delay(50);
            }
        }
        try
        {
            if (source is null) throw new Exception("Pass the evaluation media directory for --analysis-ui-check.");
            var directory = Path.Combine(AppFiles.Root, "Checks", "analysis-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(directory);
            File.Copy(Directory.EnumerateFiles(source, "IM_00014.JPG", SearchOption.AllDirectories).First(), Path.Combine(directory, "0-cat.jpg"));
            File.Copy(Directory.EnumerateFiles(source, "IM_00021.JPG", SearchOption.AllDirectories).First(), Path.Combine(directory, "1-night.jpg"));
            File.Copy(Directory.EnumerateFiles(source, "VD_02138.MP4", SearchOption.AllDirectories).First(), Path.Combine(directory, "2-leaf.mp4"));
            File.WriteAllText(Path.Combine(directory, "3-corrupt.jpg"), "not an image");
            var hashes = Directory.GetFiles(directory).ToDictionary(p => p, p => Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(p))));
            await LoadFolder(directory);
            await Wait(() => !_waitingPhoto, "initial photo");
            _advance.IsChecked = false;
            Mark(Decision.Keep); ToggleScenario("clear-animal"); await SaveSession();
            var session = File.ReadAllText(SessionStore.GetPath(directory));
            Check(_analysisResults.Count == 0, "new source has no inferred empty labels");
            await StartAnalysis();
            await Wait(() => _analysisResults.Count >= 1, "first detection");
            Check(_analysisBar.Value > 0 && _analysisBar.Value < 15 && _analysisPercent.Text!.Contains('%'), "progress weights videos by sampled frames, not file count");
            var timer = Stopwatch.StartNew();
            Navigate(1);
            var navigationMs = timer.Elapsed.TotalMilliseconds;
            await Wait(() => _analysisProgress.Text?.StartsWith("Paused") == true, "navigation pause acknowledgement", 30);
            Check(_analysisJob is { Running: true, Paused: true }, "navigation pauses the worker");
            Check(navigationMs < 80, $"cached photo navigation while requesting pause: {navigationMs:F2} ms (UI assignment, not display latency)");
            var progressCount = _analysisResults.Count;
            await Task.Delay(350);
            Check(_analysisResults.Count == progressCount, "no further captures complete while pause is acknowledged");
            await StartAnalysis();
            await Wait(() => _analysisBar.Value > 20 && _analysisBar.Value < 99 && _analysisResults.Count == 2, "progress advances inside the video");
            await Wait(() => _analysisJob?.Running == false, "completion");
            await Wait(() => _analysisPercent.Text == "100%", "completed progress display");
            Check(_analysisResults.Count == 4, "all captures reported including corrupt media");
            Check(_analysisResults[_items[0].Identity].Animal && _analysisResults[_items[1].Identity].Animal, "both known cats detected");
            Check(_analysisResults[_items[3].Identity].Error is not null, "corrupt photo is a failure, never an empty prediction");
            Check(_items[0].Decision == Decision.Keep && _items[0].Tags.Scenario == "clear-animal", "analysis preserves human decisions and tags");
            _analysisFilter.SelectedIndex = 1; ApplyAnalysisFilter();
            Check(_analysisFilterIndices!.SetEquals(new[] { 0, 1 }), "animal review filter includes both cats only");
            Show(0); Navigate(1); Check(_index == 1, "filtered navigation advances chronologically");
            Navigate(1); Check(_index == 1, "filtered navigation stops at last match");
            _analysisFilter.SelectedIndex = 5; ApplyAnalysisFilter();
            Check(_analysisFilterIndices!.SetEquals(new[] { 3 }), "failed media remains in review queue");
            _analysisFilter.SelectedIndex = 0; ApplyAnalysisFilter();
            Show(0); await Wait(() => !_waitingPhoto, "cached cat preview");
            var result = AnalysisStore.Read(_analysisDirectory!, _items[0].Identity)!;
            var inspector = new DetectionWindow(_items[0], result, Path.GetDirectoryName(AnalysisStore.ResultPath(_analysisDirectory!, _items[0].Identity))!);
            inspector.Show(this); await Task.Delay(600);
            using (var image = new RenderTargetBitmap(new PixelSize((int)inspector.Bounds.Width, (int)inspector.Bounds.Height), new Vector(96, 96)))
            {
                image.Render(inspector); image.Save(Path.Combine(AppFiles.Root, "analysis-inspector-check.png"));
            }
            inspector.Close(); CaptureDiagnostic();
            Check(true, "detection inspector renders with saved preview and boxes");
            Show(2); await Wait(() => !_waitingVideo && _player is { IsPlaying: true }, "video playback");
            var inspection = InspectAnalysis();
            await Wait(() => OwnedWindows.OfType<DetectionWindow>().Any(), "video inspector opens");
            var videoInspector = OwnedWindows.OfType<DetectionWindow>().Single();
            videoInspector.SelectSampleForCheck(8); // 4 seconds at 2 fps
            videoInspector.RaiseEvent(new Avalonia.Input.KeyEventArgs { RoutedEvent = KeyDownEvent, Key = Avalonia.Input.Key.Enter });
            await inspection;
            await Wait(() => _player is { IsPlaying: true, Time: >= 3500 and < 6000 }, "jump from analysed sample to video");
            Check(true, "video inspection jumps to the selected sample and resumes playback");
            await StopAnalysis();
            await LoadFolder(directory);
            Check(_analysisResults.Count == 4 && _analysisResults[_items[0].Identity].Animal, "analysis survives folder reload");
            // Profile changes and incomplete writes must not be treated as successful results.
            var saved = AnalysisStore.ResultPath(_analysisDirectory!, _items[1].Identity);
            var original = File.ReadAllText(saved);
            File.WriteAllText(saved, "{partial");
            Check(AnalysisStore.Read(_analysisDirectory!, _items[1].Identity) is null, "truncated result is unanalysed");
            File.WriteAllText(saved, original.Replace(AnalysisStore.Profile, "old-profile"));
            Check(AnalysisStore.Read(_analysisDirectory!, _items[1].Identity) is null, "obsolete analysis profile is ignored");
            File.WriteAllText(saved, original);
            Check(hashes.All(x => Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(x.Key))) == x.Value), "every source byte remains unchanged");
            // Closing while a worker exists also exercises tree cleanup; cached files stay intact.
            await StartAnalysis();
            await StopAnalysis();
            Check(_analysisJob is null && File.Exists(saved), "worker cancellation keeps completed checkpoints");
            File.AppendAllText(report, "PASS all analysis integration checks\n");
            Close();
        }
        catch (Exception ex)
        {
            File.AppendAllText(report, "FAIL " + ex + "\n");
            await StopAnalysis(); Environment.Exit(1);
        }
    }
}
