using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using static Tullivo.Prototype.Ui;

namespace Tullivo.Prototype;

public sealed partial class MainWindow
{
    private readonly ViewerSession? _family;
    private readonly HashSet<int> _dirty = [];
    private readonly Dictionary<string, Button> _chips = new(WildlifeTags.Comparer);
    private Button? _previousButton, _nextButton, _savePick, _skipPick, _undoPick, _backButton;
    private Button? _favouriteButton, _playButton, _muteButton, _zoomButton, _detailsButton, _fullButton;
    private Control? _videoTools, _photoTools, _sidePanel, _choicesPanel;
    private TextBlock? _position, _saveInfo;
    private Grid? _viewerRow;
    private TextBox? _newTag, _caption;
    private WrapPanel? _moreTags;
    private ContentControl? _suggestions;
    private bool _changingPicture, _muted, _saveFailed;
    private bool? _playingUi, _zoomUi;
    private bool _showDetails = true;
    private WindowState _windowBeforeFull = WindowState.Normal;

    private Control FamilyView(ViewerSession viewer)
    {
        Title = viewer.InLibrary ? "Tullivo — My library" : "Tullivo — Choose files";
        Theme(this, true);
        Width = 1210; Height = 818; MinWidth = 740; MinHeight = 475;
        var screen = Screens.Primary;
        if (screen is not null)
        {
            Width = Math.Min(Width, screen.WorkingArea.Width / screen.Scaling - 32);
            Height = Math.Min(Height, screen.WorkingArea.Height / screen.Scaling - 52);
        }
        _title.FontSize = 16; _title.FontWeight = FontWeight.SemiBold;
        _title.TextWrapping = TextWrapping.NoWrap; _title.TextTrimming = TextTrimming.CharacterEllipsis;
        _title.Text = "Getting ready…";
        _date.Foreground = Dim; _date.FontSize = 15; _date.TextWrapping = TextWrapping.NoWrap;
        _state.FontSize = 15;
        _time.FontSize = 14;
        _message.FontSize = 18; _message.Foreground = Dim; _message.Text = "Preparing viewer…";
        _ahead.SelectedIndex = viewer.LowMemory ? 0 : 2;
        _budget.SelectedIndex = viewer.LowMemory ? 0 : 2;
        _stage.IsChecked = !viewer.InLibrary;
        _advance.IsChecked = true;
        _backButton = Ui.Button(viewer.InLibrary ? "Library" : "Done", () => Close(), "back", Tone.Night);
        _detailsButton = Ui.Button("Tags", ToggleDetails, "tag", Tone.NightOn, true);
        _fullButton = IconButton("Full screen  ·  F", ToggleFullScreen, "full", Tone.NightGhost);
        var headerButtons = Ui.Row(6, _detailsButton, _fullButton);
        if (viewer.InLibrary)
        {
            var copy = IconButton("Copy file for pasting  ·  Ctrl + C", () => _ = CopyFile(), "copy", Tone.Night);
            headerButtons.Children.Insert(0, copy);
            var locate = Ui.Button("Show in Explorer", RevealFile, "show", Tone.Night, true);
            headerButtons.Children.Insert(0, locate);
        }
        var heading = Columns("Auto,*,Auto,Auto", 12, _backButton, _title, _date, headerButtons);
        heading.Margin = new Thickness(15, 11);
        _previousButton = Ui.Button("Previous", () => Navigate(-1), "left", Tone.Night, true);
        _nextButton = Ui.Button("Next", () => Navigate(1), "chevron", Tone.Night, true);
        _position = OneLine("", 15, White, true);
        _position.HorizontalAlignment = HorizontalAlignment.Center;
        _favouriteButton = Ui.Button("Favourite", ToggleFavourite, "heart", Tone.Night, true);
        _playButton = Ui.Button("Pause", TogglePlay, "pause", Tone.Night, true);
        _muteButton = IconButton("Mute  ·  M", ToggleMute, "speaker", Tone.NightGhost);
        _zoomButton = Ui.Button("Zoom in", ToggleZoom, "zoom", Tone.Night, true);
        _speed.FontSize = 15; _speed.VerticalAlignment = VerticalAlignment.Center;
        _speed.MinHeight = 35; _speed.Width = 78;
        Named(_speed, "Video speed"); Named(_seek, "Video position");
        _videoTools = Columns("Auto,*,Auto,Auto,Auto", 12, _playButton, _seek, _time, _muteButton, _speed);
        _videoTools.IsVisible = false;
        _photoTools = Columns("*,Auto", 10, OneLine("Use ← and → to browse   ·   Z for full detail", 14, Dim), _zoomButton);
        _photoTools.IsVisible = false;
        var toolRow = new Grid { MinHeight = 39, Children = { _videoTools, _photoTools } };
        var nav = Columns("Auto,*,Auto,Auto", 10, _previousButton, _position, _nextButton, _favouriteButton);
        var controls = Stack(9, toolRow, nav);
        if (!viewer.InLibrary)
        {
            _savePick = Ui.Button("Choose  S", () => Mark(Decision.Keep), "check", Tone.NightOn);
            _skipPick = Ui.Button("Skip  D", () => Mark(Decision.Discard), "chevron", Tone.Night);
            _undoPick = Ui.Button("Undo", Undo, "undo", Tone.NightGhost, true);
            _choicesPanel = Columns("Auto,Auto,Auto,*", 9, _savePick, _skipPick, _undoPick, _state);
            controls.Children.Add(_choicesPanel);
        }
        controls.Margin = new Thickness(15, 11, 15, 14);
        var stage = Rows("*,Auto", 0, _viewer, controls);
        _sidePanel = SettingsForPicture(viewer);
        _viewerRow = Columns("*,286", 0, stage, _sidePanel);
        SizeChanged += (_, _) =>
        {
            if (Bounds.Width < 880 && _showDetails) ToggleDetails();
            heading.Margin = Bounds.Width < 920 ? new Thickness(9, 8) : new Thickness(15, 11);
            _date.FontSize = Bounds.Width < 920 ? 13 : 15;
            _title.FontSize = Bounds.Width < 920 ? 14 : 16;
        };
        _notice.Text = "";
        _notice.IsVisible = false;
        _notice.Foreground = Paint("#FFCE83"); _notice.FontSize = 14; _notice.Margin = new Thickness(15, 1, 15, 9);
        _image.DoubleTapped += (_, e) => { ToggleZoom(); e.Handled = true; };
        return Rows("Auto,*,Auto", 0, heading, _viewerRow, _notice);
    }

    private Control SettingsForPicture(ViewerSession viewer)
    {
        _newTag = Entry("Type a tag, then press +", "New tag", 100);
        ToolTip.SetTip(_newTag, "Press + or Enter to add a tag. Moving to another picture also saves it. Esc cancels.");
        _caption = Entry("Write a note…", "Note", 500);
        _caption.TextWrapping = TextWrapping.Wrap;
        _caption.MinHeight = 70; _caption.MaxHeight = 130;
        _caption.VerticalContentAlignment = VerticalAlignment.Top;
        _caption.PropertyChanged += (_, e) =>
        {
            if (e.Property != TextBox.TextProperty || _changingPicture || _index < 0 || _closing) return;
            if (_items[_index].Caption == _caption.Text) return;
            _items[_index].Caption = _caption.Text ?? "";
            EditedPicture();
        };
        _moreTags = Wrap(6);
        var animalButtons = Wrap(6, WildlifeTags.Animals.Select(CreateChip).ToArray());
        var placeButtons = Wrap(6, WildlifeTags.Places.Select(CreateChip).ToArray());
        foreach (var tag in viewer.KnownTags.Where(x => !_chips.ContainsKey(x)).Take(8))
            AddExtraChip(tag);
        var addButton = IconButton("Add a tag", AddCustomTag, "plus", Tone.NightOn);
        _saveInfo = Text(viewer.InLibrary ? "Changes save automatically" : "Tags follow your chosen files", 13, Dim);
        var more = Stack(9, _moreTags, Columns("*,Auto", 7, _newTag, addButton));
        _suggestions = new ContentControl { IsVisible = false, HorizontalContentAlignment = HorizontalAlignment.Stretch };
        var subjects = Stack(9, Text("What’s in the shot?", 17, White, true), animalButtons);
        var form = Stack(18, subjects,
            Stack(9, Text("Where?", 16, White, true), placeButtons),
            Stack(7, Text("Your tags", 16, White, true), more),
            Stack(8, Text("Notes", 16, White, true), _caption), _saveInfo);
        subjects.Children.Insert(1, _suggestions);
        form.Margin = new Thickness(16, 17, 16, 19);
        var side = new Border { Background = NightPanel, Child = Scroll(form), BorderBrush = NightLine, BorderThickness = new Thickness(1, 0, 0, 0) };
        return side;
    }

    private Button CreateChip(string tag)
    {
        var chip = Ui.Button(tag, () =>
        {
            if (_index < 0 || _closing) return;
            var item = _items[_index];
            item.Labels = WildlifeTags.Toggle(item.Labels, tag);
            UpdateTags(item);
            EditedPicture();
        }, tone: Tone.Night, small: true);
        chip.MaxWidth = 232;
        chip.Padding = new Thickness(10, 5);
        chip.MinHeight = 33;
        ToolTip.SetTip(chip, tag);
        _chips.Add(tag, chip);
        return chip;
    }

    private void AddExtraChip(string name)
    {
        var button = CreateChip(name);
        button.Margin = new Thickness(0, 0, 6, 6);
        _moreTags!.Children.Add(button);
    }

    private void StartFamilyViewer(ViewerSession session)
    {
        _items = session.Items;
        _root = session.InLibrary ? null : session.Root;
        _cardVolume = _root == null ? null : SessionStore.CardKey(_root);
        ++_sourceSession;
        _keepCount = _items.Count(x => x.Decision == Decision.Keep);
        _discardCount = _items.Count(x => x.Decision == Decision.Discard);
        PrepareCaches();
        Show(session.Index);
        _viewer.Focus();
    }

    private void DisplayFamilyDetails()
    {
        _family!.Index = _index;
        var item = _items[_index];
        var capture = _family.Captures?[_index];
        _title.Text = capture?.OriginalName ?? Path.GetFileName(item.Path);
        _date.Text = (capture?.Captured ?? item.ModifiedUtc.ToLocalTime()).ToString("d MMM yyyy  ·  HH:mm:ss");
        _previousButton!.IsEnabled = _index > 0;
        _nextButton!.IsEnabled = _index < _items.Count - 1;
        _position!.Text = $"{_index + 1:N0} of {_items.Count:N0}";
        _photoTools!.IsVisible = !item.IsVideo;
        _videoTools!.IsVisible = item.IsVideo;
        _zoomUi = _playingUi = null;
        _changingPicture = true;
        _newTag!.Text = "";
        _caption!.Text = item.Caption;
        _changingPicture = false;
        UpdateTags(item);
        UpdateHeart(item);
        UpdatePlayerButtons();
        if (!_saveFailed) _notice.IsVisible = false;
    }

    private void UpdateChoices()
    {
        if (_family!.InLibrary) return;
        var item = _items[_index];
        var matches = _family.ScanMatches;
        var status = matches?.GetValueOrDefault(item.Identity)?.Level switch
        {
            MatchLevel.Likely => "Included",
            MatchLevel.Possible => _family.IncludePossible ? "Included" : "Excluded",
            MatchLevel.None => "No match",
            _ => ""
        };
        _state.Text = item.Decision switch
        {
            Decision.Keep => "Chosen", Decision.Discard => "Skipped", _ => status
        };
        _state.HorizontalAlignment = HorizontalAlignment.Right;
        _undoPick!.IsEnabled = _undo.Count > 0;
        if (matches != null) SetButton(_backButton!, "Back to results", "back", Tone.Night);
        else SetButton(_backButton!, $"Done  ·  {_keepCount:N0} chosen", "back", _keepCount == 0 ? Tone.Night : Tone.NightOn);
    }

    private void UpdateTags(MediaItem item)
    {
        var match = _family!.ScanMatches?.GetValueOrDefault(item.Identity);
        var hints = (_family.Captures?[_index].Suggestions ?? match?.Suggestions ?? [])
            .Where(tag => !item.Labels.Contains(tag, WildlifeTags.Comparer)).ToArray();
        var suggestions = Stack(6);
        if (item.IsVideo && match?.FirstHit is > .25 and var hit)
        {
            var jump = Ui.Button($"Show match at {TimeSpan.FromSeconds(hit):m\\:ss\\.f}", () =>
            {
                if (!_closing && _index >= 0 && ReferenceEquals(item, _items[_index]))
                    SeekTo((long)Math.Max(0, hit * 1000 - 250), "detected_moment");
            }, "film", Tone.Night, true);
            suggestions.Children.Add(jump);
        }
        if (hints.Length > 0)
        {
            suggestions.Children.Add(Text("Suggested by analysis", 13, Dim));
            suggestions.Children.Add(Wrap(5, hints.Select(tag => (Control)Ui.Button(tag, () =>
            {
                if (_closing || _index < 0 || !ReferenceEquals(item, _items[_index])) return;
                item.Labels = WildlifeTags.Normalise(item.Labels.Append(tag));
                UpdateTags(item); EditedPicture();
            }, "plus", Tone.Night, true)).ToArray()));
        }
        _suggestions!.IsVisible = suggestions.Children.Count > 0;
        _suggestions.Content = suggestions;
        foreach (var tag in item.Labels)
            if (!_chips.ContainsKey(tag)) AddExtraChip(tag);
        _moreTags!.IsVisible = _moreTags.Children.Count > 0;
        foreach (var (tag, button) in _chips)
        {
            bool on = item.Labels.Contains(tag, WildlifeTags.Comparer);
            if (button.Tag is bool current && on == current) continue;
            button.Tag = on;
            SetButton(button, tag, null, on ? Tone.NightOn : Tone.Night);
            Named(button, tag + (on ? " selected" : ""));
        }
    }

    private void UpdateHeart(MediaItem item) => SetButton(_favouriteButton!, item.Favourite ? "Favourited" : "Favourite",
        item.Favourite ? "heart-on" : "heart", item.Favourite ? Tone.NightOn : Tone.Night);

    private void AddCustomTag()
    {
        if (_index < 0 || _closing) return;
        if (CommitTypedTag()) _viewer.Focus();
        else _newTag!.Focus();
    }

    // Clicking Next, Choose or Done after typing a tag should never silently
    // drop it. Commit to the old item before changing the viewer's index.
    private bool CommitTypedTag()
    {
        if (_index < 0 || _newTag == null || string.IsNullOrWhiteSpace(_newTag.Text)) return false;
        var tags = WildlifeTags.Parse(_newTag.Text);
        if (tags.Length == 0) return false;
        var item = _items[_index];
        item.Labels = WildlifeTags.Normalise(item.Labels.Concat(tags));
        _newTag.Text = "";
        UpdateTags(item);
        EditedPicture();
        return true;
    }

    private void ToggleFavourite()
    {
        if (_index < 0 || _closing) return;
        var item = _items[_index];
        item.Favourite = !item.Favourite;
        UpdateHeart(item);
        EditedPicture();
    }

    private void ToggleMute()
    {
        _muted = !_muted;
        if (_player != null && _videoIssuedVersion == _version) _player.Mute = _muted;
        SetButton(_muteButton!, "", _muted ? "mute" : "speaker", Tone.NightGhost);
        Named(_muteButton!, _muted ? "Unmute" : "Mute");
        ToolTip.SetTip(_muteButton!, _muted ? "Unmute  ·  M" : "Mute  ·  M");
    }

    private void UpdatePlayerButtons()
    {
        if (_index < 0) return;
        if (_items[_index].IsVideo)
        {
            bool playing = _player?.IsPlaying == true;
            _playButton!.IsEnabled = _videoIssuedVersion == _version;
            if (playing == _playingUi) return;
            _playingUi = playing;
            SetButton(_playButton, playing ? "Pause" : "Play", playing ? "pause" : "play", Tone.Night);
        }
        else
        {
            _zoomButton!.IsEnabled = !_zoomLoading && _lease != null;
            if (_zoomUi == _zoom) return;
            _zoomUi = _zoom;
            SetButton(_zoomButton, _zoom ? "Fit picture" : "Zoom in", _zoom ? "minus" : "zoom", Tone.Night);
        }
    }

    private void ToggleDetails()
    {
        _showDetails = !_showDetails;
        SetButton(_detailsButton!, "Tags", "tag", _showDetails ? Tone.NightOn : Tone.Night);
        _sidePanel!.IsVisible = _showDetails;
        _viewerRow!.ColumnDefinitions[1].Width = new GridLength(_showDetails ? Bounds.Width < 860 ? 238 : 286 : 0);
        _viewer.Focus();
    }

    private void ToggleFullScreen()
    {
        if (WindowState == WindowState.FullScreen) WindowState = _windowBeforeFull;
        else { _windowBeforeFull = WindowState; WindowState = WindowState.FullScreen; }
    }

    private void RevealFile()
    {
        if (_index < 0) return;
        try { DesktopIntegration.ShowFile(_items[_index].Path); }
        catch (Exception ex) { _notice.Text = ex.Message; _notice.IsVisible = true; }
    }

    private async Task CopyFile()
    {
        if (_index < 0 || _family?.InLibrary != true) return;
        var item = _items[_index];
        try
        {
            await DesktopIntegration.CopyFiles(this, [item.Path]);
            if (_closing || _saveFailed || _items[_index] != item) return;
            _notice.Text = "File copied. Press Ctrl + V in your email or in a folder to paste it.";
        }
        catch (Exception ex) { _notice.Text = ex.Message; }
        _notice.IsVisible = true;
    }

    private void EditedPicture()
    {
        _saveInfo!.Foreground = Dim;
        _saveInfo.Text = "Saving…";
        _dirty.Add(_index);
        QueueSave();
    }

    private async Task SaveLibraryChanges()
    {
        await _saveGate.WaitAsync();
        try
        {
            if (_dirty.Count == 0) return;
            var pending = _dirty.ToArray();
            _dirty.Clear();
            var changes = pending.Select(i => _family!.Captures![i].Edited(_items[i].Labels, _items[i].Favourite, _items[i].Caption)).ToArray();
            try
            {
                await Task.Run(() => _family!.Library!.SaveEdits(changes));
                for (int n = 0; n < pending.Length; n++)
                {
                    var capture = _family!.Captures![pending[n]];
                    capture.Tags = changes[n].Tags; capture.Favourite = changes[n].Favourite; capture.Note = changes[n].Note;
                }
                _family!.Edited = true;
                SavedChanges();
            }
            catch (Exception ex) { _dirty.UnionWith(pending); SavingProblem(ex); }
        }
        finally { _saveGate.Release(); }
    }

    private void SavedChanges()
    {
        if (_family == null) return;
        if (_saveFailed) _notice.IsVisible = false;
        _saveFailed = false;
        if (_dirty.Count == 0 || !_family.InLibrary)
        {
            _saveInfo!.Text = _family.InLibrary ? "Changes saved" : "Review saved on this computer";
            _saveInfo.Foreground = Dim;
        }
    }

    private void SavingProblem(Exception ex)
    {
        _notice.Text = "Could not save your changes.  " + LibraryImport.FriendlyError(ex);
        _notice.IsVisible = true;
        _saveFailed = true;
        if (_saveInfo != null)
        {
            _saveInfo.Text = "Changes not saved";
            _saveInfo.Foreground = Paint("#FFCE83");
        }
    }

    private async Task<bool> LeaveWithoutSaving()
    {
        var prompt = new Window { Title = "Changes not saved", Width = 460, CanResize = false,
            SizeToContent = SizeToContent.Height, ShowInTaskbar = false };
        Theme(prompt);
        bool leave = false;
        var body = Stack(18, Heading("Changes not saved", 23), Text("Reconnect the library drive, check there’s enough free space and try closing again. Leaving now will lose recent edits.", 16, Muted),
            Ui.Row(9, Ui.Button("Stay", () => prompt.Close(), tone: Tone.Primary),
                Ui.Button("Leave without saving", () => { leave = true; prompt.Close(); })));
        body.Margin = new Thickness(22);
        prompt.Content = body;
        await prompt.ShowDialog(this);
        return _family!.Abandoned = leave;
    }
}
