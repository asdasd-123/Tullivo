using System.IO.Compression;
using System.Security.Cryptography;

namespace Tullivo.Prototype;

internal enum ScanProfile { Thorough, Extra, Compact }
internal enum ScanDevice { Automatic, Cpu }

internal sealed class MissingModelException(DetectorModel model) :
    IOException($"{model.Name} is missing or damaged. Choose Try again to download a fresh copy.")
{
    public DetectorModel Model { get; } = model;
}

internal sealed record DetectorModel(string Id, string Name, long ArchiveBytes, string ArchiveHash, long ModelBytes, string ModelHash, Uri? DirectDownload = null)
{
    // Fixed releases of the Apache-2.0 model exports from Microsoft AI for Good.
    // Both hashes are pinned so that we never execute a changed model, including
    // one left in the cache by another program.
    public static readonly DetectorModel Extra = new("MDV6-apa-rtdetr-e", "RT-DETR Extra", 277815931,
        "C85DF4D2304C90D95F142B23BCF482A2102E08967D9A9D67AF9A13C50944F7DB", 300018449,
        "136F6DAD4FB5BCAC4775D1C7942CC06E8AAE6AADFB116F5CF46A8350B6AC4D72");
    public static readonly DetectorModel Compact = new("MDV6-apa-rtdetr-c", "RT-DETR Compact", 73835576,
        "8DC0E0533C8656C2F610C6924466A3D5AFE921F1FF6B12F58BF42212832B830E", 80249060,
        "F47604D1FB47AF5071794F1EB6A2C6A2D22E74AA4E52057DE398F39CE51EEF73");
    // The general detector's Apache-2.0 ONNX export is a single model file.
    private const string GeneralHash = "238E94DDFDF6B478968E9BB4157BB49456BF384E61AD284646820FD06F650BE2";
    public static readonly DetectorModel General = new("rtdetr-v2-r101", "RT-DETRv2 R101", 307282575, GeneralHash,
        307282575, GeneralHash, new Uri("https://huggingface.co/onnx-community/rtdetr_v2_r101vd-ONNX/resolve/20760ebd6e97f223ce139bcf9c30ba993dfe953b/onnx/model.onnx"));

    public static DetectorModel[] For(ScanProfile profile) => profile switch
    {
        ScanProfile.Thorough => [Extra, General],
        ScanProfile.Compact => [Compact],
        _ => [Extra]
    };
    public string DirectoryPath => Path.Combine(AppFiles.FamilyRoot, "Models", Id, ModelHash[..16]);
    public string FilePath => Path.Combine(DirectoryPath, "model.onnx");
    public Uri Source => DirectDownload ?? new Uri($"https://zenodo.org/api/records/22711452/files/camera_trap__detector__{Id}.zip/content");
    public string DownloadSize => $"{(long)Math.Ceiling(ArchiveBytes / 1e6)} MB";
    public bool Installed
    {
        get
        {
            try { return new FileInfo(FilePath) is { Exists: true } info && info.Length == ModelBytes; }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; }
        }
    }

    private static readonly HttpClient Client = new(new HttpClientHandler { UseCookies = false })
    {
        Timeout = Timeout.InfiniteTimeSpan
    };

    public async Task<FileStream> OpenVerifiedAsync(bool allowDownload, Action<string, double?> progress, CancellationToken token)
    {
        progress("Checking the detector…", null);
        if (Installed && await CheckAsync(token).ConfigureAwait(false) is { } verified) return verified;
        if (!allowDownload) throw new MissingModelException(this);
        await DownloadAsync(progress, token).ConfigureAwait(false);
        return await CheckAsync(token).ConfigureAwait(false) ?? throw BadDownload();
    }

    private async Task DownloadAsync(Action<string, double?> progress, CancellationToken token)
    {
        Directory.CreateDirectory(DirectoryPath);
        var temp = Path.Combine(DirectoryPath, Guid.NewGuid().ToString("N") + ".zip");
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        try
        {
            var ct = timeout.Token;
            timeout.CancelAfter(TimeSpan.FromMinutes(2));
            using var request = new HttpRequestMessage(HttpMethod.Get, Source);
            request.Headers.UserAgent.ParseAdd("Tullivo/" + UpdateFeed.Current);
            using var response = await Client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
            response.EnsureSuccessStatusCode();
            if (response.RequestMessage?.RequestUri?.Scheme != Uri.UriSchemeHttps ||
                response.Content.Headers.ContentLength is long length && length != ArchiveBytes)
                throw BadDownload();
            await using var input = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
            await using var archive = new FileStream(temp, FileMode.CreateNew, FileAccess.ReadWrite,
                FileShare.None, 128 * 1024, FileOptions.Asynchronous | FileOptions.DeleteOnClose);
            await CopyCheckedAsync(input, archive, ArchiveBytes, ArchiveHash, n =>
            {
                timeout.CancelAfter(TimeSpan.FromMinutes(2));
                progress($"Downloading {Name}   ·   {n / 1e6:N0} of {DownloadSize}", (double)n / ArchiveBytes);
            }, ct).ConfigureAwait(false);
            timeout.CancelAfter(Timeout.InfiniteTimeSpan);
            progress("Verifying and unpacking the detector…", null);
            archive.Position = 0;
            if (DirectDownload == null) await InstallAsync(archive, token).ConfigureAwait(false);
            else
            {
                var partial = FilePath + "." + Guid.NewGuid().ToString("N") + ".part";
                try
                {
                    await using (var output = new FileStream(partial, FileMode.CreateNew, FileAccess.Write,
                        FileShare.None, 131072, true))
                        await CopyCheckedAsync(archive, output, ModelBytes, ModelHash, null, token).ConfigureAwait(false);
                    token.ThrowIfCancellationRequested();
                    File.Move(partial, FilePath, true);
                }
                finally { if (File.Exists(partial)) File.Delete(partial); }
            }
        }
        catch (Exception ex) when (!token.IsCancellationRequested && ex is HttpRequestException or OperationCanceledException)
        {
            var location = DirectDownload == null ? "Zenodo" : "Hugging Face";
            throw new IOException($"Couldn’t download {Name} from {location}. Check your connection, try another detector in Settings or choose files manually.", ex);
        }
    }

    internal async Task InstallAsync(Stream archive, CancellationToken token)
    {
        using var zip = new ZipArchive(archive, ZipArchiveMode.Read, true);
        // The supplied archive never gets to choose a path on this computer.
        foreach (var entryName in new[] { "ATTRIBUTION.md", "LICENSE.md", "1/model.onnx" })
        {
            var entry = zip.GetEntry(Id + "/" + entryName) ?? throw BadDownload();
            bool model = entryName == "1/model.onnx";
            if (model ? entry.Length != ModelBytes : entry.Length is <= 0 or > 100_000) throw BadDownload();
            var target = Path.Combine(DirectoryPath, Path.GetFileName(entryName));
            var temp = target + "." + Guid.NewGuid().ToString("N") + ".part";
            try
            {
                await using var input = entry.Open();
                await using (var output = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None, 131072, true))
                    await CopyCheckedAsync(input, output, entry.Length, model ? ModelHash : null, null, token).ConfigureAwait(false);
                token.ThrowIfCancellationRequested();
                File.Move(temp, target, true);
            }
            finally { if (File.Exists(temp)) File.Delete(temp); }
        }
    }

    // FileShare.Read prevents replacement between validation and the lazy
    // construction of either ONNX session on Windows.
    private async Task<FileStream?> CheckAsync(CancellationToken token)
    {
        var file = File.OpenRead(FilePath);
        try
        {
            if (file.Length == ModelBytes && Convert.ToHexString(await SHA256.HashDataAsync(file, token).ConfigureAwait(false)) == ModelHash)
                return file;
        }
        catch { file.Dispose(); throw; }
        file.Dispose();
        return null;
    }

    internal static async Task CopyCheckedAsync(Stream input, Stream output, long expected, string? hash,
        Action<long>? progress, CancellationToken token)
    {
        var buffer = new byte[128 * 1024];
        using var digest = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        long count = 0;
        while (true)
        {
            var length = await input.ReadAsync(buffer, token).ConfigureAwait(false);
            if (length == 0) break;
            if ((count += length) > expected) throw BadDownload();
            digest.AppendData(buffer, 0, length);
            await output.WriteAsync(buffer.AsMemory(0, length), token).ConfigureAwait(false);
            progress?.Invoke(count);
        }
        if (count != expected || hash != null && Convert.ToHexString(digest.GetHashAndReset()) != hash)
            throw BadDownload();
    }

    private static InvalidDataException BadDownload() =>
        new("The detector download failed verification. No unverified model will be used. Please try again.");
}
