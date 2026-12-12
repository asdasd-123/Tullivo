using System.Globalization;
using System.Net;
using System.Security.Cryptography;
using System.Text;

namespace Tullivo.Prototype;

// Public GitHub releases. Nothing from the card, the library
// or Windows credentials is sent to GitHub. Only run at the user's request.
internal sealed class UpdateFeed(HttpClient client)
{
    internal const string Repository = "asdasd-123/Tullivo";
    internal const string SetupName = "Tullivo-Setup-x64.msi";
    internal const string ManifestName = "Tullivo-Windows-x64.update";
    private const long MaxInstallerSize = 400L * 1024 * 1024;
    private const int MaxManifestSize = 2048;
    private const string Downloads = "https://github.com/" + Repository + "/releases/";
    internal static Version Current { get; } = Version.Parse(typeof(UpdateFeed).Assembly.GetName().Version!.ToString(3));
    internal static readonly Uri Latest = new(Downloads + "latest/download/" + ManifestName);
    internal sealed record Release(Version Version, long Bytes, string Sha256)
    {
        // Pin the download to the tag that was signed, even if a different
        // version is published while the user reads the update prompt.
        internal Uri Installer => new(Downloads + "download/v" + Version + "/" + SetupName);
    }

    public static HttpClient CreateClient() => new(new HttpClientHandler
    {
        AllowAutoRedirect = false, UseCookies = false, UseDefaultCredentials = false
    }) { Timeout = TimeSpan.FromSeconds(30) };

    private async Task<HttpResponseMessage> Get(Uri uri, CancellationToken token)
    {
        for (int i = 0; i < 5; ++i)
        {
            if (!Allowed(uri)) throw new InvalidDataException("The download location could not be verified.");
            using var request = new HttpRequestMessage(HttpMethod.Get, uri);
            request.Headers.UserAgent.ParseAdd("Tullivo/" + Current);
            var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token).ConfigureAwait(false);
            if ((int)response.StatusCode is not (301 or 302 or 303 or 307 or 308)) return response;
            using (response)
            {
                var next = response.Headers.Location ?? throw new InvalidDataException("Invalid download address.");
                uri = new Uri(uri, next);
            }
        }
        throw new InvalidDataException("The download address changed too many times.");
    }

    internal static bool Allowed(Uri uri) =>
        uri.IsAbsoluteUri && uri.Scheme == Uri.UriSchemeHttps && uri.IsDefaultPort && uri.UserInfo.Length == 0 &&
        (uri.Host == "github.com" && uri.AbsolutePath.StartsWith("/" + Repository + "/releases/", StringComparison.OrdinalIgnoreCase) ||
         uri.Host is "release-assets.githubusercontent.com" or "objects.githubusercontent.com" or "github-releases.githubusercontent.com");

    private static ECDsa VerificationKey()
    {
        using var stream = typeof(UpdateFeed).Assembly.GetManifestResourceStream("Tullivo.UpdateKey")
            ?? throw new InvalidDataException("Missing update verification key.");
        using var reader = new StreamReader(stream);
        var verifier = ECDsa.Create();
        verifier.ImportSubjectPublicKeyInfo(Convert.FromBase64String(reader.ReadToEnd().Trim()), out _);
        return verifier;
    }

    internal static Release Verify(string manifest)
    {
        using var key = VerificationKey();
        return Verify(manifest, key);
    }

    internal static Release Verify(string manifest, ECDsa verifier)
    {
        const string error = "This update failed its signature check. Nothing was installed.";
        if (manifest.Length > MaxManifestSize || !manifest.EndsWith('\n') || manifest.Any(c => c > 127))
            throw new InvalidDataException(error);
        var fields = manifest.Split('\n');
        if (fields.Length != 6 || fields[0] != SetupName || fields[5] != "" ||
            !Version.TryParse(fields[1], out var version) || version.Build is < 0 or > 65535 || version.Revision >= 0 ||
            version.Major > 255 || version.Minor > 255 || version.ToString(3) != fields[1] ||
            !long.TryParse(fields[2], NumberStyles.None, CultureInfo.InvariantCulture, out var size) || size is <= 0 or > MaxInstallerSize ||
            fields[3].Length != 64 || !fields[3].All(Uri.IsHexDigit))
            throw new InvalidDataException(error);
        Span<byte> signature = stackalloc byte[64];
        if (!Convert.TryFromBase64String(fields[4], signature, out int length) || length != signature.Length ||
            !verifier.VerifyData(Encoding.ASCII.GetBytes(string.Join('\n', fields.Take(4))), signature,
                HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation))
            throw new InvalidDataException(error);
        return new Release(version, size, fields[3]);
    }

    public async Task<Release?> Check(CancellationToken token)
    {
        using var response = await Get(Latest, token).ConfigureAwait(false);
        if (response.StatusCode == HttpStatusCode.NotFound) return null;
        response.EnsureSuccessStatusCode();
        if (response.Content.Headers.ContentLength > MaxManifestSize) throw new InvalidDataException("Invalid update details.");
        var data = new byte[MaxManifestSize + 1];
        using var stream = await response.Content.ReadAsStreamAsync(token).ConfigureAwait(false);
        var read = await stream.ReadAtLeastAsync(data, data.Length, false, token).ConfigureAwait(false);
        return Verify(Encoding.ASCII.GetString(data, 0, read));
    }

    public async Task<string> Download(Release release, IProgress<double> progress, CancellationToken token)
    {
        if (release.Version <= Current) throw new InvalidOperationException("This version is already installed.");
        using var response = await Get(release.Installer, token).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        if (response.Content.Headers.ContentLength is { } length && length != release.Bytes)
            throw new InvalidDataException("The update is incomplete. Check again later.");
        var folder = Path.Combine(AppFiles.FamilyRoot, "Updates", release.Version.ToString());
        Directory.CreateDirectory(folder);
        var ready = Path.Combine(folder, SetupName);
        var temporary = Path.Combine(folder, Guid.NewGuid().ToString("N") + ".part");
        try
        {
            await using var data = await response.Content.ReadAsStreamAsync(token).ConfigureAwait(false);
            await using (var output = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None, 131072, true))
            {
                await WriteVerified(data, output, release, progress, token).ConfigureAwait(false);
                output.Flush(true);
            }
            token.ThrowIfCancellationRequested();
            File.Move(temporary, ready, true);
            return ready;
        }
        finally
        {
            try { if (File.Exists(temporary)) File.Delete(temporary); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
    }

    internal static async Task WriteVerified(Stream input, Stream output, Release release, IProgress<double> progress, CancellationToken token)
    {
        var buffer = new byte[128 * 1024];
        long copied = 0;
        int percent = -1;
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        while (true)
        {
            int n = await input.ReadAsync(buffer.AsMemory(), token).ConfigureAwait(false);
            if (n == 0) break;
            copied += n;
            if (copied > release.Bytes) throw new InvalidDataException("The update was larger than expected.");
            hash.AppendData(buffer, 0, n);
            await output.WriteAsync(buffer.AsMemory(0, n), token).ConfigureAwait(false);
            if (copied * 100 / release.Bytes == percent) continue;
            percent = (int)(copied * 100 / release.Bytes);
            progress.Report(percent / 100d);
        }
        if (copied != release.Bytes || !CryptographicOperations.FixedTimeEquals(hash.GetHashAndReset(), Convert.FromHexString(release.Sha256)))
            throw new InvalidDataException("The download didn’t match the signed update. Nothing was installed.");
    }

    public static FileStream OpenVerified(string path, Release release)
    {
        var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 131072, FileOptions.SequentialScan);
        try
        {
            if (stream.Length != release.Bytes || !CryptographicOperations.FixedTimeEquals(SHA256.HashData(stream), Convert.FromHexString(release.Sha256)))
                throw new InvalidDataException("The installer did not pass verification. Please try again.");
            return stream;
        }
        catch { stream.Dispose(); throw; }
    }
}
