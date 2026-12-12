using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using static Tullivo.Prototype.Ui;

namespace Tullivo.Prototype;

internal sealed partial class FamilyWindow
{
    private LibraryQuery _query = new();
    private List<LibraryEntry> _matches = [];
    private readonly HashSet<string> _selected = [];
    private bool _selectMode;
    private int _page;
    private int _perPage = 8;
    private int _columns = 4;
    private int _rows = 2;
    private readonly List<Bitmap> _pageImages = [];
    private sealed record GalleryTile(LibraryEntry Item, Button Open, Button Heart, Image Image, TextBlock Status);
    private readonly List<GalleryTile> _tiles = [];
    private CancellationTokenSource? _pageToken;
    private Task _thumbTask = Task.CompletedTask;
    private DispatcherTimer? _searchTimer;
    private DispatcherTimer? _resizeTimer;
    private TextBox? _search;
    private TextBlock? _countText;
    private Grid? _gallery;
    private ContentControl? _pageBody;
    private ContentControl? _footer;
    private ContentControl? _selectionBar;
    private ContentControl? _quickFilters;
    private Button? _filterButton;
    private Button? _reset;
    private Button? _selectButton;
    private ComboBox? _type;
    private bool _suppressChange;
    private bool _lastImport;
    private int _wheelMovement;
    private bool HasFilters => _query.Search.Length > 0 || _query.Type != MediaFilter.All || _query.Tag != null ||
        _query.From != null || _query.To != null || _query.Selection != null;
    private int PageCount => Math.Max(1, (_matches.Count + _perPage - 1) / _perPage);
    private static readonly string[] TypeNames = ["All files", "Photos", "Videos", "Favourites", "Untagged"];
    private static readonly string[] SortNames = ["Newest first", "Oldest first", "Recently imported", "File name"];

    private void ResetGallery()
    {
        _query = new();
        _matches = [];
        _page = 0;
        _lastImport = false;
        _selected.Clear();
        _selectMode = false;
    }

    private void StopGallery()
    {
        _searchTimer?.Stop(); _resizeTimer?.Stop();
        _searchTimer = _resizeTimer = null;
        _search = null;
        _pageBody = _footer = _selectionBar = _quickFilters = null;
        _gallery = null;
        StopThumbnails();
    }

    private void StopThumbnails()
    {
        _pageToken?.Cancel(); _pageToken?.Dispose(); _pageToken = null;
        foreach (var tile in _tiles) tile.Image.Source = null;
        _tiles.Clear();
        foreach (var image in _pageImages) image.Dispose();
        _pageImages.Clear();
    }

    private static ComboBox Choices(string name, string[] values, int index)
    {
        return Named(new ComboBox
        {
            ItemsSource = values, SelectedIndex = index,
            HorizontalAlignment = HorizontalAlignment.Stretch, VerticalAlignment = VerticalAlignment.Center,
            CornerRadius = new CornerRadius(8), MinHeight = 42, FontSize = 15,
            Foreground = Ink, Background = White, BorderBrush = Line
        }, name);
    }

    private void OpenGallery(IReadOnlySet<string>? subset = null)
    {
        if (Busy) return;
        SetPage(true);
        if (subset != null)
        {
            ResetGallery();
            _query = new(Selection: subset);
        }
        if (_entries.Count == 0)
        {
            var missing = _settings.Folder != null && _library == null;
            var panel = Panel(Stack(13,
                Glyph(missing ? "alert" : "gallery", Pine, 38),
                Heading(missing ? "Reconnect your library" : "Your library is ready for its first import", 26),
                Text(missing ? "Connect the drive that holds your library or choose the folder you moved it to." :
                    "Bring files in from a card or a folder. You’ll be able to see the pictures, play videos and search for wildlife here.", 16, Muted),
                Text(_settings.LibraryFolder(), 15, Ink, true),
                Wrap(8, missing ? Button("Try again", () => _ = UseFolder(_settings.LibraryFolder(), false), "refresh", Tone.Primary) :
                    Button("Import from card", OpenImport, "card", Tone.Primary),
                    Button("Choose library", () => _ = ChangeFolder(), "folder"))), 34);
            _body.Content = Scroll(Centre(panel, 670));
            return;
        }
        _countText = OneLine("", 15, Muted);
        _selectButton = Button(_selectMode ? "Done selecting" : "Select", ToggleSelection, "check-circle",
            _selectMode ? Tone.Selected : Tone.Secondary, true);
        var folder = Button("Open folder", () => TryShell(() => DesktopIntegration.OpenFolder(_settings.LibraryFolder())),
            "folder", Tone.Subtle, true);
        var heading = Row(15, Heading("My library", 29), _countText);
        var header = Columns("*,Auto", 12, heading, Row(6, _selectButton, folder));
        _search = Entry("Search animals, places, notes or file names", "Search library", 200);
        _search.Text = _query.Search;
        _search.InnerLeftContent = new Border { Child = Glyph("search", Muted, 18), Margin = new Thickness(12, 0, 0, 0) };
        _type = Choices("File type", TypeNames, (int)_query.Type);
        _filterButton = Button("Filters", () => _ = FiltersDialog(), "settings");
        _reset = Button("Clear", ClearFilters, "close", Tone.Subtle, true);
        var controls = Columns("*,151,Auto,Auto", 9, _search, _type, _filterButton, _reset);
        _selectionBar = new ContentControl { HorizontalContentAlignment = HorizontalAlignment.Stretch, IsVisible = false };
        _quickFilters = new ContentControl { HorizontalContentAlignment = HorizontalAlignment.Stretch };
        _pageBody = new ContentControl
        {
            HorizontalContentAlignment = HorizontalAlignment.Stretch, VerticalContentAlignment = VerticalAlignment.Stretch
        };
        _footer = new ContentControl { HorizontalContentAlignment = HorizontalAlignment.Stretch };
        _gallery = Rows("Auto,*,Auto", 12, Stack(10, header, controls, _quickFilters, _selectionBar), _pageBody, _footer);
        _pageBody.PointerWheelChanged += (_, e) =>
        {
            if (Busy || e.KeyModifiers != KeyModifiers.None) return;
            _wheelMovement += (int)Math.Round(e.Delta.Y * 120);
            if (Math.Abs(_wheelMovement) >= 120)
            {
                ChangePage(-Math.Sign(_wheelMovement));
                _wheelMovement = 0;
            }
            e.Handled = true;
        };
        _body.Content = _gallery;
        _searchTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(200) };
        _searchTimer.Tick += (_, _) => { _searchTimer?.Stop(); ReadSearch(); };
        _search.PropertyChanged += (sender, e) =>
        {
            if (e.Property != TextBox.TextProperty || !ReferenceEquals(_search, sender) ||
                _suppressChange || _search == null || _search.Text == _query.Search) return;
            _searchTimer?.Stop(); _searchTimer?.Start();
        };
        _search.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter)
            {
                _searchTimer?.Stop(); ReadSearch();
                if (_tiles.Count > 0) FocusTile(_page * _perPage);
                e.Handled = true;
            }
            else if (e.Key == Key.Escape) { ClearFilters(); e.Handled = true; }
        };
        _type.SelectionChanged += (_, _) =>
        {
            if (_suppressChange || _type == null || _type.SelectedIndex < 0) return;
            _query = _query with { Type = (MediaFilter)_type.SelectedIndex };
            ApplySearch(true);
        };
        ApplySearch(false);
    }

    private void ReadSearch()
    {
        if (_search is null) return;
        var value = _search.Text ?? "";
        if (_query.Search == value) return;
        _query = _query with { Search = value };
        ApplySearch(true);
    }

    private void ClearFilters()
    {
        _query = new();
        _lastImport = false;
        _suppressChange = true;
        if (_search != null) _search.Text = "";
        if (_type != null) _type.SelectedIndex = 0;
        _suppressChange = false;
        ApplySearch(true);
    }

    private void QuickFilters()
    {
        if (_quickFilters == null) return;
        _quickFilters.IsVisible = !_selectMode;
        if (_selectMode) return;
        bool favourite = _query.Type == MediaFilter.Favourites;
        var favourites = Button("Favourites", () =>
        {
            _type!.SelectedIndex = (int)(favourite ? MediaFilter.All : MediaFilter.Favourites);
        }, favourite ? "heart-on" : "heart", favourite ? Tone.Selected : Tone.Secondary, true);
        var latest = Button("Latest import", () =>
        {
            if (_lastImport)
            {
                _query = _query with { Selection = null };
                _lastImport = false;
            }
            else
            {
                var last = _entries.MaxBy(x => x.ImportedTicks)!.Batch;
                _query = _query with { Selection = _entries.Where(x => x.Batch == last).Select(x => x.Id).ToHashSet() };
                _lastImport = true;
            }
            ApplySearch(true);
        }, "import", _lastImport ? Tone.Selected : Tone.Secondary, true);
        var line = Row(7, favourites, latest);
        var popular = _entries.SelectMany(x => x.Tags).GroupBy(x => x, WildlifeTags.Comparer)
            .OrderByDescending(g => g.Count()).ThenBy(g => g.Key, WildlifeTags.Comparer)
            .Select(g => g.Key).Where(x => x.Length <= 20);
        var names = (_query.Tag != null ? new[] { _query.Tag }.Concat(popular) : popular)
            .Distinct(WildlifeTags.Comparer);
        double space = Math.Max(200, (Bounds.Width > 0 ? Bounds.Width : Width) - 395);
        foreach (var tag in names.Take(7))
        {
            bool on = WildlifeTags.Comparer.Equals(_query.Tag, tag);
            var pick = Button("", () =>
            {
                _query = _query with { Tag = on ? null : tag };
                ApplySearch(true);
            }, tone: on ? Tone.Selected : Tone.Subtle, small: true);
            pick.Content = OneLine(tag, 14, Pine, true);
            pick.MaxWidth = 162;
            Named(pick, $"Filter by {tag}"); ToolTip.SetTip(pick, tag);
            pick.Measure(Size.Infinity);
            space -= pick.DesiredSize.Width + 7;
            if (space < 0) break;
            line.Children.Add(pick);
        }
        line.ClipToBounds = true;
        _quickFilters.Content = line;
    }

    private void ApplySearch(bool reset)
    {
        if (_gallery == null) return;
        if (reset) _page = 0;
        _matches = _query.Apply(_entries);
        _countText!.Text = HasFilters ? $"{_matches.Count:N0} of {Count(_entries.Count, "file")}" : Count(_entries.Count, "file");
        _reset!.IsVisible = HasFilters || _query.Sort != LibrarySort.Newest;
        _selectButton!.IsEnabled = _matches.Count != 0 || _selectMode;
        var filter = _query.Tag != null || _query.From != null || _query.To != null || _query.Sort != LibrarySort.Newest;
        SetButton(_filterButton!, "Filters", "settings", filter ? Tone.Selected : Tone.Secondary);
        QuickFilters();
        LayoutPage();
        DisplayPage();
    }

    private void LayoutPage()
    {
        var width = Bounds.Width > 0 ? Bounds.Width : Width;
        var height = Bounds.Height > 0 ? Bounds.Height : Height;
        var first = _page * _perPage;
        _columns = Math.Clamp((int)((width - 40) / 240), 3, 6);
        var usable = height - (_selectMode ? 322 : 307) - (_notice.IsVisible ? 55 : 0);
        _rows = Math.Clamp((int)(usable / 180), 1, 4);
        _perPage = _rows * _columns;
        _page = first / _perPage;
    }

    private void ResizeGallery()
    {
        if (_gallery == null) return;
        if (_resizeTimer == null)
        {
            _resizeTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(180) };
            _resizeTimer.Tick += (_, _) =>
            {
                _resizeTimer?.Stop();
                if (_gallery == null || _dialogs > 0) return;
                var layout = (_columns, _rows);
                LayoutPage();
                QuickFilters();
                if (layout != (_columns, _rows)) DisplayPage();
            };
        }
        _resizeTimer.Stop(); _resizeTimer.Start();
    }

    private void ChangePage(int delta)
    {
        if (_pageBody == null || _page + delta < 0 || _page + delta >= PageCount) return;
        var focused = _tiles.FindIndex(x => x.Open.IsFocused || x.Heart.IsFocused);
        _page += delta;
        DisplayPage();
        if (focused >= 0) FocusTile(_page * _perPage + Math.Min(focused, _tiles.Count - 1));
    }

    private void FocusTile(int index)
    {
        if (index < 0 || index >= _matches.Count || _pageBody == null) return;
        if (index / _perPage != _page)
        {
            _page = index / _perPage;
            DisplayPage();
        }
        var target = _tiles[index % _perPage].Open;
        if (!target.Focus(NavigationMethod.Directional))
            Dispatcher.UIThread.Post(() =>
            {
                if (!Busy && _tiles.Any(x => x.Open == target)) target.Focus(NavigationMethod.Directional);
            }, DispatcherPriority.Loaded);
    }

    private void TileKeyDown(int index, KeyEventArgs e)
    {
        if (Busy || e.KeyModifiers != KeyModifiers.None) return;
        switch (e.Key)
        {
            case Key.Left: FocusTile(index - 1); break;
            case Key.Right: FocusTile(index + 1); break;
            case Key.Up: FocusTile(index - _columns); break;
            case Key.Down:
                if (index / _columns < (_matches.Count - 1) / _columns)
                    FocusTile(Math.Min(_matches.Count - 1, index + _columns));
                break;
            case Key.Home: FocusTile(0); break;
            case Key.End: FocusTile(_matches.Count - 1); break;
            case Key.H when !_selectMode: _ = SaveFavourite(_matches[index]); break;
            default: return;
        }
        e.Handled = true;
    }

    private string FilterLabel()
    {
        var parts = new List<string>();
        if (_query.Selection is not null) parts.Add(_lastImport ? "Latest import" : "This import");
        if (_query.Tag != null) parts.Add(_query.Tag);
        if (_query.From != null) parts.Add($"From {_query.From:d MMM yyyy}");
        if (_query.To != null) parts.Add($"To {_query.To:d MMM yyyy}");
        if (parts.Count == 0 || _query.Sort != LibrarySort.Newest) parts.Add(SortNames[(int)_query.Sort]);
        return string.Join("   ·   ", parts);
    }

    private void DisplayPage()
    {
        if (_pageBody == null) return;
        StopThumbnails();
        UpdateSelection();
        _page = Math.Clamp(_page, 0, PageCount - 1);
        var back = Button("Previous", () => ChangePage(-1), "left", Tone.Secondary, true);
        var next = Button("Next", () => ChangePage(1), "chevron", Tone.Secondary, true);
        back.IsEnabled = _page > 0; next.IsEnabled = _page + 1 < PageCount;
        var caption = OneLine(FilterLabel(), 14, Pine, true);
        ToolTip.SetTip(caption, FilterLabel());
        var number = Button($"Page {_page + 1:N0} of {PageCount:N0}", () => _ = GoToPage(), tone: Tone.Subtle, small: true);
        ToolTip.SetTip(number, "Jump to a page");
        var pager = Row(8, back, number, next);
        pager.IsVisible = PageCount > 1;
        var showAll = Button("Show all files", ClearFilters, "gallery", Tone.Selected, true);
        showAll.IsVisible = _query.Selection != null;
        _footer!.Content = Columns("*,Auto,Auto", 12, caption, showAll, pager);
        if (_matches.Count == 0)
        {
            var message = Stack(13, Heading("No matching photos or videos", 23),
                Text("Check the spelling or try a wider date range.", 16, Muted), Button("Clear all filters", ClearFilters, "close", Tone.Primary));
            _pageBody.Content = Centre(Panel(message, 22), 500);
            return;
        }

        var layout = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions(string.Join(",", Enumerable.Repeat("*", _columns))),
            RowDefinitions = new RowDefinitions(string.Join(",", Enumerable.Repeat("*", _rows))),
            RowSpacing = 15, ColumnSpacing = 15
        };
        int first = _page * _perPage;
        for (int i = 0; i < _perPage && first + i < _matches.Count; ++i)
        {
            var tile = CreateTile(_matches[first + i], first + i);
            Grid.SetRow(tile, i / _columns); Grid.SetColumn(tile, i % _columns);
            layout.Children.Add(tile);
        }
        _pageBody.Content = layout;
        var batch = _pageToken = new CancellationTokenSource();
        _thumbTask = FillTiles(_tiles.ToArray(), _settings.LibraryFolder(), batch.Token);
    }

    private async Task FillTiles(GalleryTile[] tiles, string root, CancellationToken token)
    {
        foreach (var tile in tiles)
        {
            if (token.IsCancellationRequested) return;
            Thumbnails.Result result;
            try { result = await Task.Run(() => _thumbs.GetAsync(root, tile.Item, token), token); }
            catch (OperationCanceledException) { return; }
            if (token.IsCancellationRequested) { result.Image?.Dispose(); return; }
            if (result.Warning != null)
            {
                tile.Status.Text = result.Warning;
                tile.Status.IsVisible = true;
                Named(tile.Open, $"{tile.Item.OriginalName}, {result.Warning}");
            }
            if (result.Image == null) continue;
            _pageImages.Add(result.Image);
            tile.Image.Source = result.Image;
        }
    }

    private Control CreateTile(LibraryEntry entry, int index)
    {
        var image = new Image { Stretch = Stretch.Uniform, ClipToBounds = true };
        var preview = new Grid { Background = Paint("#132320"), ClipToBounds = true };
        preview.Children.Add(Glyph(entry.IsVideo ? "film" : "photo", Muted, 29));
        preview.Children.Add(image);
        if (entry.IsVideo)
        {
            var video = Panel(Row(5, Glyph("play-on", White, 14), OneLine("Video", 13, White, true)), 0, Paint("#CA102D27"), false, 7);
            video.Padding = new Thickness(8, 4); video.Margin = new Thickness(9);
            video.VerticalAlignment = VerticalAlignment.Bottom;
            video.HorizontalAlignment = HorizontalAlignment.Left;
            preview.Children.Add(video);
        }
        var status = OneLine("", 14, White, true);
        status.IsVisible = false;
        status.Background = Amber;
        status.Padding = new Thickness(8, 4);
        status.Margin = new Thickness(9);
        status.HorizontalAlignment = HorizontalAlignment.Left;
        status.VerticalAlignment = VerticalAlignment.Top;
        preview.Children.Add(status);

        var text = OneLine(entry.Captured.ToString("d MMM yyyy  ·  HH:mm"), 15, Ink, true);
        var tags = OneLine(entry.Tags.Length > 0 ? string.Join("  ·  ", entry.Tags) : entry.OriginalName,
            14, entry.Tags.Length > 0 ? Pine : Muted);
        var details = new Border { Padding = new Thickness(12, 8, 47, 10), Child = Stack(1, text, tags) };
        var frame = Panel(Rows("*,Auto", 0, preview, details), 0, White, true, 11);
        var button = Named(new Button
        {
            Content = frame, Padding = new Thickness(0), BorderThickness = new Thickness(0), Background = White,
            CornerRadius = new CornerRadius(11), HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Stretch, VerticalAlignment = VerticalAlignment.Stretch,
            VerticalContentAlignment = VerticalAlignment.Stretch, Cursor = new Cursor(StandardCursorType.Hand),
            ClipToBounds = true
        }, $"{(_selectMode ? "Select" : "Open")} {entry.OriginalName}, {entry.Captured:d MMMM yyyy HH:mm}, {string.Join(", ", entry.Tags)}");
        void UpdateOutline()
        {
            bool selected = _selectMode && _selected.Contains(entry.Id);
            frame.BorderBrush = button.IsFocused || button.IsPointerOver || selected ? Pine : Line;
            frame.BorderThickness = new Thickness(selected ? 3 : button.IsFocused ? 2 : 1);
        }
        button.KeyDown += (_, e) => TileKeyDown(index, e);
        button.GotFocus += (_, _) => UpdateOutline();
        button.LostFocus += (_, _) => UpdateOutline();
        button.PointerEntered += (_, _) => UpdateOutline();
        button.PointerExited += (_, _) => UpdateOutline();
        button.Click += (_, _) =>
        {
            if (_selectMode) ToggleCapture(entry);
            else _ = ViewMatches(index);
        };
        var tip = $"{entry.OriginalName}\n{entry.Captured:dddd d MMMM yyyy, HH:mm:ss}" +
            (entry.Tags.Length > 0 ? "\n" + string.Join(", ", entry.Tags) : "") +
            (entry.Note.Length > 0 ? "\n" + entry.Note : "");
        ToolTip.SetTip(button, tip);
        var heart = IconButton("Favourite", () =>
        {
            if (_selectMode) ToggleCapture(entry);
            else _ = SaveFavourite(entry);
        }, "heart", Tone.Secondary);
        heart.HorizontalAlignment = HorizontalAlignment.Right;
        heart.VerticalAlignment = VerticalAlignment.Bottom; heart.CornerRadius = new CornerRadius(20);
        heart.Margin = new Thickness(5, 5, 7, 11);
        _tiles.Add(new(entry, button, heart, image, status));
        StyleHeart(heart, frame, entry);
        return new Grid { Children = { button, heart } };
    }

    private void StyleHeart(Button heart, Border border, LibraryEntry item)
    {
        var selected = _selectMode && _selected.Contains(item.Id);
        string name = _selectMode ? selected ? "Deselect" : "Select" : item.Favourite ? "Remove from favourites" : "Add to favourites";
        Named(heart, name + " " + item.OriginalName);
        ToolTip.SetTip(heart, name);
        SetButton(heart, "", _selectMode ? selected ? "check" : "circle" : item.Favourite ? "heart-on" : "heart",
            selected ? Tone.Primary : Tone.Secondary);
        if (!_selectMode && item.Favourite) heart.Content = Glyph("heart-on", Paint("#B63E3A"));
        border.BorderBrush = selected ? Pine : Line;
        border.BorderThickness = new Thickness(selected ? 3 : 1);
    }

    private async Task SaveFavourite(LibraryEntry item)
    {
        if (Busy || _library == null) return;
        var edit = item.Edited(item.Tags, !item.Favourite, item.Note);
        await Work(async _ =>
        {
            await Task.Run(() => _library.SaveEdits([edit]));
            item.Favourite = edit.Favourite;
        });
        if (_query.Type == MediaFilter.Favourites) ApplySearch(false);
        else foreach (var tile in _tiles.Where(x => x.Item.Id == item.Id))
            StyleHeart(tile.Heart, (Border)tile.Open.Content!, item);
    }
}
