using System.Text.Json;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.VisualTree;
using LibVLCSharp.Shared;

namespace Tullivo.Prototype;

public sealed partial class MainWindow
{
    private async Task CheckWarmAsync(string? sourceFolder)
    {
        var report = Path.Combine(AppFiles.Root, "warm-check-result.txt");
        Directory.CreateDirectory(AppFiles.Root);
        File.WriteAllText(report, "RUNNING: prepared embedded video switch latency\n");
        var limit = sourceFolder is null ? 60 : 120;
        using var watchdog = new System.Threading.Timer(_ =>
        {
            File.AppendAllText(report, $"FAIL: playback check exceeded {limit} seconds\n");
            Environment.Exit(2);
        }, null, limit * 1000, Timeout.Infinite);
        // Keep the generated benchmark's fixed time limits. An actual camera
        // folder can contain high bitrate clips and run on a busy or slow PC.
        // Report extra preparation separately from the unchanged promotion test.
        async Task CheckReady(Func<bool> ready, string activity)
        {
            if (sourceFolder == null || ready()) return;
            var elapsed = System.Diagnostics.Stopwatch.StartNew();
            while (!ready() && elapsed.ElapsedMilliseconds < 10000) await Task.Delay(25);
            File.AppendAllText(report, $"Camera fixture  {activity} took an extra {elapsed.ElapsedMilliseconds} ms.  " +
                $"Player {_player?.State}, prepared slots {string.Join(", ", _slots.Where(s => s.Ready).Select(s => s.Index))}.\n");
        }
        try
        {
            var folder = Path.Combine(AppFiles.Root, "Checks", sourceFolder is null ? "WarmVideos" : "WarmCamera", Guid.NewGuid().ToString("N"));
            await Task.Run(() =>
            {
                Directory.CreateDirectory(folder);
                if (sourceFolder is null)
                    for (int i = 0; i < 6; i++) DemoMedia.CreateVideo(Path.Combine(folder, $"{i:0000}.avi"), i);
                else
                {
                    var videos = MediaScanner.Scan(sourceFolder, CancellationToken.None).Where(x => x.IsVideo).Take(6).ToArray();
                    if (videos.Length != 6 || videos.Sum(x => x.Length) > 512L * 1024 * 1024)
                        throw new Exception("Camera check requires six videos totalling at most 512 MiB.");
                    for (int i = 0; i < videos.Length; i++)
                        File.Copy(videos[i].Path, Path.Combine(folder, $"{i:0000}" + Path.GetExtension(videos[i].Path)));
                }
                File.WriteAllText(Path.Combine(folder, "9999-corrupt.mp4"), "not a video");
            });
            await LoadFolder(folder);
            _speed.SelectedIndex = 9;
            Show(0);
            _direction = 1; Replan();
            await Task.Delay(2000);
            var timings = new List<double>();
            for (int i = 1; i <= 4; i++)
            {
                await CheckReady(() => _slots.Any(s => s != _activeSlot && s.Index == i && s.Ready), $"Prepare {i}");
                var standby = _slots.SingleOrDefault(s => s != _activeSlot && s.Index == i);
                if (standby?.Ready != true || standby.Player.State != VLCState.Paused || standby.Player.Time > 200)
                    throw new Exception("Upcoming video is not paused near its beginning before navigation.");
                var handle = standby.Player.Hwnd;
                if (OperatingSystem.IsWindows() && handle == IntPtr.Zero) throw new Exception("Standby has no embedded native surface.");
                if (i == 1 && sourceFolder is null)
                {
                    var snapshot = Path.Combine(folder, "prepared-first-frame.png");
                    if (!await Task.Run(() => standby.Player.TakeSnapshot(0, snapshot, 640, 360)))
                        throw new Exception("Standby output could not provide a decoded frame.");
                    File.AppendAllText(report, "Prepared first-frame snapshot: " + snapshot + "\n");
                }
                Show(i);
                var trace = _currentTrace;
                var selectedSlot = _activeSlot;
                await Task.Delay(1500);
                if (_player?.IsPlaying != true) throw new Exception("Selected video did not play.");
                if (Math.Abs(_player.Rate - 8f) > .01) throw new Exception("Prepared video did not use the selected 8x speed.");
                if (_activeSlot is null || _activeSlot != selectedSlot || _activeSlot.Index != i) throw new Exception("A stale preparation replaced the selected capture.");
                if (_activeSlot.OutputEvents != 1) throw new Exception("Video output was recreated during promotion.");
                if (_player.Hwnd != handle) throw new Exception("Promotion reattached the native output.");
                if (_videoCache?.GetLocal(i - 1) is null) throw new Exception("Recent video was not retained for backtracking.");
                using var json = JsonDocument.Parse(_diagnostics.ToJson());
                var action = json.RootElement.GetProperty("Actions").EnumerateArray().Single(a => a.GetProperty("Id").GetInt64() == trace);
                var marks = action.GetProperty("MilestonesMs");
                if (action.GetProperty("Details").GetProperty("player_path").GetString() != "prepared_hit")
                    throw new Exception("Look-ahead did not prepare the next capture before navigation.");
                var ms = marks.TryGetProperty("surface_presented", out var presented) ? presented.GetDouble() : marks.GetProperty("video_output_created").GetDouble();
                timings.Add(ms);
                File.AppendAllText(report, $"Switch {i}: output available / surface selected in {ms:F2} ms\n");
            }
            await _diagnostics.FlushAsync();
            if (timings.Max() >= 80) throw new Exception("Prepared switches must make the video output available within 80 ms (excludes physical display).");
            File.AppendAllText(report, "PASS: all prepared switches below 80 ms\n");
            // Reverse direction, then exercise a prepared switch going backwards.
            Show(3);
            await Task.Delay(1200);
            await CheckReady(() => _slots.Any(s => s != _activeSlot && s.Index == 2 && s.Ready), "Prepare in reverse");
            Show(2);
            await Task.Delay(500);
            if (_activeSlot?.Index != 2 || _player?.IsPlaying != true || _videoSource != "prepared video")
                throw new Exception("Backward preparation failed.");
            File.AppendAllText(report, "PASS: reversal and prepared backward switch\n");
            // Deliberately replace work before native output can be created.
            foreach (var index in new[] { 5, 0, 4, 1, 3, 0 }) { Show(index); await Task.Delay(10); }
            await Task.Delay(1200);
            await CheckReady(() => _player?.IsPlaying == true && !_waitingVideo, "Rapid jumps");
            if (_activeSlot?.Index != 0 || _player?.IsPlaying != true || _videoViews.Count(v => v.IsVisible) != 1)
                throw new Exception("Rapid navigation did not settle on the latest capture.");
            if (_slots.Any(s => s != _activeSlot && s.Ready && s.Player.State != VLCState.Paused)) throw new Exception("Standby video is not paused.");
            File.AppendAllText(report, "PASS: rapid navigation, latest selection, single surface and paused standby\n");
            _prepare.IsChecked = false;
            Show(3);
            await Task.Delay(1200);
            await CheckReady(() => _player?.IsPlaying == true && !_waitingVideo, "Cold playback");
            if (_player?.IsPlaying != true) throw new Exception("Cold fallback did not play.");
            Seek(2); await Task.Delay(150);
            TogglePlay(); await Task.Delay(100);
            if (_player.State != VLCState.Paused) throw new Exception("Pause control failed.");
            TogglePlay(); await Task.Delay(100);
            if (!_player.IsPlaying) throw new Exception("Resume control failed.");
            File.AppendAllText(report, "PASS: preparation disabled, cold fallback, seek and pause/resume\n");
            Show(6);
            await Task.Delay(500);
            await CheckReady(() => !_waitingVideo, "Detect broken file");
            if (_waitingVideo || !_message.IsVisible || _activeSlot?.Ready == true)
                throw new Exception("Corrupt video did not report failure promptly.");
            Show(1); await Task.Delay(1000);
            await CheckReady(() => _player?.IsPlaying == true && !_waitingVideo, "Recover after broken file");
            if (_player?.IsPlaying != true) throw new Exception("Playback did not recover after corrupt video.");
            File.AppendAllText(report, "PASS: corrupt-video reporting and recovery\n");
            _prepare.IsChecked = true;
            _analysisFilterIndices = new HashSet<int> { 0, 3 };
            Show(0); _direction = 1; Replan(); await Task.Delay(1800);
            await CheckReady(() => _slots.Any(s => s != _activeSlot && s.Index == 3 && s.Ready), "Prepare filtered match");
            var filteredStandby = _slots.Single(s => s != _activeSlot);
            if (filteredStandby.Index != 3 || !filteredStandby.Ready)
                throw new Exception("Filtered navigation did not prepare the next matching video.");
            Navigate(1);
            if (_index != 3 || _activeSlot != filteredStandby || _videoSource != "prepared video")
                throw new Exception("Filtered navigation did not promote the prepared matching video.");
            _analysisFilterIndices = null;
            File.AppendAllText(report, "PASS: sparse filter stages and prepares the next matching video\n");
            var oldCache = _videoCache!;
            await LoadFolder(folder);
            await oldCache.Completion.WaitAsync(TimeSpan.FromSeconds(3));
            Show(2); await Task.Delay(1000);
            await CheckReady(() => _player?.IsPlaying == true && !_waitingVideo, "Reopen");
            if (_player?.IsPlaying != true) throw new Exception("Folder reload did not recover playback.");
            File.AppendAllText(report, "PASS: folder reload releases the old cache and restores playback\n");
            _prepare.IsChecked = true;
            Show(4); // Close while foreground/background preparation is still in flight.
            Close();
        }
        catch (Exception ex)
        {
            File.AppendAllText(report, "FAIL: " + ex.Message + "\n");
            await _diagnostics.FlushAsync();
            Environment.Exit(1);
        }
    }

    private async Task CheckUiAsync()
    {
        var reportPath = Path.Combine(AppFiles.Root, "ui-check-result.txt");
        Directory.CreateDirectory(AppFiles.Root);
        File.WriteAllText(reportPath, "RUNNING: packaged photo/video transition check\n");
        try
        {
            // Generate enough photos to bracket the clip before starting
            // the playback deadline. Encoding JPEGs is outside the test.
            var demo = await Task.Run(() => DemoMedia.Create(count: 16));
            using var watchdog = new System.Threading.Timer(_ =>
            {
                File.AppendAllText(reportPath, "FAIL: UI did not complete photo/video transitions within 30 seconds.\n");
                Environment.Exit(2);
            }, null, 30_000, Timeout.Infinite);
            await LoadFolder(demo);
            Show(0);
            await Task.Delay(500);
            if (_image.Source is null) throw new Exception("Photo was not displayed.");
            File.AppendAllText(reportPath, "PASS: first photo displayed\n");
            var intervalEditor = _discardInterval.GetVisualDescendants().OfType<TextBox>().Single();
            intervalEditor.Focus();
            if (FocusManager?.GetFocusedElement() != intervalEditor) throw new Exception("Could not focus milliseconds editor.");
            _image.RaiseEvent(new PointerPressedEventArgs(_image, new Pointer(123, PointerType.Mouse, true),
                this, new Avalonia.Point(10, 10), 0,
                new PointerPointProperties(RawInputModifiers.LeftMouseButton, PointerUpdateKind.LeftButtonPressed), KeyModifiers.None));
            var reviewFocus = FocusManager?.GetFocusedElement() as Avalonia.Interactivity.Interactive;
            reviewFocus?.RaiseEvent(new KeyEventArgs { RoutedEvent = KeyDownEvent, Key = Key.D });
            reviewFocus?.RaiseEvent(new KeyEventArgs { RoutedEvent = KeyUpEvent, Key = Key.D });
            if (_index != 1 || _items[0].Decision != Decision.Discard)
                throw new Exception("Clicking the image left keyboard focus in the milliseconds editor; D did not discard.");
            Undo();
            File.AppendAllText(reportPath, "PASS: clicking the image exits milliseconds editing and restores D shortcut\n");
            var taggedCapture = _items[0];
            taggedCapture.Tags = new(); _items[1].Tags = new(); RecountTags(); RefreshTags();
            var beforeDecision = taggedCapture.Decision;
            var beforeIndex = _index;
            _tagButtons["through-window"].RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Avalonia.Controls.Button.ClickEvent));
            if (taggedCapture.Tags.Scenario != "through-window" || taggedCapture.Decision != beforeDecision || _index != beforeIndex)
                throw new Exception("Scenario tagging changed the decision or navigated.");
            _tagNote.Focus();
            _tagNote.Text = "person in middle window at 4 seconds";
            _tagNote.RaiseEvent(new KeyEventArgs { RoutedEvent = KeyDownEvent, Key = Key.D });
            _tagNote.RaiseEvent(new KeyEventArgs { RoutedEvent = KeyUpEvent, Key = Key.D });
            if (taggedCapture.Decision != beforeDecision || _index != beforeIndex) throw new Exception("Typing a note triggered a decision shortcut.");
            _tagNote.RaiseEvent(new KeyEventArgs { RoutedEvent = KeyDownEvent, Key = Key.Enter });
            _open.RaiseEvent(new KeyEventArgs { RoutedEvent = KeyUpEvent, Key = Key.Enter });
            if (FocusManager?.GetFocusedElement() == _tagNote) throw new Exception("Enter did not return focus to review.");
            _nightTag.IsChecked = true;
            SetDecision(taggedCapture, Decision.Discard);
            Show(1); await Task.Delay(100);
            if (!_items[1].Tags.IsEmpty) throw new Exception("Showing the next capture copied the previous tags.");
            Show(0);
            if (_tagNote.Text != "person in middle window at 4 seconds" || !_nightTag.IsChecked.GetValueOrDefault())
                throw new Exception("Tags were not restored on return.");
            await SaveSession();
            await LoadFolder(demo);
            if (_index != 0 || _items[0].Decision != Decision.Discard || _items[0].Tags.Scenario != "through-window" || !_items[0].Tags.Night)
                throw new Exception("Tags, decisions or position did not survive a reload.");
            using (var manifest = JsonDocument.Parse(TaggedManifest()))
            {
                var tagged = manifest.RootElement.GetProperty("Files").EnumerateArray().Single(x => x.GetProperty("RelativePath").GetString() == _items[0].RelativePath);
                if (tagged.GetProperty("Decision").GetString() != "Discard") throw new Exception("Tagged export omitted a discarded capture.");
            }
            ToggleScenario("clear-person");
            if (_items[0].Tags.Scenario != "clear-person" || _tagCounts.GetValueOrDefault("through-window") != 0)
                throw new Exception("Changing scenario did not replace the category and counts.");
            ToggleScenario("clear-person");
            if (_items[0].Tags.Scenario is not null) throw new Exception("Clicking the selected tag did not clear it.");
            _nightTag.IsChecked = false; _tagNote.Text = "";
            SetDecision(_items[0], beforeDecision);
            _open.Focus();
            File.AppendAllText(reportPath, "PASS: independent scenario buttons, notes, night flag, persistence, counts and export of discarded tagged media\n");
            void KeyEvent(Key key, bool down, KeyModifiers modifiers = KeyModifiers.None) =>
                _open.RaiseEvent(new KeyEventArgs { RoutedEvent = down ? KeyDownEvent : KeyUpEvent, Key = key, KeyModifiers = modifiers });
            Show(2);
            KeyEvent(Key.LeftShift, true, KeyModifiers.Shift);
            KeyEvent(Key.LeftShift, true, KeyModifiers.Shift);
            if (_index != 2) throw new Exception("Left Shift navigated before release.");
            KeyEvent(Key.LeftShift, false);
            if (_index != 1) throw new Exception("Left Shift did not go back exactly one capture.");
            KeyEvent(Key.LeftShift, false);
            if (_index != 1) throw new Exception("An unmatched Shift release navigated.");
            KeyEvent(Key.LeftShift, true, KeyModifiers.Shift);
            KeyEvent(Key.Right, true, KeyModifiers.Shift);
            KeyEvent(Key.Right, false, KeyModifiers.Shift);
            KeyEvent(Key.LeftShift, false);
            if (_index != 1) throw new Exception("Shift+arrow also triggered previous capture.");
            KeyEvent(Key.RightShift, true, KeyModifiers.Shift);
            KeyEvent(Key.RightShift, false);
            if (_index != 1) throw new Exception("Right Shift triggered previous capture.");
            _tagNote.Focus();
            KeyEvent(Key.LeftShift, true, KeyModifiers.Shift);
            KeyEvent(Key.LeftShift, false);
            if (_index != 1) throw new Exception("Shift while editing a note navigated.");
            _open.Focus();
            Show(0);
            KeyEvent(Key.LeftShift, true, KeyModifiers.Shift);
            KeyEvent(Key.LeftShift, false);
            if (_index != 0) throw new Exception("Left Shift moved before the first capture.");
            File.AppendAllText(reportPath, "PASS: Left Shift release, repeat suppression, Shift+arrow, Right Shift, note editing and first-capture boundary\n");
            await CheckDiscardHoldAsync();
            File.AppendAllText(reportPath, "PASS: hold-D startup delay, configured dwell, loading exclusion, release cancellation, Shift cancellation and disabled advance\n");
            var video = _items.FindIndex(x => x.IsVideo);
            var testedSwitches = new HashSet<long>();
            for (var iteration = 0; iteration < 3; iteration++)
            {
                File.AppendAllText(reportPath, $"Switching to video, iteration {iteration + 1}\n");
                Show(video);
                testedSwitches.Add(_currentTrace);
                await Task.Delay(1200);
                if (_player is null || !_player.IsPlaying) throw new Exception("Embedded video did not enter playing state.");
                if (Math.Abs(_player.Rate - PlaybackRate) > .01) throw new Exception("Selected speed was not applied to the next video.");
                File.AppendAllText(reportPath, "PASS: embedded video playing and UI dispatcher responsive\n");
                // Exercise Stop/Play while a video is already active, including native diagnostic callbacks.
                Show(video);
                testedSwitches.Add(_currentTrace);
                await Task.Delay(700);
                if (!_player.IsPlaying) throw new Exception("Consecutive video restart did not enter playing state.");
                File.AppendAllText(reportPath, "PASS: consecutive video restart with diagnostic callbacks\n");
                if (iteration == 0)
                {
                    // Exercise Avalonia's actual routed button key handlers, not just TogglePlay.
                    var focusedButton = new Button { Content = "Keyboard regression check" };
                    int clicks = 0;
                    focusedButton.Click += (_, _) => clicks++;
                    _viewer.Children.Add(focusedButton);
                    if (!focusedButton.Focus()) throw new Exception("Could not focus the regression button.");
                    void SpacePress()
                    {
                        focusedButton.RaiseEvent(new KeyEventArgs { RoutedEvent = KeyDownEvent, Key = Key.Space });
                        focusedButton.RaiseEvent(new KeyEventArgs { RoutedEvent = KeyDownEvent, Key = Key.Space });
                        focusedButton.RaiseEvent(new KeyEventArgs { RoutedEvent = KeyUpEvent, Key = Key.Space });
                    }
                    SpacePress(); await Task.Delay(100);
                    if (_player.State != VLCState.Paused) throw new Exception("Space did not pause playback.");
                    if (clicks != 0) throw new Exception("Space also activated the focused button.");
                    SpacePress(); await Task.Delay(100);
                    if (!_player.IsPlaying || clicks != 0) throw new Exception("Space did not exclusively resume playback.");
                    focusedButton.RaiseEvent(new KeyEventArgs { RoutedEvent = KeyDownEvent, Key = Key.Enter });
                    focusedButton.RaiseEvent(new KeyEventArgs { RoutedEvent = KeyUpEvent, Key = Key.Enter });
                    if (clicks != 1) throw new Exception("Enter no longer activates the focused button.");
                    focusedButton.RaiseEvent(new KeyEventArgs { RoutedEvent = KeyDownEvent, Key = Key.D2, KeyModifiers = KeyModifiers.Control });
                    focusedButton.RaiseEvent(new KeyEventArgs { RoutedEvent = KeyUpEvent, Key = Key.D2, KeyModifiers = KeyModifiers.Control });
                    if (PlaybackRate != 2f || Math.Abs(_player.Rate - 2f) > .01 || clicks != 1)
                        throw new Exception("Ctrl+2 did not select 2x without activating the focused button.");
                    focusedButton.RaiseEvent(new KeyEventArgs { RoutedEvent = KeyDownEvent, Key = Key.NumPad8, KeyModifiers = KeyModifiers.Control });
                    focusedButton.RaiseEvent(new KeyEventArgs { RoutedEvent = KeyUpEvent, Key = Key.NumPad8, KeyModifiers = KeyModifiers.Control });
                    if (PlaybackRate != 8f || Math.Abs(_player.Rate - 8f) > .01 || clicks != 1)
                        throw new Exception("Ctrl+NumPad8 did not select 8x without activating the focused button.");
                    _speed.SelectedIndex = 3;
                    _viewer.Children.Remove(focusedButton);
                    File.AppendAllText(reportPath, "PASS: Space pauses/resumes without clicking the focused button\n");
                    var loopingSlot = _activeSlot!;
                    var outputCount = loopingSlot.OutputEvents;
                    SeekTo(_player.Length - 600, "loop_check");
                    await Task.Delay(1200);
                    if (_activeSlot != loopingSlot || !_player.IsPlaying || _player.Time >= _player.Length - 1000)
                        throw new Exception("Video did not loop back to its beginning.");
                    if (loopingSlot.OutputEvents != outputCount) throw new Exception("Looping recreated the video output.");
                    TogglePlay(); await Task.Delay(100);
                    _speed.SelectedIndex = 0;
                    if (_player.State != VLCState.Paused || Math.Abs(_player.Rate - .5f) > .01)
                        throw new Exception("Changing speed while paused changed playback state.");
                    _speed.SelectedIndex = 9;
                    TogglePlay(); await Task.Delay(100);
                    File.AppendAllText(reportPath, "PASS: Ctrl+2 speed, native looping without output recreation, and speed changes while paused\n");
                }
                Seek(2);
                await Task.Delay(250);
                TogglePlay();
                await Task.Delay(100);
                TogglePlay();
                Show(video + 1);
                await Task.Delay(300);
                if (_image.Source is null || _video.IsVisible) throw new Exception("Photo did not replace video.");
                File.AppendAllText(reportPath, "PASS: returned to photo\n");
            }
            CaptureDiagnostic();
            await _diagnostics.FlushAsync();
            using (var diagnostics = JsonDocument.Parse(await Task.Run(_diagnostics.ToJson)))
            {
                var switches = diagnostics.RootElement.GetProperty("Actions").EnumerateArray()
                    .Where(x => testedSwitches.Contains(x.GetProperty("Id").GetInt64())).ToArray();
                if (switches.Length < 6 || switches.Any(x => !x.GetProperty("MilestonesMs").TryGetProperty("vlc_playing", out _)))
                    throw new Exception("A video switch is missing its native playback event.");
            }
            File.AppendAllText(reportPath, "PASS: each video switch has its own native playback timestamp\n");
            File.AppendAllText(reportPath, "PASS: all embedded playback transitions completed\n");
            Close();
        }
        catch (Exception ex)
        {
            File.AppendAllText(reportPath, "FAIL: " + ex + "\n");
            Environment.Exit(1);
        }
    }
}
