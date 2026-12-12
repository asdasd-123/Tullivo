using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using SkiaSharp;

namespace Tullivo.Prototype;

// The same little robin appears on the Windows icon and the first-run page.
internal static class AppBrand
{
    private static readonly Lazy<Bitmap> Mark = new(() => BitmapOf(144, 144, DrawIcon));
    private static readonly Lazy<Bitmap> Scene = new(() => BitmapOf(1060, 626, DrawScene));
    private static readonly Lazy<WindowIcon?> IconFile = new(() =>
    {
        try { return new WindowIcon(Mark.Value); }
        catch { return null; }
    });
    public static WindowIcon? Icon => IconFile.Value;
    public static Image Logo(double size) => new() { Width = size, Height = size, Source = Mark.Value };
    public static Bitmap Landscape => Scene.Value;

    private static Bitmap BitmapOf(int width, int height, Action<SKCanvas> draw)
    {
        using var pixels = Draw(width, height, draw);
        using var stream = pixels.AsStream();
        return new Bitmap(stream);
    }

    private static SKData Draw(int width, int height, Action<SKCanvas> draw)
    {
        using var bmp = new SKBitmap(width, height, SKColorType.Bgra8888, SKAlphaType.Premul);
        using var canvas = new SKCanvas(bmp);
        canvas.Clear(SKColors.Transparent);
        canvas.Scale(width / (width == height ? 100f : 530f));
        draw(canvas);
        canvas.Flush();
        return bmp.Encode(SKEncodedImageFormat.Png, 100);
    }

    public static void WriteIcon(string path)
    {
        int[] sizes = [16, 20, 24, 32, 40, 48, 64, 96, 128, 256];
        using var file = new BinaryWriter(File.Create(path));
        file.Write((ushort)0);
        file.Write((ushort)1);
        file.Write((ushort)sizes.Length);
        int offset = 6 + 16 * sizes.Length;
        List<byte[]> images = [];
        foreach (int size in sizes)
        {
            using var data = Draw(size, size, DrawIcon);
            byte[] bytes = data.ToArray();
            images.Add(bytes);
            file.Write((byte)size);
            file.Write((byte)size);
            file.Write((ushort)0);
            file.Write((ushort)1);
            file.Write((ushort)32);
            file.Write(bytes.Length);
            file.Write(offset);
            offset += bytes.Length;
        }
        foreach (var image in images) file.Write(image);
    }

    private static void Shape(SKCanvas canvas, string colour, string path, float stroke = 0)
    {
        using var brush = new SKPaint { IsAntialias = true, Color = SKColor.Parse(colour), StrokeWidth = stroke,
            Style = stroke == 0 ? SKPaintStyle.Fill : SKPaintStyle.Stroke, StrokeCap = SKStrokeCap.Round, StrokeJoin = SKStrokeJoin.Round };
        using var geometry = SKPath.ParseSvgPathData(path);
        canvas.DrawPath(geometry, brush);
    }
    private static void Dot(SKCanvas canvas, string colour, float x, float y, float radius)
    {
        using var brush = new SKPaint { IsAntialias = true, Color = SKColor.Parse(colour) };
        canvas.DrawCircle(x, y, radius, brush);
    }

    private static void DrawIcon(SKCanvas canvas)
    {
        using var bg = new SKPaint { Color = SKColor.Parse("#115848"), IsAntialias = true };
        canvas.DrawRoundRect(new SKRect(0, 0, 100, 100), 25, 25, bg);
        Bird(canvas, true);
    }

    private static void Bird(SKCanvas c, bool light)
    {
        var dark = "#103C36";
        var body = light ? "#FFF4D8" : "#345E51";
        var wing = light ? "#9BCDB5" : "#163D36";
        Shape(c, light ? "#FFC66A" : dark, "M70 28L88 35L71 39Z");
        Shape(c, body, "M9 85L27 57C31 47 32 33 44 23C56 12 76 18 77 35C78 46 81 55 73 66C65 77 51 79 36 74L18 84Z");
        Shape(c, light ? "#F39147" : "#E77434", "M43 36C49 24 60 18 71 24C78 30 76 37 78 44Q82 62 67 71Q58 55 43 36Z");
        Shape(c, wing, "M18 76Q31 58 35 45C40 31 61 33 60 45Q59 60 18 76Z");
        Shape(c, light ? "#3B8873" : "#709784", "M28 67Q46 55 53 44Q50 56 28 67Z");
        Dot(c, dark, 66, 32, 4.4f);
        Dot(c, "#FFFCDF", 67, 31, 1.45f);
    }

    private static void DrawScene(SKCanvas c)
    {
        c.Clear(SKColor.Parse("#E4F1E8"));
        Dot(c, "#F5D090", 344, 104, 60);
        Shape(c, "#F3F7EB", "M70 70Q77 58 112 58Q142 28 171 61Q216 61 220 70Z M377 94Q388 83 416 84Q445 64 457 87Q483 86 500 94Z");
        Shape(c, "#B4D6C3", "M0 190Q61 148 112 162Q192 107 227 126Q256 136 294 129Q317 127 357 145Q417 95 530 114V313H0Z");
        Shape(c, "#8CBEA6", "M0 163Q135 156 230 178T378 158Q468 125 530 141V313H0Z");
        Shape(c, "#699E86", "M0 240Q87 213 194 219Q262 219 320 190Q449 128 530 163V313H0Z");
        for (int i = 0; i < 27; i++)
        {
            float x = 180 + 14 * i;
            float scale = .48f + .12f * (i * 13 % 7);
            c.Save();
            c.Translate(x, 232 - .34f * (x - 180));
            c.Scale(scale);
            Shape(c, "#699E86", "M-15 7L-6 -8L-12 -7L-4 -22L-9 -21L0 -40L9 -21L4 -22L12 -7L6 -8L15 7Z");
            c.Restore();
        }
        Shape(c, "#397960", "M0 232Q45 205 111 211Q219 224 360 255Q433 224 530 243V313H0Z");
        Shape(c, "#235B4D", "M0 298Q122 254 245 267T530 209V313H0Z");
        Shape(c, "#143F39", "M550 190Q421 231 337 220L96 188Q156 219 345 237C418 245 468 231 546 214Z");
        Shape(c, "#143F39", "M378 229Q442 186 447 99M423 171Q486 157 524 117M400 211Q445 249 458 314M251 213Q164 193 134 137", 5);
        Shape(c, "#1B5547", "M444 125Q419 74 460 39Q480 72 444 125Z M451 157Q466 110 506 106Q495 148 451 157Z M438 147Q395 139 390 89Q421 90 438 147Z M517 123Q501 83 532 63L539 107Z M154 164Q102 164 82 117Q127 116 154 164Z M433 259Q476 219 510 235Q495 272 433 259Z M453 302Q397 290 399 252Q437 255 453 302Z");
        Shape(c, "#619F72", "M141 145Q155 94 185 92Q188 122 141 145Z M400 202Q353 203 338 154Q392 164 400 202Z M455 303Q473 257 525 273Q507 308 455 303Z");
        Shape(c, "#133930", "M268 202L264 214L256 215M286 201L283 217L292 220", 4);
        c.Save();
        c.Translate(153, 52);
        c.Scale(2.05f);
        Bird(c, false);
        c.Restore();
        Shape(c, "#173E38", "M41 313Q62 260 100 268Q82 292 41 313ZM121 313Q123 273 155 257Q170 305 121 313ZM0 313V264Q38 270 43 313Z");
    }
}
