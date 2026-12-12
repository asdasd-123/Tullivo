using System.Diagnostics;
using System.Globalization;
using LibVLCSharp.Shared;

namespace Tullivo.Prototype;

// One decoder permanently attached to one native view. Commands are serialized per slot,
// never across players. Native callbacks only record events and complete async signals.
internal sealed class VideoSlot
{
    private readonly LibVLC _vlc;
    private readonly DiagnosticLog _log;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private CancellationTokenSource? _request;
    private IDisposable? _fileLease;
    private int _generation, _output, _paused, _buffered, _error;
    private bool _prepared;
    private TaskCompletionSource _ready = Signal();
    private TaskCompletionSource _primed = Signal();
    public MediaPlayer Player { get; }
    public int Index { get; private set; } = -1;
    public bool Ready { get => _prepared && Volatile.Read(ref _error) == 0; private set => _prepared = value; }
    public Task<bool>? Loading { get; private set; }
    public long Trace, PendingSeek;
    public long PreparationTrace { get; private set; }
    public int OutputEvents;
    public string Source { get; private set; } = "source_file";

    private static TaskCompletionSource Signal() => new(TaskCreationOptions.RunContinuationsAsynchronously);

    public VideoSlot(LibVLC vlc, DiagnosticLog log)
    {
        _vlc = vlc; _log = log;
        Player = new MediaPlayer(vlc) { EnableKeyInput = false, EnableMouseInput = false, Mute = true };
        Player.Opening += (_, _) => Stamp("vlc_opening");
        Player.Playing += (_, _) => Stamp("vlc_playing");
        Player.Paused += (_, _) => { Stamp("vlc_paused"); Volatile.Write(ref _paused, 1); CheckReady(); };
        Player.Buffering += (_, e) =>
        {
            Stamp("vlc_buffering_first");
            if (e.Cache >= 100) { Stamp("vlc_buffering_complete"); Volatile.Write(ref _buffered, 1); CheckReady(); }
        };
        Player.Vout += (_, e) =>
        {
            if (e.Count <= 0) return;
            Interlocked.Increment(ref OutputEvents);
            Stamp("video_output_created"); Volatile.Write(ref _output, 1); CheckReady();
        };
        Player.EncounteredError += (_, _) =>
        {
            Stamp("vlc_error"); Volatile.Write(ref _error, 1);
            _primed.TrySetResult(); _ready.TrySetResult();
        };
        Player.EndReached += (_, _) => Stamp("vlc_end_reached");
        Player.TimeChanged += (_, e) =>
        {
            var trace = Volatile.Read(ref Trace);
            if (e.Time > 0 && _log.Stamp(trace, "first_positive_media_time"))
                _log.Detail(trace, "first_reported_media_ms", e.Time.ToString(CultureInfo.InvariantCulture));
            var seek = Interlocked.Exchange(ref PendingSeek, 0);
            if (seek == 0) return;
            _log.Stamp(seek, "next_time_event_after_seek");
            _log.Detail(seek, "next_reported_media_ms", e.Time.ToString(CultureInfo.InvariantCulture));
        };
    }

    private void Stamp(string name) => _log.Stamp(Volatile.Read(ref Trace), name);
    private void CheckReady()
    {
        if (Volatile.Read(ref _paused) != 0 && Volatile.Read(ref _buffered) != 0) _primed.TrySetResult();
        if (Volatile.Read(ref _output) != 0 && Volatile.Read(ref _paused) != 0 && Volatile.Read(ref _buffered) != 0)
            _ready.TrySetResult();
    }

    // Called on the UI thread. Cancelling also wakes a preparation awaiting native events.
    private (int Generation, CancellationToken Token) ReplaceRequest()
    {
        _request?.Cancel(); _request?.Dispose();
        _request = new CancellationTokenSource();
        Ready = false;
        return (++_generation, _request.Token);
    }

    public Task<bool> Load(int index, string path, IDisposable? lease, string source, long trace)
    {
        var request = ReplaceRequest();
        Index = index; Source = source; PreparationTrace = trace;
        return Loading = LoadCore(path, lease, trace, request.Generation, request.Token);
    }

    private async Task<bool> LoadCore(string path, IDisposable? lease, long trace, int generation, CancellationToken token)
    {
        var wait = Stopwatch.GetTimestamp();
        await _gate.WaitAsync();
        _log.Duration(trace, "slot_gate_wait", wait);
        try
        {
            if (token.IsCancellationRequested) return false;
            await Task.Run(() =>
            {
                Volatile.Write(ref Trace, 0);
                Interlocked.Exchange(ref PendingSeek, 0);
                var stop = Stopwatch.GetTimestamp();
                Player.Stop();
                _log.Duration(trace, "stop_slot_before_prepare", stop);
                _fileLease?.Dispose(); _fileLease = null;
                token.ThrowIfCancellationRequested();
                _output = _paused = _buffered = _error = 0; OutputEvents = 0; _ready = Signal(); _primed = Signal();
                Volatile.Write(ref Trace, trace);
                Player.Mute = true;
                using var media = new Media(_vlc, path, FromType.FromPath);
                media.AddOption(":file-caching=300");
                media.AddOption(":start-paused");
                // Repeat inside the existing VLC input so looping keeps its decoder/output.
                // VLC 3 requires a positive repeat count; -1 does not loop.
                media.AddOption(":input-repeat=2147483647");
                _fileLease = lease; lease = null;
                var play = Stopwatch.GetTimestamp();
                _log.Stamp(trace, "play_call_begin");
                if (!Player.Play(media)) throw new IOException("VLC could not open this video.");
                _log.Duration(trace, "play_call", play);
                _log.Stamp(trace, "play_call_returned");
            });
            await _primed.Task.WaitAsync(TimeSpan.FromSeconds(8), token);
            if (Volatile.Read(ref _error) != 0) throw new IOException("VLC could not decode this video.");
            // Start-paused alone may not create a decoder/output. Step its first frame
            // while muted and hidden, rather than letting a short clip run ahead.
            await Task.Run(() => { token.ThrowIfCancellationRequested(); Player.NextFrame(); });
            await _ready.Task.WaitAsync(TimeSpan.FromSeconds(8), token);
            if (Volatile.Read(ref _error) != 0) throw new IOException("VLC could not decode this video.");
            if (generation != _generation) return false;
            Ready = true;
            _log.Stamp(trace, "prepared_paused_output");
            return true;
        }
        catch (OperationCanceledException) { _log.Stamp(trace, "preparation_cancelled"); return false; }
        catch (Exception ex) { _log.Error(trace, "prepare_video", ex); return false; }
        finally { lease?.Dispose(); _gate.Release(); }
    }

    public async Task<bool> Resume(long trace, float rate, bool muted = false)
    {
        int generation = _generation;
        await _gate.WaitAsync();
        try
        {
            if (generation != _generation || !Ready) return false;
            Volatile.Write(ref Trace, trace);
            if (Player.SetRate(rate) != 0) throw new IOException("VLC could not apply the selected playback speed.");
            _log.Detail(trace, "playback_speed", rate.ToString(CultureInfo.InvariantCulture));
            _log.Detail(trace, "loop", "true");
            _log.Detail(trace, "prepared_media_time_ms", Player.Time.ToString(CultureInfo.InvariantCulture));
            var start = Stopwatch.GetTimestamp();
            // Short nonblocking commands on the UI thread make activation atomic with
            // navigation. An obsolete worker must never unmute a retired player.
            Player.Mute = muted; Player.SetPause(false);
            _log.Duration(trace, "resume_call", start);
            return generation == _generation;
        }
        finally { _gate.Release(); }
    }

    public Task Stop()
    {
        Player.Mute = true;
        ReplaceRequest(); Index = -1; Loading = null;
        return StopCore();
    }

    private async Task StopCore()
    {
        await _gate.WaitAsync();
        try
        {
            await Task.Run(() =>
            {
                var trace = Volatile.Read(ref Trace);
                Volatile.Write(ref Trace, 0); Interlocked.Exchange(ref PendingSeek, 0);
                var start = Stopwatch.GetTimestamp();
                Player.Stop();
                _log.Duration(trace, "retire_player_stop", start);
                _fileLease?.Dispose(); _fileLease = null;
            });
        }
        finally { _gate.Release(); }
    }

    public async Task DisposeAsync()
    {
        await Stop();
        await Task.Run(Player.Dispose);
        _request?.Dispose();
    }
}
