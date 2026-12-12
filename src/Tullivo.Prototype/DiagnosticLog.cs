using System.Diagnostics;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text.Json;

namespace Tullivo.Prototype;

public sealed record DiagnosticMedia(string Id, string Kind, string Extension, long Bytes)
{
    public static DiagnosticMedia From(MediaItem item, int session, int index) =>
        new($"{session}:{index + 1}", item.IsVideo ? "video" : "photo", Path.GetExtension(item.Path).ToLowerInvariant(), item.Length);
}

public sealed record DiagnosticContext(int Ahead, int RamBudgetMiB, bool StageVideos, long PhotoCacheBytes,
    int PhotoWorkers, long VideoCacheBytes, bool VideoCopyInProgress, bool PrepareVideos = true);

// Producers only update bounded in-memory records under a short lock. Serialization, process
// sampling, retention cleanup and disk writes happen on the background writer, never in VLC callbacks.
public sealed class DiagnosticLog
{
    private sealed class Entry(long id, string action, DiagnosticMedia? media, DiagnosticContext? context, long started)
    {
        public long Id { get; } = id;
        public string Action { get; } = action;
        public DateTime Utc { get; } = DateTime.UtcNow;
        public long Started { get; } = started;
        public DiagnosticMedia? Media { get; } = media;
        public DiagnosticContext? Context { get; } = context;
        public Dictionary<string, double> Milestones { get; } = [];
        public Dictionary<string, double> Durations { get; } = [];
        public Dictionary<string, string> Details { get; } = [];
    }

    private readonly object _sync = new();
    private readonly Queue<Entry> _actions = new();
    private readonly Queue<Entry> _background = new();
    private readonly Dictionary<long, Entry> _lookup = [];
    private readonly CancellationTokenSource _stop = new();
    private readonly SemaphoreSlim _flushGate = new(1, 1);
    private readonly Task _writer;
    private readonly string _runId = Guid.NewGuid().ToString("N")[..10];
    private readonly DateTime _startUtc = DateTime.UtcNow;
    private long _nextId, _revision, _savedRevision = -1;
    private string? _lastError;
    private DateTime? _lastSaved;

    public string FilePath { get; }
    public int Count { get { lock (_sync) return _actions.Count; } }
    public string Health => Volatile.Read(ref _lastError) is { } error ? $"not saved ({error})" : "autosaving locally";

    public DiagnosticLog(bool test = false, string? directory = null)
    {
        directory ??= Path.Combine(AppFiles.Root, "Diagnostics", test ? "Tests" : "Reviews");
        FilePath = Path.Combine(directory, $"review-{_startUtc:yyyyMMdd-HHmmss}-{_runId}.json");
        _writer = Task.Run(WriteLoop);
    }

    public long Begin(string action, DiagnosticMedia? media = null, DiagnosticContext? context = null,
        long started = 0, bool background = false)
    {
        if (started == 0) started = Stopwatch.GetTimestamp();
        lock (_sync)
        {
            var entry = new Entry(++_nextId, action, media, context, started);
            var queue = background ? _background : _actions;
            if (queue.Count == (background ? 32 : 100)) _lookup.Remove(queue.Dequeue().Id);
            queue.Enqueue(entry); _lookup[entry.Id] = entry; _revision++;
            return entry.Id;
        }
    }

    // First occurrence only: recurring VLC buffering/time/playing notifications cannot flood the log.
    public bool Stamp(long id, string milestone)
    {
        var now = Stopwatch.GetTimestamp();
        lock (_sync)
        {
            if (!_lookup.TryGetValue(id, out var entry) || entry.Milestones.ContainsKey(milestone) || entry.Milestones.Count >= 24) return false;
            entry.Milestones[milestone] = Math.Round(Stopwatch.GetElapsedTime(entry.Started, now).TotalMilliseconds, 3);
            _revision++;
            return true;
        }
    }

    public void Duration(long id, string stage, long started)
    {
        var elapsed = Stopwatch.GetElapsedTime(started).TotalMilliseconds;
        lock (_sync)
        {
            if (!_lookup.TryGetValue(id, out var entry) || entry.Durations.Count >= 16) return;
            entry.Durations[stage] = Math.Round(elapsed, 3); _revision++;
        }
    }

    public void Detail(long id, string key, string value)
    {
        lock (_sync)
        {
            if (!_lookup.TryGetValue(id, out var entry) || entry.Details.Count >= 16) return;
            entry.Details[key] = value.Length > 200 ? value[..200] : value; _revision++;
        }
    }

    public void Error(long id, string stage, Exception ex)
    {
        // Exception messages can include source paths. Store type and error code instead.
        Detail(id, "error_stage", stage);
        Detail(id, "exception", ex.GetType().Name);
        Detail(id, "hresult", $"0x{ex.HResult:X8}");
        Stamp(id, "error");
    }

    public string ToJson()
    {
        object[] actions, background;
        DateTime? lastSaved;
        object Copy(Entry entry) => new
        {
            entry.Id, entry.Action, entry.Utc, entry.Media, entry.Context,
            MilestonesMs = new Dictionary<string, double>(entry.Milestones),
            DurationsMs = new Dictionary<string, double>(entry.Durations),
            Details = new Dictionary<string, string>(entry.Details)
        };
        lock (_sync)
        {
            actions = _actions.Select(Copy).ToArray();
            background = _background.Select(Copy).ToArray();
            lastSaved = _lastSaved;
        }
        using var process = Process.GetCurrentProcess();
        return JsonSerializer.Serialize(new
        {
            Schema = 1, RunId = _runId, StartedUtc = _startUtc, SnapshotUtc = DateTime.UtcNow,
            AppVersion = Assembly.GetExecutingAssembly().GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion,
            OS = RuntimeInformation.OSDescription, Architecture = RuntimeInformation.ProcessArchitecture.ToString(),
            Runtime = RuntimeInformation.FrameworkDescription, ProcessWorkingSetBytes = process.WorkingSet64,
            LastSavedUtc = lastSaved, SaveError = Volatile.Read(ref _lastError),
            Notes = new[]
            {
                "Last 100 user operations; background staging has a separate 32-operation ring.",
                "Milestones are milliseconds since the action began; durations are individual stage costs. They can overlap.",
                "vlc_playing is a native playback-state event, not first visible frame. video_output_created is not first visible frame either.",
                "poll_detected_playing is the old 200 ms UI poll, retained to quantify reporting delay.",
                "surface_presented is UI selection of an already created native output, not physical display latency. Preparation may precede navigation.",
                "next_time_event_after_seek reports VLC's next media-time notification, not guaranteed seek completion or display latency.",
                "VLC's internal file-read, demux and decode times are not measured separately.",
                "Media IDs are source-session:number. No source filenames, paths, images, or video content are recorded."
            },
            Actions = actions, BackgroundOperations = background
        }, new JsonSerializerOptions { WriteIndented = true });
    }

    private async Task WriteLoop()
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(2));
        try
        {
            while (await timer.WaitForNextTickAsync(_stop.Token)) await FlushAsync();
        }
        catch (OperationCanceledException) { }
    }

    public async Task FlushAsync()
    {
        await _flushGate.WaitAsync().ConfigureAwait(false);
        try
        {
            long revision;
            lock (_sync) revision = _revision;
            if (revision == _savedRevision) return;
            // Always offload snapshot/serialization even when explicitly called from UI shutdown.
            var json = await Task.Run(ToJson).ConfigureAwait(false);
            var directory = Path.GetDirectoryName(FilePath)!;
            Directory.CreateDirectory(directory);
            var temporary = FilePath + ".tmp";
            await File.WriteAllTextAsync(temporary, json).ConfigureAwait(false);
            File.Move(temporary, FilePath, true);
            _savedRevision = revision;
            lock (_sync) _lastSaved = DateTime.UtcNow;
            Volatile.Write(ref _lastError, null);
            // Retain this run plus four previous runs, without ever touching media or other app data.
            foreach (var old in Directory.EnumerateFiles(directory, "review-*.json")
                         .Where(x => x != FilePath).OrderByDescending(x => x, StringComparer.Ordinal).Skip(4))
            {
                try { File.Delete(old); } catch (IOException) { } catch (UnauthorizedAccessException) { }
            }
        }
        catch (Exception ex) { Volatile.Write(ref _lastError, ex.GetType().Name); }
        finally { _flushGate.Release(); }
    }

    public async Task CompleteAsync()
    {
        _stop.Cancel();
        await _writer.ConfigureAwait(false);
        await FlushAsync().ConfigureAwait(false);
    }
}
