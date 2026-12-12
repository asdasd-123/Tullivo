using System.Text;
using SkiaSharp;

namespace Tullivo.Prototype;

public static class DemoMedia
{
    public static string Create(string? folder = null, int count = 72)
    {
        folder ??= Path.Combine(AppFiles.Root, "Demo", "v1");
        Directory.CreateDirectory(folder);
        for (int i = 0; i < count; i++)
        {
            var path = Path.Combine(folder, $"{i:0000}-photo.jpg");
            if (File.Exists(path)) continue;
            var portrait = i % 9 == 0;
            using var bitmap = new SKBitmap(portrait ? 2160 : 3840, portrait ? 3840 : 2160);
            using (var canvas = new SKCanvas(bitmap))
            {
                canvas.Clear(SKColor.FromHsl(i * 37 % 360, 45, 22));
                using var paint = new SKPaint { IsAntialias = true, Color = SKColors.White, TextSize = 200 };
                canvas.DrawText($"Capture {i + 1:000}", 150, 350, paint);
                paint.TextSize = 65;
                canvas.DrawText("Synthetic test image • use your camera files for real measurements", 150, 490, paint);
                var random = new Random(i);
                for (int j = 0; j < 300; j++)
                {
                    paint.Color = new SKColor((byte)random.Next(256), (byte)random.Next(256), (byte)random.Next(256), 160);
                    canvas.DrawCircle(random.Next(bitmap.Width), random.Next(600, bitmap.Height), random.Next(8, 95), paint);
                }
            }
            using var image = SKImage.FromBitmap(bitmap);
            using var encoded = image.Encode(SKEncodedImageFormat.Jpeg, 91);
            using var output = File.Create(path); encoded.SaveTo(output);
        }
        var video = Path.Combine(folder, "0011-video.avi");
        if (!File.Exists(video)) CreateVideo(video);
        return folder;
    }

    // Small MJPEG AVI fixture, generated locally without an external encoder or download.
    public static void CreateVideo(string path, int capture = 0)
    {
        const int width = 640, height = 360, fps = 15, frames = 90;
        using var output = File.Create(path);
        using var writer = new BinaryWriter(output, Encoding.ASCII);
        void Four(string text) => writer.Write(Encoding.ASCII.GetBytes(text));
        long Chunk(string id) { Four(id); long pos = output.Position; writer.Write(0u); return pos; }
        void End(long position)
        {
            var end = output.Position;
            output.Position = position; writer.Write((uint)(end - position - 4)); output.Position = end;
            if ((end & 1) != 0) writer.Write((byte)0);
        }
        long List(string kind) { var start = Chunk("LIST"); Four(kind); return start; }
        var riff = Chunk("RIFF"); Four("AVI ");
        var hdrl = List("hdrl");
        var avih = Chunk("avih");
        foreach (uint value in new uint[] { 1_000_000 / fps, 0, 0, 0x10, frames, 0, 1, 0, width, height, 0, 0, 0, 0 }) writer.Write(value);
        End(avih);
        var strl = List("strl");
        var strh = Chunk("strh"); Four("vids"); Four("MJPG");
        writer.Write(0u); writer.Write((ushort)0); writer.Write((ushort)0);
        foreach (uint value in new uint[] { 0, 1, fps, 0, frames, width * height * 3, uint.MaxValue, 0 }) writer.Write(value);
        writer.Write((short)0); writer.Write((short)0); writer.Write((short)width); writer.Write((short)height); End(strh);
        var strf = Chunk("strf"); writer.Write(40u); writer.Write(width); writer.Write(height); writer.Write((ushort)1); writer.Write((ushort)24); Four("MJPG");
        foreach (uint value in new uint[] { width * height * 3, 0, 0, 0, 0 }) writer.Write(value);
        End(strf); End(strl); End(hdrl);
        var movi = List("movi"); long origin = output.Position - 4;
        var index = new List<(uint Offset, uint Length)>();
        using var bitmap = new SKBitmap(width, height);
        using var canvas = new SKCanvas(bitmap);
        using var paint = new SKPaint { IsAntialias = true };
        for (int i = 0; i < frames; i++)
        {
            canvas.Clear(capture == 0 ? SKColors.DarkSlateBlue : SKColor.FromHsl(capture * 57 % 360, 50, 25)); paint.Color = SKColors.White; paint.TextSize = 28;
            canvas.DrawText($"Capture {capture} • frame {i + 1}/{frames}", 24, 45, paint);
            paint.Color = SKColors.Orange; canvas.DrawCircle(40 + i * 6 % 560, 190, 40, paint);
            using var image = SKImage.FromBitmap(bitmap);
            using var jpeg = image.Encode(SKEncodedImageFormat.Jpeg, 80);
            var bytes = jpeg.ToArray();
            var offset = (uint)(output.Position - origin);
            var frame = Chunk("00dc"); writer.Write(bytes); End(frame);
            index.Add((offset, (uint)bytes.Length));
        }
        End(movi);
        var idx = Chunk("idx1");
        foreach (var entry in index) { Four("00dc"); writer.Write(0x10u); writer.Write(entry.Offset); writer.Write(entry.Length); }
        End(idx); End(riff);
    }
}
