using Avalonia.Media.Imaging;

namespace Tullivo.Prototype;

// Two decode workers. Plans replace the queue; an old result can never select an image in the UI.
// Leases keep displayed bitmaps alive while workers evict other entries.
public sealed class PreviewCache : IDisposable
{
    private sealed class Entry(Bitmap bitmap)
    {
        public Bitmap Bitmap { get; } = bitmap;
        public long Bytes { get; } = (long)bitmap.PixelSize.Width * bitmap.PixelSize.Height * 4;
        public int Users;
    }
    public sealed class Lease(Bitmap bitmap, Action release) : IDisposable
    {
        private Action? _release = release;
        public Bitmap Bitmap { get; } = bitmap;
        public void Dispose() => Interlocked.Exchange(ref _release, null)?.Invoke();
    }

    private readonly object _sync = new();
    private readonly IReadOnlyList<MediaItem> _items;
    private readonly Dictionary<int, Entry> _entries = [];
    private readonly Dictionary<int, string> _errors = [];
    private readonly HashSet<int> _working = [];
    private readonly SemaphoreSlim _wake = new(0, 2);
    private readonly CancellationTokenSource _stop = new();
    private readonly Task[] _workers;
    private List<int> _wanted = [];
    private bool _disposed;
    private readonly int _edge;
    public event Action<int>? Ready;
    public Task Completion => Task.WhenAll(_workers);

    public PreviewCache(IReadOnlyList<MediaItem> items, int maxEdge = 1920)
    {
        _items = items;
        _edge = Math.Clamp(maxEdge, 640, 4096);
        _workers = [Task.Run(Work), Task.Run(Work)];
    }

    public void Plan(int center, int direction, int ahead, int behind, int budgetMb, IReadOnlySet<int>? filter = null)
    {
        lock (_sync)
        {
            if (_disposed) return;
            // Reserve room for two in-flight decodes and the previously displayed lease.
            int capacity = Math.Max(1, (int)((long)budgetMb * 1024 * 1024 / ((long)_edge * _edge * 4)) - 3);
            var order = new List<int> { center };
            var forward = ReviewSequence.Neighbors(center, direction, ahead, filter).ToArray();
            var backward = ReviewSequence.Neighbors(center, -direction, behind, filter).ToArray();
            for (var distance = 1; distance <= Math.Max(ahead, behind); distance++)
            {
                if (distance <= forward.Length) order.Add(forward[distance - 1]);
                if (distance <= backward.Length) order.Add(backward[distance - 1]);
            }
            _wanted = order.Where(i => i >= 0 && i < _items.Count && !_items[i].IsVideo).Take(capacity).ToList();
            Evict();
            Wake();
        }
    }

    public Lease? Acquire(int index)
    {
        lock (_sync)
        {
            if (_disposed || !_entries.TryGetValue(index, out var entry)) return null;
            entry.Users++;
            return new Lease(entry.Bitmap, () =>
            {
                lock (_sync)
                {
                    entry.Users--;
                    Evict();
                }
            });
        }
    }

    public string? Error(int index) { lock (_sync) return _errors.GetValueOrDefault(index); }
    public (int Ready, int Wanted, int Working, long Bytes, int Errors) Stats
    {
        get { lock (_sync) return (_entries.Count, _wanted.Count, _working.Count, _entries.Values.Sum(x => x.Bytes), _errors.Count); }
    }
    public bool IsReady(int index) { lock (_sync) return _entries.ContainsKey(index); }

    private void Wake()
    {
        while (_wake.CurrentCount < 2) _wake.Release();
    }

    private async Task Work()
    {
        try
        {
            while (!_stop.IsCancellationRequested)
            {
                await _wake.WaitAsync(_stop.Token);
                while (!_stop.IsCancellationRequested)
                {
                    int index;
                    lock (_sync)
                    {
                        index = _wanted.FirstOrDefault(i => !_entries.ContainsKey(i) && !_working.Contains(i) && !_errors.ContainsKey(i), -1);
                        if (index < 0 || _disposed) break;
                        _working.Add(index);
                    }
                    Bitmap? bitmap = null;
                    string? error = null;
                    try { bitmap = PreviewDecoder.Decode(_items[index].Path, _edge); }
                    catch (Exception ex) { error = ex.Message; }
                    lock (_sync)
                    {
                        _working.Remove(index);
                        if (_disposed || !_wanted.Contains(index)) bitmap?.Dispose();
                        else if (bitmap is not null) _entries[index] = new(bitmap);
                        else _errors[index] = error ?? "Could not decode image.";
                    }
                    Ready?.Invoke(index);
                }
            }
        }
        catch (OperationCanceledException) { }
    }

    private void Evict()
    {
        foreach (var index in _entries.Keys.ToArray())
        {
            var entry = _entries[index];
            if (entry.Users == 0 && (_disposed || !_wanted.Contains(index)))
            {
                _entries.Remove(index);
                entry.Bitmap.Dispose();
            }
        }
    }

    public void Dispose()
    {
        lock (_sync)
        {
            if (_disposed) return;
            _disposed = true;
            _stop.Cancel();
            Evict();
        }
    }
}
