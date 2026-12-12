using System.Diagnostics;
using System.Text.Json;

namespace Tullivo.Prototype;

internal sealed record AnalysisRuntime(string Python, string ModelsDirectory);
internal sealed record AnalysisUpdate(string Type, string? Message, string? Identity, int Completed, int Total,
    long? WorkDone = null, long? WorkTotal = null);

// All process I/O and result reads happen off the dispatcher. No media or decisions are written here.
internal sealed class AnalysisJob : IAsyncDisposable
{
    private Process? _process;
    private string? _manifest;
    private Task _completion = Task.CompletedTask;
    private readonly SemaphoreSlim _commands = new(1, 1);
    private readonly SemaphoreSlim _lifecycle = new(1, 1);
    private readonly Queue<string> _errors = new();
    private bool _stopping;
    public bool Paused { get; private set; }
    public bool Running { get; private set; }
    public event Action<AnalysisUpdate>? Updated;
    public event Action<string, AnalysisSummary>? ResultReady;
    public static string RuntimePath => Path.Combine(AppFiles.Root, "analysis-runtime.json");

    public async Task StartAsync(string root, IReadOnlyList<MediaItem> items)
    {
        await _lifecycle.WaitAsync();
        try
        {
        var runtime = JsonSerializer.Deserialize<AnalysisRuntime>(await File.ReadAllTextAsync(RuntimePath), AnalysisStore.Json)
            ?? throw new IOException("Analysis runtime is not configured.");
        if (!File.Exists(runtime.Python)) throw new IOException("The configured analysis Python runtime was not found.");
        var worker = Path.Combine(AppContext.BaseDirectory, "Analysis", "worker.py");
        if (!File.Exists(worker)) throw new IOException("Analysis worker is missing from this build.");
        var directory = AnalysisStore.DirectoryFor(root);
        Directory.CreateDirectory(directory);
        var manifest = _manifest = Path.Combine(directory, "job-" + Guid.NewGuid().ToString("N") + ".json");
        await File.WriteAllTextAsync(manifest, JsonSerializer.Serialize(new
        {
            profile = AnalysisStore.Profile, output = directory, modelsDirectory = runtime.ModelsDirectory,
            items = items.Select(x => new { x.Path, x.Identity, x.Length, modifiedTicks = x.ModifiedUtc.Ticks, x.IsVideo }).ToArray()
        }, AnalysisStore.Json));
        var start = new ProcessStartInfo(runtime.Python)
        {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardInput = true,
            RedirectStandardOutput = true, RedirectStandardError = true
        };
        start.ArgumentList.Add("-u"); start.ArgumentList.Add(worker); start.ArgumentList.Add(manifest);
        start.Environment["PYTHONIOENCODING"] = "utf-8";
        if (_stopping) throw new OperationCanceledException("Analysis start was cancelled.");
        _process = Process.Start(start) ?? throw new IOException("Could not start analysis worker.");
        try { _process.PriorityClass = ProcessPriorityClass.BelowNormal; } catch (InvalidOperationException) { }
        Running = true;
        _completion = Task.Run(() => ReadAsync(_process, directory));
        }
        finally { _lifecycle.Release(); }
    }

    private async Task ReadAsync(Process process, string directory)
    {
        bool finished = false;
        var stderr = Task.Run(async () =>
        {
            while (await process.StandardError.ReadLineAsync() is { } line)
            {
                lock (_errors) { _errors.Enqueue(line.Length > 1000 ? line[..1000] : line); while (_errors.Count > 12) _errors.Dequeue(); }
            }
        });
        try
        {
            while (await process.StandardOutput.ReadLineAsync() is { } line)
            {
                var update = JsonSerializer.Deserialize<AnalysisUpdate>(line, AnalysisStore.Json);
                if (update is null) continue;
                if (update.Type == "result" && update.Identity is { } identity && AnalysisStore.Read(directory, identity) is { } result)
                    ResultReady?.Invoke(identity, AnalysisStore.Summarize(result));
                if (update.Type == "finished") { finished = true; Running = false; }
                Updated?.Invoke(update);
            }
            await process.WaitForExitAsync(); await stderr;
            if (!_stopping && (!finished || process.ExitCode != 0))
            {
                string error; lock (_errors) error = string.Join("\n", _errors);
                Updated?.Invoke(new("error", "Analysis worker stopped. " + error, null, 0, 0));
            }
        }
        catch (Exception ex) when (ex is IOException or JsonException or InvalidOperationException)
        {
            if (!_stopping) Updated?.Invoke(new("error", ex.Message, null, 0, 0));
        }
        finally
        {
            if (!finished)
            {
                try { if (!process.HasExited) process.Kill(entireProcessTree: true); } catch (InvalidOperationException) { }
                await process.WaitForExitAsync();
                await stderr;
            }
            Running = false;
        }
    }

    public void Pause()
    {
        if (!Running || Paused) return;
        Paused = true;
        _ = SendAsync("pause");
    }
    public void Resume()
    {
        if (!Running || !Paused) return;
        Paused = false;
        _ = SendAsync("resume");
    }
    private async Task SendAsync(string command)
    {
        await _commands.WaitAsync().ConfigureAwait(false);
        try { if (_process is { HasExited: false } process) { await process.StandardInput.WriteLineAsync(command); await process.StandardInput.FlushAsync(); } }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or ObjectDisposedException) { }
        finally { _commands.Release(); }
    }
    public async ValueTask DisposeAsync()
    {
        _stopping = true;
        await _lifecycle.WaitAsync();
        try
        {
        if (_process is { } process)
        {
            // Atomic per-capture checkpoints make cancellation safe even during model loading.
            try { if (!process.HasExited) process.Kill(entireProcessTree: true); } catch (InvalidOperationException) { }
            await _completion;
            process.Dispose(); _process = null;
        }
        if (_manifest is { } manifest)
        {
            try { File.Delete(manifest); } catch (IOException) { }
            _manifest = null;
        }
        }
        finally { _lifecycle.Release(); }
    }
}
