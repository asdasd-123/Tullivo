using LiteDB;

namespace Tullivo.Prototype;

// The index is part of the library. A single writer owns it while a library is open.
// No open database handle, cache, or location is ever required to read the originals.
internal sealed class LibraryCatalogue : IDisposable
{
    private readonly LiteDatabase _db;
    private readonly ILiteCollection<LibraryEntry> _entries;
    private readonly object _sync = new();
    private readonly string? _volume;
    public string Root { get; }

    public LibraryCatalogue(string folder, bool create)
    {
        Root = LibraryPaths.Normal(folder);
        _volume = CameraCard.VolumeId(Path.GetPathRoot(Root)!);
        var path = LibraryPaths.Index(Root);
        if (!create && !File.Exists(path))
            throw new DirectoryNotFoundException("This library is unavailable. Reconnect its drive or locate the library in Settings.");
        LibraryPaths.CheckParents(Root, path);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        if (File.Exists(path) && new FileInfo(path).LinkTarget is not null)
            throw new IOException("The library index cannot be a link.");
        var mapper = new BsonMapper { EmptyStringToNull = false, TrimWhitespace = false };
        _db = new LiteDatabase(new ConnectionString { Filename = path, Connection = ConnectionType.Direct }, mapper);
        try
        {
            if (_db.UserVersion > 1) throw new InvalidDataException("A newer Tullivo version is needed to open this library.");
            _entries = _db.GetCollection<LibraryEntry>("captures");
            _entries.EnsureIndex(x => x.Length);
            _entries.EnsureIndex(x => x.RelativePath, unique: true);
            if (_db.UserVersion == 0) _db.UserVersion = 1;
        }
        catch { _db.Dispose(); throw; }
    }

    public List<LibraryEntry> All()
    {
        lock (_sync)
        {
            CheckConnected();
            var entries = _entries.FindAll().ToList();
            foreach (var item in entries)
            {
                // Earlier indices used LiteDB's default empty-string mapping.
                item.Note ??= "";
                item.Tags ??= [];
                item.Suggestions ??= [];
                if (item.Id is not { Length: 64 } || !item.Id.All(Uri.IsHexDigit) ||
                    string.IsNullOrWhiteSpace(item.OriginalName) || item.Tags.Any(string.IsNullOrWhiteSpace) ||
                    item.CameraTicks < 0 || item.CameraTicks > DateTime.MaxValue.Ticks ||
                    item.ModifiedTicks < 0 || item.ModifiedTicks > DateTime.MaxValue.Ticks ||
                    item.ImportedTicks < 0 || item.ImportedTicks > DateTime.MaxValue.Ticks)
                    throw new InvalidDataException("The library has an invalid record. The original files are still in their dated folders.");
                _ = LibraryPaths.Resolve(Root, item.RelativePath);
            }
            return entries;
        }
    }

    public void CheckConnected()
    {
        var index = LibraryPaths.Index(Root);
        if (!File.Exists(index) || new FileInfo(index).LinkTarget != null ||
            (_volume != null && CameraCard.VolumeId(Path.GetPathRoot(Root)!) != _volume))
            throw new IOException("The library drive has changed or was disconnected. Reconnect it and reopen Tullivo.");
    }

    internal LibraryEntry? Find(string hash)
    {
        lock (_sync) return _entries.FindById(hash);
    }

    internal bool HasLength(long length)
    {
        lock (_sync) return _entries.Exists(x => x.Length == length);
    }

    internal bool Reserved(string relative)
    {
        lock (_sync) return _entries.Exists(x => x.RelativePath == relative);
    }

    internal void Record(LibraryEntry item)
    {
        lock (_sync) _entries.Upsert(item);
    }

    public void SaveEdits(IReadOnlyList<LibraryEntry> changes)
    {
        lock (_sync)
        {
            CheckConnected();
            _db.BeginTrans();
            try
            {
                foreach (var edit in changes)
                {
                    var before = _entries.FindById(edit.Id) ?? throw new IOException("That capture is no longer in this library.");
                    if (!_entries.Update(before.Edited(edit.Tags, edit.Favourite, edit.Note)))
                        throw new IOException("The library could not save this change.");
                }
                if (!_db.Commit()) throw new IOException("The library could not finish saving changes.");
            }
            catch { _db.Rollback(); throw; }
        }
    }

    public void Dispose() { lock (_sync) _db.Dispose(); }
}
