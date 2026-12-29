using System.Runtime.InteropServices;
using System.Windows.Automation;
using System.Windows.Interop;
using System.Windows.Shapes;
using System.Windows.Threading;
using Shape = System.Windows.Shapes.Path;

namespace D5Monitor;

internal static class Ui
{
    public static Brush ColorOf(string name) => (Brush)Application.Current.FindResource(name);
    public static Style Theme(string name) => (Style)Application.Current.FindResource(name);
    public static Thickness Top(double n = 12) => new(0, n, 0, 0);
    public static Thickness Gap(double n = 8) => new(n, 0, 0, 0);
    public static T Id<T>(T control, string id) where T : FrameworkElement
    {
        AutomationProperties.SetAutomationId(control, id);
        return control;
    }
    public static TextBlock Txt(string value, double size = 15, string brush = "Ink", bool bold = false) =>
        new() { Text = value, FontSize = size, Foreground = ColorOf(brush), FontWeight = bold ? FontWeights.SemiBold : FontWeights.Normal };
    public static TextBlock Hint(string s) => Txt(s, 14, "Muted");
    public static TextBox Field(string value, string automationName, bool readOnly = false)
    {
        var t = new TextBox { Text = value, IsReadOnly = readOnly, ToolTip = value.Length == 0 ? null : value };
        AutomationProperties.SetName(t, automationName);
        t.TextChanged += (_, _) => t.ToolTip = t.Text.Length > 0 ? t.Text : null;
        return t;
    }
    public static TextBox CopyText(string value, string name = "Путь")
    {
        var t = Field(value, name, true);
        t.TextWrapping = TextWrapping.Wrap;
        t.Foreground = ColorOf("Muted");
        t.Background = Brushes.Transparent;
        t.BorderThickness = new(0);
        t.Padding = new(0);
        t.FontSize = 14;
        t.MinHeight = 0;
        t.Cursor = Cursors.IBeam;
        t.PreviewMouseLeftButtonDown += (_, e) =>
        {
            if (e.ClickCount == 2) { t.SelectAll(); e.Handled = true; }
        };
        return t;
    }
    public static Button Btn(object caption, Action? onClick = null, string style = "")
    {
        var b = new Button { Content = caption, VerticalAlignment = VerticalAlignment.Center };
        if (style != "") b.Style = Theme(style);
        if (onClick != null) b.Click += (_, _) => onClick();
        return b;
    }
    public static Button Small(string caption, Action? click = null)
    {
        var b = Btn(caption, click);
        b.Padding = new(10, 5, 10, 5);
        b.FontSize = 13.5;
        return b;
    }
    public static CheckBox Check(string caption, bool value, Action<bool> toggle)
    {
        var cb = new CheckBox { Content = Txt(caption, 14), IsChecked = value, Margin = Top(10) };
        cb.Click += (_, _) => toggle(cb.IsChecked == true);
        return cb;
    }
    public static Expander Details(string title, string id, UIElement child, bool open = false)
    {
        var fold = Id(new Expander { Header = title, Content = child, IsExpanded = open,
            Style = Theme("Details"), Margin = Top(14) }, id);
        AutomationProperties.SetName(fold, title);
        return fold;
    }
    public static StackPanel Stack(params UIElement[] children)
    {
        var panel = new StackPanel();
        foreach (var child in children) panel.Children.Add(child);
        return panel;
    }
    public static StackPanel Row(params FrameworkElement[] children)
    {
        var panel = new StackPanel { Orientation = Orientation.Horizontal };
        foreach (var child in children)
        {
            if (panel.Children.Count > 0) child.Margin = Gap();
            panel.Children.Add(child);
        }
        return panel;
    }
    public static DockPanel Pair(UIElement left, FrameworkElement right, double gap = 10)
    {
        var panel = new DockPanel();
        right.Margin = Gap(gap);
        DockPanel.SetDock(right, Dock.Right);
        panel.Children.Add(right);
        panel.Children.Add(left);
        return panel;
    }
    public static Grid Columns(params (UIElement item, double weight)[] parts)
    {
        var grid = new Grid();
        foreach (var (item, weight) in parts)
        {
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = weight > 0 ? new(weight, GridUnitType.Star) : GridLength.Auto });
            Grid.SetColumn(item, grid.Children.Count);
            grid.Children.Add(item);
        }
        return grid;
    }
    public static Border Card(UIElement body, double padding = 16) =>
        new() { Style = Theme("Card"), Padding = new(padding), Child = body };
    public static T Under<T>(T el, double n = 12) where T : FrameworkElement
    {
        el.Margin = Top(n);
        return el;
    }
    public static ScrollViewer Scroll(UIElement child) => new()
    {
        Content = child, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled
    };
    public static DockPanel Layout(UIElement heading, UIElement body, UIElement footer)
    {
        var panel = new DockPanel();
        DockPanel.SetDock(heading, Dock.Top);
        DockPanel.SetDock(footer, Dock.Bottom);
        panel.Children.Add(heading); panel.Children.Add(footer); panel.Children.Add(body);
        return panel;
    }
    public static FrameworkElement Glyph(string kind, double size = 18, string ink = "Mint")
    {
        var path = kind switch
        {
            "Demo" => "M5 3 L20 12 L5 21 Z",
            "Local" => "M2 4 H22 V17 H2 Z M12 17 V21 M7 21 H17",
            "Shared" => "M2 6 H9 L11 8 H22 V20 H2 Z M7 14 H17 M14 11 L17 14 L14 17",
            "Settings" => "M3 5 H9 M13 5 H21 M3 12 H14 M18 12 H21 M3 19 H6 M10 19 H21 M9 3 H13 V7 H9 Z M14 10 H18 V14 H14 Z M6 17 H10 V21 H6 Z",
            "Health" => "M2 12 H6 L10 4 L14 20 L18 12 H22",
            "Users" => "M15 21 V18 Q15 14 9 14 Q3 14 3 18 V21 M13 7 A4 4 0 1 1 5 7 A4 4 0 1 1 13 7 M17 4 Q23 7 17 10 M18 14 Q22 15 22 19 V21",
            "Check" => "M4 12 L9 17 L20 6",
            "Refresh" => "M20 10 A8 8 0 1 0 19 17 M20 4 V10 H14",
            "Download" => "M12 3 V15 M7 10 L12 15 L17 10 M4 15 V20 H20 V15",
            "Folder" => "M2 5 H9 L11 8 H22 V20 H2 Z",
            "Arrow" => "M5 12 H19 M13 6 L19 12 L13 18",
            "Down" => "M5 9 L12 16 L19 9",
            "Close" => "M5 5 L19 19 M5 19 L19 5",
            _ => "M12 3 V21 M3 12 H21"
        };
        var v = new Viewbox { Width = size, Height = size, VerticalAlignment = VerticalAlignment.Center };
        var canvas = new Canvas { Width = 24, Height = 24 };
        canvas.Children.Add(new Shape { Data = Geometry.Parse(path), Stroke = ColorOf(ink), StrokeThickness = 1.8,
            StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round, StrokeLineJoin = PenLineJoin.Round });
        v.Child = canvas;
        return v;
    }

    public static bool Confirm(Window owner, string heading, string text, string yes = "Продолжить", bool info = false)
    {
        var d = new ThemedWindow(heading, 556, 320) { Owner = owner, MinWidth = 380, MinHeight = 220 };
        var ok = Id(Btn(yes, () => d.DialogResult = true, "Primary"), "Confirm");
        var cancel = Btn("Отмена", () => d.DialogResult = false, "Quiet");
        var row = info ? Row(ok) : Row(cancel, ok);
        row.HorizontalAlignment = HorizontalAlignment.Right;
        var message = CopyText(text, "Сообщение");
        message.FontSize = 14;
        message.Foreground = ColorOf("Ink");
        d.Content = new Border { Padding = new(24), Child = Layout(Txt(heading, 21, "Ink", true),
            Under(Scroll(message)), Under(row, 16)) };
        return d.ShowDialog() == true;
    }
    public static void Alert(Window owner, string text, string heading = "Проверьте данные")
        => Confirm(owner, heading, text, "Понятно", true);

    [DllImport("dwmapi.dll")]
    static extern int DwmSetWindowAttribute(IntPtr window, int attribute, ref int value, int size);
    public static void DarkChrome(Window w)
    {
        var h = new WindowInteropHelper(w).Handle;
        int enabled = 1;
        try
        {
            if (DwmSetWindowAttribute(h, 20, ref enabled, 4) != 0)
                _ = DwmSetWindowAttribute(h, 19, ref enabled, 4);
        }
        catch (DllNotFoundException) {}
    }
}

internal class ThemedWindow : Window
{
    public ThemedWindow(string title, double width, double height)
    {
        Style = Theme("WindowBase");
        Title = "D5 Monitor — " + title;
        var area = SystemParameters.WorkArea;
        Width = Math.Min(width, area.Width - 22);
        Height = Math.Min(height, area.Height - 18);
        MinHeight = Math.Min(400, Height);
        MinWidth = Math.Min(640, Width);
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        SourceInitialized += (_, _) => DarkChrome(this);
        PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape && e.OriginalSource is ComboBox { IsDropDownOpen: true } combo)
            {
                combo.IsDropDownOpen = false;
                e.Handled = true;
                return;
            }
            if (e.Key == Key.Escape && IsVisible) { e.Handled = true; Close(); }
        };
    }
}
