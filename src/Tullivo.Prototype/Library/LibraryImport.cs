using System.Buffers;
using System.Diagnostics;
using System.Globalization;
using System.Security.Cryptography;

namespace Tullivo.Prototype;

internal sealed record ImportProgress(int Current, int Count, string Name, string Action, double Fraction);
internal sealed record ImportProblem(string File, string Reason);
internal sealed class ImportReport
{
    public string Batch { get; } = Guid.NewGuid().ToString("N");
    public List<LibraryEntry> Added { get; } = [];
    public HashSet<string> Seen { get; } = [];
    public List<ImportProblem> Problems { get; } = [];
    public int Duplicates { get; set; }
    public bool Cancelled { get; set; }
    public int Processed => Added.Count + Duplicates + Problems.Count;
}

internal static class LibraryImport
{
    private const int BlockSize = 512 * 1024;

    // A quick size lookup determines which files merit a comparison. Only an
    // exact content match on both drives can hide a file from "New only".
    public static Dictionary<string, string> FindSaved(LibraryCatalogue library, string source,
        IReadOnlyList<MediaItem> items, CancellationToken token, IProgress<ImportProgress>? progress = null)
    {
        LibraryPaths.Distinct(source, library.Root);
        var found = new Dictionary<string, string>();
        var sizes = library.All().Select(x => x.Length).ToHashSet();
        var candidates = items.Where(x => sizes.Contains(x.Length)).ToList();
        var buffer = ArrayPool<byte>.Shared.Rent(BlockSize);
        var timer = Stopwatch.StartNew();
        long total = candidates.Sum(x => x.Length), completed = 0;
        try
        {
            for (int i = 0; i < candidates.Count; i++)
            {
                token.ThrowIfCancellationRequested();
                var item = candidates[i];
                CheckLocation(source, item);
                CheckSource(item);
                void Tick(long offset)
                {
                    if (progress == null || timer.ElapsedMilliseconds < 100) return;
                    timer.Restart();
                    progress.Report(new ImportProgress(i + 1, candidates.Count, Path.GetFileName(item.Path), "Checking",
                        (completed + offset / 2d) / Math.Max(1, total)));
                }
                using var stream = Read(item.Path);
                var hash = Hash(stream, null, token, buffer, Tick);
                if (library.Find(hash) is { } previous)
                {
                    var path = LibraryPaths.Resolve(library.Root, previous.RelativePath);
                    LibraryPaths.CheckParents(library.Root, path);
                    if (Matches(path, hash, item.Length, token, buffer, bytes => Tick(item.Length + bytes)))
                        found[item.Identity] = hash;
                }
                CheckSource(item);
                completed += item.Length;
            }
        }
        finally { ArrayPool<byte>.Shared.Return(buffer); }
        return found;
    }

    public static ImportReport Copy(LibraryCatalogue library, string source, IReadOnlyList<MediaItem> items,
        string[] commonTags, CancellationToken token, IProgress<ImportProgress>? progress = null,
        IReadOnlyDictionary<string, ScanMatch>? detected = null)
    {
        LibraryPaths.Distinct(source, library.Root);
        var report = new ImportReport();
        library.CheckConnected();
        var suggestions = new TagSuggestions(source);
        long total = items.Sum(x => Math.Max(1L, x.Length));
        long completed = 0;
        var started = DateTime.UtcNow.Ticks;
        var buffer = ArrayPool<byte>.Shared.Rent(BlockSize);
        var timer = Stopwatch.StartNew();
        try
        {
            for (var i = 0; i < items.Count; ++i)
            {
                var item = items[i];
                var name = Path.GetFileName(item.Path);
                long weight = Math.Max(1L, item.Length);
                void Tick(string phase, double portion, bool force = false)
                {
                    if (progress == null || (!force && timer.ElapsedMilliseconds < 100)) return;
                    timer.Restart();
                    progress.Report(new ImportProgress(i + 1, items.Count, name, phase,
                        (completed + Math.Clamp(portion, 0, 1) * weight) / total));
                }

                token.ThrowIfCancellationRequested();
                if (!Directory.Exists(source))
                {
                    report.Problems.Add(new(item.RelativePath, "The card or source folder is no longer connected. Reconnect it and import again."));
                    break;
                }
                Tick("Reading", 0, i == 0);
                try
                {
                    library.CheckConnected();
                    ScanMatch? match = null;
                    if (detected != null && !detected.TryGetValue(item.Identity, out match))
                        throw new InvalidDataException("This file was not part of the selection. Check the card again.");
                    var entry = CopyOne(library, source, item, commonTags, report.Batch, started, suggestions, match, token, buffer,
                        (phase, part) => Tick(phase, part));
                    if (entry.Batch == report.Batch && report.Seen.Add(entry.Id))
                        report.Added.Add(entry);
                    else
                    {
                        report.Seen.Add(entry.Id);
                        ++report.Duplicates;
                    }
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or ArgumentException or LiteDB.LiteException)
                {
                    report.Problems.Add(new(item.RelativePath, FriendlyError(ex)));
                    if (!Directory.Exists(library.Root) || !Directory.Exists(source) ||
                        ex is LiteDB.LiteException || (ex.HResult & 0xffff) is 39 or 112) break;
                }
                Tick("Checked", 1, i == items.Count - 1);
                completed += weight;
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { report.Cancelled = true; }
        finally { ArrayPool<byte>.Shared.Return(buffer); }
        return report;
    }

    private static LibraryEntry CopyOne(LibraryCatalogue library, string source, MediaItem item,
        string[] tags, string batch, long importedTicks, TagSuggestions suggestions, ScanMatch? match, CancellationToken token, byte[] buffer,
        Action<string, double> tick)
    {
        CheckLocation(source, item);
        CheckSource(item);
        if (item.Length == 0) throw new InvalidDataException("This file is empty.");
        using var input = Read(item.Path);
        void CheckSelection(string hash)
        {
            if (match != null && hash != match.Hash)
                throw new IOException("The file changed since the scan. Open the card and scan it again.");
        }
        string[] Hints(string hash) => match?.Suggestions ?? suggestions.Read(item, hash);
        string? sourceHash = null;
        LibraryEntry? previous = null;

        // Check for an existing copy before allocating more space. A name, size
        // or timestamp match on its own is never sufficient to skip an original.
        if (library.HasLength(item.Length))
        {
            sourceHash = Hash(input, null, token, buffer, bytes => tick("Comparing", .35 * bytes / item.Length));
            CheckSelection(sourceHash);
            previous = library.Find(sourceHash);
            if (previous is not null)
            {
                var path = LibraryPaths.Resolve(library.Root, previous.RelativePath);
                LibraryPaths.CheckParents(library.Root, path);
                if (Matches(path, sourceHash, item.Length, token, buffer, bytes => tick("Verifying", .35 + .65 * bytes / item.Length)))
                {
                    CheckSource(item);
                    if (previous.Suggestions is not { Length: > 0 })
                    {
                        var hints = Hints(sourceHash);
                        if (hints.Length > 0) { previous.Suggestions = hints; library.Record(previous); }
                    }
                    return previous;
                }
            }
            input.Position = 0;
        }

        token.ThrowIfCancellationRequested();
        var partial = Path.Combine(library.Root, LibraryPaths.IndexFolder, $"{Guid.NewGuid():N}.partial");
        var initial = sourceHash is null ? 0d : .35;
        bool owned = false;
        try
        {
            using (var output = new FileStream(partial, FileMode.CreateNew, FileAccess.Write, FileShare.None, BlockSize, FileOptions.SequentialScan))
            {
                owned = true;
                var copyHash = Hash(input, output, token, buffer, n => tick("Copying", initial + (1 - initial) * .65 * n / item.Length));
                CheckSelection(copyHash);
                if (sourceHash != null && sourceHash != copyHash) throw new IOException("The original changed while reading it. Try importing again.");
                sourceHash = copyHash;
                output.Flush(flushToDisk: true);
            }
            CheckSource(item);
            if (!Matches(partial, sourceHash, item.Length, token, buffer, n => tick("Verifying", initial + (1 - initial) * (.65 + .34 * n / item.Length))))
                throw new IOException("The copy did not match the original. Please retry.");
            var recorded = CameraDate.Read(partial, item.ModifiedUtc);
            var day = recorded.ToString("yyyy/yyyy-MM-dd", CultureInfo.InvariantCulture);
            var folder = Path.Combine(library.Root, day);
            var name = Path.GetFileName(item.Path);
            var stem = Path.GetFileNameWithoutExtension(name);
            var extension = Path.GetExtension(name);
            LibraryPaths.CheckParents(library.Root, Path.Combine(folder, name));
            Directory.CreateDirectory(folder);
            File.SetLastWriteTimeUtc(partial, item.ModifiedUtc);
            string target;
            string relative;
            for (int n = 1; ; n++)
            {
                token.ThrowIfCancellationRequested();
                target = Path.Combine(folder, n == 1 ? name : $"{stem} ({n}){extension}");
                relative = Path.GetRelativePath(library.Root, target);
                bool isPrevious = string.Equals(previous?.RelativePath, relative, StringComparison.OrdinalIgnoreCase);
                if (Directory.Exists(target) || (!isPrevious && library.Reserved(relative))) continue;
                if (File.Exists(target))
                {
                    // Recovers a previously verified file if the app closed after
                    // the final rename and before the database transaction.
                    if (Matches(target, sourceHash, item.Length, token, buffer, _ => { })) break;
                    continue;
                }
                token.ThrowIfCancellationRequested();
                try { File.Move(partial, target, overwrite: false); owned = false; break; }
                catch (IOException) when (File.Exists(target)) { }
            }

            var capture = new LibraryEntry
            {
                Id = sourceHash, RelativePath = relative, OriginalName = name,
                IsVideo = item.IsVideo, Length = item.Length, CameraTicks = recorded.Ticks,
                ModifiedTicks = File.GetLastWriteTimeUtc(target).Ticks, ImportedTicks = importedTicks, Batch = batch,
                Tags = WildlifeTags.Normalise((previous?.Tags ?? []).Concat(tags).Concat(item.Labels)),
                Suggestions = previous?.Suggestions is { Length: > 0 } known ? known : Hints(sourceHash),
                Favourite = (previous?.Favourite ?? false) || item.Favourite, Note = previous?.Note ?? item.Caption
            };
            library.CheckConnected();
            library.Record(capture);
            return capture;
        }
        finally
        {
            if (owned) try { File.Delete(partial); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
    }

    internal static void CheckSource(MediaItem item)
    {
        var info = new FileInfo(item.Path);
        if (!info.Exists || info.Length != item.Length || info.LastWriteTimeUtc != item.ModifiedUtc ||
            info.LinkTarget != null) throw new IOException("The original changed or disappeared. Reopen the card and try again.");
    }

    internal static void CheckLocation(string source, MediaItem item)
    {
        var expected = LibraryPaths.Resolve(source, item.RelativePath);
        if (!string.Equals(expected, Path.GetFullPath(item.Path), StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("This file is outside the selected folder.");
        LibraryPaths.CheckParents(source, expected);
    }

    internal static FileStream Read(string path) =>
        new(path, FileMode.Open, FileAccess.Read, FileShare.Read, BlockSize, FileOptions.SequentialScan);

    private static bool Matches(string path, string hash, long length, CancellationToken token, byte[] buffer, Action<long> report)
    {
        var file = new FileInfo(path);
        if (!file.Exists || file.Length != length || file.LinkTarget != null) return false;
        using var stream = Read(path);
        return Hash(stream, null, token, buffer, report) == hash;
    }

    internal static string Hash(Stream input, Stream? output, CancellationToken token, byte[] buffer, Action<long> report)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        long done = 0;
        while (true)
        {
            token.ThrowIfCancellationRequested();
            int read = input.Read(buffer, 0, BlockSize);
            if (read == 0) break;
            hash.AppendData(buffer, 0, read);
            output?.Write(buffer, 0, read);
            report(done += read);
        }
        return Convert.ToHexString(hash.GetHashAndReset());
    }

    public static string FriendlyError(Exception ex) => ex switch
    {
        UnauthorizedAccessException => "Windows denied access. Check that the card can be read and the library folder can be written to.",
        IOException when (ex.HResult & 0xffff) is 39 or 112 => "The library drive is full. Make space and retry.",
        IOException when (ex.HResult & 0xffff) is 32 or 33 => "A file is in use. Close the other program and retry.",
        LiteDB.LiteException => "Couldn’t read or save the library. Close any other copy of Tullivo, check the drive and try again.",
        _ => ex.Message
    };
}
