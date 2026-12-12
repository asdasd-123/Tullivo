using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using static Tullivo.Prototype.Ui;

namespace Tullivo.Prototype;

internal sealed partial class FamilyWindow
{
    private Window Dialog(string title, double width = 570)
    {
        var window = new Window
        {
            Width = width, MaxWidth = Math.Max(510, Bounds.Width - 50), MaxHeight = Math.Max(395, Bounds.Height - 45),
            Title = title + " – Tullivo", SizeToContent = SizeToContent.Height, CanResize = false,
            ShowInTaskbar = false
        };
        Theme(window);
        window.Background = White;
        window.KeyDown += (_, e) => { if (e.Key == Key.Escape && !e.Handled) { window.Close(); e.Handled = true; } };
        return window;
    }

    private static void Fill(Window dialog, string heading, Control body, params Control[] actions)
    {
        var row = Wrap(9, actions);
        row.HorizontalAlignment = HorizontalAlignment.Right;
        var panel = Rows("Auto,*,Auto,Auto", 17, Heading(heading, 25), Scroll(body), Divider(), row);
        panel.Margin = new Thickness(25, 22, 25, 20);
        dialog.Content = panel;
    }

    private async Task ShowDialogWindow(Window window)
    {
        _dialogs++;
        try { await window.ShowDialog(this); }
        finally { _dialogs--; }
    }

    private async Task<bool> Confirm(string title, string message, string action)
    {
        var dialog = Dialog(title, 510);
        bool confirmed = false;
        Fill(dialog, title, Text(message, 16, Muted), Button("Cancel", () => dialog.Close()),
            Button(action, () => { confirmed = true; dialog.Close(); }, tone: Tone.Primary));
        await ShowDialogWindow(dialog);
        return confirmed;
    }

    private async Task ChangeFolder()
    {
        if (Busy) return;
        var path = await PickFolder("Choose a folder for your Tullivo library");
        if (path == null) return;
        await UseFolder(path);
    }

    private async Task UseFolder(string path, bool confirm = true, bool create = false)
    {
        bool gallery = _libraryPage;
        ClearNotice();
        path = LibraryPaths.Normal(path);
        var exists = File.Exists(LibraryPaths.Index(path));
        if (_library != null && string.Equals(path, _library.Root, StringComparison.OrdinalIgnoreCase)) return;
        if (confirm)
        {
            var text = exists ? "Use the Tullivo library here?" : "Create a Tullivo library here?";
            var detail = exists ? "You’ll see the files saved in this library. New imports will go here."
                : "New imports will go in dated folders here. Files already in the folder won’t be imported automatically.";
            if (_settings.Folder != null) detail += " Your previous library stays where it is. You can switch back at any time.";
            if (!await Confirm(text, path + "\n\n" + detail, "Use this folder")) return;
        }
        await Work(async _ =>
        {
            if (_source != null) LibraryPaths.Distinct(_source, path);
            Working("Opening your library…", path);
            await LoadLibrary(path, !exists && (confirm || create));
            Notice("Library folder saved.");
        });
        if (gallery) OpenGallery(); else OpenImport();
    }

    private async Task SettingsDialog()
    {
        if (Busy) return;
        var window = Dialog("Settings", 625);
        var settings = _settings;
        string? pendingFolder = null;
        var status = Text("", 15, Warning);
        status.IsVisible = false;
        var savePath = Text(settings.LibraryFolder(), 16, Ink, true);
        const string folderHelp = "Switch libraries here. To move a library, copy its entire folder, including .tullivo, while Tullivo is closed.";
        var folderInfo = Text(folderHelp, 14, Muted);
        var picker = Button("Change folder", async () =>
        {
            try
            {
                var chosen = await PickFolder("Choose a folder for your Tullivo library", window);
                if (chosen == null) return;
                var path = LibraryPaths.Normal(chosen);
                if (_source != null) LibraryPaths.Distinct(_source, path);
                pendingFolder = _library != null && string.Equals(_library.Root, path, StringComparison.OrdinalIgnoreCase) ? null : path;
                savePath.Text = path;
                folderInfo.Foreground = Muted;
                folderInfo.Text = pendingFolder == null ? folderHelp : (File.Exists(LibraryPaths.Index(path))
                    ? "Save to open this library. Your current library stays where it is."
                    : "Save to start a new library here. Your current library stays where it is. Existing files won’t be added automatically.");
            }
            catch (Exception ex) { folderInfo.Text = LibraryImport.FriendlyError(ex); folderInfo.Foreground = Warning; }
        }, "folder", Tone.Secondary, true);
        var folder = Stack(6, SmallTitle("Library folder"), Columns("*,Auto", 16, savePath, picker), folderInfo);
        var auto = new CheckBox
        {
            IsChecked = DesktopIntegration.WatchingAtSignIn,
            Content = Text("Open Tullivo when I insert a camera card", 16, Ink, true),
            IsEnabled = OperatingSystem.IsWindows() && AppFiles.CheckDirectory is null
        };
        var watch = Stack(3, auto, Text("Starts quietly when you sign in to Windows. Closing the window leaves the card watcher running. Right-click the robin by the clock to quit. Keep the app in the same folder.", 14, Muted));
        var memory = new CheckBox { IsChecked = settings.LowMemory, Content = Text("Use less memory", 16, Ink, true) };
        var speed = Stack(3, memory, Text("Recommended for older computers. Tullivo still prepares the next photos and videos as you browse.", 14, Muted));
        var detection = DetectorPreferences(settings, (profile, device, rate) =>
            settings = settings with { Detector = profile, Device = device, SamplesPerSecond = rate });
        var updateHint = Text("Checks GitHub only when you ask.", 14, Muted);
        var check = Button("Check for updates", () =>
        {
            if (pendingFolder != null || settings != _settings || memory.IsChecked != settings.LowMemory ||
                auto.IsChecked != DesktopIntegration.WatchingAtSignIn)
            {
                updateHint.Foreground = Warning;
                updateHint.Text = "Please save or cancel your changes first.";
                return;
            }
            _ = UpdatesDialog(window);
        }, "refresh", Tone.Secondary, true);
        check.IsEnabled = OperatingSystem.IsWindows();
        ToolTip.SetTip(check, "Look for a new Tullivo release on GitHub");
        var updates = Columns("*,Auto", 16, Stack(3, SmallTitle($"Tullivo {UpdateFeed.Current}"), updateHint), check);
        var content = Stack(16, updates, Divider(), folder, Divider(), watch, speed, Divider(), detection);
        if (settings.Cards is { Length: > 0 })
        {
            var cards = Stack(7, Divider(), SmallTitle("Remembered cards"));
            foreach (var card in settings.Cards)
            {
                var remove = Button("Forget", () => { }, tone: Tone.Subtle, small: true);
                var row = Columns("*,Auto", 8, OneLine(card.Name + (card.UsualTags.Length > 0 ? "  ·  " + string.Join(", ", card.UsualTags) : ""), 15), remove);
                remove.Click += (_, _) => { settings = settings.Forget(card.Key); row.IsVisible = false; };
                cards.Children.Add(row);
            }
            content.Children.Add(cards);
        }
        content.Children.Add(status);
        bool saved = false;
        var apply = Button("Save settings", () =>
        {
            try
            {
                if (OperatingSystem.IsWindows() && auto.IsEnabled && auto.IsChecked != DesktopIntegration.WatchingAtSignIn)
                    DesktopIntegration.SetWatchAtSignIn(auto.IsChecked == true);
                SetupTray();
                var forgotten = _settings.Lookup(_sourceCard?.Key) != null && settings.Lookup(_sourceCard?.Key) == null;
                _settings = (settings with { LowMemory = memory.IsChecked == true }).Save();
                if (forgotten) _rememberCard = false;
                saved = true;
                window.Close();
            }
            catch (Exception ex) { status.IsVisible = true; status.Text = "Could not save the settings.  " + ex.Message; }
        }, "check", Tone.Primary);
        Fill(window, "Settings", content, Button("Cancel", () => window.Close()), apply);
        await ShowDialogWindow(window);
        if (_installingUpdate) { RequestExit(); return; }
        if (!saved) return;
        if (pendingFolder != null) await UseFolder(pendingFolder, false, true);
        else
        {
            if (!_libraryPage) OpenImport();
            Notice("Settings saved.");
        }
    }

    private async Task HelpDialog()
    {
        if (Busy) return;
        var window = Dialog("Help", 660);
        Control Part(string icon, string name, string text) =>
            Columns("Auto,*", 13, Panel(Glyph(icon), 11, Mist, false, 10), Stack(4, Text(name, 16, Ink, true), Text(text, 15, Muted)));
        var content = Stack(20,
            Part("card", "Bring pictures in", "Plug in a card or choose its folder. Pick Manually choose first to browse, or Import everything to copy all listed files. Originals stay on the card."),
            Part("search", "Choose automatically", "Look for animals or people on this PC. The first scan needs a free detector download. Check possible matches and any unreadable files before reusing your card. You can change the detector in Settings."),
            Part("check-circle", "Choose what to keep", "Use the left and right arrows to browse. Press S to choose, D to skip and Ctrl + Z to undo. When you’re done, go back and press Import chosen."),
            Part("tag", "Add a name or place", "Open a picture, then choose an animal or place on the right. You can also type your own tags and notes. The heart marks a favourite."),
            Part("search", "Find wildlife again", "Open My library and type a word such as deer, Garden or May. Use Filters to choose dates. Select a result to browse the matches."),
            Part("film", "Watch a video", "Space pauses or plays. Ctrl + Left or Right jumps two seconds. Click the speed to change it. Esc takes you back."),
            Part("show", "Share a file", "Open the photo or video and choose Show in Explorer. Drag the highlighted file into an email. You can also press Ctrl + C in the viewer to copy the file."),
            Part("refresh", "Update Tullivo", "In Settings, choose Check for updates. If a newer version is available, choose Download and install, then follow the Windows prompts."),
            Part("folder", "Keep a backup", "Photos and videos are saved in year and day folders. Back up your whole library folder, including .tullivo, to keep tags and favourites too."));
        var guidePath = Path.Combine(AppContext.BaseDirectory, "Tullivo-Quick-Guide.pdf");
        var guide = Button("Open printable guide", () =>
        {
            try
            {
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo { FileName = guidePath, UseShellExecute = true });
            }
            catch
            {
                window.Close();
                Notice("Couldn’t open the printable guide. Check that Windows can open PDF files.", true);
            }
        }, "show");
        guide.IsVisible = File.Exists(guidePath);
        Fill(window, "Using Tullivo", content, guide, Button("Got it", () => window.Close(), "check", Tone.Primary));
        await ShowDialogWindow(window);
    }
}
