using System.Diagnostics;
using System.Runtime.InteropServices;
using LibVLCSharp.Shared;
using SkiaSharp;

namespace Tullivo.Prototype;

// The Windows reader cannot decode HEVC on machines without an optional
// codec. Use the bundled VLC 3 memory stream output in that case. Its PTS
// timestamps let us sample actual frames without seeking, playing audio or
// writing the clip to disk. Stop and dispose only on the controlling thread.
internal sealed class VlcFrames : IDisposable
{
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate void Acquire(IntPtr state, out IntPtr pixels, nuint size);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate void Deliver(IntPtr state, IntPtr pixels, int width, int height, int bits, nuint size, long pts);

    private LibVLC? _engine;

    public void Read(string path, int fps, Func<SKBitmap, double, double?, bool> inspect, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        _engine ??= PlaybackEngine.Open();
        using var media = new Media(_engine, path, FromType.FromPath);
        media.Parse(MediaParseOptions.ParseLocal, 6000, token).GetAwaiter().GetResult();
        token.ThrowIfCancellationRequested();
        var track = media.Tracks.FirstOrDefault(t => t.TrackType == TrackType.Video).Data.Video;
        if (track.Width == 0 || track.Height == 0) throw new InvalidDataException("VLC found no video track.");
        double? duration = media.Duration > 0 ? media.Duration / 1000.0 : null;
        // Preserve detail for the close-up passes, keeping at most two
        // decoded frames here regardless of the length of the video.
        int width = Math.Clamp((int)Math.Min(1920u, track.Width) / 32 * 32, 32, 1920);
        long next = 0;
        long step = 1_000_000 / fps;
        long? start = null;
        long latest = 0;
        IntPtr last = IntPtr.Zero;
        int lastWidth = 0, lastHeight = 0;
        long lastActivity = Stopwatch.GetTimestamp();
        bool matched = false;
        bool reading = false;
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var gate = new object();

        bool Inspect(IntPtr data, int w, int h)
        {
            token.ThrowIfCancellationRequested();
            using var pixels = new SKBitmap();
            if (!pixels.InstallPixels(new SKImageInfo(w, h, SKColorType.Bgra8888, SKAlphaType.Opaque), data, checked(w * 4)))
                throw new InvalidDataException("Couldn’t read decoded pixels.");
            return inspect(pixels, latest / 1e6, duration);
        }

        Acquire before = (IntPtr _, out IntPtr data, nuint size) =>
        {
            data = IntPtr.Zero;
            if (done.Task.IsCompleted || token.IsCancellationRequested) return;
            try
            {
                if (size is 0 or > 128_000_000) throw new InvalidDataException("Invalid frame size.");
                data = Marshal.AllocHGlobal((int)size);
            }
            catch (Exception ex) { done.TrySetException(ex); }
        };
        Deliver after = (_, data, w, h, bits, size, pts) =>
        {
            // VLC 3's smem post-render callback supplies bits per pixel,
            // not a row stride. The raw video encoder packs rows tightly.
            lock (gate)
            {
                try
                {
                    if (done.Task.IsCompleted || token.IsCancellationRequested) return;
                    // The encoder reports coded height rounded up to a block
                    // boundary but only writes visible rows (e.g. 360 of 384).
                    int rows = checked((int)size) / (width * 4);
                    if (w != width || rows is <= 0 or > 16384 || h < rows || h - rows >= 64 ||
                        bits != 32 || (long)size != (long)w * rows * 4)
                        throw new InvalidDataException($"VLC returned an unexpected frame ({w} × {h}, {bits} bits, {size} bytes).");
                    h = rows;
                    start ??= pts;
                    latest = Math.Max(0, pts - start.Value);
                    Marshal.FreeHGlobal(last);
                    last = IntPtr.Zero;
                    if (latest + 500 >= next)
                    {
                        Volatile.Write(ref reading, true);
                        matched = Inspect(data, w, h);
                        if (matched) done.TrySetResult();
                        next = checked(((latest + 500) / step + 1) * step);
                    }
                    else
                    {
                        last = data; data = IntPtr.Zero;
                        lastWidth = w; lastHeight = h;
                    }
                }
                catch (Exception ex) { done.TrySetException(ex); }
                finally
                {
                    Marshal.FreeHGlobal(data);
                    Interlocked.Exchange(ref lastActivity, Stopwatch.GetTimestamp());
                    Volatile.Write(ref reading, false);
                }
            }
        };

        media.AddOption(":no-audio");
        media.AddOption(":no-spu");
        media.AddOption(":no-sout-audio");
        media.AddOption(":avcodec-hw=none");
        media.AddOption(":avcodec-threads=3");
        media.AddOption(":no-sout-spu");
        media.AddOption($":sout=#transcode{{vcodec=RV32,width={width},acodec=none}}:smem{{" +
            $"video-prerender-callback={Marshal.GetFunctionPointerForDelegate(before).ToInt64()}," +
            $"video-postrender-callback={Marshal.GetFunctionPointerForDelegate(after).ToInt64()},no-time-sync}}");
        using var player = new MediaPlayer(_engine);
        player.EndReached += (_, _) => done.TrySetResult();
        player.EncounteredError += (_, _) => done.TrySetException(new InvalidDataException("VLC couldn’t read this video."));
        try
        {
            try
            {
                if (!player.Play(media)) throw new InvalidDataException("VLC couldn’t open this video.");
                while (!done.Task.IsCompleted)
                {
                    token.ThrowIfCancellationRequested();
                    if (!Volatile.Read(ref reading) && Stopwatch.GetElapsedTime(Interlocked.Read(ref lastActivity)) > TimeSpan.FromSeconds(30))
                        throw new InvalidDataException("The video stopped returning frames.");
                    token.WaitHandle.WaitOne(40);
                }
                done.Task.GetAwaiter().GetResult();
            }
            finally
            {
                player.Stop();
                GC.KeepAlive(before);
                GC.KeepAlive(after);
            }
            token.ThrowIfCancellationRequested();
            if (start == null) throw new InvalidDataException("No video frames could be read.");
            if (matched || last != IntPtr.Zero && Inspect(last, lastWidth, lastHeight)) return;
            if (duration > 0 && latest / 1e6 + Math.Min(2, duration.Value / 3) < duration.Value * .95)
                throw new InvalidDataException("The video ended before all frames could be read.");
        }
        finally { Marshal.FreeHGlobal(last); }
    }

    public void Dispose() => _engine?.Dispose();
}
