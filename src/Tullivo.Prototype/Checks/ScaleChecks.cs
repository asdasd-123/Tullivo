using System.Diagnostics;
using System.Globalization;
using SkiaSharp;

namespace Tullivo.Prototype;

internal static class ScaleChecks
{
    // End-to-end indexing and navigation workload. File sizes are deliberately
    // small to measure per-capture overhead separately from SD card bandwidth.
    public static int Run()
    {
        var root = AppFiles.NewCheckFolder("scale");
        var output = Path.Combine(root, "result.txt");
        var watch = Stopwatch.StartNew();
        void Write(string name)
        {
            File.AppendAllText(output, $"{name}    {watch.Elapsed.TotalMilliseconds:N0} ms    {Environment.WorkingSet >> 20} MiB process\n");
            watch.Restart();
        }

        try
        {
            var library = Path.Combine(root, "Library");
            var folder = Path.Combine(root, "Camera", "DCIM");
            Directory.CreateDirectory(folder);
            var day = new DateTime(2025, 1, 1, 0, 0, 0, DateTimeKind.Utc);
            const int count = 5000;
            using var bitmap = new SKBitmap(240, 135);
            using var canvas = new SKCanvas(bitmap);
            using var brush = new SKPaint { Color = SKColors.White, TextSize = 22, IsAntialias = true };
            for (var i = 0; i < count; ++i)
            {
                canvas.Clear(SKColor.FromHsl(i % 360, 55, 40));
                canvas.DrawText($"Photo {i:D5}", 40, 80, brush);
                var path = Path.Combine(folder, $"IM_{i:D5}.jpg");
                using var encoded = bitmap.Encode(SKEncodedImageFormat.Jpeg, 75);
                using (var file = File.Create(path)) encoded.SaveTo(file);
                File.SetLastWriteTimeUtc(path, day.AddMinutes(i * 26));
            }
            Write($"Generated {count:N0} small test JPEGs");
            var items = MediaScanner.Scan(folder, default);
            Write($"Scanned {items.Count:N0}");
            for (var i = 0; i < items.Count; i++)
            {
                items[i].Labels = i % 5 == 0 ? ["Deer"] : ["Bird"];
                items[i].Favourite = i % 10 == 0;
            }
            using (var db = new LibraryCatalogue(library, true))
            {
                var first = LibraryImport.Copy(db, folder, items, ["Garden"], default);
                if (first.Added.Count != count || first.Problems.Count != 0) throw new Exception($"Added {first.Added.Count} of {count}. {first.Problems.FirstOrDefault()?.Reason}");
                Write($"Verified and catalogued {count:N0} unique files");
            }
            using (var db = new LibraryCatalogue(library, false))
            {
                var all = db.All();
                if (all.Count != count || all.Select(x => x.Captured.Date).Distinct().Count() < 80) throw new Exception("Incomplete dates");
                Write("Reopened library and loaded all entries");
                var search = new LibraryQuery("garden deer", MediaFilter.Favourites).Apply(all);
                if (search.Count != 500) throw new Exception("Search missed entries");
                Write($"Found {search.Count:N0} favourite deer in the garden");
                var ordered = new LibraryQuery().Apply(all);
                if (ordered[0].OriginalName != items[^1].RelativePath) throw new Exception("Sort is incorrect");
                Write("Sorted whole library");
                var edits = search.Select(x => x.Edited(["Deer", "Garden", "Dawn"], true, "Batch")).ToArray();
                db.SaveEdits(edits);
                Write($"Tagged {edits.Length:N0} files together");
                var duplicate = LibraryImport.FindSaved(db, folder, items, default);
                if (duplicate.Count != count) throw new Exception("Duplicate check missed a file");
                Write($"Verified {duplicate.Count:N0} duplicate contents");
                var again = db.All();
                if (new LibraryQuery("Dawn").Apply(again).Count != 500) throw new Exception("Lost tags");
                Write("Re-read all files and checked tags");
            }
            File.AppendAllText(output, "PASS\n");
            return 0;
        }
        catch (Exception ex) { File.AppendAllText(output, "FAIL " + ex + "\n"); return 1; }
    }
}
