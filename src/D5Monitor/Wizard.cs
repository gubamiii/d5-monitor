using System.Windows.Automation;

namespace D5Monitor;

internal sealed partial class Wizard : ThemedWindow
{
    readonly string _pointer;
    readonly Func<Plan, bool, bool?, Task> _commit;
    readonly StackPanel _body = Stack();
    readonly ScrollViewer _scroll;
    readonly TextBlock _title = Txt("", 18, "Ink", true);
    readonly TextBlock _notice = Txt("", 13, "Amber");
    readonly Button _back = Btn("Назад");
    readonly Button _next = Id(Btn("Далее", null, "Primary"), "Next");
    readonly List<Border> _steps = [];
    readonly Dictionary<Mode, (Profile profile, string? file, AccountList? initial)> _drafts = [];
    readonly Dictionary<Place, Action> _automatic = [];
    readonly Dictionary<Place, TextBox> _fields = [];
    string? _editing;
    Profile _p;
    AccountList? _initial;
    AccountList? _localMail;
    AccountList? InitialCatalog => _initial ?? (_p.Team == TeamMode.Publish && _editing == null ? _localMail : null);
    int _page;
    ShareGrant? _approved;
    bool _busy;
    bool _advanced;
    readonly string? _previousPublication;
    bool _showCatalogPath;
    bool _networkImport;
    bool? _startup;
    bool _startupOn;
    bool _moved;
    string _status;
    readonly StackPanel _logList = Stack();
    string _every, _timeout;
    public Profile Draft => _p;
    public int Step => _page;
    public Wizard(string pointer, Func<Plan, bool, bool?, Task> save, Loaded? current = null,
        string notice = "", Profile? recovered = null, string? origin = null, int startPage = 0)
        : base("Настройки путей", 810, 636)
    {
        _pointer = pointer;
        _commit = save;
        _status = notice;
        _p = (recovered ?? current?.Profile)?.Copy() ?? Profile.New();
        _initial = current?.Catalog;
        _previousPublication = current?.Profile.Team == TeamMode.Publish ? current.Profile.Dir(Place.Exchange) : null;
        if (recovered != null && _p.Team == TeamMode.Publish) _p.Team = TeamMode.Auto;
        _editing = origin ?? current?.File;
        _approved = recovered == null && _p.Shared ? current?.Approved : null;
        _networkImport = recovered != null;
        _moved = _p.Machine != Environment.MachineName;
        _startupOn = Startup.Enabled(pointer);
        _every = _p.EverySeconds.ToString(System.Globalization.CultureInfo.InvariantCulture);
        _timeout = _p.TimeoutSeconds.ToString(System.Globalization.CultureInfo.InvariantCulture);
        _scroll = Scroll(_body);
        _scroll.Padding = new(0, 0, 9, 0);
        var labels = new[] { "Режим", "Источники", "Хранение", "Проверка" };
        var tabs = new UniformGridEx();
        for (int i = 0; i < labels.Length; i++)
        {
            int page = i;
            var b = new Border { Child = Txt($"{i + 1}.  {labels[i]}", 14, "Muted", true),
                BorderThickness = new(0, 0, 0, 2), Padding = new(0, 6, 0, 10), Margin = new(0, 0, 5, 0) };
            b.MouseLeftButtonUp += (_, _) => { if (!_busy && page < _page) ShowStep(page); };
            tabs.Children.Add(b); _steps.Add(b);
        }
        var header = Stack(tabs, Under(_title, 16));
        header.Margin = new(0, 0, 0, 6);
        var cancel = Id(Btn("Отмена", Close, "Quiet"), "Cancel");
        _back.Click += (_, _) => ShowStep(_page - 1);
        _next.Click += async (_, _) => await Next();
        _next.IsDefault = true;
        var nav = Pair(Row(cancel), Row(_back, _next));
        var message = Scroll(_notice); message.MaxHeight = 68;
        var footer = new Border { Margin = Top(12), Padding = Top(8), BorderBrush = ColorOf("Edge"),
            BorderThickness = new(0, 1, 0, 0), Child = Stack(message, Under(nav, 5)) };
        Content = new Border { Padding = new(26, 20, 18, 16), Child = Layout(header, _scroll, footer) };
        Closing += (_, e) => { if (_busy) e.Cancel = true; };
        ShowStep(startPage);
    }
    sealed class UniformGridEx : System.Windows.Controls.Primitives.UniformGrid
    {
        public UniformGridEx() { Rows = 1; }
    }
    void ShowStep(int page)
    {
        _page = page;
        _title.Text = new[] { "", _p.Demo ? "Демо" : "", "", "" }[page];
        _notice.Text = _status;
        _back.Visibility = page == 0 ? Visibility.Collapsed : Visibility.Visible;
        _next.Content = page == 3 ? "Сохранить и начать" : "Далее";
        for (int i = 0; i < _steps.Count; i++)
        {
            var step = _steps[i];
            step.BorderBrush = ColorOf(i == page ? "Mint" : "Edge");
            ((TextBlock)step.Child).Foreground = ColorOf(i == page ? "Mint" : i < page ? "Ink" : "Muted");
            step.Cursor = i < page ? Cursors.Hand : Cursors.Arrow;
        }
        _body.Children.Clear();
        _automatic.Clear(); _fields.Clear();
        switch (page)
        {
            case 0: Modes(); break;
            case 1: Sources(); break;
            case 2: Destinations(); break;
            case 3: Review(); break;
        }
        _scroll.ScrollToHome();
    }

    void Modes()
    {

        foreach (var mode in new[] { Mode.Local, Mode.Demo, Mode.Shared })
        {
            string body = mode switch
            {
                Mode.Local => "Локальные журналы D5",
                Mode.Demo => "Четыре тестовых ПК без запуска D5",
                _ => "Список аккаунтов и статусы команды"
            };
            bool chosen = _p.Mode == mode;
            var icon = new Border { Child = Glyph(mode.ToString(), 23, chosen ? "Mint" : "Muted"),
                Width = 33, Margin = new(0, 0, 14, 0) };
            var mark = new Border { Width = 20, Height = 20, CornerRadius = new(10), BorderThickness = new(1),
                BorderBrush = ColorOf(chosen ? "Mint" : "Muted"), Background = ColorOf(chosen ? "Mint" : "Base"),
                Child = chosen ? Glyph("Check", 15, "Base") : null, Margin = Gap(12) };
            var content = Columns((icon, 0), (Stack(Txt(mode.Caption(), 16, "Ink", true), Under(Hint(body), 3)), 1), (mark, 0));
            var button = Id(Btn(content, () => Switch(mode)), "Mode" + mode);
            AutomationProperties.SetName(button, mode.Caption());
            button.HorizontalContentAlignment = HorizontalAlignment.Stretch;
            button.Padding = new(16, 15, 16, 15);
            button.Background = ColorOf(chosen ? "MintDark" : "Panel");
            button.BorderBrush = ColorOf(chosen ? "Mint" : "Edge");
            button.Margin = Top(10);
            _body.Children.Add(button);
        }
        var open = Small("Открыть профиль…", async () => await OpenProfile());
        var create = Small("Создать новый", () =>
        {
            _drafts.Clear(); _editing = null; _initial = null; _localMail = null;
            SetProfile(Profile.New(_p.Mode), null, null, false);
            _p.Root = Path.Combine(_p.Root, _p.Installation.ToString("N")[..8]);
            _status = "Выбран новый профиль. Прежние файлы сохранятся.";
            ShowStep(0);
        });
        var renew = Small("Новый ID установки", NewId);
        _body.Children.Add(Under(_editing != null || _moved ? Row(open, create, renew) :
            _status.Length > 0 ? Row(open, create) : Row(open), 18));
        if (_editing != null) _body.Children.Add(Under(CopyText(_editing), 8));
        if (_moved) _notice.Text = "Профиль с другого компьютера. Создайте новый ID установки и проверьте локальные пути.";
    }

    void SetProfile(Profile p, string? file, AccountList? initial, bool imported)
    {
        _p = p; _editing = file; _initial = initial;
        _moved = _p.Machine != Environment.MachineName;
        _every = p.EverySeconds.ToString(System.Globalization.CultureInfo.InvariantCulture); _timeout = p.TimeoutSeconds.ToString(System.Globalization.CultureInfo.InvariantCulture);
        _approved = null; _networkImport = imported; _status = ""; _advanced = p.Overrides.Count > 0;
        _showCatalogPath = p.CatalogLocked;
    }
    void Switch(Mode mode)
    {
        if (_p.Mode == mode) return;
        _drafts[_p.Mode] = (_p, _editing, _initial);
        if (_drafts.TryGetValue(mode, out var d)) SetProfile(d.profile, d.file, d.initial, true);
        else
        {
            var p = Profile.New(mode);
            if (!p.Demo && !_p.Demo)
            {
                p.Employee = _p.Employee; p.PC = _p.PC;
                p.Render = _p.Render; p.Launcher = _p.Launcher; p.Logs = [.. _p.Logs]; p.LauncherLogs = _p.LauncherLogs;
            }
            // A new shared profile on this PC can start from the addresses the user
            // already entered locally. Nothing is published in the default mode.
            _localMail = p.Shared && _p.Mode == Mode.Local && !_p.CatalogLocked && _initial != null
                ? new AccountList(1, _initial.Accounts.Where(a => MailCatalog.IsMailKey(a.Key)).ToList()) : null;
            SetProfile(p, null, null, false);
        }
        ShowStep(0);
    }
    void NewId()
    {
        if (!Confirm(this, "Создать ID для этого ПК?",
            "Будут предложены новые локальные папки. Выберите источники заново и проверьте список ожидаемых ПК. Старый профиль не изменится.", "Создать")) return;
        var p = _p.Copy();
        p.NewInstallation();
        p.Root = Path.Combine(Profile.New(p.Mode).Root, p.Installation.ToString("N")[..8]);
        p.Overrides.Clear();
        p.Render = p.Launcher = p.LauncherLogs = p.ReadOnlyCatalog = "";
        p.Logs.Clear();
        _localMail = null;
        SetProfile(p, null, null, false);
        _status = "Новый ID создан. Для этой установки заново выберите журналы и справочник.";
        ShowStep(0);
    }
    async Task OpenProfile(string? file = null)
    {
        file ??= Picker.Select(this, _p, Paths.Home, Pick.Json);
        if (file == null) return;
        try
        {
            var context = _p.Copy();
            var p = await Task.Run(() => SettingsStore.ReadProfile(file, context));
            if (!IsVisible || _busy) return;
            _drafts.Clear();
            _localMail = null;
            if (p.Team == TeamMode.Publish) p.Team = TeamMode.Auto;
            SetProfile(p, file, null, true);
            _status = "Профиль открыт для проверки. Подтвердите пути до начала наблюдения.";
            ShowStep(0);
        }
        catch (Exception e) { _notice.Text = Paths.Error(e); }
    }

    void Sources()
    {
        if (_p.Demo)
        {
            _body.Children.Add(Hint("5 аккаунтов, 4 вымышленных сотрудника. Журналы D5 не используются."));
            var members = Stack();
            foreach (var m in Simulation.Members)
                members.Children.Add(Under(Pair(Txt(m.Name), Hint(m.Pc)), 12));
            _body.Children.Add(Under(Card(members), 18));
            return;
        }
        var search = Id(Btn("Найти D5 на этом ПК", async () => await Search(), "Primary"), "Discover");
        _body.Children.Add(Pair(Txt("Только чтение", 16, "Ink", true), search));
        _body.Children.Add(PathRow("D5 Render (.exe)", _p.Render, Pick.Exe, x => _p.Render = x));
        _body.Children.Add(PathRow("D5 Launcher (.exe, необязательно)", _p.Launcher, Pick.Exe, x => _p.Launcher = x));
        if (_p.Logs.Count == 0) _p.Logs.Add("");
        BuildLogs();
        if (_logList.Parent is Panel old) old.Children.Remove(_logList);
        _body.Children.Add(_logList);
        var plus = Small("+ Ещё источник", () =>
        {
            if (_p.Logs.Count < 32) { _p.Logs.Add(""); BuildLogs(); }
        });
        _body.Children.Add(Under(Pair(Hint("D5Config  /  logs  /  service_*.log"), plus), 7));
        _body.Children.Add(PathRow("Журналы Launcher (необязательно)", _p.LauncherLogs, Pick.LogOrFolder, x => _p.LauncherLogs = x));

        var create = Small("Создать список…", CreateCatalog);
        var open = Small("Готовый список…", () =>
        {
            _showCatalogPath = true;
            ShowStep(1);
            Dispatcher.BeginInvoke(_scroll.ScrollToEnd);
        });
        _body.Children.Add(Under(Pair(Txt("Аккаунты", 15, "Ink", true), Row(create, open)), 15));
        if (_p.CatalogLocked || _showCatalogPath)
        {
            _body.Children.Add(PathRow("Справочник JSON (только чтение)", _p.ReadOnlyCatalog, Pick.Json,
                x =>
                {
                    _p.ReadOnlyCatalog = x;
                    if (x.Length == 0) return;
                    _initial = null;
                    if (_p.Shared) _p.Team = TeamMode.Personal;
                },
                remove: () => { _p.ReadOnlyCatalog = ""; _showCatalogPath = false; ShowStep(1); }));
        }
        else if (InitialCatalog?.Accounts.Count > 0) _body.Children.Add(Under(Hint($"Записей в справочнике — {InitialCatalog.Accounts.Count}"), 7));
    }
    void CreateCatalog()
    {
        var dlg = new DirectoryWindow(this, InitialCatalog ?? AccountList.Empty, [], false);
        if (dlg.ShowDialog() != true) return;
        _initial = dlg.Result;
        _showCatalogPath = false;
        _p.ReadOnlyCatalog = "";
        ShowStep(1); _scroll.ScrollToEnd();
    }
    void BuildLogs()
    {
        _logList.Children.Clear();
        for (int i = 0; i < _p.Logs.Count; i++)
        {
            int index = i;
            _logList.Children.Add(PathRow("Журналы D5 Render" + (_p.Logs.Count > 1 ? $"  ·  {i + 1}" : ""),
                _p.Logs[i], Pick.LogOrFolder, path => _p.Logs[index] = path, remove: _p.Logs.Count <= 1 ?
                    null : () => { _p.Logs.RemoveAt(index); BuildLogs(); }));
        }
    }
    async Task Search()
    {
        _notice.Text = "Проверяем известные локальные папки…";
        try
        {
            var result = await Task.Run(Discovery.Find);
            if (_page != 1 || _p.Demo || !IsVisible) return;
            var dlg = new ThemedWindow("Найденные источники", 744, 560) { Owner = this };
            var choices = Stack();
            var apply = new List<Action>();
            void Group(string title, List<string> values, Action<string> set, bool multiple = false)
            {
                choices.Children.Add(Under(Txt(title, 15, "Ink", true)));
                if (values.Count == 0) { choices.Children.Add(Under(Hint("Не найдено. Можно указать вручную."), 4)); return; }
                List<CheckBox> group = [];
                foreach (string value in values)
                {
                    CheckBox? box = null;
                    box = Check(value, group.Count == 0, selected =>
                    {
                        if (!multiple && selected) foreach (var other in group.Where(x => x != box)) other.IsChecked = false;
                    });
                    box.ToolTip = value;
                    group.Add(box);
                    choices.Children.Add(box);
                    apply.Add(() => { if (box.IsChecked == true) set(value); });
                }
            }
            Group("D5 Render", result.Render, v => _p.Render = v);
            Group("D5 Launcher", result.Launcher, v => _p.Launcher = v);
            Group("Журналы Render", result.Logs, v =>
            {
                _p.Logs.RemoveAll(string.IsNullOrWhiteSpace);
                if (!_p.Logs.Contains(v, StringComparer.OrdinalIgnoreCase)) _p.Logs.Add(v);
            }, true);
            Group("Журналы Launcher", result.LauncherLogs, v => _p.LauncherLogs = v);
            var nav = Row(Btn("Отмена", dlg.Close, "Quiet"), Btn("Подставить выбранное", () => dlg.DialogResult = true, "Primary"));
            nav.HorizontalAlignment = HorizontalAlignment.Right;
            dlg.Content = new Border { Padding = new(20), Child = Layout(Txt("Найдено на этом ПК", 21, "Ink", true),
                Scroll(choices), Under(nav)) };
            _status = result.Render.Count == 0 ? "Редактор не найден. Укажите EXE вручную или вернитесь к выбору демо." : "";
            if (dlg.ShowDialog() == true) foreach (var a in apply) a();
            ShowStep(1);
        }
        catch (Exception e) { _notice.Text = Paths.Error(e); }
    }
}
