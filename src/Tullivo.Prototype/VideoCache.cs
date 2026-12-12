using System.Diagnostics;
namespace Tullivo.Prototype;

// Stages compressed video files only. VLC handles decoding; no claim of predecoded video frames.
public sealed class VideoCache : IDisposable
{
    private readonly object _sync = new();
    private readonly IReadOnlyList<MediaItem> _items;
    private readonly Dictionary<int, string> _files = [];
    private readonly Dictionary<int, int> _held = [];
    private readonly HashSet<int> _failed = [];
    private readonly SemaphoreSlim _wake = new(0, 1);
    private readonly CancellationTokenSource _stop = new();
    private readonly string _directory = Path.Combine(AppFiles.Root, "VideoCache", Guid.NewGuid().ToString("N"));
    private readonly Task _worker;
    private List<int> _wanted = [];
    private CancellationTokenSource? _copy;
    private int _copying = -1;
    private int _pinned = -1;
    private bool _disposed;
    private string _status = "Video staging enabled";
    private readonly DiagnosticLog? _diagnostics;
    private readonly int _sourceSession;
    public bool IsCopying { get { lock (_sync) return _copying >= 0; } }
    internal event Action? AvailabilityChanged;
    // When staging is impossible (too large or no writable local disk), allow
    // the player to prepare directly from the source instead of waiting forever.
    internal bool Pending(int index)
    {
        lock (_sync) return !_disposed && _wanted.Contains(index) && !_failed.Contains(index);
    }
    public Task Completion => _worker;
    public string Status { get { lock (_sync) return _status; } }
    public long Bytes { get { lock (_sync) return _files.Keys.Sum(i => _items[i].Length); } }

    public VideoCache(IReadOnlyList<MediaItem> items, DiagnosticLog? diagnostics = null, int sourceSession = 0)
    {
        _items = items;
        _diagnostics = diagnostics; _sourceSession = sourceSession;
        Directory.CreateDirectory(_directory);
        _worker = Task.Run(Work);
    }

    public string? GetLocal(int index)
    {
        lock (_sync) return _files.GetValueOrDefault(index);
    }

    public sealed class Lease(VideoCache owner, int index, string path) : IDisposable
    {
        private VideoCache? _owner = owner;
        public string Path { get; } = path;
        public void Dispose()
        {
            var cache = Interlocked.Exchange(ref _owner, null);
            if (cache is null) return;
            lock (cache._sync)
            {
                if (--cache._held[index] == 0) cache._held.Remove(index);
            }
        }
    }

    public Lease? Acquire(int index)
    {
        lock (_sync)
        {
            if (_disposed || !_files.TryGetValue(index, out var path)) return null;
            _held[index] = _held.GetValueOrDefault(index) + 1;
            return new Lease(this, index, path);
        }
    }

    public void Plan(int center, int direction, bool enabled, IReadOnlySet<int>? filter = null)
    {
        lock (_sync)
        {
            if (_disposed) return;
            _pinned = center;
            var candidates = new List<int>();
            // Do not copy the currently playing source at the same time VLC is reading it.
            foreach (var i in ReviewSequence.Neighbors(center, direction, 100, filter))
            {
                if (candidates.Count >= 3) break;
                if (i >= 0 && i < _items.Count && _items[i].IsVideo) candidates.Add(i);
            }
            // Keep two videos on the other side as well, including a just-viewed source
            // that was never staged. Forward candidates retain first priority.
            int behind = 0;
            foreach (var i in ReviewSequence.Neighbors(center, -direction, 100, filter))
            {
                if (behind >= 2) break;
                if (i >= 0 && i < _items.Count && _items[i].IsVideo) { candidates.Add(i); behind++; }
            }
            var pinned = _held.Keys.Append(center).Where(_files.ContainsKey).Distinct().ToHashSet();
            long size = pinned.Sum(i => _items[i].Length);
            _wanted = [];
            if (enabled)
                foreach (var i in candidates)
                    if (size + (pinned.Contains(i) ? 0 : _items[i].Length) <= 4L * 1024 * 1024 * 1024)
                    { _wanted.Add(i); if (!pinned.Contains(i)) size += _items[i].Length; }
            if (!_wanted.Contains(_copying)) _copy?.Cancel();
            _status = enabled ? "Staging 3 ahead / 2 behind (4 GiB target)" : "Video staging off";
            if (_wake.CurrentCount == 0) _wake.Release();
        }
    }

    private async Task Work()
    {
        try
        {
            while (!_stop.IsCancellationRequested)
            {
                await _wake.WaitAsync(_stop.Token);
                lock (_sync) Evict();
                while (!_stop.IsCancellationRequested)
                {
                    int index;
                    CancellationToken token;
                    lock (_sync)
                    {
                        index = _wanted.FirstOrDefault(i => !_files.ContainsKey(i) && !_failed.Contains(i), -1);
                        if (index < 0 || _disposed) break;
                        _copying = index;
                        _copy = CancellationTokenSource.CreateLinkedTokenSource(_stop.Token);
                        token = _copy.Token;
                        _status = $"Staging {Path.GetFileName(_items[index].Path)}";
                    }
                    var destination = Path.Combine(_directory, index + Path.GetExtension(_items[index].Path));
                    var partial = destination + ".partial";
                    var copyStart = Stopwatch.GetTimestamp();
                    var trace = _diagnostics?.Begin("video_staging", DiagnosticMedia.From(_items[index], _sourceSession, index), started: copyStart, background: true) ?? 0;
                    try
                    {
                        await using (var input = new FileStream(_items[index].Path, FileMode.Open, FileAccess.Read, FileShare.Read, 256 * 1024, true))
                        await using (var output = new FileStream(partial, FileMode.Create, FileAccess.Write, FileShare.None, 256 * 1024, true))
                            await input.CopyToAsync(output, 256 * 1024, token);
                        token.ThrowIfCancellationRequested();
                        if (new FileInfo(partial).Length != _items[index].Length) throw new IOException("Source size changed during staging.");
                        File.Move(partial, destination, true);
                        lock (_sync) { _files[index] = destination; _status = $"{_files.Count} video(s) ready on local disk"; }
                        _diagnostics?.Stamp(trace, "local_copy_ready");
                        AvailabilityChanged?.Invoke();
                    }
                    catch (OperationCanceledException) { _diagnostics?.Stamp(trace, "cancelled"); }
                    catch (Exception ex)
                    {
                        _diagnostics?.Error(trace, "video_staging", ex);
                        lock (_sync) { _failed.Add(index); _status = $"Video cache unavailable: {ex.Message}"; }
                        AvailabilityChanged?.Invoke();
                    }
                    finally
                    {
                        _diagnostics?.Duration(trace, "read_and_copy", copyStart);
                        Delete(partial);
                        lock (_sync)
                        {
                            _copy?.Dispose(); _copy = null; _copying = -1;
                            Evict();
                        }
                    }
                }
            }
        }
        catch (OperationCanceledException) { }
        finally
        {
            lock (_sync)
            {
                foreach (var file in _files.Values) Delete(file);
                _files.Clear();
            }
            try { Directory.Delete(_directory); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
    }

    private void Evict()
    {
        foreach (var index in _files.Keys.ToArray())
            if (index != _pinned && !_held.ContainsKey(index) && !_wanted.Contains(index) && Delete(_files[index])) _files.Remove(index);
    }

    private static bool Delete(string path)
    {
        try { File.Delete(path); return true; }
        catch (IOException) { return false; }
        catch (UnauthorizedAccessException) { return false; }
    }

    public void Dispose()
    {
        lock (_sync)
        {
            if (_disposed) return;
            _disposed = true;
            _stop.Cancel();
            _copy?.Cancel();
        }
    }
}
