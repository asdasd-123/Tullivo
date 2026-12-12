using System.Diagnostics;
using System.Security.Cryptography;
using Avalonia.Controls;
using static Tullivo.Prototype.Ui;

namespace Tullivo.Prototype;

internal sealed partial class FamilyWindow
{
    private bool _installingUpdate;

    private async Task UpdatesDialog(Window settings, HttpClient? testClient = null, UpdateFeed.Release? testOffer = null)
    {
        if (_dialogs != 1 || _job != null || !OperatingSystem.IsWindows() ||
          (AppFiles.CheckDirectory != null) != (testClient != null) ||
          (testOffer != null && testClient == null)) return;
        var dialog = Dialog("Tullivo updates", 530);
        var status = Text("Checking GitHub for a newer version…", 17, Ink, true);
        var detail = Text("Your photos, notes and settings stay on this computer.", 15, Muted);
        var bar = new ProgressBar { Height = 8, IsIndeterminate = true, Minimum = 0, Maximum = 1, Foreground = Pine, Background = Mist };
        var cancel = Button("Cancel", () => dialog.Close());
        var install = Button("Download and install", () => { }, "import", Tone.Primary);
        install.IsVisible = false;
        var panel = Stack(14, Text($"You have Tullivo {UpdateFeed.Current} for Windows", 15, Muted), status, bar, detail);
        Fill(dialog, "Tullivo updates", panel, cancel, install);

        using var client = testClient ?? UpdateFeed.CreateClient();
        using var closed = new CancellationTokenSource();
        var feed = new UpdateFeed(client);
        var closing = false;
        var installing = false;
        UpdateFeed.Release? available = null;
        Task ongoing = Task.CompletedTask;

        void Finished(string title, string message, bool error = false)
        {
            status.Text = title; status.Foreground = error ? Warning : Pine;
            detail.Text = message;
            bar.IsVisible = false;
            install.IsVisible = false;
            SetButton(cancel, "Close", null, Tone.Secondary);
        }

        async Task Run(bool download)
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(closed.Token);
            timeout.CancelAfter(download ? TimeSpan.FromMinutes(15) : TimeSpan.FromSeconds(25));
            var token = timeout.Token;
            try
            {
                if (!download)
                {
                  var release = testOffer ?? await feed.Check(token);
                    if (closing) return;
                    if (release == null)
                        Finished("No public update found", "You can keep using Tullivo. If a new release is expected, please check again later.");
                    else if (release.Version <= UpdateFeed.Current)
                        Finished("You’re up to date", "You already have the latest version available to you.");
                    else
                    {
                        available = release;
                        status.Text = $"Tullivo {release.Version} is available";
                        detail.Text = $"The download is {LibraryPaths.ShortSize(release.Bytes)}. Tullivo will check it, close and open Windows Installer. Choose Install, then open Tullivo from your desktop. Your library and saved settings stay in place.";
                        bar.IsVisible = false;
                        install.IsVisible = true;
                        SetButton(cancel, "Later", null, Tone.Secondary);
                    }
                    return;
                }
                if (available is not { } update || update.Version <= UpdateFeed.Current) return;
                install.IsVisible = false;
                bar.IsIndeterminate = false; bar.IsVisible = true; bar.Value = 0;
                status.Text = "Downloading…";
                detail.Text = "You can cancel while the update is downloading.";
                SetButton(cancel, "Cancel", null, Tone.Secondary);
                var progress = new Progress<double>(n =>
                {
                    if (closing || !bar.IsVisible || bar.IsIndeterminate) return;
                    status.Text = $"Downloading…  {n:P0}"; bar.Value = n;
                });
                var path = await feed.Download(update, progress, token);
                token.ThrowIfCancellationRequested();
                bar.IsIndeterminate = true;
                status.Text = "Checking the installer…";
                using var verified = await Task.Run(() => UpdateFeed.OpenVerified(path, update), token);
                token.ThrowIfCancellationRequested();
              if (closing) return;
              if (AppFiles.CheckDirectory != null || testClient != null || testOffer != null)
              {
                  Finished("Installer verified", "Check complete. Setup is disabled in a test session.");
                  return;
              }
                // Never start installation from a card import, open editor or a
                // diagnostic run. A modal prompt owns the app throughout.
                if (_job != null || _dialogs != 1 || _exiting) throw new InvalidOperationException();
                using var setup = Process.Start(InstallerCommand(path))
                    ?? throw new IOException("Windows Installer could not open.");
                installing = true;
                dialog.Close();
            }
            catch (Exception ex) when (!closing)
            {
                if (ex is InvalidDataException or CryptographicException)
                    Finished("Couldn’t verify the update", "The downloaded file didn’t pass Tullivo’s checks. Nothing has been installed. Please ask for a new release.", true);
                else if (ex is HttpRequestException or OperationCanceledException)
                    Finished("Couldn’t reach the update", "Check your internet connection and try again later. You can keep using this version.", true);
                else
                    Finished("Couldn’t start the update", "Check you have space on this computer and try again. You can still use this version.", true);
            }
            catch (Exception) when (closing) { }
        }

        dialog.Closing += (_, _) => { closing = true; closed.Cancel(); };
        dialog.Opened += (_, _) => ongoing = Run(false);
        install.Click += (_, _) =>
        {
            if (available != null && ongoing.IsCompleted) ongoing = Run(true);
        };
        await dialog.ShowDialog(settings);
        await ongoing;
        if (installing)
        {
            _installingUpdate = true;
            settings.Close();
        }
    }

    internal static ProcessStartInfo InstallerCommand(string path) => new()
    {
        FileName = Path.Combine(Environment.SystemDirectory, "msiexec.exe"),
        ArgumentList = { "/package", path, "/norestart" },
        UseShellExecute = false
    };
}
