using System.Windows.Shapes;
using System.Windows.Threading;
using System.ComponentModel;

namespace D5Monitor;

internal sealed class MainWindow : ThemedWindow
{
    readonly TextBlock _available = Txt("Наблюдение выключено", 23, "Ink", true);
    readonly TextBlock _coverage = Txt("Настройте источники", 14, "Muted");
    readonly TextBlock _newPCs = Txt("", 14, "Mint", true);
    readonly TextBlock _summary = Txt("", 14, "Amber");
    readonly TextBlock _updated = Txt("", 14, "Muted");
    readonly TextBlock _error = Txt("", 13, "Amber");
    readonly Button _accountButton;
    readonly Button _addMail;
    readonly Border _demo;
    readonly Ellipse _light = new() { Width = 8, Height = 8 };
    readonly ItemsControl _rows = new();
    readonly Border _empty = new();
    RowSlot[] _slots = [];
    readonly ScrollViewer _table;
    readonly Button _bind;
    readonly Dictionary<Scenario, Button> _commands = [];
    readonly DispatcherTimer _guard = new() { Interval = TimeSpan.FromSeconds(1) };
    Frame? _frame;
    Loaded? _loaded;
    DateTimeOffset _deadline = DateTimeOffset.MaxValue;
    public event Action<Frame>? Displayed;
    public bool ExitRequested { get; set; }
    public event Action<int>? Settings;
    public event Action? DiagnosticsRequested;
    public event Action? CatalogRequested;
    public event Action? MailRequested;
    public event Action? ComputersRequested;
    public event Action? RefreshRequested;
    public event Action? UpdatesRequested;
    public event Action<Scenario>? DemoRequested;
    public event Action? Exit;
    public Frame? Current => _frame;

    public MainWindow() : base("Аккаунты", 1020, 560)
    {
        Title = "D5 Monitor";
        MinWidth = Math.Min(750, Width);
        Button Nav(string icon, string caption, Action action)
        {
            var b = Btn(Row(Glyph(icon, 16, "Muted"), Txt(caption, 14, "Ink")), action, "Quiet");
            b.Padding = new(8, 6, 8, 6);
            System.Windows.Automation.AutomationProperties.SetName(b, caption);
            return b;
        }
        _accountButton = Id(Nav("Users", "Справочник", () => CatalogRequested?.Invoke()), "Accounts");
        _addMail = Id(Nav("Add", "Добавить по почте", () => MailRequested?.Invoke()), "AddMail");
        _addMail.ToolTip = "Добавить по почте";
        _addMail.Visibility = Visibility.Collapsed;
        var diagnostics = Id(Nav("Health", "Диагностика", () => DiagnosticsRequested?.Invoke()), "Diagnostics");
        diagnostics.ToolTip = "Диагностика";
        var diagnosticsLabel = ((StackPanel)diagnostics.Content).Children[1];
        var settings = Id(Nav("Settings", "Настройки", () => Settings?.Invoke(0)), "Settings");
        settings.ToolTip = "Настройки → Пути";
        var settingsLabel = ((StackPanel)settings.Content).Children[1];
        var updates = Id(Nav("Download", "Обновления", () => UpdatesRequested?.Invoke()), "Updates");
        updates.ToolTip = "Проверить обновления D5 Monitor на GitHub";
        var updateLabel = ((StackPanel)updates.Content).Children[1];
        var header = Pair(_available, Row(_addMail, _accountButton, diagnostics, updates, settings));
        void AdaptHeader()
        {
            bool mail = _addMail.Visibility == Visibility.Visible;
            diagnosticsLabel.Visibility = mail && ActualWidth < 915 ? Visibility.Collapsed : Visibility.Visible;
            settingsLabel.Visibility = mail && ActualWidth < 850 ? Visibility.Collapsed : Visibility.Visible;
            updateLabel.Visibility = ActualWidth < (mail ? 1010 : 900) ? Visibility.Collapsed : Visibility.Visible;
        }
        _addMail.IsVisibleChanged += (_, _) => AdaptHeader();
        var link = Id(Btn(Row(_light, _coverage, _newPCs), () => ComputersRequested?.Invoke(), "Quiet"), "Computers");
        link.ToolTip = "Выбрать компьютеры команды";
        System.Windows.Automation.AutomationProperties.SetName(link, "Компьютеры");
        link.Padding = new(3, 1, 5, 1);
        link.HorizontalAlignment = HorizontalAlignment.Left;
        link.MinHeight = 26;
        var trigger = Btn(Glyph("Refresh", 16, "Muted"), () => RefreshRequested?.Invoke(), "Quiet");
        trigger.Padding = new(6, 3, 6, 3);
        trigger.MinHeight = 26;
        trigger.ToolTip = "Обновить статусы (F5)";
        var status = Pair(link, Row(_updated, trigger));
        status.Margin = new(0, 4, 0, 14);
        _bind = Id(Btn("Привязать ID…", () => CatalogRequested?.Invoke()), "Bind");
        _bind.Visibility = Visibility.Collapsed;
        var errorWrap = Pair(_error, _bind);
        errorWrap.MaxHeight = 68;
        var panel = new WrapPanel();
        var tag = new Border { Child = Txt("Демо", 15, "Mint", true), Padding = new(1, 0, 15, 0),
            Margin = new(0, 0, 6, 0), BorderBrush = ColorOf("Edge"), BorderThickness = new(0, 0, 1, 0),
            VerticalAlignment = VerticalAlignment.Center };
        panel.Children.Add(tag);
        foreach (var (scenario, title) in new (Scenario, string)[] {
            (Scenario.LoginA,"Вход A"), (Scenario.SwitchB,"A → B"), (Scenario.Close,"Закрытие D5"),
            (Scenario.Conflict,"Конфликт"), (Scenario.Disconnect,"Нет связи"), (Scenario.Reconnect,"Восстановить"),
            (Scenario.Unknown,"Без ID"), (Scenario.Reset,"Сброс") })
        {
            var b = Id(Small(title, () =>
            {
                SelectDemo(scenario);
                DemoRequested?.Invoke(scenario);
            }), "Demo" + scenario);
            b.Margin = new(0, 0, 2, 0);
            b.FontSize = 14; b.FontWeight = FontWeights.Normal;
            b.Padding = new(10, 5, 10, 5);
            b.ToolTip = scenario == Scenario.Close ? "Сымитировать закрытие редактора" : title;
            panel.Children.Add(b);
            _commands[scenario] = b;
        }
        _demo = new Border { Child = panel, Padding = Top(10) };
        _demo.Visibility = Visibility.Collapsed;
        var top = Stack(header, status, _summary, errorWrap);
        var labels = new[] { "Аккаунт", "Статус", "Сотрудник", "ПК", "Занят с", "Обновлено" };
        var tableHead = Id(MakeRow(labels.Select(t => (FrameworkElement)Txt(t, 14, "Muted", true)).ToArray(), true), "Columns");
        _rows.Style = (Style)FindResource("StatusRows");
        _rows.AddHandler(ScrollViewer.ScrollChangedEvent, new ScrollChangedEventHandler((_, args) =>
        {
            if (args.OriginalSource is not ScrollViewer scroll || scroll.ViewportWidth <= 0) return;
            // A virtualizing panel can report an estimated extent. Align with the actual scrollbar.
            var bar = scroll.Template.FindName("PART_VerticalScrollBar", scroll) as FrameworkElement;
            double gutter = scroll.ComputedVerticalScrollBarVisibility == Visibility.Visible ?
                bar is { ActualWidth: > 0 } ? bar.ActualWidth : SystemParameters.VerticalScrollBarWidth : 0;
            tableHead.Padding = new Thickness(16, 8, 15 + gutter, 8);
        }));
        var body = new Grid();
        body.Children.Add(_rows);
        body.Children.Add(_empty);
        var grid = new DockPanel { MinWidth = 705 };
        DockPanel.SetDock(tableHead, Dock.Top);
        grid.Children.Add(tableHead);
        grid.Children.Add(body);
        _table = new ScrollViewer { Content = grid, HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
            VerticalScrollBarVisibility = ScrollBarVisibility.Disabled };
        var tableFrame = Card(_table, 0);
        var page = Layout(top, tableFrame, _demo);
        var shell = new Border { Padding = new(21, 16, 21, 14), Child = page };
        Content = shell;
        SizeChanged += (_, _) =>
        {
            bool compact = ActualWidth < 850;
            AdaptHeader();
            _available.FontSize = compact ? 20 : 23;
            shell.Padding = compact ? new(12, 9, 12, 8) : new(21, 16, 21, 14);
            foreach (var btn in _commands.Values)
                btn.Padding = new(compact ? 6 : 10, 5, compact ? 6 : 10, 5);
        };
        Closing += OnClosing;
        PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.F5) RefreshRequested?.Invoke();
            if (e.Key == Key.Q && Keyboard.Modifiers == ModifierKeys.Control) Exit?.Invoke();
            if (e.Key == Key.OemComma && Keyboard.Modifiers == ModifierKeys.Control) Settings?.Invoke(0);
        };
        _guard.Tick += (_, _) => CheckAge();
        _guard.Start();
        Empty();
    }
    void SelectDemo(Scenario scenario)
    {
        foreach (var (kind, b) in _commands)
        {
            b.Background = kind == scenario ? ColorOf("MintDark") : Brushes.Transparent;
            b.Foreground = ColorOf(kind == scenario ? "Mint" : "Ink");
            b.BorderBrush = Brushes.Transparent;
        }
    }
    static Border MakeRow(FrameworkElement[] cells, bool head)
    {
        double[] weights = [1.02, 1.85, 1.25, 1.17, 1.2, 0.99];
        var parts = cells.Select((cell, i) =>
        {
            cell.Margin = new(0, 0, i == 5 ? 0 : 9, 0);
            return ((UIElement)cell, weights[i]);
        }).ToArray();
        return new Border
        {
            Background = ColorOf(head ? "Lift" : "Panel"), BorderBrush = ColorOf("Rule"),
            BorderThickness = new(0, head ? 0 : 1, 0, 0), MinHeight = head ? 44 : 51,
            Padding = new(16, head ? 8 : 9, 15, head ? 8 : 9),
            CornerRadius = head ? new(5, 5, 0, 0) : new(0), Child = Columns(parts)
        };
    }
    internal static Border DataRow(TableRow row)
    {
        var tone = row.Kind switch
        {
            Availability.Free => "Free", Availability.Busy => "Amber",
            Availability.Conflict => "Red", Availability.Unknown => "Amber",
            Availability.Lost => "Red", _ => "Muted"
        };
        var dot = new Ellipse { Width = 8, Height = 8, Fill = ColorOf(tone), Margin = new(0, 0, 9, 0) };
        var state = Columns((dot, 0), (Txt(row.Status, 15, tone, true), 1));
        TextBlock Value(string text, string tone = "Ink") => Txt(text, 15, text == "—" ? "Dash" : tone);
        var item = Id(MakeRow([Txt(row.Account, 16, "Ink", true), state, Value(row.Employee), Value(row.PC),
            Value(row.Since), Value(row.Updated, "Muted")], false), "AccountRow");
        item.ToolTip = row.Reason;
        item.MouseEnter += (_, _) => item.Background = ColorOf("Lift");
        item.MouseLeave += (_, _) => item.Background = ColorOf("Panel");
        return item;
    }
    bool TeamList => _frame?.Team?.FromFolder == true;
    bool WaitingForList => _loaded?.Profile is { Shared: true, Team: TeamMode.Auto } &&
        _frame?.Team is { FromFolder: false, Healthy: true } && _loaded.Catalog.Accounts.Count == 0;

    void Empty()
    {
        _slots = [];
        _rows.ItemsSource = null;
        var title = _loaded == null ? "Настройте наблюдение" : WaitingForList ? "Ждём список из общей папки" :
            TeamList ? "Список команды пока пуст" : "Справочник пока пуст";
        var empty = Stack(Txt(title, 18, "Ink", true));
        bool setup = _loaded == null || _loaded.Profile.CatalogLocked;
        var button = Id(Btn(setup ? "Открыть настройки" : "Добавить по почте",
            () => { if (setup) Settings?.Invoke(0); else MailRequested?.Invoke(); }, "Primary"),
            setup ? "EmptySettings" : "AddMailEmpty");
        button.HorizontalAlignment = HorizontalAlignment.Left;
        if (WaitingForList)
        {
            empty.Children.Add(Under(Hint("На основном ПК выберите «Делиться своим списком» и сохраните настройки."), 6));
            var folder = Id(Btn("Проверить настройки", () => Settings?.Invoke(2)), "TeamSettings");
            folder.HorizontalAlignment = HorizontalAlignment.Left;
            empty.Children.Add(Under(folder, 16));
        }
        else if (TeamList) empty.Children.Add(Under(Hint("Добавьте аккаунты на ПК, который ведёт список."), 6));
        else empty.Children.Add(Under(button, 16));
        empty.Margin = new(22, 28, 22, 28);
        _empty.Child = empty;
        _empty.VerticalAlignment = VerticalAlignment.Top;
    }
    public void RefreshCatalog(Loaded settings)
    {
        _loaded = settings;
        _addMail.Visibility = !settings.Profile.Demo && !settings.Profile.CatalogLocked && !settings.Profile.Shared
            ? Visibility.Visible : Visibility.Collapsed;
    }

    public void SetProfile(Loaded settings)
    {
        RefreshCatalog(settings);
        _frame = null;
        _demo.Visibility = settings.Profile.Demo ? Visibility.Visible : Visibility.Collapsed;
        _summary.Text = "";
        _coverage.Text = settings.Profile.Mode.Caption();
        _newPCs.Text = "";
        _available.Text = "Проверка…";
        _updated.Text = _error.Text = "";
        _bind.Visibility = Visibility.Collapsed;
        _slots = [];
        _rows.ItemsSource = null;
        _empty.Child = null;
        _light.Fill = ColorOf("Muted");
        _deadline = DateTimeOffset.MaxValue;
        SelectDemo(Scenario.Start);
    }
    public void Render(Frame frame, bool opening = false)
    {
        if (_loaded == null) return;
        var now = DateTimeOffset.UtcNow;
        frame = Freshness.Refresh(frame, _loaded, now, out _deadline);
        var wasWaiting = WaitingForList;
        if (TeamList != (frame.Team?.FromFolder == true)) _empty.Child = null;
        _frame = frame;
        if (wasWaiting != WaitingForList) _empty.Child = null;
        Displayed?.Invoke(frame);
        if (!IsVisible && !opening) return;
        var board = frame.Board;
        _addMail.Visibility = board.Rows.Count > 0 && !_loaded.Profile.Demo && !_loaded.Profile.CatalogLocked && !TeamList && !WaitingForList
            ? Visibility.Visible : Visibility.Collapsed;
        _available.Text = board.Total == 0 ? "Аккаунты" : $"Доступно {board.Available} из {board.Total}";
        _coverage.Text = board.Coverage + (TeamList ? "  ·  Список из папки" :
            _loaded.Profile.Team == TeamMode.Publish ? "  ·  Основной ПК" : "");
        _newPCs.Text = board.Discovered > 0 ? "Добавить ПК" : "";
        _accountButton.ToolTip = TeamList ? "Список из общей папки · только чтение" : null;
        _summary.Text = board.Complete || board.Summary.Length == 0 ? "" : board.Summary;
        if (_summary.Text != "" && board.Connected < board.Expected && !_loaded.Profile.Shared)
            _summary.Text = "Неполный охват. " + _summary.Text;
        _summary.MaxHeight = 50;
        _summary.Margin = new(1, 0, 0, 12);
        _summary.ToolTip = _summary.Text;
        _light.Fill = ColorOf(board.Complete ? "Free" : "Amber");
        _error.Text = frame.Error;
        _error.ToolTip = frame.Error.Length == 0 ? null : frame.Error;
        if (WaitingForList && board.Rows.Count > 0 && _error.Text == "")
            _error.Text = "Ждём список из общей папки. Проверьте настройки на основном ПК.";
        else if (frame.Unbound.Count > 0 && _error.Text == "")
            _error.Text = TeamList ? "Вход не распознан. Проверьте список на основном ПК." :
                _loaded.Profile.CatalogLocked ? "Аккаунта нет в готовом списке. Проверьте справочник." :
                frame.Inspection.Detected.Any(d => d.MailKey != null && frame.Unbound.Contains(d.Id))
                ? "Вход подтверждён. Добавьте почту или привяжите ID."
                : "D5 подтвердил только ID. Привяжите его в справочнике.";
        _error.Margin = _error.Text == "" ? new(0) : new(0, 0, 0, 12);
        _bind.Content = frame.MailConflict ? "Сверить записи…" : "Привязать ID…";
        _bind.Visibility = (frame.Unbound.Count > 0 || frame.MailConflict) && !_loaded.Profile.CatalogLocked && !TeamList && !WaitingForList
            ? Visibility.Visible : Visibility.Collapsed;
        _updated.Text = "Проверено " + Names.Time(frame.Timestamp);
        _demo.ToolTip = frame.DemoMessage;
        if (board.Rows.Count == 0)
        {
            if (_empty.Child == null) Empty();
        }
        else if (_slots.Length != board.Rows.Count)
        {
            _empty.Child = null;
            _slots = board.Rows.Select(row => new RowSlot(row)).ToArray();
            _rows.ItemsSource = _slots;
        }
        else
        {
            for (int i = 0; i < _slots.Length; i++) _slots[i].Update(board.Rows[i]);
        }
    }
    void CheckAge()
    {
        if (_frame == null || _loaded == null || _deadline == DateTimeOffset.MaxValue) return;
        var now = DateTimeOffset.UtcNow;
        if (now >= _deadline || _frame.Timestamp - now > TimeSpan.FromSeconds(5)) Render(_frame);
    }
    void OnClosing(object? sender, CancelEventArgs e)
    {
        if (ExitRequested) { _guard.Stop(); return; }
        e.Cancel = true;
        Hide();
    }
    public void BringBack()
    {
        if (_frame != null) Render(_frame, opening: true);
        Show();
        if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
        Activate();
    }
}
