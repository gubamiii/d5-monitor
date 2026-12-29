using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Automation;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using D5Monitor.Core;
using Frame = D5Monitor.Core.Frame;

namespace D5Monitor.UiTests;

internal static partial class Program
{
    static string _out = "";
    [STAThread]
    static int Main(string[] args)
    {
        if (args is ["--release", string exe]) return ReleaseSmoke.Run(exe);
        if (args is ["--team", string candidate]) return ReleaseSmoke.Run(candidate, teamOnly: true);
        if (args is ["--upgrade", var previous, var current, "success" or "rollback" or "team" or "recognition"])
            return ReleaseSmoke.Upgrade(previous, current, args[3] == "rollback",
                args[3] is "team" or "recognition", args[3] == "recognition");
        // A WPF Application posts Startup as soon as the dispatcher is pumped.
        // Load only the same styles; never start the production tray or read the default pointer.
        var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        try
        {
            app.Resources = new ResourceDictionary { Source = new Uri("/D5Monitor;component/Theme.xaml", UriKind.Relative) };
            SynchronizationContext.SetSynchronizationContext(
                new DispatcherSynchronizationContext(Dispatcher.CurrentDispatcher));
            _out = Path.GetFullPath(args.FirstOrDefault() ?? "artifacts/ui");
            Directory.CreateDirectory(_out);
            Smoke();
            Console.WriteLine("UI checks passed");
            return 0;
        }
        catch (Exception e) { Console.WriteLine(e.ToString()); return 1; }
        finally { app.Shutdown(); }
    }
    static IEnumerable<DependencyObject> Tree(DependencyObject parent)
    {
        yield return parent;
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
            foreach (var x in Tree(VisualTreeHelper.GetChild(parent, i))) yield return x;
    }
    static void Pump() => Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
    static void Show(Window w)
    {
        w.WindowStartupLocation = WindowStartupLocation.Manual;
        w.ShowInTaskbar = false; w.ShowActivated = false; w.Left = -16000; w.Top = -16000;
        w.Show(); Pump();
    }
    static void Press(Window w, string id)
    {
        var b = Tree(w).OfType<Button>().Single(x => AutomationProperties.GetAutomationId(x) == id);
        if (!b.IsEnabled || !b.IsVisible)
            throw new Exception($"Unavailable {id}: enabled={b.IsEnabled}, visible={b.IsVisible}, window={w.IsVisible}, modal={w.IsEnabled}");
        b.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Pump();
        var clock = System.Diagnostics.Stopwatch.StartNew();
        while (w.IsVisible && !b.IsEnabled && clock.ElapsedMilliseconds < 3000) { Thread.Sleep(10); Pump(); }
    }
    static void True(bool ok, string name)
    {
        if (!ok) throw new Exception(name);
        Console.WriteLine("PASS " + name);
    }
    static void Shot(Window window, string name, bool all = false)
    {
        Pump();
        var root = (FrameworkElement)window.Content;
        root.UpdateLayout();
        var originalDpi = VisualTreeHelper.GetDpi(window);
        if (root.ActualWidth < 250 || root.ActualHeight < 100) throw new Exception("Empty window");
        foreach (double scale in all ? new[] { 1.0, 1.5, 2.0 } : new[] { 1.0 })
        {
            VisualTreeHelper.SetRootDpi(window, new DpiScale(scale,scale));
            window.InvalidateMeasure(); window.UpdateLayout(); Pump();
            if (Math.Abs(VisualTreeHelper.GetDpi(root).DpiScaleX - scale) > 0.001)
                throw new Exception("WPF layout DPI was not applied");
            foreach (var b in Tree(root).OfType<Button>().Where(x=>x.IsVisible))
            {
                if (b.ActualWidth <= 0 || b.ActualHeight < 20)
                    throw new Exception($"Inaccessible button in {name}, {scale}");
            }
            if (window is MainWindow && all) CheckAlignment(window);
            var rtb = new RenderTargetBitmap((int)Math.Ceiling(root.ActualWidth * scale),
                (int)Math.Ceiling(root.ActualHeight * scale), 96 * scale, 96 * scale, PixelFormats.Pbgra32);
            var dv = new DrawingVisual();
            using (var dc = dv.RenderOpen())
            {
                var bounds = new Rect(0, 0, root.ActualWidth, root.ActualHeight);
                dc.DrawRectangle(window.Background, null, bounds);
                dc.DrawRectangle(new VisualBrush(root) { Viewbox = bounds, ViewboxUnits = BrushMappingMode.Absolute,
                    Stretch = Stretch.None, AlignmentX = AlignmentX.Left, AlignmentY = AlignmentY.Top }, null, bounds);
            }
            rtb.Render(dv);
            var png = new PngBitmapEncoder();
            png.Frames.Add(BitmapFrame.Create(rtb));
            using var f = File.Create(Path.Combine(_out, $"{name}-{scale * 100:0}.png"));
            png.Save(f);
        }
        VisualTreeHelper.SetRootDpi(window, originalDpi);
        window.UpdateLayout(); Pump();
    }
    static void CheckAlignment(Window w)
    {
        var header = Tree(w).OfType<Border>().Single(b => AutomationProperties.GetAutomationId(b) == "Columns");
        var rows = Tree(w).OfType<Border>().Where(b => AutomationProperties.GetAutomationId(b) == "AccountRow").ToList();
        static double X(Window w, Border b, int index) => ((Grid)b.Child).Children[index].TranslatePoint(new Point(), w).X;
        var drift = rows.Max(r => Enumerable.Range(0, 6).Max(i => Math.Abs(X(w,r,i) - X(w,header,i))));
        if (drift > 1)
        {
            foreach (var b in rows.Prepend(header))
                Console.WriteLine($"width {b.ActualWidth}, padding {b.Padding}, x0 {X(w,b,0)} x5 {X(w,b,5)}");
            foreach (var sv in Tree(w).OfType<ScrollViewer>())
                Console.WriteLine($"Scroll {sv.ActualWidth} viewport {sv.ViewportWidth}");
            throw new Exception($"Column alignment drift at {VisualTreeHelper.GetDpi(w).PixelsPerInchX} DPI = {drift}");
        }
    }
    static void Smoke()
    {
        static double Luminance(string name)
        {
            var c = ((SolidColorBrush)Ui.ColorOf(name)).Color;
            static double Linear(double b) => b / 255 <= 0.04045 ? b / 255 / 12.92 : Math.Pow((b / 255 + 0.055) / 1.055, 2.4);
            return 0.2126 * Linear(c.R) + 0.7152 * Linear(c.G) + 0.0722 * Linear(c.B);
        }
        double lowest = new[] { "Ink", "Free", "Amber", "Red", "Muted", "Dash" }.Min(ink =>
            (Luminance(ink) + .05) / (Luminance("Lift") + .05));
        True(lowest >= 4.5, $"All table colors including hover have contrast >= {lowest:F2}");
        static void CheckColumns(Window w, string label)
        {
            var header = Tree(w).OfType<Border>().Single(b => AutomationProperties.GetAutomationId(b) == "Columns");
            var rows = Tree(w).OfType<Border>().Where(b => AutomationProperties.GetAutomationId(b) == "AccountRow").ToList();
            double X(Border b, int index) => ((Grid)b.Child).Children[index].TranslatePoint(new Point(), w).X;
            double drift = rows.Max(r => Enumerable.Range(0, 6).Max(i => Math.Abs(X(r,i) - X(header,i))));
            True(drift <= 1, $"Header/body alignment {label} (delta {drift:F1} DIP)");
        }
        string root = Path.Combine(_out, "Временный профиль", "Проверка папок проекта с длинным названием", "Второй подраздел");
        string pointer = Path.Combine(_out, "Тест.pointer.json");
        True(Startup.ParseLink(["--pointer", pointer, "--tray"]) == pointer, "Explicit startup uses the exact local profile link");
        foreach (var args in new[] { new[] { "--pointer" }, ["--portable", "--pointer", pointer],
            ["--pointer", @"\\example.invalid\test\a.pointer.json"], ["--pointer", Path.Combine(root, "profile.json")] })
        {
            try { Startup.ParseLink(args); throw new Exception("Invalid command opened the default profile"); }
            catch (InputException) {}
        }
        True(true, "Malformed startup and remote profile links rejected before use");
        var wizard = new Wizard(pointer, (_, _, _) => throw new Exception("Unexpected save"));
        Show(wizard);
        True(wizard.Step == 0 && wizard.Draft.Mode == Mode.Local, "Clean setup defaults to local");
        Shot(wizard, "wizard", true);
        Press(wizard, "Next"); Shot(wizard, "sources", true);
        True(wizard.Step == 1 && wizard.Draft.Logs.Count == 1, "Sources step");
        Press(wizard, "Next"); True(wizard.Step == 1, "Real sources required");
        wizard.Close();
        wizard = new Wizard(pointer, (_, _, _) => throw new Exception("Unexpected save"));
        Show(wizard);
        Press(wizard, "ModeDemo"); Press(wizard, "Next");
        True(wizard.Draft.Demo, "Demo selected");
        wizard.Draft.Root = root;
        Press(wizard, "Next"); Shot(wizard, "folders", true);
        Press(wizard, "Next"); True(wizard.Step == 3, "Summary");
        Shot(wizard, "review");
        Tree(wizard).OfType<Expander>().Single().IsExpanded = true; Pump();
        var full = Tree(wizard).OfType<TextBox>().Any(b => b.IsVisible && b.Text == wizard.Draft.ConfigFile && b.IsReadOnly);
        True(full, "Long profile path available for copying in the review");
        Press(wizard, "Cancel");
        True(!File.Exists(pointer), "Cancel leaves no profile pointer");
        var main = new MainWindow();
        Show(main);
        UpdateChecks(main);
        ImportChecks(main);
        TeamChecks(main);
        var p = Profile.New(Mode.Demo); p.Root = root;
        var settings = new Loaded(p, Simulation.Catalog, p.ConfigFile, null);
        using var s = new MonitorSession(settings, (_,_,_) => throw new Exception("Demo tried to inspect a process"));
        main.DemoRequested += s.Simulate;
        main.SetProfile(settings);
        var now = DateTimeOffset.UtcNow;
        Frame Draw()
        {
            var next = s.Tick(now = now.AddSeconds(1));
            main.Render(next); Pump();
            return next;
        }
        True(Draw().Board.Available == 3, "Initial demo");
        Shot(main, "demo", true);
        CheckColumns(main, "standard");
        Press(main, "DemoConflict");
        True(Draw().Board.Rows.Count(r => r.Kind == Availability.Conflict) == 2, "Conflict from UI");
        Shot(main, "conflict");
        Press(main, "DemoDisconnect"); True(Draw().Board.Available == 0, "Lost PC removes free count");
        Shot(main, "lost", true);
        main.Width = 810; main.Height = 505;
        Shot(main, "narrow", true);
        True(true,"Rendered at WPF layout DPI 96/144/192 with button and column checks");
        CheckColumns(main, "with scroll bar");
        main.Width = 1080; main.Height = 688;
        var local = Profile.New();
        local.Root = root;
        var second = new Loaded(local, AccountList.Empty, local.ConfigFile, null);
        main.SetProfile(second);
        var status = new Pulse(1, local.Installation, 1, "Елена", "Студия", now, Observation.Idle, []);
        var board = StatusEngine.Calculate(local, second.Catalog, [new(status.Node, status, true, "")], now);
        var frame = new Frame(now, board, Inspection.Empty, "", "", []);
        main.Render(frame); Shot(main, "empty");
        True(Tree(main).OfType<TextBlock>().Any(t => t.Text.Contains("пока пуст")), "Empty catalog");
        int mailClicks = 0;
        main.MailRequested += () => mailClicks++;
        Press(main,"AddMailEmpty");
        var imported = MailCatalog.Prepare(AccountList.Empty,"render01@example.invalid\nrender02@example.invalid\nrender03@example.invalid").Result;
        imported.Accounts[0] = imported.Accounts[0] with {D5Id = "1234567"};
        main.SetProfile(second with { Catalog = imported });
        var occupied = status with {State=Observation.Active, Active=[new(imported.Accounts[0].Key,now,false)]};
        main.Render(frame with {Board=StatusEngine.Calculate(local,imported,[new(occupied.Node,occupied,true,"")],now)});
        main.Width = 1020; main.Height = 560;
        Shot(main, "mail-main",true);
        Press(main,"AddMail");
        True(mailClicks == 2, "Both empty and populated tables have direct mail entry");
        main.Width = 750; Shot(main, "mail-narrow",true);
        main.Width = 1080; main.Height = 688;
        var many = new AccountList(1, Enumerable.Range(1, 1000).Select(i =>
            new Account($"test-{i}", $"Аккаунт {i}", i.ToString())).ToList());
        main.SetProfile(second with { Catalog = many });
        var large = StatusEngine.Calculate(local, many, board.Nodes, now);
        main.Render(frame with { Board = large }); Pump();
        static List<Border> VisibleRows(Window window) => Tree(window).OfType<Border>().Where(b =>
            AutomationProperties.GetAutomationId(b) == "AccountRow").ToList();
        var visible = VisibleRows(main);
        True(visible.Count is > 0 and < 100, $"Virtualized catalog, {visible.Count} cell rows for 1000 accounts");
        var firstVisual = visible[0];
        var heartbeat = large with { Rows = large.Rows.Select(row => row with { Updated = "03:02:01" }).ToList() };
        main.Render(frame with { Board = heartbeat }); Pump();
        True(VisibleRows(main).Contains(firstVisual) && Tree(firstVisual).OfType<TextBlock>().Any(x => x.Text == "03:02:01"),
            "Heartbeat only updates timestamp and reuses cells");
        var scroller = Tree(main).OfType<ScrollViewer>().Single(scroll => scroll.CanContentScroll);
        scroller.ScrollToEnd(); Pump();
        True(Tree(main).OfType<TextBlock>().Any(x => x.Text == "Аккаунт 1000"), "Last row reachable by scrolling");
        CheckColumns(main, "recycled rows");
        main.Render(frame with { Board = large, Timestamp = DateTimeOffset.UtcNow.AddMinutes(-1) }); Pump();
        True(main.Current!.Board.Available == 0 && !main.Current.Board.Complete, "Delayed frame never shows a free account");
        main.SetProfile(second);
        main.Render(frame);
        var d = new DirectoryWindow(main, Simulation.Catalog, ["12340001"], false);
        Show(d); Shot(d, "accounts");
        var accounts = Tree(d).OfType<ListBox>().Single();
        var keyBox = Tree(d).OfType<TextBox>().Single(c => AutomationProperties.GetName(c) == "Общий ключ");
        var nameBox = Tree(d).OfType<TextBox>().Single(c => AutomationProperties.GetName(c) == "Название аккаунта");
        accounts.SelectedIndex = 0; Pump(); nameBox.Text = "Цех № 1";
        accounts.SelectedIndex = 1; Pump();
        True(d.Result.Accounts[0].Name == "Цех № 1" && accounts.SelectedIndex == 1, "Selecting another entry preserves staged edits");
        keyBox.Text = "BAD KEY"; accounts.SelectedIndex = 2; Pump();
        True(accounts.SelectedIndex == 1 && keyBox.Text == "BAD KEY", "Invalid edit stays visible for correction");
        d.Close();
        var diag = new DiagnosticsWindow(main, second, frame, () => {});
        Show(diag); Shot(diag, "diagnostics"); diag.Close();
        var inspection = new Inspection([new(9923, "private.exe",now,"test",false)],
            [new("private-path","private-journal",1,9923,now,"3.2.0.0770","12345678",now,true,1,0,1,1,true,0,true,false,"FAKE_TOKEN")],
            [new(9923,"12345678",now,true)],1,"FAKE_PASSWORD",false,false);
        var exported = System.Text.Encoding.UTF8.GetString(DiagnosticsWindow.Report(frame with
            { Inspection=inspection, Error="FAKE_TOKEN", Unbound=["12345678"],
              Timestamp=new DateTimeOffset(2026,1,1,10,0,0,TimeSpan.Zero) },local));
        True(!new[]{"FAKE_", "12345678", "private", "9923",local.Installation.ToString()}.Any(exported.Contains)
            && exported.Contains("3.2.0.0770"),"Report removes IDs, file paths, names, PIDs and sensitive fields");
        var c = new ComputersWindow(main, local, board.Nodes);
        Show(c); Shot(c, "computers"); c.Close();
        main.Close();
        True(!main.IsVisible, "Close hides window");
        main.BringBack(); Pump();
        True(main.IsVisible, "Reopen window");
        main.ExitRequested = true;
        main.Close();
    }
}
