using System.Diagnostics;
using System.Text.Json;

namespace Tullivo.Prototype;

internal static class DiagnosticsChecks
{
    public static async Task<int> RunAsync()
    {
        var report = new List<string>();
        var directory = Path.Combine(AppFiles.Root, "Diagnostics", "Tests", "logger-" + Guid.NewGuid().ToString("N"));
        var log = new DiagnosticLog(directory: directory);
        void Check(bool value, string message)
        {
            if (!value) throw new Exception(message);
            report.Add("PASS " + message);
        }
        try
        {
            for (var i = 0; i < 160; i++) log.Begin("navigate");
            for (var i = 0; i < 80; i++) log.Begin("staging", background: true);
            using (var snapshot = JsonDocument.Parse(log.ToJson()))
            {
                var actions = snapshot.RootElement.GetProperty("Actions");
                Check(actions.GetArrayLength() == 100 && actions[0].GetProperty("Id").GetInt64() == 61,
                    "User history retains exactly the newest 100 actions");
                Check(snapshot.RootElement.GetProperty("BackgroundOperations").GetArrayLength() == 32,
                    "Background work has its own bounded ring and does not evict user actions");
            }
            var id = log.Begin("event_deduplication");
            for (var i = 0; i < 10_000; i++) log.Stamp(id, "vlc_playing");
            using (var snapshot = JsonDocument.Parse(log.ToJson()))
                Check(snapshot.RootElement.GetProperty("Actions").EnumerateArray().Last().GetProperty("MilestonesMs").EnumerateObject().Count() == 1,
                    "Repeated native events retain only their first timestamp");

            await Task.WhenAll(Enumerable.Range(0, 4).Select(worker => Task.Run(() =>
            {
                for (var i = 0; i < 500; i++)
                {
                    var action = log.Begin("concurrent_navigation");
                    log.Stamp(action, "started");
                    log.Detail(action, "worker", worker.ToString());
                    log.Stamp(action, "finished");
                }
            })));
            using (var snapshot = JsonDocument.Parse(log.ToJson()))
            {
                var ids = snapshot.RootElement.GetProperty("Actions").EnumerateArray().Select(x => x.GetProperty("Id").GetInt64()).ToArray();
                Check(ids.Length == 100 && ids.Distinct().Count() == 100 && ids.SequenceEqual(ids.Order()),
                    "Concurrent producers preserve unique chronological action IDs and the cap");
            }

            void Record()
            {
                var started = Stopwatch.GetTimestamp();
                var action = log.Begin("benchmark", started: started);
                log.Detail(action, "source", "local_video_cache");
                log.Stamp(action, "stop_begin"); log.Duration(action, "stop_previous_video", started);
                log.Stamp(action, "play_call_begin"); log.Stamp(action, "vlc_opening");
                log.Stamp(action, "vlc_playing"); log.Stamp(action, "poll_detected_playing");
            }
            for (var i = 0; i < 1000; i++) Record();
            var contention = Task.Run(async () => { for (var i = 0; i < 10; i++) { _ = log.ToJson(); await log.FlushAsync(); } });
            var samples = new double[10_000];
            for (var i = 0; i < samples.Length; i++)
            {
                var start = Stopwatch.GetTimestamp(); Record();
                samples[i] = Stopwatch.GetElapsedTime(start).TotalMicroseconds;
            }
            await contention;
            Array.Sort(samples);
            report.Add($"Producer bundle (begin + detail + duration + 5 timestamps), 10,000 samples with concurrent serialization: median {samples[5000]:F2} µs; p95 {samples[9500]:F2} µs; p99 {samples[9900]:F2} µs; max {samples[^1]:F2} µs.");
            Check(samples[9900] < 1000, "p99 logging bundle cost is below 1 ms on this PC");
            await log.CompleteAsync();
            using (var disk = JsonDocument.Parse(await File.ReadAllTextAsync(log.FilePath)))
                Check(disk.RootElement.GetProperty("Actions").GetArrayLength() == 100,
                    "Background persistence produces a complete readable bounded JSON snapshot");
            var blocked = Path.Combine(directory, "blocked");
            await File.WriteAllTextAsync(blocked, "fixture occupying the output directory");
            var failing = new DiagnosticLog(directory: blocked);
            failing.Begin("write_failure");
            await failing.FlushAsync();
            Check(failing.Health.StartsWith("not saved"), "Write errors are reported without throwing into playback");
            failing.Begin("still_responsive");
            await failing.CompleteAsync();
            report.Add("All logging checks passed.");
            await File.WriteAllTextAsync(Path.Combine(AppFiles.Root, "log-check-result.txt"), string.Join(Environment.NewLine, report));
            return 0;
        }
        catch (Exception ex)
        {
            await log.CompleteAsync();
            report.Add("FAIL " + ex);
            await File.WriteAllTextAsync(Path.Combine(AppFiles.Root, "log-check-result.txt"), string.Join(Environment.NewLine, report));
            return 1;
        }
    }
}
