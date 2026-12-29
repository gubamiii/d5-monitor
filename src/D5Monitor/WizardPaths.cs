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
            $"{path}\n\nWindows обратится к этому адресу с вашей учётной записью. Здесь хранятся статусы, имена сотрудников и ПК. Монитор может получить список команды или опубликовать названия и коды аккаунтов. Выбирайте только доверенную папку.", "Разрешить"))
            throw new InputException("Доступ к сети не подтверждён.");
        return _approved = approval;
    }

    StackPanel PathRow(string caption, string initial, Pick kind, Action<string> changed,
        Place? place = null, bool root = false, Action? remove = null)
    {
        var box = Field(initial, caption);
        if (root) Id(box, "DataRoot");
        if (place == Place.Exchange) Id(box, "ExchangePath");
        var result = Txt("", 12.5, "Muted");
        var actions = new List<FrameworkElement>();
        bool folder = kind == Pick.Directory;
        var label = Txt(caption, 14, "Ink", true);
        bool syncing = false;
        box.TextChanged += (_, _) =>
        {
            if (!syncing) changed(box.Text.Trim());
            result.Text = "";
            if (place == Place.Exchange && box.Text != _approved?.Root) _approved = null;
        };
        var browse = Small(root ? "Выбрать папку данных" : "Обзор…", () =>
        {
            try
            {
                var net = box.Text.Length > 0 ? NetworkConsent(box.Text, place) : null;
                var next = Picker.Select(this, _p, box.Text.Trim(), kind, net);
                if (next != null)
                {
                    box.Text = next;
                    box.CaretIndex = next.Length;
                }
            }
            catch (Exception e)
            {
                result.Text = Paths.Error(e);
                result.Foreground = ColorOf("Amber");
                var next = Picker.Select(this, _p, "", kind);
                if (next != null) box.Text = next;
            }
        });
        actions.Add(browse);
        if (folder || kind == Pick.LogOrFolder)
            actions.Add(Small("Открыть", async () =>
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
            }));
        var test = Small("Проверить");
        test.Click += async (_, _) =>
        {
            string path = box.Text.Trim();
            test.IsEnabled = false;
            result.Text = "Проверка…"; result.Foreground = ColorOf("Muted");
            try
            {
                var net = NetworkConsent(path, place);
                var p = _p.Copy();
                if (folder)
                {
                    bool exists = await Task.Run(() => Directory.Exists(Paths.Destination(p, path, net)));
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
                result.Foreground = ColorOf("Mint");
                result.Text = folder ? "Запись доступна. Временный файл удалён." :
                    kind == Pick.LogOrFolder ? "Чтение доступно. Содержимое не анализировалось." : "Чтение доступно.";
            }
            catch (Exception e) { result.Text = Paths.Error(e); result.Foreground = ColorOf("Amber"); }
            finally { test.IsEnabled = true; }
        };
        actions.Add(test);
        if (place is Place k)
        {
            _fields[k] = box;
            void Recalculate()
            {
                syncing = true;
                box.Text = _p.Dir(k);
                syncing = false;
            }
            _automatic[k] = Recalculate;
            var auto = Small("Авто", () => { _p.Overrides.Remove(k); Recalculate(); });
            auto.ToolTip = "Вернуть путь внутри корневой папки";
            actions.Add(auto);
        }
        if (remove != null) actions.Add(Small("×", remove));
        return Under(Stack(label, Under(Pair(box, Row(actions.ToArray()), 7), 5), result), 13);
    }
    void TeamOptions()
    {
        var modes = new Dictionary<TeamMode, Button>();
        var caption = Hint("");
        void Selection()
        {
            foreach (var (mode, b) in modes)
            {
                b.Background = ColorOf(_p.Team == mode ? "MintDark" : "Panel");
                b.Foreground = ColorOf(_p.Team == mode ? "Mint" : "Ink");
                b.BorderBrush = ColorOf(_p.Team == mode ? "Mint" : "Edge");
            }
            caption.Text = _p.Team switch
            {
                TeamMode.Publish when InitialCatalog?.Accounts.Count > 0 =>
                    $"К публикации — {InitialCatalog.Accounts.Count(a => MailCatalog.IsMailKey(a.Key))}. Коллеги увидят названия и коды.",
                TeamMode.Publish => "Добавленные по почте аккаунты появятся у всей команды.",
                TeamMode.Personal => "В папку передаются только статусы.",
                _ => "Список появится автоматически. Локальные записи сохранятся отдельно."
            };
        }
        Button Option(TeamMode mode, string text)
        {
            var b = Id(Btn(text, () => { _p.Team = mode; Selection(); }), "Team" + mode);
            b.Padding = new(10, 5, 10, 5);
            b.FontSize = 14;
            if (mode == TeamMode.Publish && _p.CatalogLocked)
            {
                b.IsEnabled = false;
                b.ToolTip = "На шаге «Источники» отключите готовый список для чтения.";
                ToolTipService.SetShowOnDisabled(b, true);
            }
            modes.Add(mode, b);
            return b;
        }
        var folder = PathRow("Общая папка", _p.Dir(Place.Exchange), Pick.Directory,
            path => _p.Overrides[Place.Exchange] = path, Place.Exchange);
        var path = _fields[Place.Exchange];
        path.TextChanged += (_, _) =>
        {
            // Moving a publisher must never silently expose the list to another share.
            if (_p.Team == TeamMode.Publish && _previousPublication != null &&
                !Paths.Same(_previousPublication, path.Text))
            {
                _p.Team = TeamMode.Auto;
                Selection();
            }
        };
        _body.Children.Add(folder);
        var choices = Row(Option(TeamMode.Auto, "Из общей папки"),
            Option(TeamMode.Publish, "Вести на этом ПК"), Option(TeamMode.Personal, "Только свой"));
        _body.Children.Add(Under(Txt("Список аккаунтов", 14, "Ink", true), 8));
        _body.Children.Add(Under(choices, 7));
        _body.Children.Add(Under(caption, 7));
        Selection();
    }

    void Destinations()
    {
        var details = Stack();
        var list = Stack();
        void Summary()
        {
            list.Children.Clear();
            foreach (var key in _p.Destinations())
            {
                if (_p.Shared && key == Place.Exchange) continue;
                string path = key == Place.Profile ? _p.ConfigFile : key == Place.Catalog ? _p.AccountsFile :
                    key == Place.State ? _p.StateFile : _p.Dir(key);
                var name = Txt(key.Caption(), 13, "Muted", true);
                name.Width = 175;
                list.Children.Add(Under(Columns((name, 0), (CopyText(path), 1)), 7));
            }
        }
        var root = PathRow("Папка данных", _p.Root, Pick.Directory, value =>
        {
            _p.Root = value;
            foreach (var (key, update) in _automatic)
                if (!_p.Overrides.ContainsKey(key)) update();
            Summary();
        }, root: true);
        if (_p.Shared) TeamOptions();
        _body.Children.Add(root);
        _body.Children.Add(Check("Журнал ошибок (до 256 КБ)", _p.ErrorLog, value =>
        {
            _p.ErrorLog = value; ShowStep(2);
        }));
        _body.Children.Add(Check("Настроить отдельно", _advanced, value =>
        {
            _advanced = value;
            details.Visibility = value ? Visibility.Visible : Visibility.Collapsed;
            list.Visibility = !value ? Visibility.Visible : Visibility.Collapsed;
        }));
        foreach (var place in _p.Destinations())
        {
            if (_p.Shared && place == Place.Exchange) continue;
            details.Children.Add(PathRow(place.Caption(),
                _p.Dir(place), Pick.Directory, path =>
                {
                    _p.Overrides[place] = path;
                    Summary();
                }, place));
        }
        details.Visibility = _advanced ? Visibility.Visible : Visibility.Collapsed;
        list.Visibility = _advanced ? Visibility.Collapsed : Visibility.Visible;
        Summary();
        _body.Children.Add(details);
        _body.Children.Add(Under(list, 10));
        _body.Children.Add(Under(Hint("Указатель на профиль"), 14));
        _body.Children.Add(CopyText(_pointer));
        if (!_p.Demo)
        {
            _body.Children.Add(Under(Txt("Параметры наблюдения", 16, "Ink", true), 18));
            var employee = Field(_p.Employee, "Сотрудник");
            employee.TextChanged += (_, _) => _p.Employee = employee.Text.Trim();
            var pc = Field(_p.PC, "Имя ПК");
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
            var col1 = Stack(Hint("Сотрудник"), Under(employee, 5));
            var col2 = Stack(Hint("Имя ПК"), Under(pc, 5)); col2.Margin = Gap();
            var col3 = Stack(Hint("Обновление, с"), Under(refresh, 5)); col3.Margin = Gap();
            var col4 = Stack(Hint("Нет связи, с"), Under(timeout, 5)); col4.Margin = Gap();
            _body.Children.Add(Under(Columns((col1, 1.5), (col2, 1.4), (col3, 1), (col4, 1))));
            _body.Children.Add(Under(Pair(CopyText(_p.Installation.ToString(), "ID установки"),
                Small("Ожидаемые ПК…", () =>
                {
                    var w = new ComputersWindow(this, _p, []);
                    if (w.ShowDialog() == true) _p.Expected = w.Result;
                }))));
        }
        _body.Children.Add(Check("Запускать монитор при входе в Windows", _startup ?? _startupOn, value => _startup = value));
        _body.Children.Add(Under(Hint("При выключенном мониторе запуск D5 можно пропустить."), 5));
    }

    void Review()
    {
        _body.Children.Add(Under(Txt(_p.Mode.Caption() + (_p.Demo ? "" : $" — {_p.Employee}, {_p.PC}"), 16, "Mint", true)));
        void Line(string name, string path)
        {
            var title = Txt(name, 13, "Muted", true); title.Width = 174;
            _body.Children.Add(Under(Columns((title, 0), (CopyText(path), 1)), 6));
        }
        if (!_p.Demo)
        {
            _body.Children.Add(Under(Txt("Чтение", 15, "Ink", true)));
            Line("D5 Render", _p.Render);
            if (_p.Launcher != "") Line("D5 Launcher", _p.Launcher);
            foreach (var path in _p.Logs) Line("Журналы Render", path);
            if (_p.LauncherLogs != "") Line("Журналы Launcher", _p.LauncherLogs);
            if (_p.CatalogLocked) Line("Справочник", _p.ReadOnlyCatalog);
        }
        _body.Children.Add(Under(Txt("Запись", 15, "Ink", true)));
        foreach (var place in _p.Destinations())
        {
            Line(place.Caption(), place == Place.Profile ? _p.ConfigFile : place == Place.Catalog ? _p.AccountsFile :
                place == Place.State ? _p.StateFile : _p.Dir(place));
        }
        Line("Указатель", _pointer);
        if (!_p.Demo)
        {
            Line("ID установки", _p.Installation.ToString());
            _body.Children.Add(Under(Hint($"Ожидаемых ПК — {_p.Expected.Count}. Обновление каждые {_p.EverySeconds} с, потеря связи через {_p.TimeoutSeconds} с.")));
        }
        if (_p.Shared)
            _body.Children.Add(Under(Txt(_p.Team switch
            {
                TeamMode.Publish => "В папку попадут названия и коды аккаунтов. По умолчанию в названии видна часть адреса до @.",
                TeamMode.Personal => "Обмен только статусами. Список остаётся на этом ПК.",
                _ => "Список команды загрузится из общей папки автоматически."
            }, 14, _p.Team == TeamMode.Publish ? "Amber" : "Muted")));
        _body.Children.Add(Under(Hint("При сохранении проверим запись временным файлом.")));
    }

    async Task Next()
    {
        if (_busy) return;
        _notice.Text = "";
        try
        {
            if (_moved) { NewId(); return; }
            if (_page == 1 && !_p.Demo)
            {
                if (string.IsNullOrWhiteSpace(_p.Render) || _p.Logs.All(string.IsNullOrWhiteSpace))
                    throw new InputException("Укажите EXE редактора и источник журналов Render. Без D5 выберите «Демо» на шаге 1.");
                _p.Logs = _p.Logs.Where(x => !string.IsNullOrWhiteSpace(x)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            }
            if (_page == 2)
            {
                if (!int.TryParse(_every, out int every) || !int.TryParse(_timeout, out int timeout))
                    throw new InputException("Укажите интервалы в целых секундах.");
                _p.EverySeconds = every; _p.TimeoutSeconds = timeout;
                _p.CheckStructure();
                var allowed = _p.Shared ? NetworkConsent(_p.Dir(Place.Exchange), Place.Exchange) : null;
                var validation = _p.Copy();
                _next.IsEnabled = _back.IsEnabled = _scroll.IsEnabled = false;
                await Task.Run(() => Paths.CheckLayout(validation, allowed));
                if (!IsVisible || _page != 2) return;
            }
            if (_page < 3) { _status = ""; ShowStep(_page + 1); return; }
            var approved = _p.Shared ? NetworkConsent(_p.Dir(Place.Exchange), Place.Exchange) : null;
            _notice.Text = "Проверяем выбранные пути…";
            _next.IsEnabled = _back.IsEnabled = false;
            var draft = _p.Copy();
            var initial = InitialCatalog;
            var plan = await Task.Run(() => SettingsStore.Prepare(draft, _pointer, approved, _editing, initial));
            if (!IsVisible || _page != 3) return;
            if (plan.Missing.Count != 0 && !Confirm(this, "Создать недостающие папки?",
                string.Join("\n\n", plan.Missing), "Создать")) { _notice.Text = "Изменения не применены."; return; }
            if (!plan.WriteCatalog && !draft.CatalogLocked && initial != null &&
                !plan.Catalog.Accounts.SequenceEqual(initial.Accounts) && !Confirm(this, "Использовать существующий список?",
                    "В этой папке уже есть справочник. Сохранённые записи останутся без изменений.\n" + draft.AccountsFile, "Использовать"))
                return;
            _busy = true;
            _notice.Text = "Сохраняем настройки…";
            await _commit(plan, true, _startup == _startupOn ? null : _startup);
            _busy = false;
            DialogResult = true;
        }
        catch (Exception e)
        {
            _notice.Text = Paths.Error(e);
            if (_page == 3 && e is InputException && e.Message.Contains("уже есть профиль") &&
                Confirm(this, "Открыть существующий профиль?", e.Message, "Открыть"))
                await OpenProfile(_p.ConfigFile);
        }
        finally { _busy = false; _next.IsEnabled = _back.IsEnabled = _scroll.IsEnabled = true; }
    }
}
