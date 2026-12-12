using System.Security.Cryptography;

namespace Tullivo.Prototype;

internal static class LibraryChecks
{
    private sealed class InlineProgress(Action<ImportProgress> callback) : IProgress<ImportProgress>
    {
        public void Report(ImportProgress value) => callback(value);
    }

    public static int Run()
    {
        var area = AppFiles.NewCheckFolder("import");
        var report = new List<string>();
        void Check(bool ok, string message)
        {
            if (!ok) throw new Exception(message);
            report.Add("PASS " + message);
        }

        try
        {
            var card = Path.Combine(area, "Removable", "DCIM");
            var library = Path.Combine(area, "Wildlife pictures");
            var moved = Path.Combine(area, "New drive", "Wildlife pictures");
            Directory.CreateDirectory(Path.Combine(card, "100FIRST"));
            Directory.CreateDirectory(Path.Combine(card, "101SECOND"));
            var date = new DateTime(2023, 5, 20, 20, 15, 0, DateTimeKind.Local);
            var paths = new[] { Path.Combine(card, "100FIRST", "IMG_001.JPG"), Path.Combine(card, "101SECOND", "IMG_001.JPG"), Path.Combine(card, "MOV 003.avi") };
            DemoMedia.CreateVideo(paths[2]);
            File.WriteAllBytes(paths[0], "Original A"u8.ToArray());
            File.WriteAllBytes(paths[1], "Original B"u8.ToArray());
            File.WriteAllText(Path.Combine(card, "read me.txt"), "stay on card");
            foreach (var path in paths) File.SetLastWriteTime(path, date);
            var hashes = Directory.GetFiles(card, "*", SearchOption.AllDirectories)
                .ToDictionary(path => path, path => Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path))));
            var files = MediaScanner.Scan(card, default);
            Check(files.Count == 3, "Only supported media is offered across nested camera folders");
            files[0].Labels = ["Deer", "Young deer"];
            files[0].Favourite = true;
            files[0].Caption = "First sighting";
            files[0].Decision = Decision.Keep;
            files[1].Decision = Decision.Discard;
            SessionStore.Write(ReviewSession.Snapshot(card, files[0].RelativePath, files));
            var restored = MediaScanner.Scan(card, default);
            SessionStore.Read(card)!.Restore(restored);
            Check(restored[0].Favourite && restored[0].Labels.Contains("Deer") && restored[1].Decision == Decision.Discard, "Review notes and choices round-trip independently");
            var driveRoot = Path.GetDirectoryName(card)!;
            var nested = SessionStore.RestoreCard(driveRoot, MediaScanner.Scan(driveRoot, default), true);
            Check(nested.Source == card && nested.Files[0].Decision == Decision.Keep && nested.Files[1].Decision == Decision.Discard,
                "A whole-card scan finds the original review saved against DCIM");
            var mixedFiles = MediaScanner.Scan(driveRoot, default);
            mixedFiles.Add(new MediaItem(Path.Combine(driveRoot, "MOVIES", "outside.mp4"), Path.Combine("MOVIES", "outside.mp4"), 123, date.ToUniversalTime(), true));
            var mixed = SessionStore.RestoreCard(driveRoot, mixedFiles, true);
            Check(mixed.Source == driveRoot && mixed.Files.Count == 4 && mixed.Files[0].Decision == Decision.Keep &&
                mixed.Files[1].Decision == Decision.Discard && mixed.Files[^1].Decision == Decision.Unreviewed,
                "Movies outside DCIM remain available alongside earlier choices");
            if (OperatingSystem.IsWindows())
            {
                const string id = "A101208F";
                SessionStore.Write(ReviewSession.Snapshot(@"G:\DCIM", restored[0].RelativePath, restored) with { Volume = id });
                Check(SessionStore.Read(@"K:\DCIM", id)?.Current == restored[0].RelativePath &&
                    SessionStore.Read(@"G:\DCIM", "BBBBBBBB") == null,
                    "A known card keeps its session on a new drive letter while another card starts separately");
            }
            try
            {
                LibraryPaths.Distinct(card, Path.Combine(card, "Inside"));
                throw new Exception("Nested library was accepted.");
            }
            catch (IOException) { Check(true, "Reject recursive imports into the card"); }
            try
            {
                LibraryPaths.Resolve(library, @"..\outside.jpg");
                throw new Exception("Relative traversal was accepted.");
            }
            catch (InvalidDataException) { Check(true, "Reject relative traversal in a stored file path"); }
            using (var db = new LibraryCatalogue(library, true))
            {
                var hash = hashes[restored[0].Path].ToLowerInvariant();
                foreach (var target in restored.Take(2))
                {
                    var filename = AnalysisStore.ResultPath(AnalysisStore.DirectoryFor(card), target.Identity);
                    Directory.CreateDirectory(Path.GetDirectoryName(filename)!);
                    var result = new AnalysisResult(AnalysisStore.Profile, target.Identity, hash,
                        [new DetectionFrame(0, 0, 100, 100, [new DetectionBox([], .79, 0, "animal")],
                            [new DetectionBox([], .87, 0, "bird"), new DetectionBox([], .01, 1, "person")], null)], null);
                    File.WriteAllText(filename, System.Text.Json.JsonSerializer.Serialize(result, AnalysisStore.Json));
                }
                var hints = new TagSuggestions(card);
                Check(hints.Read(restored[0], hash).SequenceEqual(["Bird"]) && hints.Read(restored[1], hashes[restored[1].Path]).Length == 0,
                    "Only matching content and above-threshold cached analysis may suggest tags");
                var onlyKeep = LibraryImport.Copy(db, card, restored.Where(x => x.Decision == Decision.Keep).ToList(), ["Garden"], default);
                Check(onlyKeep.Added.Count == 1 && onlyKeep.Problems.Count == 0, "Selective import copies just the keeper");
                Check(onlyKeep.Added[0].Suggestions.SequenceEqual(["Bird"]) && !onlyKeep.Added[0].Tags.Contains("Bird"),
                    "Analysis suggestions stay separate from personal tags");
                var onCard = LibraryImport.FindSaved(db, card, restored, default);
                Check(onCard.Count == 1 && onCard.ContainsKey(restored[0].Identity),
                    "Same file name, timestamp and length with different content is still shown as new");
                var progress = new List<ImportProgress>();
                var imported = LibraryImport.Copy(db, card, restored, ["Garden", "garden"], default, new InlineProgress(progress.Add));
                Check(imported.Added.Count == 2 && imported.Duplicates == 1 && imported.Problems.Count == 0, "Whole-card import recognises a previously saved keeper");
                Check(progress.Last().Fraction == 1 && progress.Select(p => p.Fraction).SequenceEqual(progress.Select(p => p.Fraction).Order()), "Transfer progress is monotonic and includes verification");
                var entries = db.All();
                Check(entries.Count == 3 && entries.Select(e => e.RelativePath).Distinct().Count() == 3 && entries.All(e => e.RelativePath.StartsWith(Path.Combine("2023", "2023-05-20"))), "Same names and sizes with different bytes remain separate in dated folders");
                Check(entries.All(e => Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(e.Media(library).Path))) == e.Id), "All published bytes match SHA-256 and timestamps are preserved");
                var deer = new LibraryQuery("DEER garden May", Type: MediaFilter.Favourites).Apply(entries).Single();
                Check(deer.Note == "First sighting" && deer.Tags.Count(x => x == "Garden") == 1, "Search combines animal, place, date and favourite");
                Check(db.All().All(x => x.Note != null && x.Tags != null), "Blank notes and tags survive catalogue reads");
                Check(new LibraryQuery("first sight", Tag: "garden", From: date, To: date).Apply(entries).Single().Id == deer.Id, "Inclusive date filter, notes and case-insensitive tags");
                Check(new LibraryQuery(Type: MediaFilter.Videos).Apply(entries).Count == 1, "Videos filter independently");
                db.SaveEdits([deer.Edited(["Deer", "Orchard"], true, "Autumn visit")]);
                var repeat = LibraryImport.Copy(db, card, restored, ["Back garden"], default);
                Check(repeat.Duplicates == 3 && repeat.Added.Count == 0 && db.All().Count == 3, "Identical media is verified and skipped");
                var previous = Path.Combine(library, deer.RelativePath);
                File.WriteAllText(previous, "User edits");
                Check(!LibraryImport.FindSaved(db, card, restored, default).ContainsKey(restored[0].Identity),
                    "A changed destination is not hidden in new-only review");
                var repaired = LibraryImport.Copy(db, card, [restored[0]], [], default);
                Check(repaired.Added.Count == 1 && File.ReadAllText(previous) == "User edits" && repaired.Added[0].RelativePath != deer.RelativePath,
                    "Changed destination is never overwritten, even if its size is unchanged");
                var oldVideo = entries.Single(x => x.IsVideo);
                var missing = oldVideo.Media(library).Path;
                File.Move(missing, Path.Combine(area, "Moved file.avi"));
                Check(!LibraryImport.FindSaved(db, card, restored, default).ContainsKey(restored.Single(x => x.IsVideo).Identity),
                    "A missing library file remains visible in new-only review");
                Check(LibraryImport.Copy(db, card, [restored.Single(x => x.IsVideo)], [], default).Added.Count == 1 &&
                    File.Exists(missing), "A missing file can be restored from the card");
                var changed = restored[0] with { ModifiedUtc = DateTime.UtcNow };
                var failure = LibraryImport.Copy(db, card, [changed], [], default);
                Check(failure.Problems.Count == 1 && failure.Added.Count == 0, "A changed source fails safely before copying");
            }

            Directory.CreateDirectory(Path.GetDirectoryName(moved)!);
            Directory.Move(library, moved);
            using (var reopened = new LibraryCatalogue(moved, false))
            {
                var seen = new LibraryQuery("autumn orchard").Apply(reopened.All()).Single();
                Check(File.Exists(seen.Media(moved).Path) && seen.Favourite, "Personal edits and file references survive moving the whole library");
                var cardInfo = new KnownCard("ABCD", "Trail camera", ["Garden"]);
                var settingsPath = Path.Combine(AppFiles.FamilyRoot, "settings.json");
                File.WriteAllBytes(settingsPath, System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(
                    new { Folder = moved, LowMemory = false, Cards = new[] { cardInfo } }));
                var loaded = LibrarySettings.Read();
                Check(loaded is { LowMemory: false, Detector: ScanProfile.Thorough, Device: ScanDevice.Automatic, SamplesPerSecond: 2 },
                    "Settings from version 1.0 retain the library and receive detector defaults");
                (loaded with { Detector = ScanProfile.Compact, Device = ScanDevice.Cpu, SamplesPerSecond = 8 }).Save();
                loaded = LibrarySettings.Read();
                Check(loaded is { Detector: ScanProfile.Compact, Device: ScanDevice.Cpu, SamplesPerSecond: 8 },
                    "Detector, processing device and frame sampling persist");
                Check(loaded.LibraryFolder() == moved && loaded.Lookup(cardInfo.Key)?.UsualTags[0] == "Garden", "Settings remember a library and card independently of the drive letter");
                var edits = reopened.All();
                var record = edits.First();
                try
                {
                    reopened.SaveEdits([record.Edited(["Do not commit"], false, "Uncommitted"), new LibraryEntry { Id = new string('A', 64) }]);
                    throw new InvalidOperationException("Part of an invalid batch was written.");
                }
                catch (IOException)
                {
                    Check(reopened.Find(record.Id)!.Note == record.Note, "Batch tag edits roll back together if any entry cannot be saved");
                }
            }
            try
            {
                using var missingDrive = new LibraryCatalogue(library, false);
                throw new InvalidOperationException("A missing library was recreated.");
            }
            catch (DirectoryNotFoundException) { Check(!Directory.Exists(library), "A disconnected or moved library is never recreated on launch"); }
            var drop = Path.Combine(area, "Pull out card");
            var dropFiles = Path.Combine(drop, "DCIM");
            Directory.CreateDirectory(dropFiles);
            File.WriteAllText(Path.Combine(dropFiles, "A.jpg"), "verified first file");
            File.WriteAllText(Path.Combine(dropFiles, "B.jpg"), "one more picture");
            var removal = MediaScanner.Scan(dropFiles, default);
            var removed = Path.Combine(drop, "Disconnected");
            var log = new InlineProgress(p =>
            {
                if (p.Current == 1 && p.Fraction == 0 && File.Exists(removal[1].Path))
                    File.Move(removal[1].Path, Path.Combine(drop, "B.jpg"));
            });
            using (var copies = new LibraryCatalogue(Path.Combine(drop, "Library"), true))
            {
                var failure = LibraryImport.Copy(copies, dropFiles, removal, [], default, log);
                Check(failure.Problems.Count == 1 && copies.All().Count == 1 && File.Exists(copies.All()[0].Media(copies.Root).Path),
                    "A file disappearing during import preserves the finished copy and records a problem");
                File.Move(Path.Combine(drop, "B.jpg"), removal[1].Path);
                var retry = LibraryImport.Copy(copies, dropFiles, removal, [], default);
                Check(retry.Added.Count == 1 && retry.Duplicates == 1 && copies.All().Count == 2,
                    "A retry resumes without duplicating finished files");
                Directory.Move(dropFiles, removed);
                var disconnected = LibraryImport.Copy(copies, dropFiles, removal, [], default);
                Check(disconnected.Problems.Count == 1 && disconnected.Processed == 1 && copies.All().Count == 2,
                    "Unplugged reader stops the import with an actionable warning");
            }
            var large = Path.Combine(card, "long test.mp4");
            using (var file = File.Create(large)) file.SetLength(48 * 1024 * 1024);
            var fresh = MediaScanner.Scan(card, default).Single(x => x.Path == large);
            using (var cancelled = new LibraryCatalogue(Path.Combine(area, "Stop test"), true))
            {
                using var stop = new CancellationTokenSource();
                var stopped = LibraryImport.Copy(cancelled, card, [fresh], [], stop.Token, new InlineProgress(p =>
                {
                    if (p.Fraction < 1) stop.Cancel();
                }));
                Check(stopped.Cancelled && !cancelled.All().Any() && !Directory.EnumerateFiles(cancelled.Root, "*.partial", SearchOption.AllDirectories).Any(),
                    "Cancellation leaves no partial library entries");
            }
            Check(hashes.All(pair => Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(pair.Key))) == pair.Value), "All input bytes, including non-media files, remain unchanged");
            Check(LibraryImport.FriendlyError(new IOException("full", unchecked((int)0x80070070))).Contains("drive is full"), "A full drive gives actionable recovery instructions");
            var watch = System.Diagnostics.Stopwatch.StartNew();
            var sample = Enumerable.Range(0, 5000).Select(i => new LibraryEntry
            {
                OriginalName = $"IMG_{i:D5}.JPG", CameraTicks = date.AddMinutes(i).Ticks,
                Tags = i % 5 == 0 ? ["Deer", "Garden"] : ["Bird"]
            });
            Check(new LibraryQuery("deer garden May").Apply(sample).Count == 1000, "Search across 5,000 mixed entries");
            report.Add($"Search and sort including fixture generation took {watch.ElapsedMilliseconds} ms");
            File.WriteAllLines(Path.Combine(area, "result.txt"), report);
            return 0;
        }
        catch (Exception ex)
        {
            report.Add("FAIL " + ex);
            File.WriteAllLines(Path.Combine(area, "result.txt"), report);
            return 1;
        }
    }
}
