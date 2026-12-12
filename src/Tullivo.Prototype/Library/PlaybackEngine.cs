using LibVLCSharp.Shared;

namespace Tullivo.Prototype;

// VLC may need to inspect many plugins on first use. One library instance is
// enough for any number of viewing sessions, each with its own pair of players.
// Leaving a review before startup finishes no longer blocks the close button.
internal sealed class PlaybackEngine : IAsyncDisposable
{
    private readonly object _sync = new();
    private Task<LibVLC>? _opening;
    private bool _disposed;

    public static LibVLC Open()
    {
        Core.Initialize();
        if (!OperatingSystem.IsWindows()) return new LibVLC("--no-video-title-show", "--quiet");
        string[] options = ["--no-video-title-show", "--quiet", "--aout=directsound", "--no-sub-autodetect-file"];
        if (!File.Exists(PluginCache)) return new LibVLC(options);
        // We generate this catalogue from the exact bundled VLC binaries when
        // publishing. ZIP tools can change timestamps, so avoid rescanning
        // every plugin merely to check the extracted copy's last-write time.
        try { return new LibVLC([..options, "--no-plugins-scan"]); }
        catch (Exception ex) when (ex is not OutOfMemoryException) { return new LibVLC(options); }
    }

    private static string PluginCache => Path.Combine(AppContext.BaseDirectory, "libvlc", "win-x64", "plugins", "plugins.dat");

    internal static int GeneratePluginCache()
    {
        Core.Initialize();
        using (var engine = new LibVLC("--quiet", "--reset-plugins-cache", "--no-audio")) { }
        return File.Exists(PluginCache) && new FileInfo(PluginCache).Length > 1024 ? 0 : 1;
    }

    public Task<LibVLC> Acquire()
    {
        lock (_sync)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_opening is null || _opening.IsFaulted) _opening = Task.Run(Open);
            return _opening;
        }
    }

    public void Prepare()
    {
        // A failed warm-up can be retried. The viewer reports the failure if
        // the video engine is genuinely unavailable.
        _ = Acquire().ContinueWith(t => { _ = t.Exception; }, TaskContinuationOptions.OnlyOnFaulted);
    }

    public async ValueTask DisposeAsync()
    {
        Task<LibVLC>? start;
        lock (_sync)
        {
            if (_disposed) return;
            _disposed = true;
            start = _opening;
        }
        if (start == null) return;
        LibVLC engine;
        try { engine = await start.ConfigureAwait(false); }
        catch { return; }
        await Task.Run(engine.Dispose).ConfigureAwait(false);
    }
}
