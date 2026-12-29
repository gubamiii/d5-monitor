using System.Windows.Automation;

namespace D5Monitor;

internal sealed partial class Wizard
{
    ShareGrant? NetworkConsent(string path, Place? place)
    {
        if (!Paths.IsNetwork(path)) return null;
        if (!_p.Shared || place != Place.Exchange)
            throw new InputException("Сетевой путь доступен только в режиме общей папки.");
        if (_approved != null && Paths.Same(_approved.Root, path) && _approved.Matches(path)) return _approved;
        var approval = ShareGrant.ForConfirmation(path);
        string prompt = _networkImport ? "Сетевой адрес из профиля" : "Разрешить сетевой обмен?";
        if (!Confirm(this, prompt,
            $"{path}\n\nWindows подключится от вашего имени. Коллеги увидят ваше имя, имя ПК и занятость аккаунтов." +
            (_p.Team == TeamMode.Publish ? " В папку также попадут названия и коды аккаунтов." : "") +
            "\n\nПодтвердите доступ только к знакомой папке.", "Разрешить"))
            throw new InputException("Доступ к сети не подтверждён.");
        return _approved = approval;
    }

    StackPanel PathRow(string caption, string initial, Pick kind, Action<string> changed,
        Place? place = null, bool root = false, Action? remove = null, Action<string>? displayed = null)
    {
        bool exchange = _p.Shared && place == Place.Exchange;
        var box = Field(initial, caption);
        if (root) Id(box, "DataRoot");
        if (exchange) Id(box, "ExchangePath");
        var result = Txt("", 13, "Muted");
        bool folder = kind == Pick.Directory;
        bool syncing = false;
        box.TextChanged += (_, _) =>
        {
            string value = box.Text.Trim();
            if (!syncing) changed(value);
            if (!_busy) _notice.Text = _status;
            result.Text = "";
            if (exchange && box.Text != _approved?.Root) _approved = null;
            displayed?.Invoke(value);
        };

        var browse = Small("Обзор…");
        browse.MinHeight = 35;
        browse.ToolTip = root ? "Выбрать папку данных" : exchange ? "Выбрать папку в Проводнике Windows" : caption;
        AutomationProperties.SetName(browse, "Обзор — " + caption);
        if (exchange) Id(browse, "BrowseExchange");
        async Task Browse(bool singleLog = false)
        {
            if (!browse.IsEnabled) return;
            browse.IsEnabled = false;
            result.Text = "";
            try
            {
                string? next = _p.Shared ? await Picker.BrowseWindows(this, box.Text.Trim(), _networkImport, kind, exchange, singleLog) :
                    Picker.Select(this, _p, box.Text.Trim(), kind);
                if (next != null && IsVisible && box.IsVisible)
                {
                    box.Text = next;
                    box.CaretIndex = next.Length;
                }
            }
            catch (Exception e)
            {
                result.Text = _p.Shared && e is not InputException
                    ? "Не удалось открыть Проводник. Вставьте путь в поле." : Paths.Error(e);
                result.Foreground = ColorOf("Amber");
            }
            finally { browse.IsEnabled = true; }
        }
        browse.Click += async (_, _) => await Browse();

        var menu = new ContextMenu { Style = Theme("PathMenu") };
        MenuItem Command(string text, Action? run = null)
        {
            var item = new MenuItem { Header = text, Style = Theme("PathCommand") };
            if (run != null) item.Click += (_, _) => run();
            menu.Items.Add(item);
            return item;
        }
        var more = Btn(Glyph("Down", 16, "Muted"));
        more.ToolTip = "Действия с путём";
        more.Padding = new(8, 5, 8, 5);
        more.MinHeight = browse.MinHeight;
        more.ContextMenu = menu;
        AutomationProperties.SetName(more, "Действия — " + caption);
        if (exchange) Id(more, "ExchangeActions");
        more.Click += (_, _) =>
        {
            menu.PlacementTarget = more;
            menu.Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom;
            menu.IsOpen = true;
        };
        if (_p.Shared && kind == Pick.LogOrFolder) Command("Выбрать файл журнала…", async () => await Browse(true));
        var test = Command(folder ? "Проверить запись" : "Проверить чтение");
        test.Click += async (_, _) =>
        {
            string path = box.Text.Trim();
            test.IsEnabled = false;
            result.Text = "Проверка…"; result.Foreground = ColorOf("Muted");
            bool Current() => box.IsVisible && box.Text.Trim() == path;
            try
            {
                if (path.Length == 0) throw new InputException("Сначала укажите путь.");
                var net = NetworkConsent(path, place);
                var p = _p.Copy();
                if (folder)
                {
                    bool exists = await Task.Run(() => Directory.Exists(Paths.Destination(p, path, net)));
                    if (!Current()) return;
                    if (!exists && !Confirm(this, "Создать папку?", path, "Создать")) { result.Text = "Не создана."; return; }
                    await Task.Run(() => Paths.ProbeWrite(p, path, net, !exists));
                }
                else
                {
                    await Task.Run(() =>
                    {
                        if (kind == Pick.Json) SettingsStore.ReadCatalog(path, p);
                        else
                        {
                            if (kind == Pick.Exe && !path.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
                                throw new InputException("Выберите файл .exe.");
                            Paths.CheckRead(path, kind == Pick.LogOrFolder);
                        }
                    });
                }
                if (!Current()) return;
                result.Foreground = ColorOf("Free");
                result.Text = folder ? "Запись доступна. Временный файл удалён." :
                    kind == Pick.LogOrFolder ? "Чтение доступно. Содержимое не анализировалось." : "Чтение доступно.";
            }
            catch (Exception e)
            {
                if (Current()) { result.Text = Paths.Error(e); result.Foreground = ColorOf("Amber"); }
            }
            finally { test.IsEnabled = true; }
        };
        if (folder || kind == Pick.LogOrFolder)
            Command("Открыть в Проводнике", async () =>
            {
                try
                {
                    string path = box.Text.Trim();
                    var net = NetworkConsent(path, place);
                    if (kind == Pick.LogOrFolder && path.EndsWith(".log", StringComparison.OrdinalIgnoreCase))
                        path = Path.GetDirectoryName(path) ?? path;
                    await Picker.Open(this, path, net);
                }
                catch (Exception e) { result.Foreground = ColorOf("Amber"); result.Text = Paths.Error(e); }
            });
        if (place is Place k)
        {
            void Recalculate()
            {
                syncing = true;
                try { box.Text = _p.Dir(k); }
                finally { syncing = false; }
            }
            _automatic[k] = Recalculate;
            Command(exchange ? "Вернуть папку Status на этом ПК" : "Вернуть путь по умолчанию",
                () => { _p.Overrides.Remove(k); Recalculate(); });
        }
        if (remove != null) Command(kind == Pick.Json ? "Отключить справочник" : "Убрать источник", remove);
        var buttons = Row(browse, more);
        more.Margin = Gap(4);
        var label = Txt(caption, 14, "Ink", true);
        return Under(Stack(label, Under(Pair(box, buttons, 8), 6), Under(result, 5)), 15);
    }
    static string TeamChoice(TeamMode team) => team switch
    {
        TeamMode.Publish => "Делиться своим списком",
        TeamMode.Personal => "Только обмен статусами",
        _ => "Получать список из папки"
    };

    int MailCount => InitialCatalog?.Accounts.Count(a => MailCatalog.IsMailKey(a.Key)) ?? 0;

    void TeamOptions()
    {
        var modes = Id(new ComboBox { Style = Theme("Choice"), MaxDropDownHeight = 210 }, "TeamMode");
        AutomationProperties.SetName(modes, "Список аккаунтов");
        var caption = Hint("");
        var pathNote = Hint("");
        void Selection()
        {
            caption.Text = _p.Team switch
            {
                TeamMode.Publish when MailCount > 0 =>
                    $"Аккаунтов для команды — {MailCount}. Изменять список можно на этом ПК.",
                TeamMode.Publish => "После сохранения добавьте почты на этом ПК. Коллеги увидят список автоматически.",
                TeamMode.Personal => "У каждого свой список. Коллеги видят занятость совпадающих аккаунтов.",
                _ when MailCount > 0 || _localMail?.Accounts.Count > 0 && _editing == null =>
                    "Чтобы коллеги увидели ваши аккаунты, выберите «Делиться своим списком».",
                _ => "Аккаунты и изменения загрузятся автоматически."
            };
        }
        foreach (TeamMode mode in new[] { TeamMode.Auto, TeamMode.Publish, TeamMode.Personal })
        {
            var item = Id(new ComboBoxItem { Tag = mode, Content = TeamChoice(mode) }, "Team" + mode);
            if (mode == TeamMode.Publish && _p.CatalogLocked)
            {
                item.IsEnabled = false;
                item.ToolTip = "На шаге «Источники» отключите справочник, открытый только для чтения.";
                ToolTipService.SetShowOnDisabled(item, true);
            }
            modes.Items.Add(item);
            if (_p.Team == mode) modes.SelectedItem = item;
        }
        modes.SelectionChanged += (_, _) =>
        {
            if (modes.SelectedItem is not ComboBoxItem { Tag: TeamMode selected, IsEnabled: true }) return;
            _p.Team = selected;
            Selection();
        };
        // Do not change the sharing role by accidentally scrolling the wizard.
        modes.PreviewMouseWheel += (_, e) =>
        {
            if (modes.IsDropDownOpen) return;
            e.Handled = true;
            if (e.Delta > 0) _scroll.LineUp(); else _scroll.LineDown();
        };

        void PathChanged(string path, bool edit)
        {
            if (edit && _p.Team == TeamMode.Publish && _previousPublication != null &&
                !Paths.Same(_previousPublication, path)) modes.SelectedIndex = 0;
            pathNote.Text = @"Выберите папку, куда все участники могут записывать файлы, например \\Сервер\D5 Monitor.";
            if (path.Length == 0) return;
            try
            {
                pathNote.Text = Paths.IsNetwork(path)
                    ? "На остальных ПК выберите эту же папку."
                    : "Папка на этом ПК. Коллеги увидят её, только если к ней открыт общий доступ.";
            }
            catch (InputException) { } // Incomplete text while typing. Validate on Next.
        }
        string initial = _p.Dir(Place.Exchange);
        var folder = PathRow("Общая папка", initial, Pick.Directory,
            path => _p.Overrides[Place.Exchange] = path, Place.Exchange, displayed: path => PathChanged(path, true));
        PathChanged(initial, false);
        Selection();
        _body.Children.Add(folder);
        _body.Children.Add(Under(pathNote, 6));
        _body.Children.Add(Under(Txt("Список аккаунтов", 14, "Ink", true), 18));
        _body.Children.Add(Under(modes, 6));
        _body.Children.Add(Under(caption, 6));
    }

    void Destinations()
    {
        if (_p.Shared) TeamOptions();
        var more = Stack();
        var paths = Stack();
        var root = PathRow("Папка данных на этом ПК", _p.Root, Pick.Directory, value =>
        {
            _p.Root = value;
            foreach (var (key, update) in _automatic)
                if (!_p.Overrides.ContainsKey(key)) update();
        }, root: true);
        var local = _p.Shared ? more : _body;
        local.Children.Add(root);
        local.Children.Add(Under(Hint("Личные настройки и история. Можно оставить как есть."), 6));
        foreach (var place in _p.Destinations())
        {
            if (_p.Shared && place == Place.Exchange) continue;
            paths.Children.Add(PathRow(place.Caption(), _p.Dir(place), Pick.Directory,
                path => _p.Overrides[place] = path, place));
        }
        paths.Children.Add(Under(Hint("Указатель на профиль"), 14));
        paths.Children.Add(CopyText(_pointer));
        var custom = Details("Изменить папки по отдельности", "CustomPaths", paths, _customPaths);
        custom.Expanded += (_, _) => _customPaths = true;
        custom.Collapsed += (_, _) => _customPaths = false;
        more.Children.Add(custom);
        more.Children.Add(Check("Журнал ошибок (до 256 КБ)", _p.ErrorLog, value =>
        {
            _p.ErrorLog = value;
            var offset = _scroll.VerticalOffset;
            ShowStep(2);
            _scroll.ScrollToVerticalOffset(offset);
        }));

        if (!_p.Demo)
        {
            var employee = Id(Field(_p.Employee, "Ваше имя"), "Employee");
            employee.TextChanged += (_, _) => _p.Employee = employee.Text.Trim();
            var pc = Id(Field(_p.PC, "Имя ПК"), "ComputerName");
            pc.TextChanged += (_, _) =>
            {
                _p.PC = pc.Text.Trim();
                int i = _p.Expected.FindIndex(e => e.Id == _p.Installation);
                if (i >= 0) _p.Expected[i] = new(_p.Installation, _p.PC);
            };
            var refresh = Field(_every, "Обновление в секундах");
            refresh.TextChanged += (_, _) => _every = refresh.Text;
            var timeout = Field(_timeout, "Потеря связи в секундах");
            timeout.TextChanged += (_, _) => _timeout = timeout.Text;
            var col1 = Stack(Txt("Ваше имя", 14, "Ink", true), Under(employee, 6));
            var col2 = Stack(Txt("Имя ПК", 14, "Ink", true), Under(pc, 6)); col2.Margin = Gap(14);
            var col3 = Stack(Hint("Обновление, с"), Under(refresh, 5));
            var col4 = Stack(Hint("Нет связи, с"), Under(timeout, 5)); col4.Margin = Gap(14);
            _body.Children.Add(Under(Columns((col1, 1), (col2, 1)), 18));
            more.Children.Add(Under(Columns((col3, 1), (col4, 1)), 16));
            more.Children.Add(Under(Pair(CopyText(_p.Installation.ToString(), "ID установки"),
                Small("Ожидаемые ПК…", () =>
                {
                    var w = new ComputersWindow(this, _p, []);
                    if (w.ShowDialog() == true) _p.Expected = w.Result;
                }))));
        }
        more.Children.Add(Check("Запускать монитор при входе в Windows", _startup ?? _startupOn, value => _startup = value));
        var options = Details("Дополнительно", "StorageOptions", more, _expandedStorage);
        options.Expanded += (_, e) =>
        {
            if (e.OriginalSource != options) return;
            _expandedStorage = true;
            Dispatcher.BeginInvoke(() => { if (options.IsExpanded && options.IsVisible) options.BringIntoView(); });
        };
        options.Collapsed += (_, e) => { if (e.OriginalSource == options) _expandedStorage = false; };
        _body.Children.Add(options);
    }

    void Review()
    {
        var summary = Stack();
        var paths = Stack();
        static void Line(StackPanel section, string name, string path)
        {
            var title = Txt(name, 14, "Muted", true);
            title.Width = 178;
            var value = CopyText(path, name);
            value.Foreground = ColorOf("Ink");
            section.Children.Add(Under(Columns((title, 0), (value, 1)), 9));
        }

        if (_p.Shared)
        {
            Line(summary, "Общая папка", _p.Dir(Place.Exchange));
            Line(summary, "Список аккаунтов", TeamChoice(_p.Team));
            Line(summary, "Коллеги увидят", $"{_p.Employee}  ·  {_p.PC}");
            if (_p.Team == TeamMode.Publish)
            {
                string count = MailCount > 0 ? $"Аккаунтов для команды — {MailCount}. " : "";
                summary.Children.Add(Under(Txt(count + "В папке будут названия и коды аккаунтов. По умолчанию название — часть почты до @.", 14, "Amber")));
            }
        }
        else
        {
            Line(summary, "Режим", _p.Mode.Caption());
            Line(summary, "Папка данных", _p.Root);
        }
        if (!_p.Demo)
        {
            summary.Children.Add(Under(Txt("Чтение на этом ПК", 15, "Ink", true), 18));
            Line(summary, "D5 Render", _p.Render);
            foreach (var path in _p.Logs) Line(summary, "Журналы Render", path);
            if (_p.Launcher != "") Line(summary, "D5 Launcher", _p.Launcher);
            if (_p.LauncherLogs != "") Line(summary, "Журналы Launcher", _p.LauncherLogs);
            if (_p.CatalogLocked) Line(summary, "Справочник", _p.ReadOnlyCatalog);
        }
        _body.Children.Add(summary);
        foreach (var place in _p.Destinations())
        {
            if (_p.Shared && place == Place.Exchange) continue;
            Line(paths, place.Caption(), place == Place.Profile ? _p.ConfigFile : place == Place.Catalog ? _p.AccountsFile :
                place == Place.State ? _p.StateFile : _p.Dir(place));
        }
        Line(paths, "Указатель", _pointer);
        if (!_p.Demo)
        {
            Line(paths, "ID установки", _p.Installation.ToString());
            paths.Children.Add(Under(Hint($"Ожидаемых ПК — {_p.Expected.Count}. Обновление каждые {_p.EverySeconds} с, потеря связи через {_p.TimeoutSeconds} с.")));
        }
        _body.Children.Add(Details("Куда сохраняются данные", "ReviewPaths", paths));
    }

    internal static string CreationSummary(Plan plan)
    {
        var p = plan.Profile;
        var lines = new List<string>();
        if (p.Shared && plan.Missing.Any(path => Paths.Same(path, p.Dir(Place.Exchange))))
            lines.Add("Общая папка для команды\n" + p.Dir(Place.Exchange));
        var local = plan.Missing.Where(path => !p.Shared || !Paths.Same(path, p.Dir(Place.Exchange))).ToList();
        if (local.Any(path => Paths.Inside(path, p.Root)))
            lines.Add("Настройки и данные на этом ПК\n" + p.Root);
        lines.AddRange(local.Where(path => !Paths.Inside(path, p.Root)));
        return string.Join("\n\n", lines);
    }

    async Task Next()
    {
        if (_busy) return;
        _notice.Text = "";
        try
        {
            if (_moved) { NewId(); return; }
            if (_page == 0 && CanReuseSources)
            {
                _status = "";
                ShowStep(2);
                return;
            }
            if (_page == 1 && !_p.Demo)
            {
                if (string.IsNullOrWhiteSpace(_p.Render) || _p.Logs.All(string.IsNullOrWhiteSpace))
                    throw new InputException("Укажите EXE редактора и источник журналов Render. Без D5 выберите «Демо» на шаге 1.");
                _p.Logs = _p.Logs.Where(x => !string.IsNullOrWhiteSpace(x)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            }
            if (_page == 2)
            {
                if (_p.Shared && string.IsNullOrWhiteSpace(_p.Dir(Place.Exchange)))
                    throw new InputException("Выберите общую папку через «Обзор» или вставьте путь.");
                if (!int.TryParse(_every, out int every) || !int.TryParse(_timeout, out int timeout))
                    throw new InputException("Укажите интервалы в целых секундах.");
                _p.EverySeconds = every; _p.TimeoutSeconds = timeout;
                _p.CheckStructure();
                var allowed = _p.Shared ? NetworkConsent(_p.Dir(Place.Exchange), Place.Exchange) : null;
                var validation = _p.Copy();
                _busy = true;
                _next.IsEnabled = _back.IsEnabled = _scroll.IsEnabled = false;
                await Task.Run(() => Paths.CheckLayout(validation, allowed));
                if (!IsVisible || _page != 2) return;
            }
            if (_page < 3) { _status = ""; ShowStep(_page + 1); return; }
            var approved = _p.Shared ? NetworkConsent(_p.Dir(Place.Exchange), Place.Exchange) : null;
            _notice.Text = "Проверяем выбранные пути…";
            _busy = true;
            _next.IsEnabled = _back.IsEnabled = false;
            var draft = _p.Copy();
            var initial = InitialCatalog;
            var plan = await Task.Run(() => SettingsStore.Prepare(draft, _pointer, approved, _editing, initial));
            if (!IsVisible || _page != 3) return;
            if (plan.Missing.Count != 0 && !Confirm(this, "Создать папки D5 Monitor?",
                CreationSummary(plan), "Создать")) { _notice.Text = "Изменения не применены."; return; }
            if (!plan.WriteCatalog && !draft.CatalogLocked && initial != null &&
                !plan.Catalog.Accounts.SequenceEqual(initial.Accounts) && !Confirm(this, "Использовать существующий список?",
                    "В этой папке уже есть справочник. Сохранённые записи останутся без изменений.\n" + draft.AccountsFile, "Использовать"))
                return;
            _saving = true;
            _notice.Text = "Сохраняем настройки…";
            await _commit(plan, true, _startup == _startupOn ? null : _startup);
            _busy = _saving = false;
            DialogResult = true;
        }
        catch (Exception e)
        {
            if (!IsVisible) return;
            _notice.Text = Paths.Error(e);
            if (_page == 3 && e is InputException && e.Message.Contains("уже есть профиль") &&
                Confirm(this, "Открыть существующий профиль?", e.Message, "Открыть"))
            {
                _busy = false;
                await OpenProfile(_p.ConfigFile);
            }
        }
        finally { _busy = _saving = false; _next.IsEnabled = _back.IsEnabled = _scroll.IsEnabled = true; }
    }
}
