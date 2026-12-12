using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using static Tullivo.Prototype.Ui;

namespace Tullivo.Prototype;

// Owns a single library and a single foreground operation. The player lives in
// its own window so closing it releases the video decoders and preview buffers.
internal sealed partial class FamilyWindow : Window
{
    private readonly IClassicDesktopStyleApplicationLifetime _desktop;
    private readonly string[] _args;
    private readonly ContentControl _body = new() { HorizontalContentAlignment = HorizontalAlignment.Stretch,
        VerticalContentAlignment = VerticalAlignment.Stretch };
    private readonly Border _notice = new() { IsVisible = false };
    private readonly Button _importTab;
    private readonly Button _libraryTab;
    private readonly Button _settingsButton;
    private readonly Button _helpButton;
    private readonly PlaybackEngine _playback = new();
    private readonly Thumbnails _thumbs;
    private readonly DispatcherTimer _pollTimer = new() { Interval = TimeSpan.FromSeconds(12) };
    private readonly DispatcherTimer _arrivedTimer = new() { Interval = TimeSpan.FromMilliseconds(550) };
    private bool _secondLook;
    private readonly DispatcherTimer _noticeTimer = new() { Interval = TimeSpan.FromSeconds(6) };
    private readonly CardArrivals _arrivals = new();
    private readonly List<CameraCard> _pendingCards = [];
    private IReadOnlyList<CameraCard> _cards = [];
    private LibrarySettings _settings = new();
    private LibraryCatalogue? _library;
    private List<LibraryEntry> _entries = [];
    private bool _libraryPage;
    private bool _polling;
    private bool _initialised;
    private bool _allowClose;
    private bool _exiting;
    private int _dialogs;
    private TrayIcon? _tray;
    private CancellationTokenSource? _job;
    private bool Busy => _job != null || _dialogs != 0 || _exiting;

    public FamilyWindow(IClassicDesktopStyleApplicationLifetime desktop, string[] args)
    {
        _desktop = desktop;
        _thumbs = new Thumbnails(_playback);
        _args = args;
        Title = "Tullivo";
        Theme(this);
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        Width = 1140; Height = 796; MinWidth = 750; MinHeight = 480;
        var work = Screens.Primary;
        if (work is not null)
        {
            Width = Math.Min(Width, work.WorkingArea.Width / work.Scaling - 32);
            Height = Math.Min(Height, work.WorkingArea.Height / work.Scaling - 52);
        }

        _importTab = Button("Import from card", OpenImport, "card", Tone.Selected);
        _libraryTab = Button("My library", () => OpenGallery(), "gallery", Tone.Subtle);
        _settingsButton = Button("Settings", () => _ = SettingsDialog(), "settings", Tone.Subtle);
        _helpButton = IconButton("Help", () => _ = HelpDialog(), "help");
        var name = OneLine("Tullivo", 25, Forest, true);
        name.FontWeight = FontWeight.Bold;
        var navigation = Columns("Auto,*,Auto", 24,
            Row(10, AppBrand.Logo(40), name), Row(6, _importTab, _libraryTab), Row(2, _settingsButton, _helpButton));
        var header = new Border
        {
            Background = White, BorderBrush = Line, BorderThickness = new Thickness(0, 0, 0, 1),
            Padding = new Thickness(28, 14), Child = navigation
        };
        _body.Margin = new Thickness(30, 21, 30, 22);
        _notice.Margin = new Thickness(30, 12, 30, 0);
        Content = Rows("Auto,Auto,*", 0, header, _notice, _body);

        AddHandler(KeyDownEvent, (_, e) =>
        {
            if (Busy) return;
            if (e.KeyModifiers == KeyModifiers.Control && e.Key == Key.F)
            {
                if (!_libraryPage) OpenGallery();
                _search?.Focus(); _search?.SelectAll();
                e.Handled = true;
            }
            else if (_libraryPage && e.Source is not TextBox && e.KeyModifiers == KeyModifiers.None &&
                e.Key is Key.PageDown or Key.PageUp)
            {
                ChangePage(e.Key == Key.PageDown ? 1 : -1);
                e.Handled = true;
            }
        }, RoutingStrategies.Tunnel);
        _pollTimer.Tick += async (_, _) => await PollCards();
        // Use device notifications for the fast path. Some integrated readers
        // signal before the volume is mounted, so check again a little later.
        if (OperatingSystem.IsWindows() && (AppFiles.CheckDirectory == null || args.Contains("--watch-check")))
            Win32Properties.AddWndProcHookCallback(this, DeviceMessage);
        _arrivedTimer.Tick += async (_, _) =>
        {
            _arrivedTimer.Stop();
            if (_secondLook)
            {
                _secondLook = false;
                _arrivedTimer.Interval = TimeSpan.FromSeconds(2);
                _arrivedTimer.Start();
            }
            await PollCards();
        };
        _noticeTimer.Tick += (_, _) => ClearNotice();
        Closing += OnClosing;
        SizeChanged += (_, _) =>
        {
            var compact = Bounds.Width < 940 || Bounds.Height < 645;
            name.IsVisible = Bounds.Width >= 830;
            header.Padding = compact ? new Thickness(15, 8) : new Thickness(28, 14);
            _body.Margin = compact ? new Thickness(17, 13) : new Thickness(30, 21, 30, 22);
            _notice.Margin = compact ? new Thickness(17, 7, 17, 0) : new Thickness(30, 12, 30, 0);
            ResizeGallery();
        };
    }

    public void Start()
    {
        _desktop.ShutdownMode = ShutdownMode.OnExplicitShutdown;
        if (Program.Instance != null)
            Program.Instance.OpenRequested += () => Dispatcher.UIThread.Post(() => _ = Reveal());
        string? warning = null;
        try { _settings = LibrarySettings.Read(); }
        catch (Exception ex) { warning = "Could not read your settings. Choose your library again in Settings.  " + ex.Message; }
        if (_args.Contains("--watch-check") && AppFiles.CheckDirectory != null)
        {
            Dispatcher.UIThread.Post(async () => await RunWatchChecks());
            return;
        }
        if (OperatingSystem.IsWindows())
        {
            try { DesktopIntegration.RefreshInstalledWatcher(); }
            catch (Exception) { warning ??= "Check automatic opening in Settings. Windows couldn’t update the card shortcut."; }
        }
        SetupTray();
        Dispatcher.UIThread.Post(async () =>
        {
            if (!_args.Contains("--watch") || _tray == null) await Reveal();
            if (warning is not null) Notice(warning, true);
            if (_args.Contains("--family-check")) { await RunFamilyChecks(); return; }
            _pollTimer.Start();
            await PollCards();
        });
    }

    private async Task Reveal()
    {
        if (_exiting) return;
        if (!IsVisible)
        {
            _desktop.MainWindow = this;
            Show();
        }
        if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
        if (_dialogs == 0) Activate();
        if (_initialised) return;
        _initialised = true;
        var root = _settings.LibraryFolder();
        if (File.Exists(LibraryPaths.Index(root)) || _settings.Folder != null)
        {
            await Work(async _ =>
            {
                Working("Opening your library…", root);
                await LoadLibrary(root, false);
            });
        }
        if (_entries.Count != 0 || _settings.Folder != null && _library == null) OpenGallery();
        else OpenImport();
    }

    private async Task LoadLibrary(string path, bool create)
    {
        // Keep the current library open until the replacement has opened and
        // all of its records have been validated.
        if (_library != null && string.Equals(_library.Root, LibraryPaths.Normal(path), StringComparison.OrdinalIgnoreCase))
        {
            _entries = await Task.Run(_library.All);
            return;
        }
        var opened = await Task.Run(() =>
        {
            var catalogue = new LibraryCatalogue(path, create);
            try { return (catalogue, all: catalogue.All()); }
            catch { catalogue.Dispose(); throw; }
        });
        try
        {
            if (_settings.Folder != opened.catalogue.Root)
                _settings = (_settings with { Folder = opened.catalogue.Root }).Save();
        }
        catch { opened.catalogue.Dispose(); throw; }
        StopGallery();
        _library?.Dispose();
        _library = opened.catalogue;
        _entries = opened.all;
        _scanReport = null; _showResults = false;
        RefreshComparison();
        ResetGallery();
        _report = null;
    }

    private void SetPage(bool gallery)
    {
        StopGallery();
        _libraryPage = gallery;
        SetButton(_importTab, "Import from card", "card", gallery ? Tone.Subtle : Tone.Selected);
        SetButton(_libraryTab, "My library", "gallery", gallery ? Tone.Selected : Tone.Subtle);
    }

    private async Task Work(Func<CancellationToken, Task> run)
    {
        if (Busy) return;
        using var job = new CancellationTokenSource();
        _job = job;
        _importTab.IsEnabled = _libraryTab.IsEnabled = _settingsButton.IsEnabled = _helpButton.IsEnabled = false;
        if (_gallery != null) _gallery.IsEnabled = false;
        try { await run(job.Token); }
        catch (OperationCanceledException) when (job.IsCancellationRequested) { }
        catch (Exception ex) { Notice(LibraryImport.FriendlyError(ex), true); }
        finally
        {
            _job = null;
            if (_gallery != null) _gallery.IsEnabled = true;
            _importTab.IsEnabled = _libraryTab.IsEnabled = _settingsButton.IsEnabled = _helpButton.IsEnabled = true;
        }
    }

    private void Working(string heading, string detail)
    {
        var progress = new ProgressBar { IsIndeterminate = true, Height = 5 };
        _body.Content = Centre(Panel(Stack(14, Heading(heading, 24), Text(detail, 15, Muted), progress), 28), 650);
    }

    private static Control Centre(Control content, double maxWidth = 1020)
    {
        content.MaxWidth = maxWidth;
        content.VerticalAlignment = VerticalAlignment.Center;
        return content;
    }

    private void Notice(string text, bool error = false)
    {
        _noticeTimer.Stop();
        var colour = error ? Warning : Pine;
        var panel = Panel(Columns("Auto,*,Auto", 10, Glyph(error ? "alert" : "check-circle", colour),
            Text(text, 15, colour, true), IconButton("Dismiss", ClearNotice, "close")), 0,
            error ? Paint("#FCECE6") : Mist, false, 9);
        panel.Padding = new Thickness(14, 4, 6, 4);
        _notice.Child = panel;
        _notice.IsVisible = true;
        if (!error) _noticeTimer.Start();
        ResizeGallery();
    }

    private void ClearNotice()
    {
        _noticeTimer.Stop();
        if (!_notice.IsVisible) return;
        _notice.IsVisible = false; _notice.Child = null;
        ResizeGallery();
    }
    private void TryShell(Action action)
    {
        try { action(); }
        catch (Exception ex) { Notice(LibraryImport.FriendlyError(ex), true); }
    }

    private async Task<string?> PickFolder(string title, Window? owner = null)
    {
        _dialogs++;
        try
        {
            var picked = await (owner ?? this).StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions
                { Title = title, AllowMultiple = false });
            if (picked.Count == 0) return null;
            return picked[0].TryGetLocalPath() ?? throw new IOException("Choose a folder on this computer.");
        }
        catch (Exception ex) when (owner == null) { Notice(LibraryImport.FriendlyError(ex), true); return null; }
        finally { _dialogs--; }
    }

    private void SetupTray()
    {
        _tray?.Dispose(); _tray = null;
        if (!DesktopIntegration.WatchingAtSignIn || AppBrand.Icon == null) return;
        try
        {
            var menu = new NativeMenu();
            var open = new NativeMenuItem("Open Tullivo");
            open.Click += async (_, _) => await Reveal();
            var exit = new NativeMenuItem("Quit Tullivo");
            exit.Click += (_, _) => RequestExit();
            menu.Items.Add(open); menu.Items.Add(new NativeMenuItemSeparator()); menu.Items.Add(exit);
            _tray = new TrayIcon { Icon = AppBrand.Icon, ToolTipText = "Tullivo · Watching for camera cards", Menu = menu, IsVisible = true };
            _tray.Clicked += async (_, _) => await Reveal();
        }
        catch (Exception ex) { Notice("Keep Tullivo open to detect cards.  " + ex.Message, true); }
    }

    private IntPtr DeviceMessage(IntPtr window, uint message, IntPtr eventType, IntPtr data, ref bool handled)
    {
        const uint DeviceChange = 0x0219;
        const long DevicesChanged = 0x0007, Arrived = 0x8000, Removed = 0x8004;
        if (message == DeviceChange && eventType.ToInt64() is DevicesChanged or Arrived or Removed && !_exiting)
            Dispatcher.UIThread.Post(CheckForNewCard);
        return IntPtr.Zero;
    }

    private void CheckForNewCard()
    {
        if (_exiting || AppFiles.CheckDirectory != null && _watchFixture == null) return;
        _arrivedTimer.Stop();
        _secondLook = true;
        _arrivedTimer.Interval = TimeSpan.FromMilliseconds(550);
        _arrivedTimer.Start();
    }

    private async Task PollCards()
    {
        if (_polling || _exiting) return;
        _polling = true;
        try
        {
            var cards = _watchFixture ?? await Task.Run(CameraCard.Scan);
            if (!_exiting) await ReceiveCards(cards);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { /* manual folder picker remains available */ }
        finally { _polling = false; }
    }

    private async Task ReceiveCards(IReadOnlyList<CameraCard> cards)
    {
        bool changed = !_cards.SequenceEqual(cards);
        _cards = cards;
        _pendingCards.RemoveAll(c => !cards.Contains(c));
        _pendingCards.AddRange(_arrivals.Update(cards, _settings));
        if (Busy) return;
        if (_sourceCard != null && _report?.Problems.Count > 0 && _pendingCards.Remove(_sourceCard))
        {
            Notice("Your card is back. Choose Try again to finish copying.");
            return;
        }
        if (_sourceCard != null && !cards.Contains(_sourceCard) && _report == null)
        {
            ForgetSource();
            if (_libraryPage == false && IsVisible) { OpenImport(); Notice("Card removed. Plug it back in to continue."); }
        }
        if (_pendingCards.Count > 0 && (_source == null || _libraryPage || _report != null || !IsVisible))
        {
            var card = _pendingCards[0];
            var multiple = _pendingCards.Count > 1;
            _pendingCards.Clear();
            await Reveal();
            if (multiple) { ForgetSource(); OpenImport(); }
            else await ScanSource(card.Source, card);
        }
        else if (changed && !_libraryPage && _source == null && IsVisible) OpenImport();
        else if (_pendingCards.Count > 0)
        {
            _pendingCards.Clear();
            Notice("Another card is ready. Choose Change card to switch to it.");
        }
    }

    private void OnClosing(object? sender, WindowClosingEventArgs e)
    {
        if (_allowClose) return;
        e.Cancel = true;
        if (Busy) { ExplainBusy(); return; }
        if (_tray != null && e.CloseReason != WindowCloseReason.ApplicationShutdown)
        {
            StopGallery();
            ResetGallery();
            _body.Content = null;
            ClearNotice();
            ForgetSource();
            try { _library?.Dispose(); }
            catch (Exception ex)
            {
                _library = null; _entries = [];
                OpenGallery();
                Notice("Tullivo couldn’t finish closing the library.  " + LibraryImport.FriendlyError(ex), true);
                return;
            }
            _library = null; _entries = [];
            _initialised = false;
            Hide();
            return;
        }
        RequestExit();
    }

    private void ExplainBusy()
    {
        if (_dialogs == 0 && !_exiting) Notice("Please wait for this step to finish, or press Stop if it’s available.");
        else if (_dialogs != 0) OwnedWindows.LastOrDefault()?.Activate();
    }

    private void RequestExit(int code = 0)
    {
        if (Busy) { ExplainBusy(); return; }
        _exiting = true;
        _pollTimer.Stop();
        _arrivedTimer.Stop();
        _noticeTimer.Stop();
        StopGallery();
        _tray?.Dispose(); _tray = null;
        Dispatcher.UIThread.Post(async () =>
        {
            try
            {
                await _thumbs.DisposeAsync();
                _library?.Dispose();
                await _playback.DisposeAsync();
            }
            catch (Exception ex)
            {
                Notice("Could not finish closing the library.  " + ex.Message, true);
                code = 1;
            }
            _allowClose = true;
            _desktop.Shutdown(code);
        });
    }
}
