using System.Windows.Automation;

namespace D5Monitor;

internal sealed partial class Wizard : ThemedWindow
{
    readonly string _pointer;
    readonly Func<Plan, bool, bool?, Task> _commit;
    readonly StackPanel _body = Stack();
    readonly ScrollViewer _scroll;
    readonly TextBlock _notice = Txt("", 13, "Amber");
    readonly Button _back = Id(Btn("Назад"), "Back");
    readonly Button _next = Id(Btn("Далее", null, "Primary"), "Next");
    readonly List<Border> _steps = [];
    readonly Dictionary<Mode, (Profile profile, string? file, AccountList? initial, bool imported)> _drafts = [];
    readonly Dictionary<Place, Action> _automatic = [];
    readonly Profile? _knownSources;
    string? _editing;
    Profile _p;
    AccountList? _initial;
    AccountList? _localMail;
    AccountList? InitialCatalog => _initial ?? (_p.Team == TeamMode.Publish && _editing == null ? _localMail : null);
    int _page;
    ShareGrant? _approved;
    bool _busy;
    bool _saving;
    bool _expandedSources, _expandedStorage, _customPaths;
    Candidates? _found;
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
        : base("Настройки", 754, 590)
    {
        _pointer = pointer;
        _commit = save;
        _status = notice;
        _p = (recovered ?? current?.Profile)?.Copy() ?? Profile.New();
        _initial = current?.Catalog;
        _knownSources = recovered == null && current is { Profile.Demo: false } ? current.Profile : null;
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
        var header = Stack(tabs);
        header.Margin = new(0, 0, 0, 10);
        var cancel = Id(Btn("Отмена", Close, "Quiet"), "Cancel");
        _back.Click += (_, _) => ShowStep(_page - 1);
        _next.Click += async (_, _) => await Next();
        _next.IsDefault = true;
        var nav = Pair(Row(cancel), Row(_back, _next));
        var message = Scroll(_notice); message.MaxHeight = 68;
        var footer = new Border { Margin = Top(12), Padding = Top(8), BorderBrush = ColorOf("Edge"),
            BorderThickness = new(0, 1, 0, 0), Child = Stack(message, Under(nav, 5)) };
        Content = new Border { Padding = new(26, 20, 18, 16), Child = Layout(header, _scroll, footer) };
        Closing += (_, e) => { if (_saving) e.Cancel = true; };
        ShowStep(startPage);
    }
    sealed class UniformGridEx : System.Windows.Controls.Primitives.UniformGrid
    {
        public UniformGridEx() { Rows = 1; }
    }
    void ShowStep(int page)
    {
        _page = page;
        ((TextBlock)_steps[2].Child).Text = _p.Shared ? "3.  Команда" : "3.  Хранение";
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
        _automatic.Clear();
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

        foreach (var mode in new[] { Mode.Local, Mode.Shared, Mode.Demo })
        {
            string body = mode switch
            {
                Mode.Local => "Показывать активность D5 только на этом ПК",
                Mode.Demo => "Четыре тестовых ПК без запуска D5",
                _ => "Видеть, какие аккаунты заняты у коллег"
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
            SetProfile(NewDraft(_p.Mode), null, null, false);
            _p.Root = Path.Combine(_p.Root, _p.Installation.ToString("N")[..8]);
            _status = "Выбран новый профиль. Прежние файлы сохранятся.";
            ShowStep(0);
        });
        var renew = Small("Новый ID установки", NewId);
        var profile = Stack(_editing != null || _moved ? Row(open, create, renew) :
            _status.Length > 0 ? Row(open, create) : Row(open));
        if (_editing != null) profile.Children.Add(Under(CopyText(_editing), 8));
        _body.Children.Add(Details("Профиль", "ProfileOptions", profile, _moved || _status.Length > 0));
        if (_moved) _notice.Text = "Профиль с другого компьютера. Создайте новый ID установки и проверьте локальные пути.";
    }

    static Profile NewDraft(Mode mode)
    {
        var p = Profile.New(mode);
        // A computer's private Status subfolder cannot connect two installations by default.
        if (p.Shared) p.Overrides[Place.Exchange] = "";
        return p;
    }

    bool CanReuseSources => _p.Shared && !_networkImport && _knownSources != null &&
        _p.Render.Length > 0 && _p.Render == _knownSources.Render && _p.Launcher == _knownSources.Launcher &&
        _p.LauncherLogs == _knownSources.LauncherLogs && _p.Logs.Count > 0 &&
        _p.Logs.SequenceEqual(_knownSources.Logs);

    void SetProfile(Profile p, string? file, AccountList? initial, bool imported)
    {
        _p = p; _editing = file; _initial = initial;
        _moved = _p.Machine != Environment.MachineName;
        _every = p.EverySeconds.ToString(System.Globalization.CultureInfo.InvariantCulture); _timeout = p.TimeoutSeconds.ToString(System.Globalization.CultureInfo.InvariantCulture);
        _approved = null; _networkImport = imported; _status = "";
        _expandedStorage = _expandedSources = _customPaths = false;
        _found = null;
        _showCatalogPath = p.CatalogLocked;
    }
    void Switch(Mode mode)
    {
        if (_p.Mode == mode) return;
        _drafts[_p.Mode] = (_p, _editing, _initial, _networkImport);
        if (_drafts.TryGetValue(mode, out var d)) SetProfile(d.profile, d.file, d.initial, d.imported);
        else
        {
            var p = NewDraft(mode);
            bool hasLocal = _drafts.TryGetValue(Mode.Local, out var local);
            var source = p.Shared && hasLocal ? local.profile : _p;
            if (!p.Demo && !source.Demo)
            {
                p.Employee = source.Employee; p.PC = source.PC;
                p.Expected = [new(p.Installation, p.PC)];
                p.Render = source.Render; p.Launcher = source.Launcher; p.Logs = [.. source.Logs]; p.LauncherLogs = source.LauncherLogs;
            }
            // A new shared profile on this PC can start from the addresses the user
            // already entered locally. Nothing is published in the default mode.
            if (p.Shared && hasLocal && !local.profile.CatalogLocked && local.initial != null)
                _localMail = new AccountList(1, local.initial.Accounts.Where(a => MailCatalog.IsMailKey(a.Key)).ToList());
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
        if (p.Shared) p.Overrides[Place.Exchange] = "";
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
        var search = Id(Btn("Найти D5 на этом ПК", async () => await Search()), "Discover");
        _body.Children.Add(Under(Pair(Txt("Источники D5", 17, "Ink", true), search), 6));
        _body.Children.Add(PathRow("D5 Render (.exe)", _p.Render, Pick.Exe, x => _p.Render = x));
        if (_p.Logs.Count == 0) _p.Logs.Add("");
        BuildLogs();
        if (_logList.Parent is Panel old) old.Children.Remove(_logList);
        _body.Children.Add(_logList);
        var plus = Small("+ Ещё источник", () =>
        {
            if (_p.Logs.Count < 32) { _p.Logs.Add(""); BuildLogs(); }
        });
        _body.Children.Add(Under(Hint(@"Папка D5Config\…\logs с файлами service_*.log"), 6));
        plus.HorizontalAlignment = HorizontalAlignment.Left;
        var choose = Small("Все найденные варианты…", () => { if (_found != null) ChooseSources(_found); });
        choose.Visibility = _found == null ? Visibility.Collapsed : Visibility.Visible;
        var extra = Stack(Under(Row(plus, choose), 4),
            PathRow("D5 Launcher (.exe)", _p.Launcher, Pick.Exe, x => _p.Launcher = x),
            PathRow("Журналы Launcher", _p.LauncherLogs, Pick.LogOrFolder, x => _p.LauncherLogs = x));

        var create = Small("Создать список…", CreateCatalog);
        var open = Small("Готовый список…", () =>
        {
            _expandedSources = _showCatalogPath = true;
            ShowStep(1);
            Dispatcher.BeginInvoke(_scroll.ScrollToEnd);
        });
        extra.Children.Add(Under(Pair(Txt("Локальный справочник", 15, "Ink", true), Row(create, open)), 15));
        if (_p.CatalogLocked || _showCatalogPath)
        {
            extra.Children.Add(PathRow("Справочник JSON (только чтение)", _p.ReadOnlyCatalog, Pick.Json,
                x =>
                {
                    _p.ReadOnlyCatalog = x;
                    if (x.Length == 0) return;
                    _initial = null;
                    if (_p.Shared) _p.Team = TeamMode.Personal;
                },
                remove: () => { _p.ReadOnlyCatalog = ""; _showCatalogPath = false; ShowStep(1); }));
        }
        else if (InitialCatalog?.Accounts.Count > 0) extra.Children.Add(Under(Hint($"Записей в справочнике — {InitialCatalog.Accounts.Count}"), 7));
        var optional = Details("Дополнительно", "SourceOptions", extra, _expandedSources || _p.CatalogLocked);
        optional.Expanded += (_, _) => _expandedSources = true;
        optional.Collapsed += (_, _) => _expandedSources = false;
        _body.Children.Add(optional);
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
    // Discovery only suggests paths. Even an unambiguous result still goes through
    // the editable fields and the normal review before monitoring starts.
    internal static bool SuggestSources(Profile profile, Candidates found)
    {
        if (profile.Demo || profile.Render.Length > 0 || profile.Logs.Any(x => !string.IsNullOrWhiteSpace(x)))
            return false;
        var editors = found.Render.Where(x => Path.GetFileName(x).Equals("d5_launcher.exe", StringComparison.OrdinalIgnoreCase)).ToList();
        var logs = found.Logs.Where(x => x.Contains(@"\D5Config\", StringComparison.OrdinalIgnoreCase)).ToList();
        if (editors.Count != 1 || logs.Count != 1) return false;
        profile.Render = editors[0];
        profile.Logs = [logs[0]];
        return true;
    }

    async Task Search()
    {
        _notice.Text = "Проверяем известные локальные папки…";
        var draft = _p;
        _scroll.IsEnabled = _next.IsEnabled = _back.IsEnabled = false;
        try
        {
            var result = await Task.Run(Discovery.Find);
            if (_page != 1 || _p.Demo || !IsVisible || draft != _p) return;
            _found = result;
            if (SuggestSources(_p, result))
            {
                _status = "";
                ShowStep(1);
            }
            else ChooseSources(result);
        }
        catch (Exception e) { _notice.Text = Paths.Error(e); }
        finally { _scroll.IsEnabled = _next.IsEnabled = _back.IsEnabled = true; }
    }
    void ChooseSources(Candidates result)
    {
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
        var nav = Row(Btn("Отмена", dlg.Close, "Quiet"), Btn("Выбрать", () => dlg.DialogResult = true, "Primary"));
        nav.HorizontalAlignment = HorizontalAlignment.Right;
        dlg.Content = new Border { Padding = new(20), Child = Layout(Txt("Найдено на этом ПК", 21, "Ink", true),
            Scroll(choices), Under(nav)) };
        _status = result.Render.Count == 0 ? "Редактор не найден. Укажите EXE вручную или вернитесь к выбору демо." : "";
        if (dlg.ShowDialog() == true) foreach (var a in apply) a();
        ShowStep(1);
    }
}
