using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Layout;
using System.Globalization;
using static Tullivo.Prototype.Ui;

namespace Tullivo.Prototype;

internal sealed partial class FamilyWindow
{
    private string[] SavedTags() => _entries.SelectMany(x => x.Tags).Distinct(WildlifeTags.Comparer)
        .OrderBy(x => x, WildlifeTags.Comparer).ToArray();

    private async Task GoToPage()
    {
        if (Busy) return;
        var dialog = Dialog("Jump to a page", 390);
        int last = PageCount;
        var input = Entry($"1 to {last:N0}", "Page number", 8);
        input.Text = (_page + 1).ToString(CultureInfo.InvariantCulture);
        var error = Text($"Enter a page between 1 and {last:N0}.", 14, Warning);
        error.IsVisible = false;
        var go = Button("Go", () =>
        {
            if (!int.TryParse(input.Text, out int number) || number < 1 || number > last)
            { error.IsVisible = true; return; }
            _page = number - 1; DisplayPage(); dialog.Close();
        }, "right", Tone.Primary);
        go.IsDefault = true;
        Fill(dialog, "Jump to a page", Stack(8, Text($"Page number (1 to {last:N0})", 15, Muted), input, error),
            Button("Cancel", () => dialog.Close()), go);
        dialog.Opened += (_, _) => { input.Focus(); input.SelectAll(); };
        await ShowDialogWindow(dialog);
    }

    private async Task FiltersDialog()
    {
        if (Busy) return;
        var dialog = Dialog("Filters", 555);
        var names = new[] { "All tags" }.Concat(SavedTags()).ToArray();
        var tags = Choices("Filter by tag", names, _query.Tag == null ? 0 :
            Math.Max(0, Array.FindIndex(names, x => WildlifeTags.Comparer.Equals(x, _query.Tag))));
        var sort = Choices("Sort", SortNames, (int)_query.Sort);
        CalendarDatePicker DatePicker(string name, DateTime? date) => Named(new CalendarDatePicker
        {
            Watermark = "Any date", SelectedDate = date, FirstDayOfWeek = DayOfWeek.Monday,
            SelectedDateFormat = CalendarDatePickerFormat.Custom, CustomDateFormatString = "dd MMM yyyy",
            FontSize = 15, HorizontalAlignment = HorizontalAlignment.Stretch, MinHeight = 42
        }, name);
        var from = DatePicker("From date", _query.From);
        var to = DatePicker("Until date", _query.To);
        var error = Text("Choose an end date that’s on or after the start date.", 14, Warning);
        error.IsVisible = false;
        var resetDates = Button("Any date", () => { from.SelectedDate = null; to.SelectedDate = null; }, "calendar", Tone.Subtle, true);
        var today = DateTime.Today;
        var month = Button("This month", () =>
        {
            from.SelectedDate = new DateTime(today.Year, today.Month, 1);
            to.SelectedDate = from.SelectedDate.Value.AddMonths(1).AddDays(-1);
        }, tone: Tone.Selected, small: true);
        var year = Button("This year", () =>
        {
            from.SelectedDate = new DateTime(today.Year, 1, 1);
            to.SelectedDate = new DateTime(today.Year, 12, 31);
        }, tone: Tone.Selected, small: true);
        var panel = Stack(14,
            Columns("*,*", 12, Stack(7, SmallTitle("Animal or place"), tags), Stack(7, SmallTitle("Sort by"), sort)),
            Divider(), Text("Date taken", 17, Ink, true),
            Columns("*,*", 12, Stack(6, SmallTitle("From"), from), Stack(6, SmallTitle("To (inclusive)"), to)),
            Row(7, month, year, resetDates), error);
        var apply = Button("Show matches", () =>
        {
            if (from.SelectedDate > to.SelectedDate) { error.IsVisible = true; return; }
            _query = _query with { Tag = tags.SelectedIndex <= 0 ? null : names[tags.SelectedIndex],
                Sort = (LibrarySort)sort.SelectedIndex, From = from.SelectedDate, To = to.SelectedDate };
            ApplySearch(true);
            dialog.Close();
        }, "search", Tone.Primary);
        Fill(dialog, "Filter your library", panel, Button("Reset all", () => { ClearFilters(); dialog.Close(); }, tone: Tone.Subtle),
            Button("Cancel", () => dialog.Close()), apply);
        await ShowDialogWindow(dialog);
    }

    private void ToggleSelection()
    {
        if (Busy) return;
        _selectMode = !_selectMode;
        _selected.Clear();
        SetButton(_selectButton!, _selectMode ? "Done selecting" : "Select", "check-circle",
            _selectMode ? Tone.Selected : Tone.Secondary);
        QuickFilters();
        LayoutPage();
        DisplayPage();
    }

    private void ToggleCapture(LibraryEntry entry)
    {
        if (!_selected.Remove(entry.Id)) _selected.Add(entry.Id);
        UpdateSelection();
    }

    private void UpdateSelection()
    {
        if (_selectionBar == null) return;
        _selectionBar.IsVisible = _selectMode;
        if (!_selectMode) { _selectionBar.Content = null; return; }
        var total = Text($"{_selected.Count:N0} selected", 15, Pine, true);
        var all = Button($"All {_matches.Count:N0} matches", () =>
        {
            foreach (var item in _matches) _selected.Add(item.Id);
            UpdateSelection();
        }, "check-circle", Tone.Subtle, true);
        var clear = Button("None", () => { _selected.Clear(); UpdateSelection(); }, tone: Tone.Subtle, small: true);
        var edit = Button("Tag selected", () => _ = TagSelection(), "tag", Tone.Primary, true);
        var copy = Button("Copy files", () => _ = CopySelected(), "copy", Tone.Secondary, true);
        clear.IsEnabled = copy.IsEnabled = edit.IsEnabled = _selected.Count > 0;
        var strip = Panel(Columns("*,Auto,Auto,Auto,Auto", 9, total, all, clear, copy, edit), 6, Mist, false, 10);
        strip.Padding = new Thickness(14, 6, 6, 6);
        _selectionBar.Content = strip;
        foreach (var tile in _tiles) StyleHeart(tile.Heart, (Border)tile.Open.Content!, tile.Item);
    }

    private async Task CopySelected()
    {
        if (Busy || _library == null || _selected.Count == 0) return;
        var paths = _entries.Where(x => _selected.Contains(x.Id)).Select(x => x.Media(_library.Root).Path).ToArray();
        if (!await ConfirmHiddenSelections("Copy")) return;
        if (paths.Length > 100 && !await Confirm($"Copy {Count(paths.Length, "file")}?",
            "Large selections may take a moment to copy to the Windows clipboard.", "Copy files")) return;
        await Work(async _ =>
        {
            await DesktopIntegration.CopyFiles(this, paths);
            Notice($"{Count(paths.Length, "file")} copied. Press Ctrl + V in a folder or email to paste.");
        });
    }

    private async Task<bool> ConfirmHiddenSelections(string action)
    {
        int hidden = _selected.Count - _matches.Count(x => _selected.Contains(x.Id));
        if (hidden <= 0) return true;
        return await Confirm($"{action} all {Count(_selected.Count, "file")}?",
            $"The current filter hides {Count(hidden, "selected file")}. This will include those files too. Choose Cancel and then None to start a new selection.",
            $"{action} all");
    }

    private async Task TagSelection()
    {
        if (Busy || _library == null || _selected.Count == 0) return;
        if (!await ConfirmHiddenSelections("Tag")) return;
        var chosen = _entries.Where(x => _selected.Contains(x.Id)).ToArray();
        var window = Dialog("Tag selected files", 555);
        var value = Entry("e.g. Deer, Garden", "Tags", 400);
        var common = WildlifeTags.Normalise(WildlifeTags.Animals.Take(6).Concat(WildlifeTags.Places).Concat(SavedTags().Take(12)));
        var chips = Wrap(6, common.Select(tag => (Control)Button(tag, () =>
        {
            value.Text = string.Join(", ", WildlifeTags.Toggle(WildlifeTags.Parse(value.Text), tag));
            value.CaretIndex = value.Text.Length;
        }, tone: Tone.Selected, small: true)).ToArray());
        var remove = new CheckBox { Content = "Remove these tags instead", FontSize = 15 };
        string[] changes = [];
        var apply = Button("Add tags", () =>
        {
            changes = WildlifeTags.Parse(value.Text);
            if (changes.Length == 0) { value.Focus(); return; }
            window.Close();
        }, "tag", Tone.Primary);
        remove.IsCheckedChanged += (_, _) => SetButton(apply, remove.IsChecked == true ? "Remove tags" : "Add tags",
            "tag", remove.IsChecked == true ? Tone.Danger : Tone.Primary);
        var panel = Stack(12, Text("Pick a tag or type your own. Separate multiple tags with commas. Other tags will stay as they are.", 16, Muted),
            value, chips, remove);
        Fill(window, $"Tag {Count(chosen.Length, "file")}", panel, Button("Cancel", () => window.Close()), apply);
        await ShowDialogWindow(window);
        if (changes.Length == 0) return;
        await ApplyBulkTags(chosen, changes, remove.IsChecked == true);
    }

    private async Task ApplyBulkTags(LibraryEntry[] chosen, string[] changes, bool remove)
    {
        if (_library == null || Busy) return;
        bool written = false;
        await Work(async _ =>
        {
            var edits = chosen.Select(x => x.Edited(remove ? x.Tags.Except(changes, WildlifeTags.Comparer).ToArray()
                : WildlifeTags.Normalise(x.Tags.Concat(changes)), x.Favourite, x.Note)).ToArray();
            await Task.Run(() => _library.SaveEdits(edits));
            for (var i = 0; i < chosen.Length; i++) chosen[i].Tags = edits[i].Tags;
            written = true;
        });
        if (!written) return;
        _selectMode = false; _selected.Clear();
        OpenGallery();
        Notice($"Updated tags on {Count(chosen.Length, "file")}.");
    }
}
