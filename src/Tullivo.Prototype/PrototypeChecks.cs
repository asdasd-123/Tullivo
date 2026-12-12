using System.Diagnostics;
using System.Security.Cryptography;
using System.Text.Json;
using LibVLCSharp.Shared;

namespace Tullivo.Prototype;

// An executable integration check against real JPEG decoding and VLC, not mocked media.
internal static class PrototypeChecks
{
    public static async Task<int> RunAsync()
    {
        var report = new List<string>();
        var directory = Path.Combine(AppFiles.Root, "Checks", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        async Task Wait(Func<bool> condition, string operation)
        {
            var watch = Stopwatch.StartNew();
            while (!condition())
            {
                if (watch.Elapsed > TimeSpan.FromSeconds(25)) throw new Exception("Timed out: " + operation);
                await Task.Delay(20);
            }
        }
        void Check(bool value, string message)
        {
            if (!value) throw new Exception(message);
            report.Add("PASS " + message);
        }
        try
        {
            DemoMedia.Create(directory, 40);
            var bad = Path.Combine(directory, "9999-corrupt.jpg");
            await File.WriteAllTextAsync(bad, "not an image");
            var items = MediaScanner.Scan(directory, CancellationToken.None);
            Check(items.Count == 42, "Recursive scan finds 40 photos, one AVI, and the corrupt JPEG");
            var sourceHashes = items.ToDictionary(x => x.Path, x => Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(x.Path))));
            using var cache = new PreviewCache(items);
            cache.Plan(0, 1, 24, 12, 128);
            await Wait(() => cache.IsReady(0), "first photo");
            using var pinned = cache.Acquire(0)!;
            Check(pinned.Bitmap.PixelSize.Height == 1920 && pinned.Bitmap.PixelSize.Width == 1080, "Portrait preview is sized to the long edge");
            await Wait(() => cache.IsReady(1), "next photo prefetch");
            var watch = Stopwatch.StartNew();
            using (var hit = cache.Acquire(1)) Check(hit is not null, "Next photo is available from RAM before navigation");
            report.Add($"Cached acquire: {watch.Elapsed.TotalMilliseconds:F3} ms (no physical display timing)");
            for (int i = 2; i < 32; i++) cache.Plan(i, 1, 24, 12, 128);
            cache.Plan(30, -1, 24, 12, 128);
            await Wait(() => cache.IsReady(30) && cache.IsReady(29), "rapid navigation and reversal");
            Check(pinned.Bitmap.PixelSize.Height == 1920, "Displayed lease survives eviction during rapid navigation");
            Check(cache.Stats.Bytes <= 128L * 1024 * 1024, "Decoded cache remains within configured 128 MiB budget");
            cache.Plan(items.Count - 1, 1, 8, 12, 128);
            await Wait(() => cache.Error(items.Count - 1) is not null, "corrupt image reporting");
            Check(cache.Error(items.Count - 1) is not null, "Corrupt image reports an error without stopping workers");
            cache.Plan(0, 1, 8, 12, 128, new HashSet<int> { 0, 35 });
            await Wait(() => cache.IsReady(35), "filtered next photo prefetch");
            Check(cache.IsReady(35), "Sparse review filters prefetch the next matching photo");
            cache.Plan(2, 1, 8, 12, 128);
            await Wait(() => cache.IsReady(2), "recovery after error");
            var snapshot = new ReviewSession(directory, items[2].RelativePath, new() { [items[2].Identity] = Decision.Keep });
            SessionStore.Write(snapshot);
            var restored = SessionStore.Read(directory);
            Check(restored?.Decisions[items[2].Identity] == Decision.Keep && restored.Current == items[2].RelativePath, "Decision and review position survive a session reload");
            var legacy = JsonSerializer.Deserialize<ReviewSession>(JsonSerializer.Serialize(new { snapshot.Root, snapshot.Current, snapshot.Decisions }))!;
            Check(legacy.Tags is null && legacy.Decisions[items[2].Identity] == Decision.Keep, "Older untagged sessions retain decisions and position");
            SessionStore.Write(snapshot with { Tags = new() { [items[2].Identity] = new("through-window", true, "person at 4 seconds") } });
            restored = SessionStore.Read(directory);
            Check(restored?.Tags?[items[2].Identity].Scenario == "through-window" && restored.Tags[items[2].Identity].Night && restored.Tags[items[2].Identity].Note == "person at 4 seconds" && restored.Decisions[items[2].Identity] == Decision.Keep,
                "Scenario, night flag and note persist independently of keep decisions");
            var videoIndex = items.FindIndex(x => x.IsVideo);
            var videoCache = new VideoCache(items);
            videoCache.Plan(videoIndex - 1, 1, true);
            await Wait(() => videoCache.GetLocal(videoIndex) is not null, "video staging");
            var local = videoCache.GetLocal(videoIndex)!;
            Check(Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(local))) == sourceHashes[items[videoIndex].Path], "Staged video matches the original byte for byte");
            using (var videoLease = videoCache.Acquire(videoIndex))
            {
                Check(videoLease is not null, "A player can pin its staged video");
                videoCache.Plan(0, 1, false);
                await Task.Delay(150);
                Check(File.Exists(local), "Disabling staging retains a player-owned file");
            }
            videoCache.Plan(0, 1, false);
            await Wait(() => videoCache.GetLocal(videoIndex) is null, "released video eviction");
            Check(!File.Exists(local), "Released video can be evicted after playback ownership ends");
            videoCache.Plan(videoIndex - 1, 1, true);
            await Wait(() => videoCache.GetLocal(videoIndex) is not null, "video restaging");
            Core.Initialize();
            using (var vlc = new LibVLC("--quiet", "--vout=dummy", "--aout=dummy"))
            using (var player = new MediaPlayer(vlc))
            using (var media = new Media(vlc, local, FromType.FromPath))
            {
                Check(player.Play(media), "VLC accepts the staged AVI");
                await Wait(() => player.Time > 250, "VLC decoding and playback");
                Check(player.Length >= 5000, "VLC reads the generated video's duration");
                player.Time = 3500;
                await Wait(() => player.Time >= 3000, "VLC seeking");
                Check(player.Time >= 3000, "VLC seeks within the video");
                player.Stop();
            }
            videoCache.Dispose(); await videoCache.Completion;
            Check(!File.Exists(local), "Temporary video copy is removed after cache shutdown");
            Check(items.All(x => Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(x.Path))) == sourceHashes[x.Path]), "Every source file is unchanged after review and staging");
            cache.Dispose(); await cache.Completion;
            report.Add("All integration checks passed.");
            await File.WriteAllTextAsync(Path.Combine(AppFiles.Root, "checks-result.txt"), string.Join(Environment.NewLine, report));
            return 0;
        }
        catch (Exception ex)
        {
            report.Add("FAIL " + ex);
            await File.WriteAllTextAsync(Path.Combine(AppFiles.Root, "checks-result.txt"), string.Join(Environment.NewLine, report));
            return 1;
        }
    }
}
