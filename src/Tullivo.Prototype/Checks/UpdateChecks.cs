using System.Net;
using System.Security.Cryptography;
using System.Text;

namespace Tullivo.Prototype;

// In-process HTTP fixtures only. These cannot launch setup, send network
// requests, or write anywhere in the actual installation / Windows profile.
internal static class UpdateChecks
{
    internal sealed class Stub(Func<Uri, HttpResponseMessage> answer) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            return Task.FromResult(answer(request.RequestUri!));
        }
    }
    private sealed class Meter : IProgress<double>
    {
        public List<double> Reported { get; } = [];
        public void Report(double value) => Reported.Add(value);
    }

    private static HttpResponseMessage Redirect(Uri uri)
    {
        var result = new HttpResponseMessage(HttpStatusCode.Redirect);
        result.Headers.Location = uri;
        return result;
    }

    public static async Task<int> Run(string[] args)
    {
        var root = AppFiles.NewCheckFolder("update");
        var log = new FamilyCheckLog(root);
        async Task Reject(Func<Task> operation, string message)
        {
            try { await operation(); throw new InvalidOperationException(message); }
            catch (InvalidDataException) { log.Log("OK    " + message); }
        }

        try
        {
            using var signer = ECDsa.Create(ECCurve.NamedCurves.nistP256);
            var content = RandomNumberGenerator.GetBytes(300000);
            var digest = Convert.ToHexString(SHA256.HashData(content));
            var current = UpdateFeed.Current;
            var next = new Version(current.Major, current.Minor + 1, 0);
            var message = $"{UpdateFeed.SetupName}\n{next}\n{content.Length}\n{digest}";
            var signature = signer.SignData(Encoding.ASCII.GetBytes(message), HashAlgorithmName.SHA256);
            string manifest = $"{message}\n{Convert.ToBase64String(signature)}\n";
            var signed = UpdateFeed.Verify(manifest, signer);
            log.Check(signed.Version == next && signed.Sha256 == digest, "New release verified against the signing key");
            await Reject(() => Task.FromResult(UpdateFeed.Verify(manifest)), "A different signing key is rejected");
            await Reject(() => Task.FromResult(UpdateFeed.Verify(manifest.Replace(next.ToString(), "90.1.0"), signer)), "A substituted version is rejected");
            await Reject(() => Task.FromResult(UpdateFeed.Verify(manifest.Replace(digest, new string('E', 64)), signer)), "A substituted hash is rejected");
            await Reject(() => Task.FromResult(UpdateFeed.Verify(manifest.Replace(next.ToString(), "../images"), signer)), "Tag path substitution is rejected");
            await Reject(() => Task.FromResult(UpdateFeed.Verify(manifest.Replace(UpdateFeed.SetupName, "other.msi"), signer)), "Another product is rejected");

            using (var empty = new HttpClient(new Stub(_ => new(HttpStatusCode.NotFound))))
                log.Check(await new UpdateFeed(empty).Check(default) == null, "No releases is an expected state");
            foreach (var target in new[] { "http://github.com/" + UpdateFeed.Repository + "/releases/", "https://github.com/other/app/releases/",
                         "https://release-assets.githubusercontent.com.bad.example/", "https://user@github.com/" + UpdateFeed.Repository + "/releases/" })
            {
                using var redirect = new HttpClient(new Stub(_ => Redirect(new Uri(target))));
                await Reject(() => new UpdateFeed(redirect).Check(default), "Untrusted redirect blocked");
            }
            var meter = new Meter();
            var url = new Uri("https://release-assets.githubusercontent.com/assets/installer");
            using var online = new HttpClient(new Stub(uri => uri == signed.Installer ? Redirect(url) : uri == url ?
                new(HttpStatusCode.OK) { Content = new ByteArrayContent(content) } : throw new InvalidOperationException("Unexpected URL.")));
            var feed = new UpdateFeed(online);
            var path = await feed.Download(signed, meter, default);
            using (var verified = UpdateFeed.OpenVerified(path, signed))
                log.Check(verified.Length == signed.Bytes && meter.Reported.Count > 0 && meter.Reported[^1] == 1, "Pinned release download, size, progress and disk hash verified");
            var command = FamilyWindow.InstallerCommand(path);
            log.Check(command.FileName == Path.Combine(Environment.SystemDirectory, "msiexec.exe") &&
                command.ArgumentList.SequenceEqual(["/package", path, "/norestart"]), "Windows Installer gets exactly the selected package without a forced restart");
            await File.WriteAllBytesAsync(path, new byte[content.Length]);
            await Reject(() => Task.FromResult(UpdateFeed.OpenVerified(path, signed)), "Tampering after download is rejected");
            foreach (var data in new[] { new byte[content.Length], content[..^1], new byte[content.Length + 1] })
                await Reject(() => UpdateFeed.WriteVerified(new MemoryStream(data), Stream.Null, signed, meter, default), "Corrupt or incomplete downloads are rejected");
            using var failed = new HttpClient(new Stub(_ => new(HttpStatusCode.OK) { Content = new ByteArrayContent(new byte[content.Length]) }));
            await Reject(() => new UpdateFeed(failed).Download(signed, meter, default), "A corrupt response is never published");
            log.Check(!Directory.EnumerateFiles(Path.GetDirectoryName(path)!, "*.part").Any(), "No failed download remains");
            try
            {
                await feed.Download(signed with { Version = current }, meter, default);
                throw new Exception("Reinstall allowed");
            }
            catch (InvalidOperationException) { log.Log("OK    Current versions are not reinstalled"); }
            try
            {
                await feed.Download(signed, meter, new CancellationToken(true));
                throw new Exception("Cancellation ignored");
            }
            catch (OperationCanceledException) { log.Log("OK    Download cancelled safely"); }
            var location = args.FirstOrDefault(x => !x.StartsWith("--"));
            if (location != null)
            {
                var real = await File.ReadAllBytesAsync(Path.Combine(location, UpdateFeed.ManifestName));
                using var latest = new HttpClient(new Stub(_ => new(HttpStatusCode.OK) { Content = new ByteArrayContent(real) }));
                var parsed = await new UpdateFeed(latest).Check(default);
                log.Check(parsed?.Version == current, "Published descriptor has this app version and the embedded public key accepts it");
                using var stream = UpdateFeed.OpenVerified(Path.Combine(location, UpdateFeed.SetupName), parsed!);
                log.Check(stream.Length == parsed!.Bytes, "The actual MSI matches the signed descriptor on disk");
            }
            log.Log("PASS");
            return 0;
        }
        catch (Exception ex) { log.Log("FAIL    " + ex); return 1; }
    }
}
