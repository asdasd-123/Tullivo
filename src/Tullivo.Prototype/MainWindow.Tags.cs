using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Platform.Storage;

namespace Tullivo.Prototype;

public sealed partial class MainWindow
{
    private sealed record Scenario(string Id, string Label, int Target);
    private static readonly Scenario[] Scenarios =
    [
        new("wind-vegetation", "Wind / vegetation", 30),
        new("other-empty", "Other empty", 15),
        new("clear-animal", "Clear animal", 20),
        new("clear-person", "Clear person", 15),
        new("partially-hidden", "Partially hidden", 15),
        new("through-window", "Through window", 15),
        new("small-distant-brief", "Small / distant / brief", 10)
    ];
    private readonly Dictionary<string, ToggleButton> _tagButtons = [];
    private readonly Dictionary<string, int> _tagCounts = [];
    private readonly CheckBox _nightTag = new() { Content = "Night / infrared" };
    private readonly TextBox _tagNote = new() { Watermark = "Optional note: subject, location, video time", MinWidth = 250, MaxLength = 2000 };
    private bool _updatingTags;

    private Control BuildTags()
    {
        var panel = new StackPanel { Spacing = 5, Margin = new Thickness(0, 0, 0, 8) };
        panel.Children.Add(Row(Label("Evaluation tags — independent of Keep / Discard"), Button("Export tagged list…", ExportTags)));
        var buttons = new WrapPanel { Orientation = Orientation.Horizontal };
        foreach (var scenario in Scenarios)
        {
            var button = new ToggleButton { Margin = new Thickness(0, 0, 5, 5), Padding = new Thickness(8, 5) };
            ToolTip.SetTip(button, $"{scenario.Label}: target {scenario.Target}. Click to set this category; click again to remove it. Does not advance or change Keep/Discard.");
            button.Click += (_, _) => ToggleScenario(scenario.Id);
            _tagButtons[scenario.Id] = button;
            buttons.Children.Add(button);
        }
        panel.Children.Add(buttons);
        var notes = new Grid { ColumnDefinitions = new("Auto,*") };
        _nightTag.Margin = new Thickness(0, 0, 12, 0);
        notes.Children.Add(_nightTag); Grid.SetColumn(_tagNote, 1); notes.Children.Add(_tagNote);
        ToolTip.SetTip(_tagNote, "Optional subject/location/time note. Enter or Escape returns keyboard control to review. Notes save automatically.");
        panel.Children.Add(notes);
        _nightTag.IsCheckedChanged += (_, _) =>
        {
            if (_updatingTags || _index < 0 || _closing) return;
            var item = _items[_index]; item.Tags = item.Tags with { Night = _nightTag.IsChecked == true };
            QueueSave();
        };
        _tagNote.PropertyChanged += (_, change) =>
        {
            if (change.Property != TextBox.TextProperty || _updatingTags || _index < 0 || _closing) return;
            var item = _items[_index]; item.Tags = item.Tags with { Note = _tagNote.Text ?? "" };
            QueueSave();
        };
        RefreshTags();
        return panel;
    }

    private void ToggleScenario(string id)
    {
        if (_index < 0 || _closing || !Scenarios.Any(s => s.Id == id)) return;
        var item = _items[_index];
        var before = item.Tags.Scenario;
        var after = before == id ? null : id;
        if (before is not null) _tagCounts[before] = Math.Max(0, _tagCounts.GetValueOrDefault(before) - 1);
        if (after is not null) _tagCounts[after] = _tagCounts.GetValueOrDefault(after) + 1;
        item.Tags = item.Tags with { Scenario = after };
        var trace = BeginAction("scenario_tag_changed");
        _diagnostics.Detail(trace, "scenario", after ?? "none");
        RefreshTags(); QueueSave();
    }

    private void RecountTags()
    {
        _tagCounts.Clear();
        foreach (var item in _items)
            if (item.Tags.Scenario is { } id) _tagCounts[id] = _tagCounts.GetValueOrDefault(id) + 1;
    }

    private void RefreshTags()
    {
        _updatingTags = true;
        try
        {
            var tags = _items.ElementAtOrDefault(_index)?.Tags;
            foreach (var scenario in Scenarios)
            {
                var button = _tagButtons[scenario.Id];
                button.Content = $"{scenario.Label} ({_tagCounts.GetValueOrDefault(scenario.Id)}/{scenario.Target})";
                button.IsChecked = tags?.Scenario == scenario.Id;
                button.IsEnabled = tags is not null;
            }
            _nightTag.IsEnabled = _tagNote.IsEnabled = tags is not null;
            _nightTag.IsChecked = tags?.Night == true;
            _tagNote.Text = tags?.Note ?? "";
        }
        finally { _updatingTags = false; }
    }

    private string TaggedManifest() => JsonSerializer.Serialize(new
    {
        Source = _root, ExportedUtc = DateTime.UtcNow,
        Files = _items.Where(x => !x.Tags.IsEmpty).Select(x => new
        {
            x.RelativePath, x.Length, x.ModifiedUtc, x.Identity, x.IsVideo,
            Decision = x.Decision.ToString(), x.Tags
        })
    }, new JsonSerializerOptions { WriteIndented = true });

    private async void ExportTags()
    {
        if (_root is null) return;
        var file = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
            { Title = "Export tagged capture list", SuggestedFileName = "tullivo-tagged-captures.json", DefaultExtension = "json" });
        if (file is null) return;
        try
        {
            var json = TaggedManifest();
            await using var stream = await file.OpenWriteAsync(); stream.SetLength(0);
            await using var writer = new StreamWriter(stream); await writer.WriteAsync(json);
            _notice.Text = "Tagged list exported, including Keep and Discard captures. Original media has not been copied or removed.";
        }
        catch (Exception ex) { _notice.Text = "Tag export failed: " + ex.Message; }
    }
}
