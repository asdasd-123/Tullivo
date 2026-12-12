using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;

namespace Tullivo.Prototype;

internal sealed class DetectionWindow : Window
{
    private sealed record FrameChoice(DetectionFrame Frame)
    {
        public override string ToString() => $"{Frame.Time:0.00}s · Redwood {AnalysisStore.Visible(Frame, true).Count()} / YOLO {AnalysisStore.Visible(Frame, false).Count()} boxes";
    }
    public double? JumpTime { get; private set; }
    private readonly DetectionCanvas _canvas = new();
    private readonly ComboBox _frames = new() { MinWidth = 330 };
    private readonly ComboBox _model = new() { ItemsSource = new[] { "Redwood ≥ 0.30", "YOLO26x ≥ 0.25" }, SelectedIndex = 0, MinWidth = 190 };
    private readonly TextBlock _status = new() { TextWrapping = TextWrapping.Wrap };
    private int _version;
    private bool _closed;
    internal void SelectSampleForCheck(int index) => _frames.SelectedIndex = index;

    public DetectionWindow(MediaItem item, AnalysisResult result, string directory)
    {
        Title = "Detections — " + item.RelativePath;
        Width = 1100; Height = 800; MinWidth = 700; MinHeight = 500;
        Background = new SolidColorBrush(Color.Parse("#14181E"));
        var root = new Grid { RowDefinitions = new("Auto,*,Auto,Auto"), Margin = new Thickness(12) };
        var top = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10 };
        top.Children.Add(_model); top.Children.Add(_frames);
        var boxes = new CheckBox { Content = "Show boxes", IsChecked = true };
        top.Children.Add(boxes); root.Children.Add(top);
        Grid.SetRow(_canvas, 1); root.Children.Add(_canvas);
        Grid.SetRow(_status, 2); root.Children.Add(_status);
        var bottom = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10, Margin = new Thickness(0, 10, 0, 0) };
        var jump = new Button { Content = "Play from this frame [Enter]", IsVisible = item.IsVideo };
        void Jump() { if (item.IsVideo && _frames.SelectedItem is FrameChoice c) { JumpTime = c.Frame.Time; Close(); } }
        jump.Click += (_, _) => Jump(); bottom.Children.Add(jump);
        var close = new Button { Content = "Close [Esc]" }; close.Click += (_, _) => Close(); bottom.Children.Add(close);
        bottom.Children.Add(new TextBlock { Text = "← / → sample frames · species labels are approximate", VerticalAlignment = VerticalAlignment.Center });
        Grid.SetRow(bottom, 3); root.Children.Add(bottom); Content = root;
        _frames.ItemsSource = result.Frames.Select(f => new FrameChoice(f)).ToArray();
        _frames.SelectionChanged += async (_, _) =>
        {
            var version = ++_version;
            _canvas.SetFrame(null, null);
            if (_frames.SelectedItem is not FrameChoice choice) return;
            var frame = choice.Frame;
            _status.Text = result.Error is not null ? "Analysis incomplete: " + result.Error :
                $"{result.Frames.Count} sampled frame(s). Videos: 2 frames/sec plus final frame; brief appearances can be missed. " +
                (frame.Preview is null ? "This sample has no cached preview. Jump to it in the video." : "Up to eight representative previews saved per capture.");
            if (frame.Preview is null) return;
            try
            {
                // Only read cache-relative filenames, never arbitrary paths from a saved result.
                var path = Path.Combine(directory, Path.GetFileName(frame.Preview));
                var bitmap = await Task.Run(() => new Bitmap(path));
                if (_closed || version != _version) { bitmap.Dispose(); return; }
                _canvas.SetFrame(bitmap, frame);
            }
            catch (Exception ex) { if (version == _version) _status.Text = "Preview unavailable: " + ex.Message; }
        };
        _model.SelectionChanged += (_, _) => { _canvas.Redwood = _model.SelectedIndex == 0; _canvas.InvalidateVisual(); };
        boxes.IsCheckedChanged += (_, _) => { _canvas.Boxes = boxes.IsChecked == true; _canvas.InvalidateVisual(); };
        KeyDown += (_, e) =>
        {
            if (_frames.IsDropDownOpen || _model.IsDropDownOpen) return;
            if (e.Key == Key.Escape) Close();
            else if (e.Key == Key.Enter) Jump();
            else if (e.Key is Key.Left or Key.Right) _frames.SelectedIndex = Math.Clamp(_frames.SelectedIndex + (e.Key == Key.Right ? 1 : -1), 0, Math.Max(0, result.Frames.Count - 1));
            else return;
            e.Handled = true;
        };
        Closed += (_, _) => { _closed = true; ++_version; _canvas.SetFrame(null, null); };
        _frames.SelectedIndex = result.Frames.FindIndex(f => f.Preview is not null && (AnalysisStore.Visible(f, true).Any() || AnalysisStore.Visible(f, false).Any()));
        if (_frames.SelectedIndex < 0 && result.Frames.Count > 0) _frames.SelectedIndex = 0;
        if (result.Frames.Count == 0) _status.Text = result.Error ?? "No analysed frames.";
    }
}

internal sealed class DetectionCanvas : Control
{
    private Bitmap? _bitmap;
    private DetectionFrame? _frame;
    public bool Redwood { get; set; } = true;
    public bool Boxes { get; set; } = true;
    public void SetFrame(Bitmap? bitmap, DetectionFrame? frame)
    {
        _bitmap?.Dispose(); _bitmap = bitmap; _frame = frame; InvalidateVisual();
    }
    public override void Render(DrawingContext context)
    {
        context.FillRectangle(Brushes.Black, new Rect(Bounds.Size));
        if (_bitmap is null || _frame is null) return;
        var scale = Math.Min(Bounds.Width / _frame.Width, Bounds.Height / _frame.Height);
        var width = _frame.Width * scale; var height = _frame.Height * scale;
        var left = (Bounds.Width - width) / 2; var top = (Bounds.Height - height) / 2;
        context.DrawImage(_bitmap, new Rect(_bitmap.Size), new Rect(left, top, width, height));
        if (!Boxes) return;
        foreach (var box in AnalysisStore.Visible(_frame, Redwood))
        {
            if (box.Xyxy.Length != 4) continue;
            var xy = box.Xyxy;
            var rect = new Rect(left + xy[0] * scale, top + xy[1] * scale,
                Math.Max(0, xy[2] - xy[0]) * scale, Math.Max(0, xy[3] - xy[1]) * scale);
            var colour = box.ClassId == 1 ? Brushes.Cyan : Brushes.Lime;
            context.DrawRectangle(null, new Pen(colour, 2), rect);
            var text = new FormattedText($"{box.Label} {box.Score:P0}", CultureInfo.InvariantCulture,
                FlowDirection.LeftToRight, Typeface.Default, 13, colour);
            var point = new Point(rect.X, Math.Max(top, rect.Y - text.Height));
            context.FillRectangle(Brushes.Black, new Rect(point, new Size(text.Width, text.Height)));
            context.DrawText(text, point);
        }
    }
}
