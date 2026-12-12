namespace Tullivo.Prototype;

// Library navigation keeps the original search order stable for the entire
// sitting, even if a tag or favourite is edited out of the result set.
internal sealed class ViewerSession
{
    public required List<MediaItem> Items { get; init; }
    public IReadOnlyList<MediaItem>? AllOnCard { get; init; }
    public IReadOnlyDictionary<string, ScanMatch>? ScanMatches { get; init; }
    public bool IncludePossible { get; init; }
    public required int Index { get; set; }
    public required bool LowMemory { get; init; }
    public required string[] KnownTags { get; init; }
    public required string Root { get; init; }
    public required PlaybackEngine Playback { get; init; }
    public LibraryCatalogue? Library { get; init; }
    public IReadOnlyList<LibraryEntry>? Captures { get; init; }
    public bool InLibrary => Library != null;
    public bool Edited { get; set; }
    public bool Abandoned { get; set; }
    public static ViewerSession ForResults(LibraryCatalogue library, List<LibraryEntry> entries, int index,
        bool lowMemory, string[] known, PlaybackEngine playback)
    {
        var items = entries.Select(entry =>
        {
            var file = entry.Media(library.Root);
            file.Labels = entry.Tags;
            file.Caption = entry.Note;
            file.Favourite = entry.Favourite;
            return file;
        }).ToList();
        return new ViewerSession
        {
            Root = library.Root, Library = library, Captures = entries, Items = items, Index = index,
            LowMemory = lowMemory, KnownTags = known, Playback = playback
        };
    }
}

internal sealed partial class FamilyWindow
{
    private MainWindow? _playerWindow;

    private async Task ReviewCard(List<MediaItem>? subset = null)
    {
        var items = subset ?? Offered;
        if (Busy || _source == null || items.Count == 0) return;
        var resume = items.FindIndex(x => ReferenceEquals(x, _items[_resume]));
        if (resume < 0) resume = Math.Max(0, items.FindIndex(x => x.Decision == Decision.Unreviewed));
        var session = new ViewerSession
        {
            ScanMatches = subset == null ? null : _scanReport?.Checked.ToDictionary(x => x.Item.Identity),
            IncludePossible = _scanReport?.IncludePossible == true,
            Root = _source, Items = items, AllOnCard = _items, Index = resume, LowMemory = _settings.LowMemory, KnownTags = SavedTags(), Playback = _playback
        };
        var alreadyChosen = subset?.Where(x => x.Decision == Decision.Keep).Select(x => x.Identity).ToHashSet();
        await OpenViewer(session);
        if (alreadyChosen != null && _scanReport != null)
        {
            foreach (var item in items.Where(x => x.Decision == Decision.Keep && !alreadyChosen.Contains(x.Identity)))
                _scanReport.PickedInReview.Add(item.Identity);
        }
        _resume = _items.IndexOf(session.Items[session.Index]);
        OpenImport();
    }

    private async Task ViewMatches(int index)
    {
        if (Busy || _library == null || index < 0 || index >= _matches.Count) return;
        _searchTimer?.Stop();
        var snapshot = ViewerSession.ForResults(_library, _matches, index, _settings.LowMemory, SavedTags(), _playback);
        _pageToken?.Cancel();
        await OpenViewer(snapshot);
        // Picking an item during the search debounce mustn't leave stale results
        // underneath the new search text when the viewer closes.
        if (_search is not null && _query.Search != (_search.Text ?? ""))
        {
            ReadSearch();
            return;
        }
        if (snapshot.Edited)
        {
            _matches = _query.Apply(_entries);
            _countText!.Text = HasFilters ? $"{_matches.Count:N0} of {Ui.Count(_entries.Count, "file")}" : Ui.Count(_entries.Count, "file");
            QuickFilters();
        }
        var target = _matches.IndexOf(snapshot.Captures![snapshot.Index]);
        _page = (target < 0 ? snapshot.Index : target) / _perPage;
        DisplayPage();
        if (target >= 0) FocusTile(target);
    }

    private async Task OpenViewer(ViewerSession session)
    {
        _dialogs++;
        try
        {
            _playerWindow = new MainWindow(session);
            await _playerWindow.ShowDialog(this);
        }
        catch (Exception ex) { Notice("Could not open the viewer.  " + ex.Message, true); }
        finally { _dialogs--; _playerWindow = null; }
        if (session.Abandoned) Notice("Some recent changes couldn’t be saved. Your original files are safe.", true);
    }
}
