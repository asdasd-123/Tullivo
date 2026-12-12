using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using LibVLCSharp.Avalonia;
using LibVLCSharp.Shared;

namespace Tullivo.Prototype;

public sealed partial class MainWindow : Window
{
    private readonly Button _open = new() { Content = "Open SD card / folder…" };
    private readonly ComboBox _ahead = new() { ItemsSource = new[] { 8, 24, 48, 96 }, SelectedIndex = 2, Width = 75 };
    private readonly ComboBox _budget = new() { ItemsSource = new[] { 128, 256, 512, 1024, 2048 }, SelectedIndex = 2, Width = 90 };
    private sealed record SpeedOption(float Rate)
    {
        public override string ToString() => Rate.ToString("0.##", CultureInfo.InvariantCulture) + "×";
    }
    private readonly ComboBox _speed = new()
    {
        ItemsSource = new[] { .5f, 1f, 1.5f, 2f, 3f, 4f, 5f, 6f, 7f, 8f }.Select(r => new SpeedOption(r)).ToArray(),
        SelectedIndex = 1, Width = 80
    };
    private float PlaybackRate => (_speed.SelectedItem as SpeedOption)?.Rate ?? 1f;
    private readonly CheckBox _stage = new() { Content = "Stage upcoming videos on local disk", IsChecked = true };
    private readonly CheckBox _advance = new() { Content = "Advance after S / D", IsChecked = true };
    private readonly TextBlock _folder = Label("Select an SD card or media folder. Originals stay where they are.");
    private readonly TextBlock _title = Label("Tullivo · Advanced review", 18);
    private readonly TextBlock _date = Label("");
    private readonly TextBlock _state = Label("Unreviewed", 18);
    private readonly Image _image = new() { Stretch = Stretch.Uniform };
    private readonly ScrollViewer _scroll = new() { HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, VerticalScrollBarVisibility = ScrollBarVisibility.Disabled };
    private readonly VideoView[] _videoViews = [new() { IsVisible = false }, new() { IsVisible = false }];
    private readonly CheckBox _prepare = new() { Content = "Prepare next video", IsChecked = true };
    private VideoSlot[] _slots = [];
    private VideoSlot? _activeSlot;
    private MediaPlayer? _player => _activeSlot?.Player;
    private VideoView _video => _videoViews[_activeSlot is null ? 0 : Array.IndexOf(_slots, _activeSlot)];
    private readonly TextBlock _message = Label("Open a folder to start.\n\n← / →  navigate     S  keep     D  discard     Space  play / pause", 22);
    private readonly Grid _viewer = new();
    private readonly Slider _seek = new() { Minimum = 0, Maximum = 1000, MinWidth = 100, HorizontalAlignment = HorizontalAlignment.Stretch };
    private readonly TextBlock _time = Label("00:00 / 00:00");
    private readonly TextBlock _stats = Label("RAM cache: waiting for a folder");
    private readonly TextBlock _timing = Label("Switch timing measures image assignment, not physical display latency.");
    private readonly TextBlock _notice = Label("Keep and discard save your choices. Use Import from card in Tullivo to copy the keepers.");
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromMilliseconds(200) };
    private readonly DispatcherTimer _saveTimer = new() { Interval = TimeSpan.FromMilliseconds(600) };
    private readonly HashSet<Key> _down = [];
    private readonly HashSet<Key> _shortcutKeys = [];
    private bool _leftShiftTap;
    private readonly Stack<(int Index, Decision Before)> _undo = [];
    private readonly List<string> _measurements = ["utc,index,type,source,elapsed_ms,file"];
    private readonly SemaphoreSlim _saveGate = new(1, 1);
    private readonly DiagnosticLog _diagnostics;
    private long _currentTrace;
    private int _sourceSession;
    private List<MediaItem> _items = [];
    private PreviewCache? _cache;
    private VideoCache? _videoCache;
    private PreviewCache.Lease? _lease;
    private Bitmap? _full;
    private LibVLC? _vlc;
    private Task _engineStartup = Task.CompletedTask;
    private bool _loadingEngine;
    private CancellationTokenSource? _scan;
    private string? _root;
    private string? _cardVolume;
    private int _index = -1, _direction = 1, _version, _loadVersion, _hits, _misses, _superseded;
    private int _keepCount, _discardCount, _videoIssuedVersion = -1;
    private long _started;
    private bool _waitingPhoto, _waitingVideo, _seeking, _zoom, _zoomLoading, _closing, _allowClose;
    private string _videoSource = "source";

    public MainWindow(string[] args) : this(args, null) { }
    internal MainWindow(ViewerSession viewer) : this([], viewer) { }

    private Control AdvancedView()
    {
        Title = "Tullivo — Advanced review";
        Width = 1260; Height = 850; MinWidth = 960; MinHeight = 650;
        Background = new SolidColorBrush(Color.Parse("#14181E"));
        var root = new Grid { RowDefinitions = new("Auto,Auto,*,Auto,Auto,Auto"), Margin = new Thickness(16) };
        var toolbar = new StackPanel { Spacing = 8 };
        toolbar.Children.Add(Row(_open, Label("Ahead:"), _ahead, Label("RAM MiB:"), _budget, _advance, _prepare));
        toolbar.Children.Add(Row(_stage, Button("Export decisions…", ExportDecisions), Button("Export timings…", ExportTimings), Button("Export diagnostics…", ExportDiagnostics), Button("Create demo media", CreateDemo)));
        toolbar.Children.Add(Row(Label("Video speed:"), _speed, Label("Ctrl+1–8 sets speed · Videos loop automatically")));
        toolbar.Children.Add(Row(Label("Hold D: discard every"), _discardInterval, Label("ms · Starts after 1 second · Release to stop")));
        toolbar.Children.Add(_folder);
        toolbar.Children.Add(BuildAnalysis());
        Add(root, toolbar, 0);
        var heading = new Grid { ColumnDefinitions = new("*,Auto,Auto"), Margin = new Thickness(0, 12, 0, 10) };
        _title.TextWrapping = TextWrapping.NoWrap; _title.TextTrimming = TextTrimming.CharacterEllipsis;
        _date.Margin = new Thickness(16, 0, 20, 0);
        heading.Children.Add(_title); Grid.SetColumn(_date, 1); heading.Children.Add(_date);
        Grid.SetColumn(_state, 2); heading.Children.Add(_state);
        Add(root, heading, 1);
        Add(root, _viewer, 2);
        var transport = new Grid { ColumnDefinitions = new("Auto,Auto,Auto,Auto,Auto,*,Auto") };
        Control[] transportControls = [Button("◀ Previous", () => Navigate(-1)), Button("Keep [S]", () => Mark(Decision.Keep)),
            Button("Discard [D]", () => Mark(Decision.Discard)), Button("Next ▶", () => Navigate(1)),
            Button("Play / pause", TogglePlay), _seek, _time];
        for (var column = 0; column < transportControls.Length; column++)
        {
            var control = transportControls[column]; control.Margin = new Thickness(0, 0, 8, 0);
            Grid.SetColumn(control, column); transport.Children.Add(control);
        }
        transport.Margin = new Thickness(0, 10, 0, 8);
        var reviewControls = new StackPanel();
        reviewControls.Children.Add(transport); reviewControls.Children.Add(BuildTags());
        Add(root, reviewControls, 3);
        var diagnostics = new StackPanel { Spacing = 5 };
        diagnostics.Children.Add(_stats); diagnostics.Children.Add(_timing); diagnostics.Children.Add(_notice);
        Add(root, diagnostics, 4);
        Add(root, Label("← → navigate   Left Shift back   S keep   D discard   U reset   Ctrl+Z undo   Z full detail   Space play/pause   Ctrl+← → seek 2s   Shift+← → seek 5s   F full screen", 12), 5);
        return root;
    }

    internal MainWindow(string[] args, ViewerSession? viewer, PlaybackEngine? sharedPlayback = null)
    {
        _family = viewer;
        var playback = viewer?.Playback ?? sharedPlayback;
        _diagnostics = new DiagnosticLog(test: AppFiles.CheckDirectory != null || args.Contains("--ui-check") || args.Contains("--warm-check") || args.Contains("--analysis-ui-check"));
        _diagnostics.Begin("app_open");
        _scroll.Content = _image;
        _viewer.Background = Brushes.Black;
        _viewer.Focusable = true;
        _viewer.AddHandler(PointerPressedEvent, (_, _) => _viewer.Focus(), RoutingStrategies.Tunnel);
        _viewer.Children.Add(_scroll);
        foreach (var view in _videoViews) _viewer.Children.Add(view);
        _message.HorizontalAlignment = HorizontalAlignment.Center; _message.VerticalAlignment = VerticalAlignment.Center;
        _message.TextAlignment = TextAlignment.Center; _message.Margin = new Thickness(20);
        _viewer.Children.Add(_message);
        Content = viewer is null ? AdvancedView() : FamilyView(viewer);

        _open.Click += async (_, _) => await ChooseFolder();
        _ahead.SelectionChanged += (_, _) => { Replan(); BeginAction("settings_changed"); };
        _budget.SelectionChanged += (_, _) => { Replan(); BeginAction("settings_changed"); };
        _stage.IsCheckedChanged += (_, _) => { Replan(); BeginAction("settings_changed"); };
        _prepare.IsCheckedChanged += (_, _) => { PrepareNextVideo(); BeginAction("settings_changed"); };
        _speed.SelectionChanged += (_, _) =>
        {
            var trace = BeginAction("playback_speed_changed");
            _diagnostics.Detail(trace, "playback_speed", PlaybackRate.ToString(CultureInfo.InvariantCulture));
            if (_player is not null && _videoIssuedVersion == _version && _player.SetRate(PlaybackRate) != 0)
                _notice.Text = "VLC could not apply this playback speed to the current video.";
        };
        _viewer.SizeChanged += (_, _) => SizeImage();
        AddHandler(KeyDownEvent, OnKeyDown, RoutingStrategies.Tunnel);
        AddHandler(KeyUpEvent, (_, e) =>
        {
            _down.Remove(e.Key);
            if (e.Key == Key.D) StopDiscardHold();
            if (e.Key == Key.LeftShift)
            {
                bool navigate = _leftShiftTap && !_closing && ReviewShortcutsAvailable;
                _leftShiftTap = false;
                if (navigate) { Navigate(-1); e.Handled = true; }
            }
            // Buttons can activate on key-up even when their key-down was handled.
            // Consume the release only when this window claimed the matching shortcut.
            if (_shortcutKeys.Remove(e.Key)) e.Handled = true;
        }, RoutingStrategies.Tunnel);
        Deactivated += (_, _) => { _down.Clear(); _leftShiftTap = false; StopDiscardHold(); };
        AddHandler(PointerPressedEvent, (_, _) => { _leftShiftTap = false; StopDiscardHold(); }, RoutingStrategies.Tunnel);
        AddHandler(GotFocusEvent, (_, _) => { _leftShiftTap = false; StopDiscardHold(); }, RoutingStrategies.Tunnel);
        _discardTimer.Tick += (_, _) => TickDiscardHold();
        _discardInterval.ValueChanged += (_, _) => StopDiscardHold();
        _advance.IsCheckedChanged += (_, _) => StopDiscardHold();
        _seek.AddHandler(PointerPressedEvent, (_, _) => _seeking = true, RoutingStrategies.Tunnel);
        _seek.AddHandler(PointerReleasedEvent, (_, _) =>
        {
            if (_player is not null && _items.ElementAtOrDefault(_index)?.IsVideo == true && _player.Length > 0)
                SeekTo((long)(_seek.Value / 1000 * _player.Length), "seek_bar");
            _seeking = false;
        }, RoutingStrategies.Tunnel);
        _timer.Tick += (_, _) => RefreshStats();
        _timer.Start();
        _saveTimer.Tick += async (_, _) => { _saveTimer.Stop(); await SaveSession(); };
        Closing += async (_, e) =>
        {
            if (_allowClose) return;
            e.Cancel = true;
            if (_closing) return;
            CommitTypedTag();
            _closing = true;
            if (_family != null) IsEnabled = false;
            StopDiscardHold();
            BeginAction("app_close");
            _timer.Stop(); _saveTimer.Stop(); _scan?.Cancel(); ++_version;
            await StopAnalysis();
            await SaveSession();
            if (_family != null && _saveFailed)
            {
                _closing = false; IsEnabled = true;
                --_version;
                _timer.Start();
                if (!await LeaveWithoutSaving()) return;
                _closing = true; IsEnabled = false;
                _timer.Stop(); _saveTimer.Stop(); ++_version;
            }
            var photoCache = _cache; var videoCache = _videoCache;
            _image.Source = null; _lease?.Dispose(); _full?.Dispose();
            photoCache?.Dispose();
            if (playback == null)
                try { await _engineStartup; } catch { /* Initialization failure was reported by Opened. */ }
            await Task.WhenAll(_slots.Select(s => s.Stop()));
            foreach (var view in _videoViews) view.MediaPlayer = null;
            await Task.WhenAll(_slots.Select(s => s.DisposeAsync()));
            if (playback == null) _vlc?.Dispose();
            videoCache?.Dispose();
            if (photoCache is not null) await photoCache.Completion;
            if (videoCache is not null) await videoCache.Completion;
            try { await _diagnostics.CompleteAsync().WaitAsync(TimeSpan.FromSeconds(2)); } catch (TimeoutException) { }
            _allowClose = true; Close();
        };
        Opened += async (_, _) =>
        {
            if (_family != null)
            {
                _loadingEngine = _family.Items.Any(item => item.IsVideo);
                StartFamilyViewer(_family);
                if (!_loadingEngine) return;
            }
            var engineTrace = _diagnostics.Begin("video_engine_startup", background: true);
            var engineStart = Stopwatch.GetTimestamp();
            try
            {
                // Load VLC off the UI thread; photos can still be reviewed if it is unavailable.
                var engine = playback?.Acquire() ?? Task.Run(PlaybackEngine.Open);
                _engineStartup = engine;
                _vlc = await engine;
                if (_closing) return;
                _slots = [new VideoSlot(_vlc!, _diagnostics), new VideoSlot(_vlc!, _diagnostics)];
                _diagnostics.Duration(engineTrace, "initialize_engine", engineStart);
                for (int i = 0; i < _slots.Length; i++) _videoViews[i].MediaPlayer = _slots[i].Player;
            }
            catch (Exception ex)
            {
                if (_closing) return;
                _diagnostics.Error(engineTrace, "initialize_engine", ex);
                _notice.Text = "Video engine unavailable. Make sure you extracted the complete Tullivo folder.";
                _notice.IsVisible = true;
            }
            if (_closing) return;
            if (_family != null)
            {
                _loadingEngine = false;
                if (_waitingVideo) _ = ChangeVideo(_items[_index].Path, _version, _currentTrace);
                else PrepareNextVideo();
                return;
            }
            var folderArg = args.FirstOrDefault(a => !a.StartsWith("--") && Directory.Exists(a));
            if (args.Contains("--analysis-ui-check")) await CheckAnalysisUiAsync(folderArg);
            else if (args.Contains("--warm-check")) await CheckWarmAsync(folderArg);
            else if (args.Contains("--ui-check")) await CheckUiAsync();
            else if (args.Contains("--demo")) await CreateDemoAsync();
            else if (folderArg is not null) await LoadFolder(folderArg);
        };
    }

    private static TextBlock Label(string text, double size = 13) => new()
        { Text = text, FontSize = size, VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.Wrap };
    private static StackPanel Row(params Control[] controls)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 9, VerticalAlignment = VerticalAlignment.Center };
        foreach (var control in controls) row.Children.Add(control);
        return row;
    }
    private static Button Button(string text, Action action)
    {
        var button = new Button { Content = text, Padding = new Thickness(10, 7) };
        button.Click += (_, _) => action();
        return button;
    }
    private static void Add(Grid grid, Control control, int row) { Grid.SetRow(control, row); grid.Children.Add(control); }

    private async Task ChooseFolder()
    {
        var chosen = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions { Title = "Choose SD card or media folder", AllowMultiple = false });
        var path = chosen.FirstOrDefault()?.TryGetLocalPath();
        if (path is not null) await LoadFolder(path);
    }

    private async Task LoadFolder(string root)
    {
        StopDiscardHold();
        await StopAnalysis();
        _analysisFilterIndices = null;
        var trace = _diagnostics.Begin("open_folder");
        var scanStart = Stopwatch.GetTimestamp();
        int loadVersion = ++_loadVersion;
        _scan?.Cancel(); _scan = new(); var token = _scan.Token;
        _open.IsEnabled = false;
        _notice.Text = "Scanning filenames… No images are copied before review starts.";
        try
        {
            var items = await Task.Run(() => MediaScanner.Scan(root, token));
            _diagnostics.Duration(trace, "scan", scanStart);
            _diagnostics.Detail(trace, "media_count", items.Count.ToString(CultureInfo.InvariantCulture));
            if (_closing || loadVersion != _loadVersion) return;
            await SaveSession();
            ++_version; _waitingPhoto = _waitingVideo = false;
            await ChangeVideo(null, _version);
            _image.Source = null; _lease?.Dispose(); _lease = null; _full?.Dispose(); _full = null;
            _cache?.Dispose(); _videoCache?.Dispose(); _videoCache = null;
            _items = items; _root = root; _cardVolume = SessionStore.CardKey(root); _index = -1; _undo.Clear(); ++_sourceSession;
            _keepCount = _discardCount = _hits = _misses = _superseded = 0;
            PrepareCaches();
            var start = 0;
            string? restoreError = null;
            try
            {
                var session = await Task.Run(() => SessionStore.Read(root));
                if (session is not null)
                {
                    session.Restore(items);
                    start = Math.Max(0, items.FindIndex(x => x.RelativePath == session.Current));
                }
            }
            catch (Exception ex) { restoreError = "Could not restore previous decisions: " + ex.Message; }
            _keepCount = items.Count(x => x.Decision == Decision.Keep); _discardCount = items.Count(x => x.Decision == Decision.Discard);
            RecountTags(); RefreshTags();
            _folder.Text = root;
            _date.Text = "";
            _notice.Text = restoreError ?? $"{items.Count:N0} files · filename order · originals untouched · decisions autosaved locally";
            if (items.Count > 0) Show(start);
            else { _video.IsVisible = false; _message.IsVisible = true; _message.Text = "No supported photos or videos found.\nTry JPG, PNG, WebP, BMP, MP4, MOV or AVI."; _title.Text = "Empty folder"; }
            await LoadAnalysis(root, items);
        }
        catch (OperationCanceledException) { _diagnostics.Stamp(trace, "cancelled"); }
        catch (Exception ex) { _diagnostics.Error(trace, "open_folder", ex); _notice.Text = "Could not open folder: " + ex.Message; }
        finally { if (loadVersion == _loadVersion) _open.IsEnabled = true; }
    }

    private void PrepareCaches()
    {
        var cache = _cache = new PreviewCache(_items, _family?.LowMemory == true ? 1440 : 1920);
        cache.Ready += i => Dispatcher.UIThread.Post(() =>
        {
            if (!_closing && ReferenceEquals(_cache, cache) && i == _index && _waitingPhoto) DisplayPhoto(false);
        });
        if (_family?.InLibrary == true || !_items.Any(x => x.IsVideo)) return;
        try
        {
            var videos = _videoCache = new VideoCache(_items, _diagnostics, _sourceSession);
            videos.AvailabilityChanged += () => Dispatcher.UIThread.Post(() =>
            {
                if (!_closing && ReferenceEquals(_videoCache, videos)) PrepareNextVideo();
            }, DispatcherPriority.Background);
        }
        catch (Exception ex) { _videoCache = null; _notice.Text = "Local video cache unavailable: " + ex.Message; }
    }

    private void Replan()
    {
        if (_index < 0 || _closing) return;
        _cache?.Plan(_index, _direction, (int)(_ahead.SelectedItem ?? 48), 12, (int)(_budget.SelectedItem ?? 512), _analysisFilterIndices);
        _videoCache?.Plan(_index, _direction, _stage.IsChecked == true, _analysisFilterIndices);
        PrepareNextVideo();
    }

    private void Navigate(int delta)
    {
        if (_items.Count == 0 || _closing) return;
        var target = FilteredTarget(delta);
        if (target != _index) Show(target);
    }

    private void Show(int index)
    {
        CommitTypedTag();
        PauseAnalysisForReview();
        if (!_autoDiscardAdvancing) StopDiscardHold();
        _diagnostics.Stamp(_currentTrace, _waitingPhoto || _waitingVideo ? "superseded_while_loading" : "navigated_away");
        var oldSeek = _activeSlot is null ? 0 : Interlocked.Exchange(ref _activeSlot.PendingSeek, 0);
        _diagnostics.Stamp(oldSeek, "superseded_by_navigation");
        if (_waitingPhoto || _waitingVideo) _superseded++;
        _direction = index >= _index ? 1 : -1;
        _index = index; ++_version; _videoIssuedVersion = -1; _started = Stopwatch.GetTimestamp();
        _currentTrace = BeginAction("navigate", _started);
        _waitingPhoto = _waitingVideo = false; _zoom = false;
        _image.Source = null; _lease?.Dispose(); _lease = null; _full?.Dispose(); _full = null;
        _scroll.Offset = default; SizeImage();
        var item = _items[index];
        _title.Text = $"{index + 1:N0} / {_items.Count:N0}   {item.RelativePath}";
        ToolTip.SetTip(_title, item.RelativePath);
        _date.Text = $"Modified {item.ModifiedUtc.ToLocalTime():dd MMM yyyy HH:mm:ss}";
        UpdateDecision();
        if (_family != null) DisplayFamilyDetails();
        else { RefreshTags(); RefreshAnalysis(); }
        foreach (var view in _videoViews) view.IsVisible = false;
        _scroll.IsVisible = !item.IsVideo;
        _message.IsVisible = true;
        _message.Text = item.IsVideo ? "Opening video…" : "Preparing photo…";
        _seek.IsEnabled = item.IsVideo;
        _time.Text = item.IsVideo ? "Opening…" : "";
        if (item.IsVideo)
        {
            _waitingVideo = true;
            var local = _videoCache?.GetLocal(index);
            _videoSource = local is null ? "SD / source" : "local video cache";
            _diagnostics.Detail(_currentTrace, "source", local is null ? "source_file" : "local_video_cache");
            _diagnostics.Detail(_currentTrace, "file_caching_ms", "300");
            if (!_loadingEngine) _ = ChangeVideo(local ?? item.Path, _version, _currentTrace);
        }
        else
        {
            _ = ChangeVideo(null, _version, _currentTrace);
            _waitingPhoto = true;
            DisplayPhoto(true);
        }
        var planStart = Stopwatch.GetTimestamp();
        Replan();
        _diagnostics.Duration(_currentTrace, "replan", planStart);
        QueueSave();
    }

    private void DisplayPhoto(bool initial)
    {
        if (_index < 0 || _items[_index].IsVideo) return;
        var lease = _cache?.Acquire(_index);
        if (initial) { if (lease is null) _misses++; else _hits++; }
        if (initial) _diagnostics.Detail(_currentTrace, "source", lease is null ? "photo_cache_miss" : "photo_ram_hit");
        if (lease is null)
        {
            var error = _cache?.Error(_index);
            if (error is not null)
            {
                _diagnostics.Stamp(_currentTrace, "photo_decode_error");
                _message.Text = MediaFailure(error);
                _waitingPhoto = false;
            }
            return;
        }
        _lease?.Dispose(); _lease = lease;
        _image.Source = lease.Bitmap; _message.IsVisible = false; _waitingPhoto = false;
        _diagnostics.Stamp(_currentTrace, "photo_assigned");
        RecordTiming(initial ? "RAM hit" : "decoded on demand", "photo");
    }

    private string MediaFailure(string reason)
    {
        if (_family != null && !File.Exists(_items[_index].Path))
            return _family.InLibrary
                ? "This file is missing.\nReconnect your drive or import it again from the card.\nUse the arrows to keep browsing."
                : "The original is unavailable.\nReconnect your card and open it again.";
        return _family != null ? "Couldn’t open this file.\nUse the arrows to keep browsing." : reason + "\nUse the arrow keys to continue.";
    }

    private async Task ChangeVideo(string? path, int version, long trace = 0)
    {
        if (_closing || version != _version) return;
        var previous = _activeSlot;
        // Audio is silenced immediately; decoder teardown runs independently of the new slot.
        if (previous is not null) previous.Player.Mute = true;
        if (path is null)
        {
            foreach (var view in _videoViews) view.IsVisible = false;
            _activeSlot = null;
            // A photo doesn't retire a prepared video. Only a folder switch
            // invalidates both slots and their source indices.
            if (trace == 0) await Task.WhenAll(_slots.Select(s => s.Stop()));
            else if (previous != null) await previous.Stop();
            return;
        }
        if (_slots.Length == 0)
        {
            _message.Text = "Video engine could not start. Photos still work."; _waitingVideo = false;
            return;
        }
        var slot = _slots.FirstOrDefault(s => s != previous && s.Index == _index && s.Loading is not null)
                   ?? _slots.First(s => s != previous);
        bool prepared = slot.Index == _index && slot.Ready;
        bool preparing = slot.Index == _index && slot.Loading is not null && (!slot.Loading.IsCompleted || slot.Ready);
        _activeSlot = slot;
        if (previous is not null && previous != slot) _ = previous.Stop();
        try
        {
            Task<bool> load;
            if (preparing) load = slot.Loading!;
            else
            {
                var lease = _videoCache?.Acquire(_index);
                load = slot.Load(_index, lease?.Path ?? _items[_index].Path, lease,
                    lease is null ? "source_file" : "local_video_cache", trace);
            }
            _diagnostics.Detail(trace, "player_path", prepared ? "prepared_hit" : preparing ? "preparation_in_progress" : "cold_player");
            _diagnostics.Detail(trace, "source", slot.Source);
            if (preparing) _diagnostics.Detail(trace, "preparation_action_id", slot.PreparationTrace.ToString(CultureInfo.InvariantCulture));
            var ready = await load;
            if (_closing || version != _version || _activeSlot != slot) return;
            if (!ready) throw new IOException("Video could not prepare. Try navigating away and back, or another file.");
            _diagnostics.Stamp(trace, "output_available");
            if (!await slot.Resume(trace, PlaybackRate, _muted) || _closing || version != _version || _activeSlot != slot) return;
            _video.IsVisible = true;
            _diagnostics.Stamp(trace, "surface_presented");
            _videoIssuedVersion = version;
            _waitingVideo = false; _message.IsVisible = false;
            _videoSource = prepared ? "prepared video" : preparing ? "waited for preparation" : "cold video";
            RecordTiming(_videoSource, "video");
            PrepareNextVideo();
        }
        catch (Exception ex)
        {
            _diagnostics.Error(trace, "change_video", ex);
            if (version == _version) { _message.Text = MediaFailure(ex.Message); _waitingVideo = false; }
        }
    }

    private void PrepareNextVideo()
    {
        if (_closing || !_open.IsEnabled || _index < 0 || _slots.Length == 0) return;
        var spare = _activeSlot is null ? _slots.FirstOrDefault(s => s.Index >= 0) ?? _slots[0] :
            _slots.First(s => s != _activeSlot);
        if (_prepare.IsChecked != true)
        {
            if (spare.Index >= 0) _ = spare.Stop();
            return;
        }
        // Current playback takes priority over background decoding.
        if (_activeSlot is not null && !_activeSlot.Ready) return;
        int next = -1;
        foreach (int i in ReviewSequence.Neighbors(_index, _direction, 100, _analysisFilterIndices))
        {
            if (i < 0 || i >= _items.Count) break;
            if (_items[i].IsVideo) { next = i; break; }
        }
        if (spare.Index == next) return;
        if (next < 0) { if (spare.Index >= 0) _ = spare.Stop(); return; }
        var lease = _videoCache?.Acquire(next);
        // Wait for staging when enabled instead of reading a source twice concurrently.
        if (_stage.IsChecked == true && lease is null && _videoCache?.Pending(next) == true) return;
        var trace = _diagnostics.Begin("video_prepare", DiagnosticMedia.From(_items[next], _sourceSession, next), background: true);
        _diagnostics.Detail(trace, "source", lease is null ? "source_file" : "local_video_cache");
        _ = spare.Load(next, lease?.Path ?? _items[next].Path, lease,
            lease is null ? "source_file" : "local_video_cache", trace);
    }

    private void RecordTiming(string source, string type)
    {
        var ms = Stopwatch.GetElapsedTime(_started).TotalMilliseconds;
        _timing.Text = $"{source}: {ms:F1} ms to {(type == "photo" ? "image assignment" : "prepared surface selection (not screen latency)")} · hits {_hits} / misses {_misses} · skipped while loading {_superseded}";
        if (_measurements.Count < 50_000)
            _measurements.Add($"{DateTime.UtcNow:O},{_index + 1},{type},{source},{ms.ToString("F2", CultureInfo.InvariantCulture)},\"{_items[_index].RelativePath.Replace("\"", "\"\"")}\"");
    }

    private void RefreshStats()
    {
        if (_closing) return;
        PrepareNextVideo();
        if (_family != null) UpdatePlayerButtons();
        if (_family == null && _cache is not null)
        {
            var stats = _cache.Stats;
            var spare = _slots.FirstOrDefault(s => s != _activeSlot);
            var preparation = _prepare.IsChecked != true ? "off" : spare?.Ready == true ? "next ready" : spare?.Loading?.IsCompleted == false ? "preparing next" : "waiting";
            _stats.Text = $"Photos: {stats.Ready}/{stats.Wanted} ready · {stats.Working} decoding · {stats.Bytes / 1048576d:F0} MiB decoded cache · {stats.Errors} errors   |   Keep {_keepCount} · Discard {_discardCount} · Unreviewed {_items.Count - _keepCount - _discardCount}\nVideos: {_videoCache?.Bytes / 1048576d:F0} MiB staged · {preparation} · {_videoCache?.Status ?? "cache unavailable"}   |   Log {_diagnostics.Count}/100 · {_diagnostics.Health}";
        }
        if (_player is null || _items.ElementAtOrDefault(_index)?.IsVideo != true || _videoIssuedVersion != _version) return;
        if (_player.IsPlaying)
        {
            _diagnostics.Stamp(_currentTrace, "poll_detected_playing");
        }
        if (_player.State == VLCState.Error)
        {
            _diagnostics.Stamp(_currentTrace, "poll_detected_error");
            if (!_message.IsVisible) _message.Text = MediaFailure("VLC could not decode this video.");
            _message.IsVisible = true; _waitingVideo = false;
        }
        if (!_seeking && _player.Length > 0) _seek.Value = (double)_player.Time / _player.Length * 1000;
        _time.Text = $"{FormatTime(_player.Time)} / {FormatTime(_player.Length)}";
    }

    private static string FormatTime(long ms) => TimeSpan.FromMilliseconds(Math.Max(0, ms)).ToString(@"mm\:ss");
    private void TogglePlay()
    {
        PauseAnalysisForReview();
        if (_items.ElementAtOrDefault(_index)?.IsVideo != true || _player is null || _videoIssuedVersion != _version) return;
        if (_player.State is VLCState.Ended or VLCState.Stopped) Show(_index);
        else
        {
            var trace = BeginAction("toggle_play_pause");
            var start = Stopwatch.GetTimestamp();
            _player.Pause();
            _diagnostics.Duration(trace, "pause_api_call", start);
        }
    }
    private void Seek(int seconds)
    {
        if (_items.ElementAtOrDefault(_index)?.IsVideo == true && _player is not null)
            SeekTo(Math.Clamp(_player.Time + seconds * 1000L, 0, Math.Max(0, _player.Length)), $"keyboard_{seconds}s");
    }

    private void SeekTo(long target, string input)
    {
        PauseAnalysisForReview();
        if (_player is null || _videoIssuedVersion != _version) return;
        var trace = BeginAction("seek");
        _diagnostics.Detail(trace, "input", input);
        _diagnostics.Detail(trace, "playback_action_id", (_activeSlot?.Trace ?? 0).ToString(CultureInfo.InvariantCulture));
        _diagnostics.Detail(trace, "from_media_ms", _player.Time.ToString(CultureInfo.InvariantCulture));
        _diagnostics.Detail(trace, "target_media_ms", target.ToString(CultureInfo.InvariantCulture));
        var old = Interlocked.Exchange(ref _activeSlot!.PendingSeek, trace);
        _diagnostics.Stamp(old, "superseded_by_seek");
        var start = Stopwatch.GetTimestamp();
        _player.Time = target;
        _diagnostics.Duration(trace, "seek_api_call", start);
        _diagnostics.Stamp(trace, "seek_api_returned");
    }

    private long BeginAction(string action, long started = 0)
    {
        var item = _items.ElementAtOrDefault(_index);
        var photo = _cache?.Stats;
        return _diagnostics.Begin(action, item is null ? null : DiagnosticMedia.From(item, _sourceSession, _index),
            new DiagnosticContext((int)(_ahead.SelectedItem ?? 48), (int)(_budget.SelectedItem ?? 512),
                _stage.IsChecked == true, photo?.Bytes ?? 0, photo?.Working ?? 0,
                _videoCache?.Bytes ?? 0, _videoCache?.IsCopying ?? false, _prepare.IsChecked == true), started);
    }

    private void Mark(Decision value)
    {
        if (_index < 0 || _closing || _family?.InLibrary == true) return;
        var item = _items[_index];
        var trace = BeginAction("decision");
        _diagnostics.Detail(trace, "decision", value.ToString());
        _undo.Push((_index, item.Decision)); SetDecision(item, value); UpdateDecision(); QueueSave();
        if (_advance.IsChecked == true && value != Decision.Unreviewed) Navigate(1);
    }
    private void SetDecision(MediaItem item, Decision value)
    {
        if (item.Decision == Decision.Keep) _keepCount--; if (item.Decision == Decision.Discard) _discardCount--;
        item.Decision = value;
        if (value == Decision.Keep) _keepCount++; if (value == Decision.Discard) _discardCount++;
    }
    private void UpdateDecision()
    {
        if (_index < 0) return;
        _state.Text = _items[_index].Decision.ToString();
        _state.Foreground = _items[_index].Decision switch { Decision.Keep => Brushes.LightGreen, Decision.Discard => Brushes.Salmon, _ => Brushes.LightGray };
        if (_family != null) UpdateChoices();
    }
    private void Undo()
    {
        if (!_undo.TryPop(out var undo)) return;
        BeginAction("undo_decision");
        SetDecision(_items[undo.Index], undo.Before); Show(undo.Index);
    }

    private async void ToggleZoom()
    {
        if (_index < 0 || _items[_index].IsVideo || _lease is null || _zoomLoading) return;
        if (_zoom)
        {
            _zoom = false; _image.Source = _lease.Bitmap; _full?.Dispose(); _full = null; SizeImage(); return;
        }
        int version = _version;
        var path = _items[_index].Path;
        _zoomLoading = true;
        _notice.Text = "Loading original detail…";
        try
        {
            var full = await Task.Run(() => PreviewDecoder.Decode(path, 0));
            if (version != _version || _closing || _zoom) { full.Dispose(); return; }
            _full = full; _zoom = true; _image.Source = full; SizeImage();
            _notice.Text = "Full detail: scroll to pan; Shift+wheel for horizontal scrolling. Z returns to fit.";
        }
        catch (Exception ex) { if (version == _version) _notice.Text = ex.Message; }
        finally { _zoomLoading = false; }
    }
    private void SizeImage()
    {
        _scroll.HorizontalScrollBarVisibility = _zoom ? ScrollBarVisibility.Auto : ScrollBarVisibility.Disabled;
        _scroll.VerticalScrollBarVisibility = _zoom ? ScrollBarVisibility.Auto : ScrollBarVisibility.Disabled;
        _image.Width = _zoom && _full is not null ? _full.PixelSize.Width / RenderScaling : Math.Max(1, _viewer.Bounds.Width);
        _image.Height = _zoom && _full is not null ? _full.PixelSize.Height / RenderScaling : Math.Max(1, _viewer.Bounds.Height);
    }

    private bool ReviewShortcutsAvailable => FocusManager?.GetFocusedElement() is not TextBox
        && !_ahead.IsDropDownOpen && !_budget.IsDropDownOpen && !_speed.IsDropDownOpen && !_analysisFilter.IsDropDownOpen;

    private void OnKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key != Key.D) StopDiscardHold();
        // A modifier becomes a standalone shortcut only if no other key was used.
        if (e.Key != Key.LeftShift) _leftShiftTap = false;
        if (_closing) return;
        // Typing an annotation must not invoke keep/discard, navigation or speed shortcuts.
        if (FocusManager?.GetFocusedElement() is TextBox)
        {
            if (e.Key is Key.Enter or Key.Escape)
            {
                if (_family == null) _open.Focus();
                else
                {
                    if (e.Key == Key.Enter && FocusManager.GetFocusedElement() == _newTag) AddCustomTag();
                    if (e.Key == Key.Escape && _newTag != null && FocusManager.GetFocusedElement() == _newTag) _newTag.Text = "";
                    _viewer.Focus();
                }
                _shortcutKeys.Add(e.Key); e.Handled = true;
            }
            return;
        }
        bool first = _down.Add(e.Key);
        if (first) _shortcutKeys.Remove(e.Key);
        if (e.Key == Key.LeftShift)
        {
            if (first) _leftShiftTap = ReviewShortcutsAvailable && _down.Count == 1
                && (e.KeyModifiers & ~KeyModifiers.Shift) == KeyModifiers.None;
            return;
        }
        bool shift = e.KeyModifiers.HasFlag(KeyModifiers.Shift);
        bool ctrl = e.KeyModifiers.HasFlag(KeyModifiers.Control);
        // Leave dropdown navigation to the dropdown while it is open.
        if (!ReviewShortcutsAvailable) return;
        switch (e.Key)
        {
            case Key.D1 or Key.NumPad1 when ctrl: _speed.SelectedIndex = 1; break;
            case Key.D2 or Key.NumPad2 when ctrl: _speed.SelectedIndex = 3; break;
            case Key.D3 or Key.NumPad3 when ctrl: _speed.SelectedIndex = 4; break;
            case Key.D4 or Key.NumPad4 when ctrl: _speed.SelectedIndex = 5; break;
            case Key.D5 or Key.NumPad5 when ctrl: _speed.SelectedIndex = 6; break;
            case Key.D6 or Key.NumPad6 when ctrl: _speed.SelectedIndex = 7; break;
            case Key.D7 or Key.NumPad7 when ctrl: _speed.SelectedIndex = 8; break;
            case Key.D8 or Key.NumPad8 when ctrl: _speed.SelectedIndex = 9; break;
            case Key.Right: if (ctrl) Seek(2); else if (shift) Seek(5); else Navigate(1); break;
            case Key.Left: if (ctrl) Seek(-2); else if (shift) Seek(-5); else Navigate(-1); break;
            case Key.PageDown: Navigate(10); break;
            case Key.PageUp: Navigate(-10); break;
            case Key.Home: if (_items.Count > 0) Show(_analysisFilterIndices is null ? 0 : _analysisFilterIndices.DefaultIfEmpty(_index).Min()); break;
            case Key.End: if (_items.Count > 0) Show(_analysisFilterIndices is null ? _items.Count - 1 : _analysisFilterIndices.DefaultIfEmpty(_index).Max()); break;
            case Key.S: if (first) Mark(Decision.Keep); break;
            case Key.D when _family?.InLibrary != true: if (first) StartDiscardHold(); break;
            case Key.U: if (first) Mark(Decision.Unreviewed); break;
            case Key.Z: if (first) { if (ctrl) Undo(); else ToggleZoom(); } break;
            case Key.Space: if (first) TogglePlay(); break;
            case Key.F: if (first) ToggleFullScreen(); break;
            case Key.H when _family != null: if (first) ToggleFavourite(); break;
            case Key.M when _family != null: if (first) ToggleMute(); break;
            case Key.C when ctrl && _family?.InLibrary == true: if (first) _ = CopyFile(); break;
            case Key.Escape:
                if (WindowState == WindowState.FullScreen) ToggleFullScreen();
                else if (_family != null && first) Close();
                else if (_family == null) WindowState = WindowState.Normal;
                break;
            case Key.F12: CaptureDiagnostic(); break;
            case Key.I: if (first) _ = InspectAnalysis(); break;
            default: return;
        }
        _shortcutKeys.Add(e.Key);
        e.Handled = true;
    }

    private void CaptureDiagnostic()
    {
        try
        {
            Directory.CreateDirectory(AppFiles.Root);
            using var bitmap = new RenderTargetBitmap(new PixelSize((int)Bounds.Width, (int)Bounds.Height), new Vector(96, 96));
            bitmap.Render(this);
            bitmap.Save(Path.Combine(AppFiles.Root, "viewer-diagnostic.png"));
            File.WriteAllText(Path.Combine(AppFiles.Root, "viewer-diagnostic.txt"), $"{_title.Text}\n{_stats.Text}\n{_timing.Text}\nVideo state: {_player?.State}; time: {_player?.Time}; source: {_videoSource}");
            _notice.Text = "Diagnostic saved locally. Native video surface is not included in the PNG.";
        }
        catch (Exception ex) { _notice.Text = "Diagnostic capture failed: " + ex.Message; }
    }

    private void QueueSave() { _saveTimer.Stop(); _saveTimer.Start(); }
    private async Task SaveSession()
    {
        if (_family?.InLibrary == true) { await SaveLibraryChanges(); return; }
        if (_root is null || _index < 0) return;
        var snapshot = ReviewSession.Snapshot(_root, _items[_index].RelativePath, _family?.AllOnCard ?? _items)
            with { Volume = _cardVolume };
        await _saveGate.WaitAsync();
        try { await Task.Run(() => SessionStore.Write(snapshot)); SavedChanges(); }
        catch (Exception ex) { SavingProblem(ex); }
        finally { _saveGate.Release(); }
    }

    private async void ExportDecisions()
    {
        if (_root is null) return;
        var file = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions { Title = "Export review decisions", SuggestedFileName = "tullivo-decisions.json", DefaultExtension = "json" });
        if (file is null) return;
        try
        {
            var data = JsonSerializer.Serialize(new { Source = _root, ExportedUtc = DateTime.UtcNow, Files = _items.Select(x => new { x.RelativePath, x.Length, x.ModifiedUtc, Decision = x.Decision.ToString() }) }, new JsonSerializerOptions { WriteIndented = true });
            await using var stream = await file.OpenWriteAsync(); stream.SetLength(0);
            await using var writer = new StreamWriter(stream); await writer.WriteAsync(data);
            _notice.Text = "Decisions exported. No source media was changed.";
        }
        catch (Exception ex) { _notice.Text = "Export failed: " + ex.Message; }
    }
    private async void ExportTimings()
    {
        var file = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions { Title = "Export switch timings", SuggestedFileName = "tullivo-timings.csv", DefaultExtension = "csv" });
        if (file is null) return;
        try
        {
            var text = string.Join(Environment.NewLine, _measurements);
            await using var stream = await file.OpenWriteAsync(); stream.SetLength(0);
            await using var writer = new StreamWriter(stream); await writer.WriteAsync(text);
            _notice.Text = "Timings exported. Photos end at image assignment; videos end at selecting a prepared native surface. Neither measures physical display latency.";
        }
        catch (Exception ex) { _notice.Text = "Export failed: " + ex.Message; }
    }

    private async void ExportDiagnostics()
    {
        var file = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
            { Title = "Export recent diagnostics", SuggestedFileName = "tullivo-diagnostics.json", DefaultExtension = "json" });
        if (file is null) return;
        try
        {
            var json = await Task.Run(_diagnostics.ToJson);
            await using var stream = await file.OpenWriteAsync(); stream.SetLength(0);
            await using var writer = new StreamWriter(stream); await writer.WriteAsync(json);
            _notice.Text = "Diagnostics exported: timings and anonymous media IDs only; no images, video content or source paths.";
        }
        catch (Exception ex) { _notice.Text = "Diagnostics export failed: " + ex.Message; }
    }
    private async void CreateDemo() => await CreateDemoAsync();
    private async Task CreateDemoAsync()
    {
        _notice.Text = "Generating numbered demonstration images and video…";
        try { var folder = await Task.Run(() => DemoMedia.Create()); await LoadFolder(folder); }
        catch (Exception ex) { _notice.Text = "Demo generation failed: " + ex.Message; }
    }

}
