using Avalonia;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using SkiaSharp;

namespace Tullivo.Prototype;

public static class PreviewDecoder
{
    public static Bitmap Decode(string path, int maxEdge)
    {
        using var upright = DecodePixels(path, maxEdge);
        return new Bitmap(PixelFormat.Bgra8888, AlphaFormat.Premul, upright.GetPixels(),
            new PixelSize(upright.Width, upright.Height), new Vector(96, 96), upright.RowBytes);
    }

    internal static SKBitmap DecodePixels(string path, int maxEdge)
    {
        using var stream = File.OpenRead(path);
        using var managed = new SKManagedStream(stream);
        using var codec = SKCodec.Create(managed) ?? throw new InvalidDataException("Unsupported or damaged image.");
        var original = codec.Info;
        if ((long)original.Width * original.Height > 100_000_000 || original.Width <= 0 || original.Height <= 0)
            throw new InvalidDataException("This picture is too large to display safely.");
        var scale = maxEdge == 0 ? 1f : Math.Min(1f, (float)maxEdge / Math.Max(original.Width, original.Height));
        var size = codec.GetScaledDimensions(scale);
        using var decoded = new SKBitmap(new SKImageInfo(size.Width, size.Height, SKColorType.Bgra8888, SKAlphaType.Premul));
        var status = codec.GetPixels(decoded.Info, decoded.GetPixels());
        if (status != SKCodecResult.Success) throw new InvalidDataException($"Image decode failed: {status}.");
        var targetWidth = Math.Max(1, (int)Math.Round(original.Width * scale));
        var targetHeight = Math.Max(1, (int)Math.Round(original.Height * scale));
        using var resized = decoded.Width == targetWidth && decoded.Height == targetHeight
            ? null : decoded.Resize(new SKImageInfo(targetWidth, targetHeight, SKColorType.Bgra8888, SKAlphaType.Premul), SKFilterQuality.Medium);
        var pixels = resized ?? decoded;
        var rotated = codec.EncodedOrigin is SKEncodedOrigin.LeftTop or SKEncodedOrigin.RightTop or SKEncodedOrigin.RightBottom or SKEncodedOrigin.LeftBottom;
        var upright = new SKBitmap(rotated ? pixels.Height : pixels.Width, rotated ? pixels.Width : pixels.Height, SKColorType.Bgra8888, SKAlphaType.Premul);
        using (var canvas = new SKCanvas(upright))
        {
            switch (codec.EncodedOrigin)
            {
                case SKEncodedOrigin.TopRight: canvas.Translate(pixels.Width, 0); canvas.Scale(-1, 1); break;
                case SKEncodedOrigin.BottomRight: canvas.Translate(pixels.Width, pixels.Height); canvas.RotateDegrees(180); break;
                case SKEncodedOrigin.BottomLeft: canvas.Translate(0, pixels.Height); canvas.Scale(1, -1); break;
                case SKEncodedOrigin.LeftTop: canvas.RotateDegrees(90); canvas.Scale(1, -1); break;
                case SKEncodedOrigin.RightTop: canvas.Translate(pixels.Height, 0); canvas.RotateDegrees(90); break;
                case SKEncodedOrigin.RightBottom: canvas.Translate(pixels.Height, pixels.Width); canvas.RotateDegrees(90); canvas.Scale(-1, 1); break;
                case SKEncodedOrigin.LeftBottom: canvas.Translate(0, pixels.Width); canvas.RotateDegrees(-90); break;
            }
            canvas.DrawBitmap(pixels, 0, 0);
        }
        return upright;
    }
}
