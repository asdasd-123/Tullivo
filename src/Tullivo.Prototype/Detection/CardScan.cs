using System.Diagnostics;
using System.Text.Json;
using SkiaSharp;

namespace Tullivo.Prototype;

// A scan never edits review decisions. Only an explicit Import action takes
// this snapshot of files and their hashes to LibraryImport.
internal sealed record ScanMatch(MediaItem Item, string Hash, MatchLevel Level, string[] Suggestions, double? FirstHit);
internal sealed record ScanProblem(MediaItem Item, string Message);
internal sealed record ScanProgress(string Action, string Detail, double? Fraction, int Completed, int Matches, string Device);

internal sealed class ScanReport(ScanOptions options, MediaItem[] candidates)
{
    public ScanOptions Options { get; } = options;
    public MediaItem[] Candidates { get; } = candidates;
    public List<ScanMatch> Checked { get; } = [];
    public List<ScanProblem> Problems { get; } = [];
    public int Completed => Checked.Count + Problems.Count;
    public int Unfinished => Candidates.Length - Completed;
    public int Reused { get; set; }
    public int Frames { get; set; }
    public int CacheErrors { get; set; }
    public string Device { get; set; } = "";
    public string? Error { get; set; }
    public DetectorModel? NeedsDownload { get; set; }
    public bool IncludePossible { get; set; } = true;
    public bool IncludeChosen { get; set; }
    public HashSet<string> PickedInReview { get; } = [];

    public bool InGroup(ScanMatch m) => m.Level == MatchLevel.Likely || (IncludePossible && m.Level == MatchLevel.Possible);
    public ScanMatch[] Selection() => Checked.Where(m => m.Item.Decision != Decision.Discard &&
        (InGroup(m) || m.Item.Decision == Decision.Keep && (IncludeChosen || PickedInReview.Contains(m.Item.Identity)))).ToArray();
}

internal sealed class CardScan
{
    private sealed record Result(string Hash, string Profile, Evidence Evidence, int Frames, double? FirstHit);
    private readonly Func<ScanOptions, IFrameDetector>? _detectorForChecks;
    private readonly string _cacheRoot;
    internal CardScan(Func<ScanOptions, IFrameDetector>? detectorForChecks = null, string? testRoot = null)
    {
        _detectorForChecks = detectorForChecks;
        _cacheRoot = Path.Combine(testRoot ?? AppFiles.FamilyRoot, "Scans");
    }

    public async Task<ScanReport> RunAsync(string source, MediaItem[] items, ScanOptions options,
        DetectorModel[] downloads, CancellationToken token, IProgress<ScanProgress>? progress = null)
    {
        if (options.SamplesPerSecond is not (1 or 2 or 4 or 8)) throw new ArgumentOutOfRangeException(nameof(options));
        var report = new ScanReport(options, items);
        IFrameDetector? detector = null;
        var modelFiles = new List<FileStream>();
        var throttle = Stopwatch.StartNew();
        int matches = 0;
        void Show(string action, string detail, double? fraction = null, bool force = false)
        {
            if (progress == null || !force && throttle.ElapsedMilliseconds < 130) return;
            throttle.Restart();
            progress.Report(new ScanProgress(action, detail, fraction, report.Completed, matches, detector?.Device ?? ""));
        }

        try
        {
            token.ThrowIfCancellationRequested();
            if (_detectorForChecks == null)
            {
                var models = options.Models;
                for (int i = 0; i < models.Length; ++i)
                {
                    var title = models.Length == 1 ? "Getting the detector ready" : $"Preparing detector {i + 1} of {models.Length}";
                    Show(title, models[i].Name, null, true);
                    modelFiles.Add(await models[i].OpenVerifiedAsync(downloads.Contains(models[i]),
                        (name, portion) => Show(title, name, portion), token).ConfigureAwait(false));
                }
            }
            var buffer = new byte[512 * 1024];
            using var fallback = new VlcFrames();
            var previous = new TagSuggestions(source);
            double total = items.Sum(item => Weight(item, options)), done = 0;
            foreach (var item in items)
            {
                token.ThrowIfCancellationRequested();
                var weight = Weight(item, options);
                var name = Path.GetFileName(item.Path);
                void Tick(string message, double portion, bool force = false) =>
                    Show($"Checking {report.Completed + 1:N0} of {items.Length:N0}", name + "   ·   " + message,
                        (done + weight * Math.Clamp(portion, 0, .999)) / Math.Max(1, total), force);

                try
                {
                    LibraryImport.CheckLocation(source, item);
                    LibraryImport.CheckSource(item);
                    if (item.Length == 0) throw new InvalidDataException("This file is empty.");
                    // Keep a read-only handle open while decoding. This prevents a
                    // writer from changing the content between hashing and inference.
                    using var file = LibraryImport.Read(item.Path);
                    Tick("Reading", 0);
                    var hash = LibraryImport.Hash(file, null, token, buffer, n => Tick("Reading", .06 * n / item.Length));
                    var result = Load(hash, item.IsVideo, options);
                    if (result == null)
                    {
                        if (detector == null)
                        {
                            Tick("Starting the detector…", .06, true);
                            detector = _detectorForChecks?.Invoke(options) ?? new WildlifeDetector(options);
                            token.ThrowIfCancellationRequested();
                        }
                        int frames = 0;
                        double? firstHit = null;
                        Evidence best = default;
                        bool Inspect(SKBitmap pixels, double time, double? duration)
                        {
                            token.ThrowIfCancellationRequested();
                            double fraction = duration is > 0 ? time / duration.Value : time / (time + 10);
                            Tick(item.IsVideo ? $"{time:0.0} s   ·   Frame {frames + 1:N0}" : "Checking photo", .06 + .93 * fraction);
                            best = best.Merge(detector.Inspect(pixels, token));
                            report.Device = detector.Device;
                            frames++;
                            var level = best.Level(options.Target, item.IsVideo, options.Profile);
                            if (level == MatchLevel.Likely || level == MatchLevel.Possible && firstHit == null)
                                firstHit = time;
                            // The question is whether this file belongs in the selection.
                            // Keep looking beyond weak hits for better evidence.
                            return level == MatchLevel.Likely;
                        }
                        if (item.IsVideo)
                        {
                            try { VideoFrames.Read(item.Path, options.SamplesPerSecond, Inspect, token); }
                            catch (Exception ex) when (ex is SharpGen.Runtime.SharpGenException or InvalidDataException or DllNotFoundException or EntryPointNotFoundException)
                            {
                                best = default;
                                firstHit = null;
                                frames = 0;
                                fallback.Read(item.Path, options.SamplesPerSecond, Inspect, token);
                            }
                        }
                        else
                        {
                            using var photo = PreviewDecoder.DecodePixels(item.Path, 3840);
                            Inspect(photo, 0, null);
                        }
                        if (frames == 0) throw new InvalidDataException("No pictures could be read.");
                        LibraryImport.CheckSource(item);
                        token.ThrowIfCancellationRequested();
                        result = new Result(hash, options.Signature, best, frames, firstHit);
                        if (!Save(result, item.IsVideo)) report.CacheErrors++;
                        report.Frames += frames;
                    }
                    else report.Reused++;

                    var hints = options.Profile == ScanProfile.Thorough ? previous.Read(item, hash) : [];
                    report.Checked.Add(Classify(item, options, hash, result.Evidence, result.FirstHit, hints));
                    if (report.Checked[^1].Level != MatchLevel.None) matches++;
                }
                catch (Exception ex) when (ex is not (OperationCanceledException or DetectorException or OutOfMemoryException))
                {
                    report.Problems.Add(new(item, AppFiles.CheckDirectory != null ? ex.ToString() : ex is SharpGen.Runtime.SharpGenException or DllNotFoundException
                        ? "Windows couldn’t decode this video. Try watching it manually." : LibraryImport.FriendlyError(ex)));
                    if (!Directory.Exists(source))
                    {
                        report.Error = "The source is no longer connected. Reconnect it and scan again.";
                        break;
                    }
                }
                done += weight;
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (MissingModelException ex) { report.NeedsDownload = ex.Model; report.Error = ex.Message; }
        catch (Exception ex) when (ex is not OutOfMemoryException) { report.Error = LibraryImport.FriendlyError(ex); }
        finally
        {
            detector?.Dispose();
            foreach (var model in modelFiles) model.Dispose();
        }
        return report;
    }

    internal static ScanMatch Classify(MediaItem item, ScanOptions options, string hash, Evidence best,
        double? firstHit, string[] previousHints)
    {
        var target = options.Target;
        MatchLevel Score(Subjects subject) => best.Level(subject, item.IsVideo, options.Profile);
        var level = Score(target);
        // The earlier, optional Advanced review process can add a possible
        // match only after its stored result has been checked against this SHA.
        var previous = previousHints.Where(hint => target == Subjects.Both ||
            (target == Subjects.People) == (hint == "Person")).ToArray();
        if (previous.Length > 0 && level == MatchLevel.None) level = MatchLevel.Possible;
        var suggestions = new List<string>(previous);
        if (level != MatchLevel.None)
        {
            var animal = target != Subjects.People && Score(Subjects.Animals) == level;
            var person = target != Subjects.Animals && Score(Subjects.People) == level;
            // Keep an ambiguous file in the review without guessing a tag.
            if (level != MatchLevel.Possible || !animal || !person)
            {
                if (animal && previous.All(x => x == "Person")) suggestions.Add("Animal");
                if (person && !previous.Contains("Person")) suggestions.Add("Person");
            }
        }
        return new ScanMatch(item, hash, level, suggestions.ToArray(), firstHit);
    }

    // A typical clip lasts ten seconds. Account for duration within the clip
    // once the decoder knows it. Positive clips can finish early.
    internal static double Weight(MediaItem item, ScanOptions options) => item.IsVideo ? 10 * options.SamplesPerSecond + 1 : 1;

    private string CachePath(string hash, bool video, string profile) =>
        Path.Combine(_cacheRoot, profile, hash[..2], hash + (video ? "-video.json" : "-photo.json"));

    private Result? Load(string hash, bool video, ScanOptions options)
    {
        try
        {
            var path = CachePath(hash, video, options.Signature);
            if (new FileInfo(path) is not { Exists: true, Length: > 0 and < 4096 }) return null;
            var result = JsonSerializer.Deserialize<Result>(File.ReadAllBytes(path));
            return result != null && result.Profile == options.Signature && result.Hash == hash &&
                   result.Evidence.Valid && result.Frames > 0 && result.FirstHit is null or >= 0 ? result : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) { return null; }
    }

    private bool Save(Result result, bool video)
    {
        var path = CachePath(result.Hash, video, result.Profile);
        var temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            try
            {
                File.WriteAllBytes(temp, JsonSerializer.SerializeToUtf8Bytes(result));
                File.Move(temp, path, true);
                return true;
            }
            finally { if (File.Exists(temp)) File.Delete(temp); }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; }
    }
}
