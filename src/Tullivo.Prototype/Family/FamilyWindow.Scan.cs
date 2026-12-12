using Avalonia.Controls;
using static Tullivo.Prototype.Ui;

namespace Tullivo.Prototype;

internal sealed partial class FamilyWindow
{
    private ScanReport? _scanReport;
    private bool _showResults;
    private Button? _chooseAutomatically, _importMatches, _everything;
    private DetectorModel? _replaceModel;
    private Subjects _subject = Subjects.Both;
    private bool _stayAwake = true;
    private bool? _scanPhotos, _scanVideos;

    private static Control DetectorPreferences(LibrarySettings current, Action<ScanProfile, ScanDevice, int> changed)
    {
        int[] rates = [1, 2, 4, 8];
        var profile = Choices("Detector", ["Thorough · two models and close-ups", "RT-DETR Extra · whole frame",
            "RT-DETR Compact · lower memory"], (int)current.Detector);
        var device = Choices("Processing", ["Automatic · try GPU first", "CPU only"], (int)current.Device);
        var rate = Choices("Video sampling", ["1 frame per second", "2 frames per second", "4 frames per second",
            "8 frames per second"], Array.IndexOf(rates, current.SamplesPerSecond));
        var description = Text("", 14, Muted);
        void Update(bool save)
        {
            if (profile.SelectedIndex < 0 || device.SelectedIndex < 0 || rate.SelectedIndex < 0) return;
            var choice = (ScanProfile)profile.SelectedIndex;
            var size = DetectorModel.For(choice).Sum(m => m.ArchiveBytes);
            var hint = choice switch
            {
                ScanProfile.Thorough => "MegaDetector Extra checks the whole frame. If unsure, it also uses RT-DETRv2 R101 and close-ups for small or hidden subjects. Takes longer and uses more memory.",
                ScanProfile.Extra => "MegaDetector Extra checks the whole picture once per sample.",
                _ => "A smaller model for computers with less memory. It can miss small or partly hidden subjects."
            };
            description.Text = hint + $" Up to {Math.Ceiling(size / 1e6)} MB to download once.";
            if (save) changed(choice, (ScanDevice)device.SelectedIndex, rates[rate.SelectedIndex]);
        }
        profile.SelectionChanged += (_, _) => Update(true);
        device.SelectionChanged += (_, _) => Update(true);
        rate.SelectionChanged += (_, _) => Update(true);
        Update(false);
        return Stack(9, Text("Automatic selection", 17, Ink, true), profile, description,
            Columns("*,*", 12, Stack(5, SmallTitle("Processing"), device), Stack(5, SmallTitle("Video sampling"), rate)),
            Text("More frames can catch brief visits. Automatic tries DirectML on the graphics card and switches to the CPU if needed.", 14, Muted));
    }

    private async Task DetectionDialog()
    {
        if (Busy || _source == null) return;
        var dialog = Dialog("Choose automatically", 600);
        var videos = Offered.Where(x => x.IsVideo).ToArray();
        var photos = Offered.Where(x => !x.IsVideo).ToArray();
        var checkVideos = new CheckBox { Content = Count(videos.Length, "video"), IsChecked = videos.Length > 0 && (_scanVideos ?? true),
            IsVisible = videos.Length > 0, FontSize = 16 };
        var checkPhotos = new CheckBox { Content = Count(photos.Length, "photo"), IsChecked = photos.Length > 0 && (videos.Length == 0 || _scanPhotos == true),
            IsVisible = photos.Length > 0, FontSize = 16 };
        if (photos.Length == 0) checkVideos.IsChecked = videos.Length > 0;
        var awake = new CheckBox { Content = "Keep this PC awake during the scan", IsChecked = _stayAwake, FontSize = 15 };
        var target = Choices("Look for", ["Wildlife and people", "Wildlife only", "People only"], (int)_subject);
        var options = new ScanOptions(_settings.Detector, _settings.Device, _settings.SamplesPerSecond, _subject);
        var missing = options.Models.Where(m => m == _replaceModel || !m.Installed).ToArray();
        var hosts = string.Join(" and ", missing.Select(m => m.DirectDownload == null ? "Zenodo" : "Hugging Face"));
        bool allowDownload = missing.Length > 0;
        var smaller = options.Profile == ScanProfile.Compact ? "" : " For a smaller download, choose Compact in Settings.";
        var consent = allowDownload
            ? $"Download up to {Math.Ceiling(missing.Sum(m => m.ArchiveBytes) / 1e6)} MB from {hosts}. Tullivo saves the detector files here for offline use." + smaller
            : "The detector is saved on this PC. You can scan offline.";
        var privacy = Text("Photos and videos stay on this PC. You choose what to import after the scan.", 15, Pine, true);
        var description = Text("", 14, Muted);
        bool start = false;
        var scan = Button(allowDownload ? (missing.Any(m => m == _replaceModel) ? "Download again and scan" : "Download and scan") : "Start scan",
            () => { start = true; dialog.Close(); }, "search", Tone.Primary);
        void Selection()
        {
            var includeVideos = checkVideos.IsChecked == true;
            scan.IsEnabled = checkPhotos.IsChecked == true || includeVideos;
            var rate = options.SamplesPerSecond;
            var timing = includeVideos ? $"Checks {rate} {(rate == 1 ? "frame" : "frames")} per second until a strong match. " : "";
            description.Text = timing + (options.Profile == ScanProfile.Thorough
                ? "Large cards can take hours. For a faster scan, choose Extra or Compact in Settings."
                : "You can change the detector and video sampling in Settings.");
        }
        checkVideos.IsCheckedChanged += (_, _) => Selection();
        checkPhotos.IsCheckedChanged += (_, _) => Selection();
        Selection();
        var content = Stack(11, target, Row(22, checkVideos, checkPhotos), SmallTitle(options.Name), description, awake,
            Panel(Stack(6, Text(allowDownload ? "Free detector download" : "Ready to scan", 16, Ink, true),
                Text(consent, 15, Muted)), 16, Paper), privacy);
        Fill(dialog, "Choose automatically", content, Button("Cancel", () => dialog.Close()), scan);
        await ShowDialogWindow(dialog);
        if (!start || target.SelectedIndex < 0) return;
        _stayAwake = awake.IsChecked == true;
        _scanVideos = checkVideos.IsChecked == true;
        _scanPhotos = checkPhotos.IsChecked == true;
        _subject = (Subjects)target.SelectedIndex;
        var files = Offered.Where(x => (x.IsVideo ? checkVideos : checkPhotos).IsChecked == true).ToArray();
        await ScanForSubjects(files, options with { Target = _subject }, missing);
    }

    private async Task ScanForSubjects(MediaItem[] files, ScanOptions options, DetectorModel[] downloads, CardScan? scanner = null)
    {
        if (Busy || _source == null || files.Length == 0) return;
        var source = _source;
        ClearNotice();
        await Work(async token =>
        {
            if (_sourceCard?.Key is { } key && AppFiles.CheckDirectory == null && CameraCard.VolumeId(_sourceCard.Root) != key)
                throw new IOException("The camera card has changed. Please open the card again.");
            var heading = Heading("Getting ready…", 25);
            var subtitle = OneLine(options.Name, 15, Muted);
            var status = Text("Checking the detector…", 16, Ink, true);
            var percent = OneLine("", 22, Forest, true);
            var detail = Text("", 15, Muted);
            var bar = new ProgressBar { Minimum = 0, Maximum = 1, Foreground = Pine, Background = Mist, Height = 10 };
            var stop = Button("Stop", () => _job?.Cancel(), "close");
            stop.Click += (_, _) => { stop.IsEnabled = false; heading.Text = "Stopping safely…"; };
            using var power = new ScanPower(_stayAwake);
            var advice = power.Active ? "You can minimise Tullivo. Leave the card connected. The display can turn off." :
                "You can minimise Tullivo. Leave the card connected and the PC awake.";
            _body.Content = Scroll(Centre(Panel(Stack(18,
                Columns("*,Auto", 10, heading, percent), subtitle, bar, status, detail, Divider(),
                Columns("*,Auto", 15, Text(advice + " If you stop, completed checks are saved for next time.", 15, Muted), stop)), 28), 700));
            var clock = System.Diagnostics.Stopwatch.StartNew();
            var progress = new Progress<ScanProgress>(p =>
            {
                if (token.IsCancellationRequested || _job?.Token != token) return;
                heading.Text = p.Action;
                bar.IsIndeterminate = !p.Fraction.HasValue;
                bar.Value = Math.Clamp(p.Fraction ?? 0, 0, 1);
                percent.Text = p.Fraction.HasValue ? $"≈ {Math.Min(99, (int)(100 * bar.Value))}%" : "";
                status.Text = p.Detail;
                var elapsed = clock.Elapsed;
                detail.Text = $"{p.Completed:N0} checked   ·   {p.Matches:N0} possible or likely matches   ·   " +
                    $"{(int)elapsed.TotalHours}:{elapsed.Minutes:00}:{elapsed.Seconds:00} elapsed";
                subtitle.Text = options.Name + (p.Device.Length > 0 ? "   ·   " + p.Device : "");
            });
            var previous = _scanReport;
            _scanReport = await Task.Run(() => (scanner ?? new CardScan()).RunAsync(source, files, options, downloads, token, progress));
            if (previous?.Options == options && previous.Candidates.SequenceEqual(files))
            {
                _scanReport.IncludePossible = previous.IncludePossible;
                _scanReport.IncludeChosen = previous.IncludeChosen;
                _scanReport.PickedInReview.UnionWith(previous.PickedInReview);
            }
            _replaceModel = _scanReport.NeedsDownload;
            _showResults = true;
        });
        OpenImport();
    }

    private Control DetectionResults(ScanReport report)
    {
        var likely = report.Checked.Where(m => m.Level == MatchLevel.Likely).ToArray();
        var possible = report.Checked.Where(m => m.Level == MatchLevel.Possible).ToArray();
        var others = report.Checked.Where(m => m.Level == MatchLevel.None).ToArray();
        var title = report.Error != null ? "Scan interrupted" : report.Unfinished > 0 ? "Scan stopped" :
            report.Problems.Count > 0 ? "Scan finished with some issues" : "Scan complete";
        void Back() { _showResults = false; OpenImport(); }
        var top = Columns("*,Auto", 12, Stack(5, Heading(title, 26), OneLine(SourceName() + "   ·   " + report.Options.Name +
            (report.Device.Length > 0 ? "   ·   " + report.Device : ""), 15, Muted)), Button("Back to card", Back, "back", Tone.Subtle, true));
        var totals = $"{report.Checked.Count:N0} checked   ·   {report.Problems.Count:N0} unreadable   ·   {report.Unfinished:N0} left";
        if (report.Reused > 0) totals += $"   ·   {report.Reused:N0} reused";
        var lookingFor = report.Options.Target switch
        {
            Subjects.Animals => "Wildlife only", Subjects.People => "People only", _ => "Wildlife and people"
        };
        int videoCount = report.Candidates.Count(m => m.IsVideo);
        var scope = $"{lookingFor}   ·   {Count(videoCount, "video")}   ·   {Count(report.Candidates.Length - videoCount, "photo")}";
        var body = Stack(13, Text(scope, 15, Muted), Text(totals, 16, Ink, true));
        if (report.Error is { } message) body.Children.Add(Text(message, 15, Warning, true));
        if (report.CacheErrors > 0) body.Children.Add(Text("Some results could not be saved. Those files will be checked again next time.", 15, Warning));
        if (report.Problems.Count > 0)
        {
            var list = Scroll(Stack(5, report.Problems.Take(30).Select(x => (Control)Text($"{x.Item.RelativePath}  —  {x.Message}", 14, Warning)).ToArray()));
            list.MaxHeight = 88;
            body.Children.Add(list);
            body.Children.Add(Button("Review unreadable files", () => _ = ReviewCard(report.Problems.Select(x => x.Item).ToList()), "alert", Tone.Secondary, true));
            body.Children.Add(Text("To import a file the scan couldn’t check, choose it manually and use Back to card.", 14, Muted));
        }
        if (report.Unfinished > 0 || report.Problems.Count > 0)
        {
            var again = report.Error != null || report.Problems.Count > 0 || report.Options.Models.Any(m => !m.Installed);
            body.Children.Add(Button(again ? "Try again…" : "Resume scan", () =>
            {
                if (again) _ = DetectionDialog();
                else _ = ScanForSubjects(report.Candidates, report.Options, []);
            }, "refresh", Tone.Selected, true));
        }
        if (report.Checked.Count > 0)
        {
            body.Children.Add(Divider());
            var groups = new List<Control>();
            void Group(ScanMatch[] matches, string label)
            {
                if (matches.Length > 0) groups.Add(Button($"{label} ({matches.Length:N0})",
                    () => _ = ReviewCard(matches.Select(x => x.Item).ToList()), "photo", Tone.Secondary, true));
            }
            Group(likely, "Likely matches");
            Group(possible, "Possible matches");
            Group(others, "No match");
            body.Children.Add(Wrap(10, groups.ToArray()));
            body.Children.Add(Text("The detector can miss animals and people. Open a group to choose or skip files. Skipped files stay out of this import.", 15, Muted));
            if (possible.Length > 0)
            {
                var include = new CheckBox { Content = "Include possible matches", IsChecked = report.IncludePossible, FontSize = 16 };
                include.IsCheckedChanged += (_, _) => { report.IncludePossible = include.IsChecked == true; OpenImport(); };
                body.Children.Add(include);
            }
            var extras = report.Checked.Where(m => !report.InGroup(m) && m.Item.Decision == Decision.Keep).ToArray();
            var picked = extras.Count(m => report.PickedInReview.Contains(m.Item.Identity));
            if (picked > 0)
                body.Children.Add(Text($"Included {Count(picked, "file")} you chose while reviewing. Skip to remove.", 15, Forest));
            var additions = extras.Length - picked;
            if (additions > 0)
            {
                var add = new CheckBox { Content = $"Also include {additions:N0} chosen manually outside these matches", IsChecked = report.IncludeChosen, FontSize = 16 };
                add.IsCheckedChanged += (_, _) => { report.IncludeChosen = add.IsChecked == true; OpenImport(); };
                body.Children.Add(add);
            }
            var selection = report.Selection();
            var skipped = report.Checked.Count(m => report.InGroup(m) && m.Item.Decision == Decision.Discard);
            var videos = selection.Count(m => m.Item.IsVideo);
            var recap = selection.Length == 0 ? "No files selected" :
                $"{Count(videos, "video")}   ·   {Count(selection.Length - videos, "photo")}   ·   {LibraryPaths.ShortSize(selection.Sum(x => x.Item.Length))}";
            if (skipped > 0) recap += $"   ·   {skipped:N0} skipped";
            _importMatches = Button($"Import {Count(selection.Length, "file")}", () =>
                _ = ImportSelection(new ImportPlan(selection.Select(x => x.Item).ToArray(), selection.ToDictionary(x => x.Item.Identity))),
                "import", Tone.Primary);
            _importMatches.IsEnabled = selection.Length > 0;
            body.Children.Add(Divider());
            body.Children.Add(Columns("*,Auto", 12, Stack(5, Text(recap, 17, Forest, true), OneLine(_settings.LibraryFolder(), 14, Muted)), _importMatches));
        }
        var footer = Wrap(12, Button("Manually choose", () => { _showResults = false; _ = ReviewCard(); }, "photo"),
            Button("Change scan…", () => _ = DetectionDialog(), "search", Tone.Subtle));
        return Centre(Stack(17, top, Panel(body), footer, Text("Nothing has been removed from your card.", 14, Muted)), 860);
    }
}
