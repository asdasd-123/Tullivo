using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using static Tullivo.Prototype.Ui;

namespace Tullivo.Prototype;

internal sealed partial class FamilyWindow
{
    private string? _source;
    private CameraCard? _sourceCard;
    private List<MediaItem> _items = [];
    private List<MediaItem>? _newItems;
    private List<MediaItem> Offered => _newItems ?? _items;
    private Dictionary<string, string>? _savedOnCard;
    private bool _canCompare;
    private int _resume;
    private int _scanWarnings;
    private string _batchTags = "";
    private bool _rememberCard;
    private string _cardName = "";
    private ImportReport? _report;
    private int _requested;
    private sealed record ImportPlan(MediaItem[] Items, IReadOnlyDictionary<string, ScanMatch>? Matches = null);
    private ImportPlan? _retry;
    private Button? _startImport;
    private Button? _chooseFirst;
    private TextBox? _tagBatch;
    private TextBox? _nameCard;
    private CheckBox? _remember;

    private void OpenImport()
    {
        if (Busy) return;
        SetPage(false);
        _startImport = _chooseFirst = null; _tagBatch = _nameCard = null; _remember = null;
        _chooseAutomatically = _importMatches = _everything = null;
        var page = _report != null ? ImportFinished(_report) : _source == null ? WaitingForCard() :
            _showResults && _scanReport != null ? DetectionResults(_scanReport) : ReadyToImport();
        // Scroll only if the work area or Windows text scaling needs the extra room.
        _body.Content = Scroll(Centre(page, 1000));
    }

    private Control WaitingForCard()
    {
        var choose = Button("Choose a folder", () => _ = PickSource(), "folder", Tone.Primary);
        choose.HorizontalAlignment = HorizontalAlignment.Left;
        var heading = Heading("Plug in your memory card", 33);
        heading.MaxWidth = 435; heading.HorizontalAlignment = HorizontalAlignment.Left;
        Control[] cards = _cards.Select(c => (Control)Button(CardTitle(c), () => _ = ScanSource(c.Source, c),
            "card", Tone.Selected)).ToArray();
        var intro = Stack(15,
            heading, Text("Pick your favourites, look for wildlife and people automatically, or copy everything.", 17, Muted),
            choose, Text("You can also choose a card or folder yourself.", 14, Muted));
        if (cards.Length > 0)
        {
            heading.Text = "Choose your card";
            intro.Children.Insert(2, Wrap(6, cards));
        }
        var left = new Border { Padding = new Thickness(32, 29), Child = intro, VerticalAlignment = VerticalAlignment.Center };
        var art = new Border { ClipToBounds = true, MinHeight = 268 };
        // Constrain the illustration to the height of its neighbour.
        art.Background = new ImageBrush(AppBrand.Landscape) { Stretch = Stretch.UniformToFill, AlignmentX = AlignmentX.Center };
        var hero = Panel(Columns("1.1*,*", 0, left, art), 0);
        var hint = _tray == null ?
            Button("Open automatically when I insert a card", () => _ = SettingsDialog(), "settings", Tone.Subtle, true) :
            Button("Watching for cards at sign-in", () => _ = SettingsDialog(), "check-circle", Tone.Subtle, true);
        var more = Button("Advanced review", () => _ = AdvancedReview(), "list", Tone.Subtle, true);
        more.HorizontalAlignment = HorizontalAlignment.Right;
        return Stack(18, hero, Destination(), Columns("*,Auto", 4, hint, more));
    }

    private string CardTitle(CameraCard card) => $"{card.Name(_settings)}  ({card.DriveLabel})";
    private string SourceName() => _sourceCard is not null ? CardTitle(_sourceCard) :
        Path.GetFileName(_source) is { Length: > 0 } name ? name : _source ?? "Card";

    private Control Destination()
    {
        var location = OneLine(_settings.LibraryFolder(), 16, Ink, true);
        ToolTip.SetTip(location, _settings.LibraryFolder());
        var title = _settings.Folder == null ? "Save to my library" : "My library folder";
        var change = Button("Change folder", () => _ = ChangeFolder(), tone: Tone.Secondary, small: true);
        var box = Panel(Columns("Auto,*,Auto", 17,
            Panel(Glyph("folder", Forest, 26), 13, Mist, false, 12),
            Stack(4, SmallTitle(title), location), change), 18);
        box.Padding = new Thickness(20, 15);
        return box;
    }

    private void ForgetSource()
    {
        _source = null; _sourceCard = null; _items = []; _resume = 0; _report = null;
        _scanReport = null; _showResults = false; _retry = null;
        _scanPhotos = _scanVideos = null;
        _newItems = null; _savedOnCard = null; _canCompare = false;
        _batchTags = _cardName = ""; _rememberCard = false; _scanWarnings = 0;
    }

    private async Task PickSource()
    {
        if (Busy) return;
        var folder = await PickFolder("Choose your memory card or a folder with photos and videos");
        if (folder == null) return;
        var selected = LibraryPaths.Normal(folder);
        var card = _cards.FirstOrDefault(x => new[] { x.Source, x.Root, Path.Combine(x.Root, "DCIM") }
            .Any(path => string.Equals(LibraryPaths.Normal(path), selected, StringComparison.OrdinalIgnoreCase)));
        await ScanSource(folder, card);
    }

    private async Task ScanSource(string folder, CameraCard? card, bool retry = false)
    {
        if (Busy) return;
        ClearNotice();
        SetPage(false);
        var oldTags = _batchTags;
        var oldName = _cardName;
        var remember = _rememberCard;
        ForgetSource();
        await Work(async token =>
        {
            var info = Text("Looking for photos and videos…", 16, Muted);
            var stop = Button("Stop", () => _job?.Cancel(), "close");
            _body.Content = Centre(Panel(Stack(15, Heading("Reading your card", 27), OneLine(folder, 16, Muted),
                new ProgressBar { IsIndeterminate = true, Height = 5 }, Columns("*,Auto", 12, info, stop)), 30), 650);
            var progress = new Progress<int>(n => { if (!token.IsCancellationRequested) info.Text = $"Found {Count(n, "file")} so far"; });
            string? issue = null;
            int warnings = 0;
            var (source, files, session) = await Task.Run(() =>
            {
                var list = MediaScanner.Scan(folder, token, ((IProgress<int>)progress).Report, _ => warnings++);
                try
                {
                    return SessionStore.RestoreCard(folder, list, card != null &&
                        string.Equals(LibraryPaths.Normal(folder), LibraryPaths.Normal(card.Root), StringComparison.OrdinalIgnoreCase));
                }
                catch (Exception ex)
                {
                    issue = "The previous review could not be read.  " + ex.Message;
                    return (folder, list, (ReviewSession?)null);
                }
            }, token);
            token.ThrowIfCancellationRequested();
            _source = source;
            _sourceCard = card;
            _items = files;
            RefreshComparison();
            if (files.Any(x => x.IsVideo)) _playback.Prepare();
            _resume = Math.Max(0, files.FindIndex(x => x.RelativePath == session?.Current));
            if (files.ElementAtOrDefault(_resume)?.Decision != Decision.Unreviewed &&
                files.FindIndex(x => x.Decision == Decision.Unreviewed) is >= 0 and var remaining) _resume = remaining;
            _scanWarnings = warnings;
            var known = _settings.Lookup(card?.Key);
            _cardName = retry ? oldName : known?.Name ?? card?.Label ?? "";
            _rememberCard = retry ? remember : known != null;
            _batchTags = retry ? oldTags : string.Join(", ", known?.UsualTags ?? []);
            if (issue != null) Notice(issue, true);
        });
        OpenImport();
    }

    private Control ReadyToImport()
    {
        var title = OneLine(SourceName(), 26, Ink, true);
        var change = Button("Change card", () => { ForgetSource(); ClearNotice(); OpenImport(); }, "back", Tone.Subtle, true);
        var path = OneLine(_source!, 14, Muted);
        ToolTip.SetTip(path, _source);
        var top = Columns("Auto,*,Auto", 14, Panel(Glyph("card", Pine, 25), 11, Mist, false),
            Stack(3, title, path), change);
        var extra = Button("Advanced review", () => _ = AdvancedReview(), "list", Tone.Subtle, true);
        if (_items.Count == 0)
        {
            return Stack(20, top, Panel(Stack(14, Heading("No photos or videos found", 23),
                Text("Try another folder on the card, or check that it contains camera files such as JPG, MP4 or AVI.", 16, Muted),
                Row(10, Button("Choose a folder", () => _ = PickSource(), "folder", Tone.Primary),
                    Button("Check again", () => _ = ScanSource(_source!, _sourceCard, true), "refresh")))),
                Destination());
        }
        if (_newItems is { Count: 0 } && _savedOnCard != null)
        {
            return Stack(20, top, Panel(Stack(15, Heading("Everything is already saved", 25),
                Text($"All {Count(_items.Count, "file")} matched the copies in your library.", 16, Muted),
                Row(10, Button("View these files", () => OpenGallery(_savedOnCard.Values.ToHashSet()), "gallery", Tone.Primary),
                    Button("Show all on card", ShowWholeCard, "card")))), Destination());
        }
        var offered = Offered;
        int chosen = offered.Count(x => x.Decision == Decision.Keep);
        int skipped = offered.Count(x => x.Decision == Decision.Discard);
        int unmarked = offered.Count - chosen - skipped;
        int videos = offered.Count(x => x.IsVideo);
        bool reviewed = chosen + skipped > 0;
        var info = Wrap(19, Row(7, Glyph("photo"), Text(Count(offered.Count - videos, "photo"), 17, Ink, true)),
            Row(7, Glyph("film"), Text(Count(videos, "video"), 17, Ink, true)),
            Text(LibraryPaths.ShortSize(offered.Sum(x => x.Length)), 17, Muted));
        Control summary = info;
        if (_newItems != null)
            summary = Columns("*,Auto", 16, Stack(6, info, Text($"Showing new files only. {_items.Count - offered.Count:N0} already saved.", 15, Pine, true)),
                Button("Show all on card", ShowWholeCard, "card", Tone.Secondary, true));
        else if (_canCompare)
        {
            var compare = Button("Find new files", () => _ = FindNewFiles(), "search", Tone.Selected, true);
            ToolTip.SetTip(compare, "Check the contents of possible duplicates before choosing. Large videos can take a while.");
            summary = Columns("*,Auto", 16, info, compare);
        }
        var tags = _tagBatch = Entry("e.g. Garden, pond", "Tags to add to new files", 250);
        tags.Text = _batchTags;
        tags.PropertyChanged += (_, e) => { if (e.Property == TextBox.TextProperty && tags == _tagBatch) _batchTags = tags.Text ?? ""; };
        var options = Stack(9, SmallTitle("Add tags to all new files (optional)"), tags);
        if (_sourceCard?.Key != null)
        {
            var remember = _remember = new CheckBox { Content = "Remember this card and these tags", IsChecked = _rememberCard, FontSize = 15 };
            var name = _nameCard = Entry("Garden camera", "Card name", 45);
            name.IsVisible = _rememberCard; name.Text = _cardName;
            name.PropertyChanged += (_, e) => { if (e.Property == TextBox.TextProperty && name == _nameCard) _cardName = name.Text ?? ""; };
            remember.IsCheckedChanged += (_, _) => name.IsVisible = _rememberCard = remember.IsChecked == true;
            options.Children.Add(Columns("Auto,*", 14, remember, name));
        }

        var actions = Stack(14);
        if (reviewed) actions.Children.Add(Text($"{chosen:N0} chosen   ·   {skipped:N0} skipped   ·   {unmarked:N0} still to review", 16, Pine, true));
        if (_scanWarnings > 0)
            actions.Children.Add(Text($"Windows could not read {Count(_scanWarnings, "folder")}. Only the files listed above can be copied.", 15, Warning, true));
        _chooseFirst = Button(reviewed ? "Continue choosing" : "Manually choose first", () => _ = ReviewCard(), "photo",
            chosen > 0 ? Tone.Secondary : Tone.Primary);
        var automatic = _chooseAutomatically = Button("Choose automatically", () => _ = DetectionDialog(), "search", Tone.Selected);
        ToolTip.SetTip(automatic, "Find videos or photos that may show wildlife or people before you copy anything.");
        var all = _everything = Button(_newItems != null ? "Import all new files…" : "Import everything…",
            () => _ = ConfirmEverything(), "import", Tone.Secondary);
        var buttons = new List<Control> { _chooseFirst, automatic, all };
        if (chosen > 0)
        {
            var bytes = offered.Where(x => x.Decision == Decision.Keep).Sum(x => x.Length);
            _startImport = Button($"Import {chosen:N0} chosen · {LibraryPaths.ShortSize(bytes)}",
                () => _ = ImportSelection(new ImportPlan(Offered.Where(x => x.Decision == Decision.Keep).ToArray())), "import", Tone.Primary);
            actions.Children.Add(_startImport);
        }
        if (_scanReport != null)
            actions.Children.Add(Button("Back to scan results", () => { _showResults = true; OpenImport(); }, "back", Tone.Subtle, true));
        actions.Children.Add(Wrap(10, buttons.ToArray()));
        actions.Children.Add(Text("The automatic scan looks for wildlife and people. You decide what to copy afterwards.", 15, Muted));
        var safety = Columns("Auto,*", 7, Glyph("check-circle", Pine, 17), Text("Originals stay on the card. Copies are checked and duplicates are skipped.", 14, Muted));
        var main = Panel(Stack(17, summary, Divider(), options, Divider(), actions));
        return Stack(15, top, main, Destination(), Columns("*,Auto", 10, safety, extra));
    }

    private void RefreshComparison()
    {
        _savedOnCard = null; _newItems = null;
        var sizes = _entries.Select(x => x.Length).ToHashSet();
        _canCompare = _items.Any(x => sizes.Contains(x.Length));
    }

    private void ShowWholeCard()
    {
        _scanReport = null; _showResults = false;
        _newItems = null;
        _resume = Math.Clamp(_resume, 0, Math.Max(0, _items.Count - 1));
        ClearNotice();
        OpenImport();
    }

    private async Task FindNewFiles()
    {
        if (Busy || _source == null || _library == null) return;
        var source = _source;
        var library = _library;
        ClearNotice();
        await Work(async token =>
        {
            var bar = new ProgressBar { Minimum = 0, Maximum = 1, Height = 9, Foreground = Pine, Background = Mist };
            var detail = OneLine("Looking for copies…", 16, Muted);
            var stop = Button("Stop", () => _job?.Cancel(), "close");
            _body.Content = Centre(Panel(Stack(16, Heading("Finding new files", 26),
                Text("Tullivo is comparing files on the card with your library. Your pictures stay where they are.", 16, Muted),
                bar, Columns("*,Auto", 12, detail, stop)), 28), 670);
            var progress = new Progress<ImportProgress>(p =>
            {
                bar.Value = p.Fraction;
                detail.Text = $"{p.Current:N0} of {p.Count:N0} possible matches   ·   {p.Name}";
            });
            _savedOnCard = await Task.Run(() => LibraryImport.FindSaved(library, source, _items, token, progress), token);
            if (_savedOnCard.Count == 0) { Notice("All the files on this card are new."); return; }
            _newItems = _items.Where(x => !_savedOnCard.ContainsKey(x.Identity)).ToList();
            _scanReport = null; _showResults = false;
        });
        OpenImport();
    }

    private async Task ConfirmEverything()
    {
        if (Busy || _source == null) return;
        var files = Offered.ToArray();
        var size = LibraryPaths.ShortSize(files.Sum(x => x.Length));
        var skipped = files.Any(x => x.Decision == Decision.Discard) ? "This includes files you skipped. " : "";
        if (await Confirm($"Import {Count(files.Length, "file")}?",
            $"Tullivo will copy up to {size} to\n{_settings.LibraryFolder()}\n\n{skipped}Identical copies are skipped. Originals stay on the card.",
            "Copy everything")) await ImportSelection(new ImportPlan(files));
    }

    private async Task ImportSelection(ImportPlan plan)
    {
        if (Busy || _source == null) return;
        var folder = _source;
        var selected = plan.Items;
        if (selected.Length == 0) return;
        _retry = plan;
        _requested = selected.Length;
        ClearNotice();
        _report = null;
        await Work(async token =>
        {
            if (_sourceCard?.Key is { } original && AppFiles.CheckDirectory == null &&
                CameraCard.VolumeId(_sourceCard.Root) != original)
                throw new IOException("The camera card has changed. Choose the card again to check its files.");
            var bar = new ProgressBar { Minimum = 0, Maximum = 1, Value = 0, Height = 10, Foreground = Pine, Background = Mist };
            var status = OneLine("Getting ready…", 16, Muted);
            var percent = OneLine("0%", 24, Forest, true);
            var action = Text("Copying to your library", 27, Ink, true);
            var stop = Button("Stop", () => _job?.Cancel(), "close");
            stop.Click += (_, _) => { stop.IsEnabled = false; action.Text = "Stopping safely…"; };
            var path = OneLine(_settings.LibraryFolder(), 15, Muted);
            _body.Content = Centre(Panel(Stack(20, Columns("*,Auto", 8, action, percent), path, bar, status, Divider(),
                Columns("*,Auto", 15, Text("Please leave the card connected. If you stop, finished copies will stay in your library.", 15, Muted), stop)), 30), 690);
            LibraryPaths.Distinct(folder, _settings.LibraryFolder());
            if (_library == null) await LoadLibrary(_settings.LibraryFolder(), _settings.Folder == null);
            var library = _library!;
            var tags = WildlifeTags.Parse(_batchTags);
            var progress = new Progress<ImportProgress>(p =>
            {
                bar.Value = p.Fraction;
                percent.Text = $"{Math.Min(99, (int)(p.Fraction * 100))}%";
                status.Text = $"{p.Action} {p.Current:N0} of {p.Count:N0}    ·    {p.Name}";
            });
            _report = await Task.Run(() => LibraryImport.Copy(library, folder, selected, tags, token, progress, plan.Matches));
            if (_report.Seen.Count > 0 && _sourceCard?.Key is { } key)
            {
                var next = _rememberCard ? _settings.Remember(new KnownCard(key,
                    string.IsNullOrWhiteSpace(_cardName) ? _sourceCard.Label : _cardName.Trim(), tags)) : _settings.Forget(key);
                if (next != _settings)
                    try { _settings = next.Save(); } catch (Exception ex) { Notice("Could not remember the card.  " + ex.Message, true); }
            }
            try { _entries = await Task.Run(library.All); }
            catch
            {
                _entries = [];
                _library = null;
                _report = null;
                try { library.Dispose(); } catch (Exception) { /* report the read failure */ }
                throw;
            }
        });
        OpenImport();
    }

    private Control ImportFinished(ImportReport report)
    {
        bool success = !report.Cancelled && report.Problems.Count == 0 && report.Processed == _requested;
        bool partial = report.Seen.Count > 0;
        var heading = report.Cancelled ? "Import stopped" : !success ? "Some files need attention" :
            report.Added.Count == 0 ? "Already in your library" : "Import complete";
        var title = Row(14, Panel(Glyph(success ? "check-circle" : "alert", success ? Pine : Amber, 32),
            13, success ? Mist : Paint("#FAEBDC"), false, 30), Heading(heading, 28));
        var numbers = Wrap(16, Text($"{report.Added.Count:N0} added", 18, Pine, true),
            Text($"{report.Duplicates:N0} already saved", 17, Muted),
            Text($"{_requested - report.Added.Count - report.Duplicates:N0} not copied", 17, success ? Muted : Warning));
        var status = success ? _sourceCard == null
            ? "Tullivo checked each selected file. The originals are still in their folder."
            : "All selected files have been checked. You can now eject the card in Windows. The originals are still on it."
            : "Finished copies are in your library. The originals have not been removed. It’s safe to try again.";
        var results = Stack(18, title, numbers, Text(status, 16, Muted));
        if (_scanWarnings > 0)
            results.Children.Add(Text($"Windows could not read {Count(_scanWarnings, "folder")}. Check those folders before reusing this card.", 15, Warning, true));
        if (report.Problems.Count > 0)
        {
            var problems = Scroll(Stack(8, report.Problems.Take(50)
                .Select(p => (Control)Text($"{p.File}  —  {p.Reason}", 15, Warning)).ToArray()));
            problems.MaxHeight = 128;
            results.Children.Add(Panel(problems, 12, Paint("#FFF1EB"), false, 9));
        }
        var actions = new List<Control>();
        if (partial) actions.Add(Button("View these files", () => OpenGallery(report.Seen), "gallery", Tone.Primary));
        if (!success && _retry is { } plan)
            actions.Add(Button("Try again", () => _ = ImportSelection(plan), "refresh", partial ? Tone.Secondary : Tone.Primary));
        actions.Add(Button("Another import", () => { ClearNotice(); ForgetSource(); OpenImport(); }, "card"));
        if (partial) actions.Add(Button("Open folder", () => TryShell(() => DesktopIntegration.OpenFolder(_settings.LibraryFolder())), "folder", Tone.Subtle));
        results.Children.Add(Divider());
        results.Children.Add(Wrap(10, actions.ToArray()));
        if (_source != null)
            results.Children.Add(Button("Back to this card", () => _ = ScanSource(_source!, _sourceCard, true), "back", Tone.Subtle, true));
        return Centre(Panel(results, 30), 780);
    }

    private async Task AdvancedReview()
    {
        if (Busy) return;
        _dialogs++;
        try
        {
            var window = new MainWindow(_source is null ? [] : [_source], null, _playback) { Icon = AppBrand.Icon };
            await window.ShowDialog(this);
        }
        catch (Exception ex) { Notice(ex.Message, true); }
        finally { _dialogs--; }
        if (_source != null) await ScanSource(_source, _sourceCard, true);
    }
}
