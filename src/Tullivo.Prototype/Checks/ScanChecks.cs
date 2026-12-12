using System.IO.Compression;
using System.Security.Cryptography;
using SkiaSharp;

namespace Tullivo.Prototype;

internal static class ScanChecks
{
    internal sealed class Simulated(Func<int, Evidence> next) : IFrameDetector
    {
        public int Frames { get; private set; }
        public string Device => "Test";
        public Evidence Inspect(SKBitmap pixels, CancellationToken token) => next(++Frames);
        public void Dispose() { }
    }

    public static async Task<int> RunAsync(string[] args)
    {
        var folder = AppFiles.NewCheckFolder("detect");
        var log = new List<string>();
        void Check(bool ok, string text)
        {
            if (!ok) throw new InvalidDataException(text);
            log.Add("PASS " + text);
        }
        var report = Path.Combine(AppFiles.CheckDirectory!, "scan-check.txt");
        try
        {
            var card = Path.Combine(folder, "Camera");
            Directory.CreateDirectory(card);
            string Photo(string name, SKColor colour)
            {
                var path = Path.Combine(card, name + ".bmp");
                using var pixels = new SKBitmap(80, 50);
                pixels.Erase(colour);
                using var stream = File.Create(path);
                pixels.Encode(stream, SKEncodedImageFormat.Png, 100);
                return path;
            }
            Photo("a", SKColors.DarkGreen);
            Photo("b", SKColors.Gold);
            Photo("c", SKColors.DarkBlue);
            var options = new ScanOptions(ScanProfile.Thorough, ScanDevice.Automatic, 2, Subjects.Both);
            var files = MediaScanner.Scan(card, default).ToArray();
            files[1].Decision = Decision.Discard;
            files[2].Decision = Decision.Keep;
            var fake = new Simulated(frame => frame switch
            {
                1 => new(.90f, .10f, 0, 0), 2 => new(0, .65f, 0, 0), _ => default
            });
            var scan = new CardScan(_ => fake, folder);
            var results = await scan.RunAsync(card, files, options, [], default);
            Check(fake.Frames == 3 && results.Completed == 3 && results.Problems.Count == 0,
                "All three photos checked without downloading a model");
            Check(results.Checked[1].Level == MatchLevel.Possible && results.Selection() is [{ Item.Decision: Decision.Unreviewed }],
                "A skipped match and a manual choice outside results stay separate");
            results.IncludeChosen = true;
            Check(results.Selection().Length == 2 && results.Selection()[1].Item == files[2], "Manual additions require explicit inclusion");
            results.IncludeChosen = false;
            files[1].Decision = Decision.Unreviewed;
            Check(results.Selection().Length == 2, "Possible matches are included initially");
            results.IncludePossible = false;
            Check(results.Selection().Length == 1 && files[2].Decision == Decision.Keep, "Stricter filtering does not change decisions");
            var again = await scan.RunAsync(card, files, options, [], default);
            Check(again.Reused == 3 && fake.Frames == 3, "Same bytes and options skip repeat inference");
            using var cancel = new CancellationTokenSource();
            var interrupted = new CardScan(_ => new Simulated(n => { if (n == 2) cancel.Cancel(); return default; }), folder);
            var changed = options with { Target = Subjects.Animals };
            var stop = await interrupted.RunAsync(card, files, changed, [], cancel.Token);
            Check(stop.Completed == 1 && stop.Unfinished == 2 && stop.Problems.Count == 0, "Stop keeps completed items separate from errors");
            var resumed = await scan.RunAsync(card, files, changed, [], default);
            Check(resumed.Reused == 1 && resumed.Completed == 3, "Resume processes only remaining items with matching options");
            var selected = results.Selection();
            var hashes = selected.ToDictionary(m => m.Item.Identity);
            using (var library = new LibraryCatalogue(Path.Combine(folder, "Library"), true))
            {
                var import = LibraryImport.Copy(library, card, files, [], default, detected: hashes);
                Check(import.Added is [{ Suggestions: ["Animal"] }] && import.Problems.Count == 2,
                    "An automatic import can never widen its selection and adds only a tag suggestion");
                var retry = LibraryImport.Copy(library, card, [files[0]], [], default, detected: hashes);
                Check(retry.Duplicates == 1 && library.All().Count == 1, "Retry does not duplicate a completed import");
                var bytes = File.ReadAllBytes(files[0].Path);
                bytes[^1] ^= 1;
                File.WriteAllBytes(files[0].Path, bytes);
                File.SetLastWriteTimeUtc(files[0].Path, files[0].ModifiedUtc);
                var stale = LibraryImport.Copy(library, card, [files[0]], [], default, detected: hashes);
                Check(stale.Processed == 1 && stale.Problems.Count == 1 && stale.Duplicates == 0, "Same name, length and date with new bytes is rejected");
                using var empty = new LibraryCatalogue(Path.Combine(folder, "New"), true);
                stale = LibraryImport.Copy(empty, card, [files[0]], [], default, detected: hashes);
                Check(stale.Problems.Count == 1 && empty.All().Count == 0, "Stale content cannot be published to an empty library");
            }
            var data = new float[300 * 6];
            data[4] = 1; data[5] = 2;
            Check(Evidence.Read(data, false).Level(Subjects.Both) == MatchLevel.None, "A vehicle alone does not count");
            data[5] = 1;
            Check(Evidence.Read(data, false).Level(Subjects.Animals) == MatchLevel.None &&
                Evidence.Read(data, false).Level(Subjects.People) == MatchLevel.Likely, "People and animal filters are independent");
            data[4] = float.NaN;
            var general = Enumerable.Repeat(-10f, 300 * 80).ToArray();
            general[2] = 6;
            Check(Evidence.ReadGeneral(general, false).Level(Subjects.Both) == MatchLevel.None, "Ignore general car scores");
            general[14] = 3;
            Check(Evidence.ReadGeneral(general, false).Level(Subjects.Animals) == MatchLevel.Likely, "A bird qualifies as wildlife");
            general[0] = 3;
            Check(Evidence.ReadGeneral(general, true).Level(Subjects.People) == MatchLevel.Likely, "A person can qualify in a close-up");
            var weakCrop = new Evidence(0, 0, .86f, 0, DetailPerson: .38f);
            Check(weakCrop.Level(Subjects.People) == MatchLevel.Possible && weakCrop.Level(Subjects.Animals) == MatchLevel.Possible &&
                weakCrop.Level(Subjects.Both, video: true) == MatchLevel.None, "A photo can qualify on weaker close-up evidence than a clip");
            var compact = options with { Profile = ScanProfile.Compact };
            var uncertain = CardScan.Classify(files[0], compact, hash: "", new(.58f, 0, 0, 0), 0, []);
            Check(uncertain is { Level: MatchLevel.Possible, Suggestions: ["Animal"] },
                "Compact retains lower scoring wildlife photos for review");
            var ambiguous = CardScan.Classify(files[0], compact, "", new(.81f, .83f, 0, 0), 0, []);
            Check(ambiguous is { Level: MatchLevel.Possible, Suggestions.Length: 0 },
                "Conflicting weak predictions retain the file without guessing its tag");
            bool rejected = false;
            try { Evidence.Read(data, false); } catch (InvalidDataException) { rejected = true; }
            Check(rejected, "Invalid model output is not treated as an empty frame");
            var video = Path.Combine(card, "clip.avi");
            DemoMedia.CreateVideo(video);
            var times = new List<double>();
            VideoFrames.Read(video, 2, (image, time, duration) =>
            {
                if (image.Width != 640 || image.Height != 360) throw new InvalidDataException("Video dimensions");
                times.Add(time);
                return false;
            }, default);
            log.Add("Frame times " + string.Join(", ", times.Select(t => $"{t:0.00}")));
            Check(times.Count == 13 && times[0] == 0 && times[^1] > 5.8,
                "First, twice per second and last video frames included");
            times.Clear();
            using (var fallback = new VlcFrames())
                fallback.Read(video, 2, (_, time, _) => { times.Add(time); return false; }, default);
            log.Add("VLC times " + string.Join(", ", times.Select(t => $"{t:0.00}")));
            Check(times.Count == 13 && times[0] == 0 && times[^1] > 5.8, "VLC uses the same sampling schedule");
            File.WriteAllText(Path.Combine(card, "broken.mp4"), "invalid video");
            var clips = MediaScanner.Scan(card, default).Where(i => i.IsVideo).ToArray();
            var firstMatch = new CardScan(_ => new Simulated(n => n switch
            {
                1 => new(.80f, 0, 0, 0), 3 => new(.90f, 0, 0, 0), _ => default
            }), folder);
            var clipScan = await firstMatch.RunAsync(card, clips, options, [], default);
            Check(clipScan.Problems.Count == 1 && clipScan.Checked.Count == 1 && clipScan.Frames == 3 &&
                  clipScan.Checked[0].FirstHit >= .9, "An unreadable video is separate and the viewer can jump to the first strong match");
            var contents = "model-bytes"u8.ToArray();
            string hash = Convert.ToHexString(SHA256.HashData(contents));
            foreach (var (size, digest) in new[] { (1, hash), (200, hash), (contents.Length, new string('0', 64)) })
            {
                rejected = false;
                try { await DetectorModel.CopyCheckedAsync(new MemoryStream(contents), Stream.Null, size, digest, null, default); }
                catch (InvalidDataException) { rejected = true; }
                Check(rejected, "Download with a wrong size or hash is rejected");
            }
            await DetectorModel.CopyCheckedAsync(new MemoryStream(contents), Stream.Null, contents.Length, hash, null, default);
            log.Add("PASS Verified model bytes accepted");
            var probe = new DetectorModel("Test-" + Guid.NewGuid().ToString("N"), "Test detector", contents.Length, hash, contents.Length, hash);
            Directory.CreateDirectory(probe.DirectoryPath);
            File.WriteAllBytes(probe.FilePath, contents);
            using (var verified = await probe.OpenVerifiedAsync(false, (_, _) => { }, default))
            {
                rejected = false;
                try { using var writer = File.OpenWrite(probe.FilePath); } catch (IOException) { rejected = true; }
                Check(rejected, "A verified detector cannot be replaced while in use");
            }
            File.WriteAllBytes(probe.FilePath, new byte[contents.Length]);
            rejected = false;
            try { using var bad = await probe.OpenVerifiedAsync(false, (_, _) => { }, default); }
            catch (MissingModelException ex) { rejected = ex.Model == probe; }
            Check(rejected, "Corrupted model requests permission before a new download");
            File.WriteAllLines(report, log);
            if (args.Contains("--source"))
            {
                var source = Path.GetFullPath(args[Array.IndexOf(args, "--source") + 1]);
                var available = MediaScanner.Scan(source, default).ToArray();
                var config = options with
                {
                    Device = args.Contains("--cpu") ? ScanDevice.Cpu : ScanDevice.Automatic,
                    Profile = args.Contains("--compact") ? ScanProfile.Compact : args.Contains("--whole") ? ScanProfile.Extra : ScanProfile.Thorough
                };
                var clock = System.Diagnostics.Stopwatch.StartNew();
                var real = await new CardScan().RunAsync(source, available, config, args.Contains("--download-model") ? config.Models : [], default);
                log.Add($"Model {config.Name} | {real.Device} | {real.Completed} files | {real.Frames} frames | {real.Reused} cached | {clock.Elapsed.TotalSeconds:0.0} s");
                log.AddRange(real.Checked.Select(m => $"{m.Item.RelativePath}  {m.Level}  {string.Join(", ", m.Suggestions)}  {m.FirstHit:0.00}"));
                log.AddRange(real.Problems.Select(p => p.Item.RelativePath + "  " + p.Message));
                Check(real.Error == null && real.Problems.Count == 0 && real.Completed == available.Length && available.Length > 0,
                    real.Error ?? "Scanned every file in the supplied folder");
            }
            File.WriteAllLines(report, log);
            return 0;
        }
        catch (Exception ex)
        {
            log.Add("FAIL " + ex);
            File.WriteAllLines(report, log);
            return 1;
        }
    }
}
