using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Styling;

namespace Tullivo.Prototype;

internal static class Ui
{
    public static readonly IBrush Ink = Paint("#19362F");
    public static readonly IBrush Pine = Paint("#17634E");
    public static readonly IBrush Forest = Paint("#114D40");
    public static readonly IBrush Muted = Paint("#50645F");
    public static readonly IBrush Mist = Paint("#E4F0EA");
    public static readonly IBrush Line = Paint("#D6E0DA");
    public static readonly IBrush Paper = Paint("#F6F7F3");
    public static readonly IBrush Amber = Paint("#965020");
    public static readonly IBrush Ochre = Paint("#D68234");
    public static readonly IBrush Warning = Paint("#A33528");
    public static readonly IBrush White = Brushes.White;
    public static readonly IBrush Dim = Paint("#A6BAB3");
    public static readonly IBrush Night = Paint("#132320");
    public static readonly IBrush NightPanel = Paint("#1E322E");
    public static readonly IBrush NightLine = Paint("#3A514C");

    public static IBrush Paint(string colour) => new SolidColorBrush(Color.Parse(colour));

    public static TextBlock Text(string value, double size = 15, IBrush? colour = null, bool bold = false) => new()
    {
        Text = value, FontSize = size, Foreground = colour ?? Ink, FontWeight = bold ? FontWeight.SemiBold : FontWeight.Normal,
        VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.Wrap
    };

    public static TextBlock OneLine(string value, double size = 15, IBrush? colour = null, bool bold = false)
    {
        var label = Text(value, size, colour, bold);
        label.TextWrapping = TextWrapping.NoWrap;
        label.TextTrimming = TextTrimming.CharacterEllipsis;
        return label;
    }

    public static TextBlock Heading(string value, double size = 31) => Text(value, size, Ink, true);
    public static TextBlock SmallTitle(string value) => Text(value, 14, Muted, true);
    public static Border Panel(Control content, double padding = 22, IBrush? colour = null, bool outlined = true, double radius = 14) => new()
    {
        Child = content, Background = colour ?? White, BorderBrush = Line, BorderThickness = new Thickness(outlined ? 1 : 0),
        Padding = new Thickness(padding), CornerRadius = new CornerRadius(radius), ClipToBounds = true
    };

    public static StackPanel Stack(double gap, params Control[] controls)
    {
        var panel = new StackPanel { Spacing = gap };
        foreach (var c in controls) panel.Children.Add(c);
        return panel;
    }

    public static StackPanel Row(double gap, params Control[] controls)
    {
        var panel = Stack(gap, controls);
        panel.Orientation = Orientation.Horizontal;
        panel.VerticalAlignment = VerticalAlignment.Center;
        return panel;
    }

    public static WrapPanel Wrap(double gap, params Control[] controls)
    {
        var panel = new WrapPanel { Margin = new Thickness(0, 0, -gap, -gap) };
        foreach (var c in controls)
        {
            c.Margin = new Thickness(0, 0, gap, gap);
            panel.Children.Add(c);
        }
        return panel;
    }

    public static Grid Columns(string columns, double gap, params Control[] controls)
    {
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions(columns), ColumnSpacing = gap };
        for (int i = 0; i < controls.Length; i++) { Grid.SetColumn(controls[i], i); grid.Children.Add(controls[i]); }
        return grid;
    }

    public static Grid Rows(string rows, double gap, params Control[] controls)
    {
        var grid = new Grid { RowDefinitions = new RowDefinitions(rows), RowSpacing = gap };
        for (int i = 0; i < controls.Length; i++) { Grid.SetRow(controls[i], i); grid.Children.Add(controls[i]); }
        return grid;
    }

    public static ScrollViewer Scroll(Control content) => new()
    {
        Content = content, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, VerticalScrollBarVisibility = ScrollBarVisibility.Auto
    };

    public static TextBox Entry(string placeholder, string name, int limit = 200) => Named(new TextBox
    {
        Watermark = placeholder, MaxLength = limit, FontSize = 16, MinHeight = 42, VerticalContentAlignment = VerticalAlignment.Center,
        Padding = new Thickness(12, 8), CornerRadius = new CornerRadius(8)
    }, name);

    public static T Named<T>(T control, string name) where T : Control
    {
        AutomationProperties.SetName(control, name);
        return control;
    }

    public static void Theme(Window window, bool dark = false)
    {
        window.RequestedThemeVariant = dark ? ThemeVariant.Dark : ThemeVariant.Light;
        window.Background = dark ? Night : Paper;
        window.Foreground = dark ? White : Ink;
        window.FontFamily = new FontFamily("Segoe UI");
        window.FontSize = 15;
        window.Resources["SystemAccentColor"] = Color.Parse("#17634E");
        window.Resources["TextControlBorderBrushFocused"] = Pine;
        window.Resources["TextControlBorderBrush"] = dark ? NightLine : Line;
        window.Resources["TextControlBackground"] = dark ? NightPanel : White;
        window.Resources["ComboBoxBackground"] = dark ? NightPanel : White;
        window.Resources["ComboBoxBorderBrush"] = dark ? NightLine : Line;
        window.Resources["ControlCornerRadius"] = new CornerRadius(8);
        window.Resources["ProgressBarForeground"] = Pine;
        window.Resources["FocusVisualStrokeColor"] = Color.Parse("#CC772C");
        window.WindowStartupLocation = WindowStartupLocation.CenterOwner;
        if (AppBrand.Icon is { } icon) window.Icon = icon;
    }

    public enum Tone { Primary, Secondary, Subtle, Selected, Night, NightOn, NightGhost, Danger }
    public static Button Button(string title, Action action, string? icon = null, Tone tone = Tone.Secondary, bool small = false)
    {
        var button = new Button
        {
            MinHeight = small ? 35 : 44,
            Padding = small ? new Thickness(11, 6) : new Thickness(16, 9),
            VerticalAlignment = VerticalAlignment.Center, HorizontalContentAlignment = HorizontalAlignment.Center,
            VerticalContentAlignment = VerticalAlignment.Center, CornerRadius = new CornerRadius(small ? 7 : 9),
            Cursor = new Cursor(StandardCursorType.Hand), FontWeight = FontWeight.SemiBold, FontSize = small ? 14 : 16
        };
        SetButton(button, title, icon, tone);
        button.Click += (_, _) => action();
        return button;
    }

    public static void SetButton(Button button, string title, string? icon, Tone tone)
    {
        var (back, ink, edge, hover) = tone switch
        {
            Tone.Primary => (Pine, White, Pine, Forest),
            Tone.Subtle => (Brushes.Transparent, Pine, Brushes.Transparent, Mist),
            Tone.Selected => (Mist, Forest, Paint("#BFDBCE"), Paint("#D1E7DB")),
            Tone.Night => (NightPanel, White, NightLine, Paint("#365149")),
            Tone.NightOn => (Paint("#C5EED8"), Night, Paint("#C5EED8"), Paint("#9ADDB9")),
            Tone.NightGhost => (Brushes.Transparent, White, Brushes.Transparent, NightLine),
            Tone.Danger => (Warning, White, Warning, Paint("#832E21")),
            _ => (White, Ink, Line, Paper)
        };
        button.Background = back;
        button.Foreground = ink;
        button.BorderBrush = edge;
        button.BorderThickness = new Thickness(1);
        button.Resources["ButtonBackgroundPointerOver"] = hover;
        button.Resources["ButtonBackgroundPressed"] = hover;
        button.Resources["ButtonForegroundPointerOver"] = ink;
        button.Resources["ButtonForegroundPressed"] = ink;
        button.Resources["ButtonBorderBrushPointerOver"] = tone == Tone.Night || tone == Tone.NightGhost ? Dim : Pine;
        button.Resources["ButtonBorderBrushPressed"] = edge;
        button.Content = icon is null ? (object)title : title.Length == 0 ? Glyph(icon, ink) :
            Row(8, Glyph(icon, ink, button.FontSize + 3), OneLine(title, button.FontSize, ink, true));
        if (title.Length > 0) Named(button, title);
    }

    public static Button IconButton(string label, Action action, string icon, Tone tone = Tone.Subtle)
    {
        var button = Button("", action, icon, tone, true);
        button.MinWidth = 36;
        button.Padding = new Thickness(7);
        ToolTip.SetTip(button, label);
        return Named(button, label);
    }

    public static Control Glyph(string key, IBrush? colour = null, double size = 20) => new Viewbox
    {
        Stretch = Stretch.Uniform, Width = size, Height = size, VerticalAlignment = VerticalAlignment.Center,
        Child = new Canvas
        {
            Width = 24, Height = 24, Children =
            {
                new Avalonia.Controls.Shapes.Path
                {
                    Data = Geometry.Parse(Symbols.Data(key)), Stroke = colour ?? Pine,
                    StrokeLineCap = PenLineCap.Round, StrokeJoin = PenLineJoin.Round,
                    StrokeThickness = 1.9, Fill = key is "heart-on" or "play-on" ? colour ?? Pine : null
                }
            }
        }
    };

    public static string Count(int number, string single, string? plural = null) =>
        $"{number:N0} {(number == 1 ? single : plural ?? single + "s")}";

    public static Border Pill(string title, IBrush? back = null, IBrush? colour = null)
    {
        var b = Panel(OneLine(title, 13, colour ?? Pine, true), 0, back ?? Mist, false, 12);
        b.Padding = new Thickness(10, 4);
        b.HorizontalAlignment = HorizontalAlignment.Left;
        return b;
    }

    public static Border Divider() => new() { Background = Line, Height = 1 };
}

internal static class Symbols
{
    public static string Data(string key) => key switch
    {
        "card" => "M5 21V8L10 3H18Q19 3 19 4V20Q19 21 18 21Z M10 8V11 M13 6V11 M16 6V11",
        "gallery" => "M3 3H10V10H3Z M14 3H21V10H14Z M3 14H10V21H3Z M14 14H21V21H14Z",
        "photo" => "M5 3H19Q21 3 21 5V19Q21 21 19 21H5Q3 21 3 19V5Q3 3 5 3Z M3 17L9 11L15 17L18 14L21 17 M15.5 7A1.5 1.5 0 1 0 15.5 10A1.5 1.5 0 1 0 15.5 7",
        "film" => "M3 5H16V19H3Z M16 10L21 7V17L16 14",
        "heart" or "heart-on" => "M12 21C6 16 2 13 2 8.7C2 3 9 1.5 12 6C15 1.5 22 3 22 8.7C22 13 18 16 12 21Z",
        "tag" => "M3 3H12L21 12L12 21L3 12Z M8 7A1 1 0 1 0 8 9A1 1 0 1 0 8 7",
        "search" => "M10 3A7 7 0 1 0 10 17A7 7 0 1 0 10 3M15 15L21 21",
        "folder" => "M3 19V5Q3 4 4 4H9L11.5 7H20Q21 7 21 8V19Q21 20 20 20H4Q3 20 3 19Z M3 10H21",
        "show" => "M3 19V5H10L12 7H20V10 M3 19L6 11H22L19 20H3Z",
        "copy" => "M8 8H20V21H8Z M4 16V3H15",
        "settings" => "M4 6H8M12 6H20M4 12H14M18 12H20M4 18H7M11 18H20M8 4H12V8H8Z M14 10H18V14H14Z M7 16H11V20H7Z",
        "import" => "M12 3V15M7 10L12 15L17 10M3 15V20H21V15",
        "chevron" => "M9 5L16 12L9 19",
        "left" => "M15 5L8 12L15 19",
        "back" => "M20 12H4 M10 6L4 12L10 18",
        "right" => "M4 12H20M14 6L20 12L14 18",
        "check" => "M4 12L9 17L20 6",
        "check-circle" => "M12 2A10 10 0 1 0 12 22A10 10 0 1 0 12 2M7 12L10.5 15.5L17 9",
        "circle" => "M12 2A10 10 0 1 0 12 22A10 10 0 1 0 12 2",
        "help" => "M12 2A10 10 0 1 0 12 22A10 10 0 1 0 12 2M9 9C9 5 15 5 15 9C15 11 12 11 12 14M12 17V17.2",
        "alert" => "M12 3L22 21H2ZM12 9V14 M12 17V17.2",
        "calendar" => "M4 5H20V21H4Z M4 10H20M8 3V7M16 3V7 M9 14H10 M14 14H15 M9 17H10",
        "close" => "M5 5L19 19M5 19L19 5",
        "plus" => "M12 4V20M4 12H20",
        "minus" => "M4 12H20",
        "play" or "play-on" => "M6 3L21 12L6 21Z",
        "pause" => "M7 4V20M17 4V20",
        "zoom" => "M10 3A7 7 0 1 0 10 17A7 7 0 1 0 10 3M15 15L21 21M7 10H13M10 7V13",
        "refresh" => "M20 9A8.5 8.5 0 1 0 19 17M20 4V9H15",
        "full" => "M4 9V4H9 M4 15V20H9 M15 4H20V9 M15 20H20V15",
        "list" => "M4 5H6V7H4Z M10 6H20 M4 11H6V13H4Z M10 12H20 M4 17H6V19H4Z M10 18H20",
        "speaker" => "M3 9H7L12 5V19L7 15H3Z M16 8Q20 12 16 16 M19 5Q25 12 19 19",
        "mute" => "M3 9H7L12 5V19L7 15H3Z M16 9L22 15M16 15L22 9",
        "undo" => "M4 5V11H10 M4 11Q12 1 19 9Q24 18 11 19",
        _ => throw new ArgumentOutOfRangeException(nameof(key), key, "Unknown icon")
    };
}
