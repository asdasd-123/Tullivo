using Avalonia.Media.Imaging;
using LibVLCSharp.Shared;
using SkiaSharp;
using System.Runtime.InteropServices;

namespace Tullivo.Prototype;

// A page owns only the decoded thumbnails it displays. A single background
// producer reads the disk cache first and drops stale page requests.
internal sealed class Thumbnails(PlaybackEngine playback) : IAsyncDisposable
{
    internal sealed record Result(Bitmap? Image, string? Warning = null);
    private static readonly Result Unavailable = new(null, "No preview");
    private static readonly Result Missing = new(null, "File missing");
    private readonly SemaphoreSlim _gate = new(1, 1);
    private bool _disposed;
    private static readonly string CacheRoot = Path.Combine(AppFiles.FamilyRoot, "Thumbnails", "v1");

    internal static string PathFor(LibraryEntry entry) => Path.Combine(CacheRoot, entry.Id[..2], entry.Id + ".jpg");

    public async Task<Result> GetAsync(string root, LibraryEntry entry, CancellationToken token)
    {
        await _gate.WaitAsync(token).ConfigureAwait(false);
        try
        {
            if (_disposed) return Unavailable;
            var cached = PathFor(entry);
            try
            {
                string original = LibraryPaths.Resolve(root, entry.RelativePath);
                var file = new FileInfo(original);
                if (!file.Exists) return Missing;
                // An original edited in Explorer no longer belongs to the old
                // content-addressed cache. Display its current contents only.
                bool changed = file.Length != entry.Length || file.LastWriteTimeUtc.Ticks != entry.ModifiedTicks;
                if (!changed && File.Exists(cached))
                {
                    try
                    {
                        using var stream = File.OpenRead(cached);
                        return new Result(new Bitmap(stream));
                    }
                    catch (Exception ex) when (ex is not OutOfMemoryException) { /* regenerate */ }
                }
                token.ThrowIfCancellationRequested();
                using var bitmap = entry.IsVideo
                    ? await FirstVideoFrame(original, token).ConfigureAwait(false)
                    : PreviewDecoder.DecodePixels(original, 448);
                if (bitmap is null) return Unavailable;
                token.ThrowIfCancellationRequested();
                using var image = SKImage.FromBitmap(bitmap);
                using var encoded = image.Encode(SKEncodedImageFormat.Jpeg, 84);
                var bytes = encoded.ToArray();
                using var memory = new MemoryStream(bytes, writable: false);
                if (changed) return new Result(new Bitmap(memory), "File changed");
                try
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(cached)!);
                    var temp = cached + "." + Guid.NewGuid().ToString("N") + ".tmp";
                    try
                    {
                        File.WriteAllBytes(temp, bytes);
                        File.Move(temp, cached, true);
                    }
                    finally { if (File.Exists(temp)) File.Delete(temp); }
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { /* optional cache */ }
                return new Result(new Bitmap(memory));
            }
            catch (FileNotFoundException) { return Missing; }
            catch (DirectoryNotFoundException) { return Missing; }
            catch (Exception ex) when (ex is not (OperationCanceledException or OutOfMemoryException)) { return Unavailable; }
        }
        finally { _gate.Release(); }
    }

    private async Task<SKBitmap?> FirstVideoFrame(string path, CancellationToken token)
    {
        var decoder = await playback.Acquire().WaitAsync(token).ConfigureAwait(false);
        using var media = new Media(decoder, path, FromType.FromPath);
        media.AddOption(":no-audio");
        media.AddOption(":no-spu");
        media.AddOption(":avcodec-threads=1");
        media.AddOption(":avcodec-hw=none");
        await media.Parse(MediaParseOptions.ParseLocal, 2000, token).ConfigureAwait(false);
        token.ThrowIfCancellationRequested();
        var video = media.Tracks.FirstOrDefault(t => t.TrackType == TrackType.Video).Data.Video;
        if (video.Width == 0 || video.Height == 0) return null;
        var zoom = Math.Min(448d / video.Width, 336d / video.Height);
        int width = Math.Max(1, (int)Math.Round(video.Width * zoom));
        int height = Math.Max(1, (int)Math.Round(video.Height * zoom));
        int pitch = (width * 4 + 31) & ~31;
        int paddedHeight = (height + 31) & ~31;
        var frame = new TaskCompletionSource<byte[]?>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var player = new MediaPlayer(decoder) { Mute = true };
        player.EncounteredError += (_, _) => frame.TrySetResult(null);
        player.EndReached += (_, _) => frame.TrySetResult(null);
        player.SetVideoFormat("RV32", (uint)width, (uint)height, (uint)pitch);
        // LibVLC may own several frames at once. Each lock gets independent
        // 32-byte-aligned storage that is freed by its matching unlock.
        player.SetVideoCallbacks((_, planes) =>
        {
            var block = Marshal.AllocHGlobal(pitch * paddedHeight + 31);
            Marshal.WriteIntPtr(planes, (block + 31) & ~(nint)31);
            return block;
        }, (_, block, planes) =>
        {
            try
            {
                if (!frame.Task.IsCompleted)
                {
                    var pixels = new byte[pitch * height];
                    Marshal.Copy(Marshal.ReadIntPtr(planes), pixels, 0, pixels.Length);
                    frame.TrySetResult(pixels);
                }
            }
            finally { Marshal.FreeHGlobal(block); }
        }, (_, _) => { });
        if (!player.Play(media)) return null;
        byte[]? data;
        try { data = await frame.Task.WaitAsync(TimeSpan.FromSeconds(4), token).ConfigureAwait(false); }
        finally { player.Stop(); }
        if (data is null) return null;
        var result = new SKBitmap(new SKImageInfo(width, height, SKColorType.Bgra8888, SKAlphaType.Opaque));
        for (var y = 0; y < height; ++y)
            Marshal.Copy(data, y * pitch, result.GetPixels() + y * result.RowBytes, width * 4);
        return result;
    }

    public async ValueTask DisposeAsync()
    {
        await _gate.WaitAsync().ConfigureAwait(false);
        try { _disposed = true; }
        finally { _gate.Release(); }
    }
}
