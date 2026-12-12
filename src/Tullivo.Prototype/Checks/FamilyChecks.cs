using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Avalonia.VisualTree;

namespace Tullivo.Prototype;

// Exercises the released controls through an isolated Windows desktop session.
// A generated card is always used. An optional sample directory supplies copies
// for a second test with actual camera codecs, never the user's live card.
internal sealed class FamilyCheckLog(string root)
{
    public void Log(string message) => File.AppendAllText(Path.Combine(root, "result.txt"),
        $"{DateTime.Now:HH:mm:ss.fff}    {message}\n");
    public void Check(bool success, string message)
    {
        if (!success) throw new InvalidOperationException(message);
        Log("OK    " + message);
    }
    public static async Task Until(Func<bool> condition, string what, int timeout = 15000)
    {
        var watch = Stopwatch.StartNew();
        while (!condition())
        {
            if (watch.ElapsedMilliseconds > timeout) throw new TimeoutException(what);
            await Task.Delay(40);
        }
    }
    public async Task Picture(Window window, string name)
    {
        await Task.Delay(180);
        await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Render);
        using var bitmap = new RenderTargetBitmap(new PixelSize((int)window.Bounds.Width, (int)window.Bounds.Height), new Vector(96, 96));
        bitmap.Render(window);
        bitmap.Save(Path.Combine(root, name + ".png"));
        Log($"{name}   {window.Bounds.Width} x {window.Bounds.Height}");
    }
    public static void Click(Button? button)
    {
        if (button == null || !button.IsEffectivelyEnabled) throw new InvalidOperationException("Button unavailable.");
        button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    }
}

internal sealed partial class FamilyWindow
{
    private async Task RunFamilyChecks()
    {
        var root = AppFiles.NewCheckFolder("family");
        var log = new FamilyCheckLog(root);
        var samples = _args.FirstOrDefault(x => !x.StartsWith("--") && Directory.Exists(x));
        var card = new CameraCard(Path.Combine(root, "Memory card"), "01485A74", "Trail camera",
            Path.Combine(root, "Memory card", "DCIM"), true);
        int result = 0;
        try
        {
            log.Log("Start");
            _settings = new LibrarySettings();
            _library?.Dispose(); _library = null; _entries = [];
            ForgetSource(); ResetGallery(); OpenImport();
            await log.Picture(this, "01-welcome");
            await CheckUpdateDialog(log);
            await CheckDialog(log, HelpDialog, "03-help");
            var libraryPath = Path.Combine(root, "Pictures with spaces", "Trail camera");
            await UseFolder(libraryPath, false, true);
            log.Check(_library != null && Directory.Exists(libraryPath), "Chosen folder created");
            await Task.Run(() =>
            {
                var dir = Path.Combine(card.Source, "100CAM");
                Directory.CreateDirectory(dir);
                if (samples == null) DemoMedia.Create(dir, 14);
                else
                {
                    string[] names = ["IM_00014.JPG", "IM_00021.JPG", "IM_00068.JPG", "VD_02138.MP4", "IM_00811.JPG"];
                    var all = Directory.GetFiles(samples, "*", SearchOption.AllDirectories).Where(MediaScanner.Supported).ToArray();
                    var picked = names.Select(n => all.FirstOrDefault(p => Path.GetFileName(p) == n))
                        .OfType<string>().Concat(all.Where(p => p.EndsWith(".JPG", StringComparison.OrdinalIgnoreCase))).Distinct().Take(14).ToArray();
                    foreach (var path in picked) File.Copy(path, Path.Combine(dir, Path.GetFileName(path)));
                }
            });
            await ReceiveCards([card]);
            log.Check(_sourceCard == card && _items.Count >= 4, "New card offered without asking for a folder");
            _tagBatch!.Text = "Garden";
            _remember!.IsChecked = true; _nameCard!.Text = "Garden camera";
            await log.Picture(this, "04-card");
            await ReceiveCards([card]);
            log.Check(_tagBatch.Text == "Garden" && _batchTags == "Garden", "Same insertion did not steal focus or reset tags");
            var original = _items.Select(x => x.Identity).ToArray();
            FamilyCheckLog.Click(_chooseFirst);
            await FamilyCheckLog.Until(() => _playerWindow != null, "Card viewer did not open");
            await _playerWindow!.CheckFamilySession(log, false);
            await FamilyCheckLog.Until(() => _playerWindow == null && _chooseFirst != null, "Card review did not return");
            await log.Picture(this, "06-chosen");
            log.Check(_items[0].Decision == Decision.Keep && _items[1].Decision == Decision.Discard, "Choose and skip applied");
            log.Check(_items[0].Labels.Contains("Woodpecker") && !_items[1].Labels.Contains("Woodpecker"),
                "Move after typing keeps the tag on the right picture");
            FamilyCheckLog.Click(_startImport);
            await FamilyCheckLog.Until(() => !Busy, "Import selected timed out");
            log.Check(_report?.Added.Count == 1 && _entries.Count == 1 && _entries[0].Tags.Contains("Garden"), "Only the chosen file was imported");
            await log.Picture(this, "07-import-finished");
            log.Check(_settings.Lookup(card.Key)?.Name == "Garden camera", "Remembered card name");
            ForgetSource();
            await ReceiveCards([]);
            await ReceiveCards([card]);
            log.Check(_batchTags == "Garden" && _items[0].Decision == Decision.Keep, "Re-insertion restored place and saved review");
            await FindNewFiles();
            log.Check(_newItems?.Count == _items.Count - 1 && !Offered.Contains(_items[0]) && Offered.Contains(_items[1]),
                "Find new files excludes the verified keeper and retains the skipped one");
            await log.Picture(this, "07b-new-files");
            ShowWholeCard();
            await BeginImport(false);
            log.Check(_report?.Duplicates == 1 && _report.Problems.Count == 0 && _entries.Count == _items.Count, "Repeat import skips existing content");
            log.Check(original.SequenceEqual(MediaScanner.Scan(card.Source, default).Select(x => x.Identity)), "Original paths, sizes and timestamps unchanged");
            var imported = _report!.Seen;
            await ScanSource(card.Source, card);
            await FindNewFiles();
            log.Check(_newItems is { Count: 0 }, "All files already saved");
            await log.Picture(this, "07c-already-saved");
            ForgetSource(); await ReceiveCards([]);
            OpenGallery(imported);
            await _thumbTask.WaitAsync(TimeSpan.FromSeconds(50));
            await log.Picture(this, "08-gallery");
            log.Check(_pageImages.Count == _tiles.Count && _tiles.Count > 0, "Photo and video previews filled first page");
            async Task Arrow(Key key, int expected)
            {
                var tile = _tiles.Single(t => t.Open.IsFocused);
                tile.Open.RaiseEvent(new KeyEventArgs { RoutedEvent = KeyDownEvent, Key = key });
                await FamilyCheckLog.Until(() => _tiles.Any(t => t.Open.IsFocused && t.Item == _matches[expected]), "Grid key " + key);
            }
            FocusTile(0);
            await FamilyCheckLog.Until(() => _tiles[0].Open.IsFocused, "Initial tile focus");
            await Arrow(Key.Right, 1);
            await Arrow(Key.Down, 1 + _columns);
            await Arrow(Key.Up, 1);
            await Arrow(Key.Left, 0);
            await Arrow(Key.End, _matches.Count - 1);
            await Arrow(Key.Home, 0);
            log.Check(_page == 0, "Keyboard movement between rows and pages");
            if (PageCount > 1)
            {
                ChangePage(1);
                await _thumbTask.WaitAsync(TimeSpan.FromSeconds(30));
                log.Check(_pageImages.Count == _tiles.Count, "Second page previews filled");
                ChangePage(-1);
            }
            await CheckDialog(log, FiltersDialog, "09-filters");
            await CheckDialog(log, GoToPage, "09b-jump");
            ClearFilters();
            _type!.SelectedIndex = (int)MediaFilter.Videos;
            await _thumbTask.WaitAsync(TimeSpan.FromSeconds(30));
            log.Check(_tiles.Count > 0 && _tiles.All(t => t.Item.IsVideo && t.Image.Source != null), "Video thumbnail and type filter");
            await log.Picture(this, "10-video-filter");
            FamilyCheckLog.Click(_tiles[0].Open);
            await FamilyCheckLog.Until(() => _playerWindow != null, "Video viewer did not open");
            await _playerWindow!.CheckFamilySession(log, true);
            await FamilyCheckLog.Until(() => _playerWindow == null, "Video viewer did not close");
            ClearFilters();
            var sequence = _entries.Where(e => !e.IsVideo).Take(2).Append(_entries.First(e => e.IsVideo)).ToList();
            var mixed = ViewerSession.ForResults(_library!, sequence, 0, _settings.LowMemory, SavedTags(), _playback);
            var viewing = OpenViewer(mixed);
            await FamilyCheckLog.Until(() => _playerWindow != null, "Mixed viewer did not open");
            await _playerWindow!.CheckMixedPlayback(log);
            await viewing;
            _search!.Text = "Garden fox";
            await FamilyCheckLog.Until(() => _matches.Count == 1, "Tag search did not return the edited item");
            await _thumbTask;
            log.Check(_matches[0].Favourite && _matches[0].Note == "Robin’s favourite", "Library edits survived viewer close");
            ClearFilters();
            ToggleSelection();
            FamilyCheckLog.Click(_tiles[0].Open);
            FamilyCheckLog.Click(_tiles[1].Heart);
            log.Check(_selected.Count == 2, "Multi-select works");
            await _thumbTask;
            await log.Picture(this, "11-selection");
            await CheckDialog(log, TagSelection, "12-bulk-tags");
            await ApplyBulkTags(_matches.Take(2).ToArray(), ["Pond"], false);
            log.Check(_entries.Count(x => x.Tags.Contains("Pond")) == 2, "Batch of tags written");
            await _thumbTask;
            await CheckMissingPicture(log, root);
            Width = 900; Height = 590;
            await Task.Delay(400); await _thumbTask;
            await log.Picture(this, "13-small-gallery");
            Width = 760; Height = 500;
            await Task.Delay(420); await _thumbTask;
            await log.Picture(this, "13b-compact-gallery");
            await CheckDialog(log, SettingsDialog, "13c-compact-settings");
            await CheckDialog(log, FiltersDialog, "13d-compact-filters");
            await CheckDialog(log, HelpDialog, "13e-compact-help");
            OpenImport();
            await log.Picture(this, "14-small-welcome");
            _library!.Dispose(); _library = null; _entries = [];
            _settings = LibrarySettings.Read();
            await LoadLibrary(_settings.LibraryFolder(), false);
            log.Check(_entries.Count == original.Length && _entries.Count(x => x.Favourite) == 1 &&
                _entries.Count(x => x.Tags.Contains("Pond")) == 2, "Library reopened after eject with tags, favourites and notes");
            log.Log("PASS");
        }
        catch (Exception ex)
        {
            result = 1;
            log.Log(ex.ToString());
            try { await log.Picture(_playerWindow ?? (Window)this, "failed"); } catch { }
            _playerWindow?.Close();
            if (_playerWindow != null) await FamilyCheckLog.Until(() => _playerWindow == null, "Viewer cleanup failed");
        }
        RequestExit(result);
    }

    private async Task CheckMissingPicture(FamilyCheckLog log, string root)
    {
        _type!.SelectedIndex = (int)MediaFilter.Photos;
        await _thumbTask;
        var tile = _tiles.First();
        var original = tile.Item.Media(_library!.Root).Path;
        var moved = Path.Combine(root, "Moved by owner.jpg");
        log.Check(File.Exists(Thumbnails.PathFor(tile.Item)), "A cached preview exists before moving");
        File.Move(original, moved);
        DisplayPage();
        await _thumbTask;
        log.Check(_tiles[0].Image.Source == null && _tiles[0].Status.IsVisible && _tiles[0].Status.Text == "File missing",
            "Moving the original does not leave a misleading preview");
        FamilyCheckLog.Click(_tiles[0].Open);
        await FamilyCheckLog.Until(() => _playerWindow != null, "Missing picture did not open the viewer");
        await _playerWindow!.CheckMissingItem(log);
        await FamilyCheckLog.Until(() => _playerWindow == null, "Failed to leave a missing file");
        File.Move(moved, original);
        ClearFilters();
        await _thumbTask;
        log.Check(_tiles.All(t => t.Image.Source != null && !t.Status.IsVisible), "Restoring a missing file restores its picture");
    }

    private async Task CheckUpdateDialog(FamilyCheckLog log)
    {
        var opened = SettingsDialog();
        await FamilyCheckLog.Until(() => OwnedWindows.Count == 1, "Settings did not open");
        var settings = OwnedWindows.Single();
        await log.Picture(settings, "02-settings");
        var button = settings.GetVisualDescendants().OfType<Button>().Single(b =>
            Avalonia.Automation.AutomationProperties.GetName(b) == "Check for updates");
        log.Check(button.IsVisible && button.IsEnabled, "Update button is visible inside Settings");
        using var client = new HttpClient(new UpdateChecks.Stub(_ => new(System.Net.HttpStatusCode.NotFound)));
        var check = UpdatesDialog(settings, client);
        await FamilyCheckLog.Until(() => settings.OwnedWindows.Count == 1, "Update prompt");
        var dialog = settings.OwnedWindows.Single();
        await FamilyCheckLog.Until(() => dialog.GetVisualDescendants().OfType<TextBlock>().Any(x =>
            x.Text == "No public update found"), "No-release message not shown");
        await log.Picture(dialog, "02b-updates");
        dialog.Close();
        await check;
        log.Check(!_installingUpdate && settings.IsVisible, "No update leaves the app open");
        // Exercise the actual offer, button, progress and final verification.
        // No network or installation is possible in this isolated session.
        var payload = System.Security.Cryptography.RandomNumberGenerator.GetBytes(350000);
        var current = UpdateFeed.Current;
        var offered = new UpdateFeed.Release(new Version(current.Major, current.Minor, current.Build + 1),
            payload.Length, Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(payload)));
        using var newer = new HttpClient(new UpdateChecks.Stub(uri => uri == offered.Installer ?
            new(System.Net.HttpStatusCode.OK) { Content = new ByteArrayContent(payload) } :
            throw new InvalidOperationException("Unpinned update request")));
        var download = UpdatesDialog(settings, newer, offered);
        await FamilyCheckLog.Until(() => settings.OwnedWindows.Count == 1, "Offer did not open");
        dialog = settings.OwnedWindows.Single();
        Button? Install() => dialog.GetVisualDescendants().OfType<Button>().FirstOrDefault(b =>
            b.IsVisible && Avalonia.Automation.AutomationProperties.GetName(b) == "Download and install");
        await FamilyCheckLog.Until(() => Install() != null, "Install button did not appear");
        await log.Picture(dialog, "02c-update-available");
        FamilyCheckLog.Click(Install());
        await FamilyCheckLog.Until(() => dialog.GetVisualDescendants().OfType<TextBlock>().Any(x =>
            x.Text == "Installer verified"), "Update did not reach verified installer handoff");
        dialog.Close();
        await download;
        log.Check(!_installingUpdate && settings.IsVisible, "New version prompt and download verified without invoking setup");
        settings.Close();
        await opened;
    }

    private async Task CheckDialog(FamilyCheckLog log, Func<Task> action, string name)
    {
        var wait = action();
        await FamilyCheckLog.Until(() => OwnedWindows.Count > 0, $"No window for {name}");
        var dialog = OwnedWindows.Last();
        await log.Picture(dialog, name);
        dialog.Close();
        await wait;
    }
}

public sealed partial class MainWindow
{
    internal async Task CheckMissingItem(FamilyCheckLog log)
    {
        await FamilyCheckLog.Until(() => _index == 0 && !_waitingPhoto, "Missing picture did not finish checking");
        log.Check(_message.IsVisible && _message.Text?.Contains("missing") == true, "Viewer explains how to find a missing file");
        Navigate(1);
        await FamilyCheckLog.Until(() => _image.Source != null, "Could not navigate past a missing picture");
        FamilyCheckLog.Click(_backButton);
    }

    internal async Task CheckMixedPlayback(FamilyCheckLog log)
    {
        await FamilyCheckLog.Until(() => _index == 0 && _image.Source != null && _cache?.IsReady(1) == true
            && _slots.Any(slot => slot.Index == 2 && slot.Ready), "Video never prepared behind a photo", 30000);
        var spare = _slots.Single(s => s.Index == 2);
        long preparation = spare.PreparationTrace;
        Navigate(1);
        log.Check(_index == 1 && _image.Source != null && spare.Ready, "Another photo leaves the prepared video in place");
        Navigate(1);
        await FamilyCheckLog.Until(() => _player?.IsPlaying == true && _player.Time > 0, "Prepared video did not play");
        log.Check(_activeSlot == spare && spare.PreparationTrace == preparation && _videoSource == "prepared video",
            "Mixed library sequence plays the prepared video");
        Navigate(-1);
        log.Check(_index == 1 && _image.Source != null && !_video.IsVisible, "Reverse to a buffered photo");
        FamilyCheckLog.Click(_backButton);
    }

    internal async Task CheckFamilySession(FamilyCheckLog log, bool video)
    {
        await FamilyCheckLog.Until(() => _index >= 0 && !_waitingPhoto && !_waitingVideo, "Viewer did not finish loading.", 24000);
        void KeyTap(Key key, KeyModifiers modifiers = KeyModifiers.None)
        {
            var source = FocusManager?.GetFocusedElement() as Control ?? _viewer;
            source.RaiseEvent(new KeyEventArgs { RoutedEvent = KeyDownEvent, Key = key, KeyModifiers = modifiers });
            source.RaiseEvent(new KeyEventArgs { RoutedEvent = KeyUpEvent, Key = key, KeyModifiers = modifiers });
        }
        if (!video)
        {
            log.Check(_image.Source != null, "Card photo decoded");
            await FamilyCheckLog.Until(() => _cache!.IsReady(1), "Next photo not preloaded");
            if (!_showDetails) ToggleDetails();
            log.Check(_caption!.Focus(), "Focused notes");
            KeyTap(Key.S); KeyTap(Key.D); KeyTap(Key.H); KeyTap(Key.Right); KeyTap(Key.Space);
            log.Check(_index == 0 && _items[0].Decision == Decision.Unreviewed && !_items[0].Favourite, "Typing leaves review and navigation alone");
            KeyTap(Key.Escape);
            KeyTap(Key.Z);
            await FamilyCheckLog.Until(() => _zoom && _full != null, "Original resolution zoom");
            KeyTap(Key.Z);
            log.Check(!_zoom && _full == null, "Zoom returned to the buffered image");
            FamilyCheckLog.Click(_chips["Bird"]);
            await log.Picture(this, "05-viewer");
            _newTag!.Text = "Woodpecker";
            KeyTap(Key.S);
            log.Check(_index == 1 && _image.Source != null && _hits > 0, "Chosen photo advanced to a RAM hit");
            KeyTap(Key.D);
            KeyTap(Key.Z, KeyModifiers.Control);
            log.Check(_index == 1 && _items[1].Decision == Decision.Unreviewed, "Undo on card");
            FamilyCheckLog.Click(_skipPick);
        }
        else
        {
            await FamilyCheckLog.Until(() => _player?.IsPlaying == true && _player.Time > 0, "Video not playing");
            log.Check(_video.IsVisible, "Video playing in library viewer");
            KeyTap(Key.Space);
            await FamilyCheckLog.Until(() => _player?.IsPlaying == false, "Space did not pause the video");
            KeyTap(Key.Right, KeyModifiers.Control);
            KeyTap(Key.D2, KeyModifiers.Control);
            log.Check(PlaybackRate == 2, "2× speed and quick seek");
            KeyTap(Key.D);
            log.Check(_items[0].Decision == Decision.Unreviewed, "Review keys inactive in library");
            if (!_showDetails) ToggleDetails();
            FamilyCheckLog.Click(_chips["Fox"]);
            _newTag!.Focus();
            _newTag!.Text = "Kingfisher";
            KeyTap(Key.Enter);
            log.Check(_items[0].Labels.Contains("Kingfisher"), "Enter saves a custom wildlife tag");
            _caption!.Text = "Robin’s favourite";
            FamilyCheckLog.Click(_favouriteButton);
            await log.Picture(this, "10b-video-controls");
            Width = 760; Height = 500;
            await Task.Delay(100);
            await log.Picture(this, "10c-compact-viewer");
            if (!_showDetails) ToggleDetails();
            await log.Picture(this, "10d-compact-tags");
        }
        FamilyCheckLog.Click(_backButton);
    }
}
