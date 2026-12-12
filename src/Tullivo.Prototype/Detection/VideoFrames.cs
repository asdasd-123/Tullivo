using SkiaSharp;
using Vortice.MediaFoundation;
using static Vortice.MediaFoundation.MediaFactory;

namespace Tullivo.Prototype;

// Media Foundation is independent of the viewer. Read sequentially instead of
// seeking to key frames, which can repeatedly return the same frame on a GOP.
// The callback borrows its pixels only for the duration of the call.
internal static class VideoFrames
{
    private const SourceReaderIndex Video = SourceReaderIndex.FirstVideoStream;

    public static void Read(string path, int fps, Func<SKBitmap, double, double?, bool> inspect, CancellationToken token)
    {
        MFStartup().CheckError();
        try
        {
            using var settings = MFCreateAttributes(2);
            settings.Set(SourceReaderAttributeKeys.EnableVideoProcessing, 1u).CheckError();
            using var reader = MFCreateSourceReaderFromURL(Path.GetFullPath(path), settings);
            reader.SetStreamSelection(SourceReaderIndex.AllStreams, false);
            reader.SetStreamSelection(Video, true);
            using var type = MFCreateMediaType();
            type.Set(MediaTypeAttributeKeys.MajorType, MediaTypeGuids.Video).CheckError();
            type.Set(MediaTypeAttributeKeys.Subtype, VideoFormatGuids.Rgb32).CheckError();
            reader.SetCurrentMediaType(Video, type);
            var layout = Layout.Read(reader);
            var duration = Duration(reader);
            long step = TimeSpan.TicksPerSecond / fps;
            long? start = null;
            long frameTime = 0, next = 0;
            int emptyReads = 0;
            IMFSample? last = null;
            try
            {
                while (true)
                {
                    token.ThrowIfCancellationRequested();
                    var sample = reader.ReadSample(Video, SourceReaderControlFlag.None, out _, out var flags, out var stamp);
                    try
                    {
                        if (flags.HasFlag(SourceReaderFlag.Error)) throw new InvalidDataException("Video decoding failed.");
                        if (flags.HasFlag(SourceReaderFlag.CurrentMediaTypeChanged))
                        {
                            if (last != null && layout.Inspect(last, frameTime, duration, inspect)) return;
                            last?.Dispose(); last = null;
                            layout = Layout.Read(reader);
                        }
                        if (sample != null)
                        {
                            emptyReads = 0;
                            start ??= stamp;
                            frameTime = Math.Max(0, stamp - start.Value);
                            last?.Dispose(); last = null;
                            if (frameTime >= next)
                            {
                                if (layout.Inspect(sample, frameTime, duration, inspect)) return;
                                next = checked((frameTime / step + 1) * step);
                            }
                            else
                            {
                                last = sample;
                                sample = null;
                            }
                        }
                        else if (++emptyReads > 512) throw new InvalidDataException("The video stopped returning frames.");
                        if (flags.HasFlag(SourceReaderFlag.EndOfStream)) break;
                    }
                    finally { sample?.Dispose(); }
                }
                if (start == null) throw new InvalidDataException("No video frames could be read.");
                if (last != null && layout.Inspect(last, frameTime, duration, inspect)) return;
                if (duration != null && frameTime + 2 * TimeSpan.TicksPerSecond < duration * TimeSpan.TicksPerSecond * .95)
                    throw new InvalidDataException("The video ended before all of its frames could be read.");
            }
            finally { last?.Dispose(); }
        }
        finally { MFShutdown(); }
    }

    private static double? Duration(IMFSourceReader reader)
    {
        try
        {
            var value = reader.GetPresentationAttribute(SourceReaderIndex.MediaSource, PresentationDescriptionAttributeKeys.Duration);
            double seconds = Convert.ToDouble(value.Value) / TimeSpan.TicksPerSecond;
            return seconds is > 0 and < 604800 ? seconds : null;
        }
        catch (Exception) { return null; } // Optional for streams without duration metadata.
    }

    private readonly record struct Layout(int Width, int Height, int Stride)
    {
        public static Layout Read(IMFSourceReader reader)
        {
            using var current = reader.GetCurrentMediaType(Video);
            MFGetAttributeSize(current, MediaTypeAttributeKeys.FrameSize, out var width, out var height).CheckError();
            if (width is 0 or > 16384 || height is 0 or > 16384 || (long)width * height > 50_000_000 ||
                current.GetGUID(MediaTypeAttributeKeys.Subtype) != VideoFormatGuids.Rgb32)
                throw new InvalidDataException("Unsupported frame size or format.");
            int pitch = current.GetUInt32(MediaTypeAttributeKeys.DefaultStride, out var s).Success
                ? unchecked((int)s) : (int)width * 4;
            return new((int)width, (int)height, pitch);
        }

        public bool Inspect(IMFSample sample, long time, double? duration, Func<SKBitmap, double, double?, bool> inspect)
        {
            using var buffer = sample.ConvertToContiguousBuffer();
            using var plane = buffer.QueryInterfaceOrNull<IMF2DBuffer>();
            if (plane != null)
            {
                plane.Lock2D(out var first, out int pitch);
                try { return Inspect(first, pitch, time, duration, inspect); }
                finally { plane.Unlock2D(); }
            }
            buffer.Lock(out var data, out int capacity, out int length);
            try
            {
                if (length > capacity || length < Math.Abs((long)Stride) * (Height - 1) + Width * 4)
                    throw new InvalidDataException("Incomplete video frame.");
                var first = Stride < 0 ? data - checked((Height - 1) * Stride) : data;
                return Inspect(first, Stride, time, duration, inspect);
            }
            finally { buffer.Unlock(); }
        }

        private bool Inspect(IntPtr first, int pitch, long time, double? duration, Func<SKBitmap, double, double?, bool> inspect)
        {
            if (first == IntPtr.Zero || Math.Abs((long)pitch) < Width * 4 || Math.Abs((long)pitch) * Height > int.MaxValue)
                throw new InvalidDataException("Invalid video frame layout.");
            using var frame = new SKBitmap();
            var info = new SKImageInfo(Width, Height, SKColorType.Bgra8888, SKAlphaType.Opaque);
            var pixels = pitch < 0 ? first + pitch * (Height - 1) : first;
            if (!frame.InstallPixels(info, pixels, Math.Abs(pitch))) throw new InvalidDataException("Unreadable video frame.");
            var seconds = time / (double)TimeSpan.TicksPerSecond;
            if (pitch > 0) return inspect(frame, seconds, duration);
            using var upright = new SKBitmap(info);
            using var canvas = new SKCanvas(upright);
            canvas.Translate(0, Height);
            canvas.Scale(1, -1);
            canvas.DrawBitmap(frame, 0, 0);
            return inspect(upright, seconds, duration);
        }
    }
}
