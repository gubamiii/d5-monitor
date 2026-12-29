namespace D5Monitor;

internal sealed class DirectoryWindow : ThemedWindow
{
    readonly List<Account> _items;
    readonly bool _locked;
    readonly IReadOnlyList<Detection> _live;
    readonly IReadOnlySet<string>? _seen;
    readonly Profile? _profile;
    readonly Button _export;
    readonly Button _merge;
    readonly Button _remove;
    readonly ListBox _list = new();
    readonly TextBox _name = Field("", "Название аккаунта");
    readonly TextBox _key = Field("", "Общий ключ");
    readonly TextBox _id = Field("", "Подтверждённый D5 ID");
    readonly TextBlock _notice = Txt("", 13, "Amber");
    readonly TextBlock _title = Txt("Аккаунты", 20, "Ink", true);
    readonly TextBlock _keyTitle = Hint("Код для команды");
    readonly TextBlock _idTitle = Hint("D5 ID");
    readonly CheckBox _enabled;
    readonly Button _apply;
    bool _changing;
    int _index = -1;
    string _newKey = "";
    public AccountList Result => new(1, [.. _items]);
    public DirectoryWindow(Window owner, AccountList current, IEnumerable<string> unbound, bool readOnly,
        IReadOnlyList<Detection>? live = null, IReadOnlySet<string>? seen = null, Profile? profile = null, bool fromFolder = false)
        : base("Справочник", 780, 590)
    {
        Owner = owner;
        _items = [.. current.Accounts];
        _locked = readOnly || fromFolder;
        _live = live ?? [];
        _seen = seen;
        _profile = profile;
        _name.MaxLength = 64;
        _key.MaxLength = 40;
        _keyTitle.ToolTip = "На разных ПК один аккаунт должен иметь один код. При импорте он создаётся по адресу.";
        _id.MaxLength = 128;
        _enabled = Check("Включён", true, _ => {});
        _apply = Btn("Добавить", Apply);
        var editor = Stack(Hint("Название"), Under(_name, 5),
            Under(_idTitle), Under(_id, 5),
            Under(_keyTitle), Under(_key, 5), _enabled);
        var ids = new WrapPanel();
        foreach (var id in unbound.Distinct())
        {
            var button = Small("Привязать " + Names.Mask(id), () => { _id.Text = id; _id.Focus(); });
            button.Margin = new(0, 0, 6, 5);
            ids.Children.Add(button);
        }
        if (ids.Children.Count > 0 && !_locked) editor.Children.Add(Under(ids));
        _remove = Id(Btn("Убрать", RemovePending, "Quiet"), "RemovePending");
        _remove.ToolTip = "Убрать ошибочно введённый адрес до первого подтверждённого входа";
        var actions = new WrapPanel();
        actions.Children.Add(_apply);
        actions.Children.Add(Btn("Новая запись", () => SwitchTo(-1), "Quiet"));
        actions.Children.Add(_remove);
        editor.Children.Add(Under(actions));
        _merge = Id(Btn("Объединить по ID…", Merge), "MergeAccounts");
        _merge.HorizontalAlignment = HorizontalAlignment.Left;
        editor.Children.Add(Under(_merge));
        editor.Children.Add(Under(_notice));
        editor.Margin = new(18, 0, 0, 0);
        editor.IsEnabled = !_locked;
        _list.SelectionChanged += (_, _) =>
        {
            if (!_changing && _list.SelectedIndex >= 0) SwitchTo(_list.SelectedIndex);
        };
        var save = Id(Btn(_locked ? "Закрыть" : "Сохранить список", () =>
        {
            if (!_locked && Dirty() && !ApplyChanges()) return;
            DialogResult = !_locked;
        }, "Primary"), "SaveAccounts");
        _export = Id(Btn(_profile?.Team == TeamMode.Publish ? "Сохранить копию…" : "Список для команды…",
            Export, "Quiet"), "ExportTeam");
        _export.ToolTip = "Сохранить названия и коды из импорта без адресов и D5 ID";
        var footer = Pair(_locked ? Hint(fromFolder ? "Из общей папки · только чтение" : "Только чтение") : Row(_export),
            _locked ? Row(save) : Row(Btn("Отмена", Close, "Quiet"), save));
        var import = Id(Btn("Добавить по почте…", Import), "ImportEmails");
        import.Visibility = _locked ? Visibility.Collapsed : Visibility.Visible;
        var heading = Pair(_title, import);
        if (fromFolder)
        {
            MinWidth = Math.Min(440, Width);
            Width = Math.Min(560, Width);
        }
        FrameworkElement body = fromFolder ? _list : Columns((_list, 1), (Scroll(editor), 1.25));
        Content = new Border { Padding = new(22), Child = Layout(heading, Under(body, 18), Under(footer, 16)) };
        Refresh();
        int selected = _items.Count > 0 && (_locked || ids.Children.Count == 0) ? 0 : -1;
        if (MailCatalog.FindMerge(_live, _items) is { } pair) selected = _items.IndexOf(pair.Pending);
        Edit(selected);
    }

    bool Pending(Account a) => !_locked && MailCatalog.IsMailKey(a.Key) && a.D5Id == "" &&
        _seen?.Contains(a.Key) != true && !_live.Any(d => d.MailKey == a.Key);

    void RemovePending()
    {
        if (_index < 0 || !Pending(_items[_index])) return;
        _items.RemoveAt(_index);
        Refresh();
        Edit(Math.Min(_index, _items.Count - 1));
    }

    bool StageBeforeAction()
    {
        if (_locked) return false;
        if (!Dirty()) return true;
        int target = _index < 0 ? _items.Count : _index;
        if (!ApplyChanges()) return false;
        Edit(target);
        return true;
    }

    void Merge()
    {
        if (!StageBeforeAction()) return;
        if (MailCatalog.FindMerge(_live, _items) is not { } pair) return;
        var (manual, pending) = pair;
        if (!Confirm(this, "Объединить записи?",
            $"D5 подтвердил один аккаунт для «{manual.Name}» и «{pending.Name}».\n\n" +
            $"Останутся название «{manual.Name}», {Names.Mask(manual.D5Id)} и общий код из импорта. " +
            "Изменение вступит в силу после сохранения списка.", "Объединить")) return;
        _items.Remove(pending);
        int index = _items.IndexOf(manual);
        _items[index] = manual with { Key = pending.Key };
        Refresh();
        Edit(index);
    }

    async void Export()
    {
        if (_profile == null || !StageBeforeAction()) return;
        var copy = Result;
        var count = copy.Accounts.Count(a => MailCatalog.IsMailKey(a.Key));
        if (count < copy.Accounts.Count && !Confirm(this, "Сохранить импортированные аккаунты?",
            $"В файл попадут {count} из {copy.Accounts.Count} записей. Аккаунтам, созданным вручную, сначала нужна привязка по почте.",
            "Продолжить")) return;
        var path = Picker.Select(this, _profile, _profile.Dir(Place.Export), Pick.Team);
        if (path == null) return;
        try
        {
            _export.IsEnabled = false;
            await Task.Run(() => MailCatalog.Export(_profile, copy, path));
            if (IsVisible) Alert(this, path + "\n\nНа другом ПК выберите локальную копию в «Настройки → Источники → Готовый список…».",
                "Список сохранён");
        }
        catch (Exception ex) { if (IsVisible) Alert(this, Paths.Error(ex)); }
        finally { _export.IsEnabled = true; }
    }

    void Import()
    {
        if (!StageBeforeAction()) return;
        var dialog = new MailImportWindow(this, Result, _live);
        if (dialog.ShowDialog() != true || dialog.Result == null) return;
        var old = _items.Select(a => a.Key).ToHashSet(StringComparer.Ordinal);
        _items.Clear();
        _items.AddRange(dialog.Result.Accounts);
        Refresh();
        int first = _items.FindIndex(item => !old.Contains(item.Key));
        Edit(first >= 0 ? first : _items.FindIndex(item => MailCatalog.IsMailKey(item.Key)));
    }
    void SwitchTo(int index)
    {
        // Stage a valid edit locally before navigating. Invalid entries stay editable.
        // The only disk write remains the explicit Save action.
        if (!_locked && Dirty() && !ApplyChanges())
        {
            _changing = true;
            _list.SelectedIndex = _index;
            _changing = false;
            return;
        }
        Edit(index);
    }
    bool Dirty() => _index < 0 ? _name.Text != "" || _id.Text != "" || _key.Text != _newKey || _enabled.IsChecked != true :
        _items[_index] != new Account(_key.Text.Trim(), _name.Text.Trim(), _id.Text.Trim(), _enabled.IsChecked == true);
    void Refresh()
    {
        _changing = true;
        _list.Items.Clear();
        _title.Text = _items.Count == 0 ? "Аккаунты" : $"Аккаунты · {_items.Count}";
        _export.Visibility = !_locked && _profile != null && _items.Exists(a => MailCatalog.IsMailKey(a.Key))
            ? Visibility.Visible : Visibility.Collapsed;
        _merge.Visibility = !_locked && MailCatalog.FindMerge(_live, _items) != null ? Visibility.Visible : Visibility.Collapsed;
        foreach (var a in _items)
        {
            bool mail = MailCatalog.IsMailKey(a.Key);
            string status = !a.Enabled ? "Отключён" : a.D5Id != "" ? Names.Mask(a.D5Id) :
                mail ? _seen?.Contains(a.Key) == true ? "Вход подтверждён" : "Ожидает входа" : "Нет привязки";
            _list.Items.Add(Stack(Txt(a.Name, 14, a.Enabled ? "Ink" : "Muted", true),
                Under(Hint((mail ? "По почте" : a.Key) + "  ·  " + status), 4)));
        }
        _changing = false;
    }
    void Edit(int index)
    {
        _changing = true;
        _index = index;
        _list.SelectedIndex = index;
        if (index >= 0) _list.ScrollIntoView(_list.Items[index]);
        if (index < 0)
        {
            var keys = _items.Select(item => item.Key).ToHashSet(StringComparer.Ordinal);
            int number = 1;
            while (keys.Contains($"render-{number:00}")) number++;
            _newKey = $"render-{number:00}";
        }
        var a = index >= 0 ? _items[index] : new Account(_newKey, "", "");
        bool mail = MailCatalog.IsMailKey(a.Key);
        _name.Text = a.Name;
        _key.Text = a.Key;
        _key.IsReadOnly = mail;
        _key.Visibility = _keyTitle.Visibility = mail ? Visibility.Collapsed : Visibility.Visible;
        _id.Text = a.D5Id;
        _idTitle.Text = mail && a.D5Id == "" ? "D5 ID определится при входе на этом ПК" : "D5 ID";
        _enabled.IsChecked = a.Enabled;
        _apply.Content = index >= 0 ? "Применить" : "Добавить";
        _remove.Visibility = Pending(a) ? Visibility.Visible : Visibility.Collapsed;
        _notice.Text = _merge.Visibility == Visibility.Visible && MailCatalog.FindMerge(_live, _items) is { } pair &&
            (a == pair.Pending || a == pair.Manual) ? "Этот аккаунт уже добавлен вручную." : "";
        _changing = false;
    }
    void Apply() { if (ApplyChanges()) Edit(-1); }
    bool ApplyChanges()
    {
        try
        {
            Account a = new(_key.Text.Trim(), _name.Text.Trim(), _id.Text.Trim(), _enabled.IsChecked == true);
            if (!Names.Key(a.Key)) throw new InputException("Начните код с латинской буквы. Допускаются строчные a–z, цифры, дефис и подчёркивание.");
            if (MailCatalog.IsMailKey(a.Key) && (_index < 0 || _items[_index].Key != a.Key))
                throw new InputException("Этот код создаётся при импорте адресов.");
            var next = Result;
            if (_index < 0) next.Accounts.Add(a); else next.Accounts[_index] = a;
            next.Check();
            _items.Clear(); _items.AddRange(next.Accounts);
            Refresh(); return true;
        }
        catch (Exception e) { _notice.Text = Paths.Error(e); return false; }
    }
}

internal sealed class ComputersWindow : ThemedWindow
{
    readonly StackPanel _rows = Stack();
    readonly TextBox _guid = Field("", "ID установки");
    readonly TextBox _label = Field("", "Имя ПК");
    readonly TextBlock _notice = Txt("", 13, "Amber");
    readonly Profile _p;
    readonly IReadOnlyList<NodeView> _nodes;
    public List<Computer> Result { get; }
    public ComputersWindow(Window owner, Profile p, IReadOnlyList<NodeView> nodes)
        : base("Ожидаемые компьютеры", 748, 520)
    {
        Owner = owner; _p = p; _nodes = nodes;
        Result = [.. p.Expected];
        var heading = Stack(Txt("Ожидаемые компьютеры", 21, "Ink", true),
            Under(Hint("Для статуса «Свободен» нужны ответы всех ПК."), 5));
        if (p.Shared)
            heading.Children.Add(Under(Stack(Hint("ID этой установки"), CopyText(p.Installation.ToString()))));
        var manual = Stack(Under(Hint("ID установки и имя ПК")),
            Under(Columns((_guid, 1.7), (new Border { Child = _label, Margin = Gap() }, 1),
                (new Border { Child = Small("Добавить", () =>
                {
                    if (!Guid.TryParse(_guid.Text, out var id) || id == Guid.Empty || !Names.Label(_label.Text.Trim()))
                    { _notice.Text = "Проверьте ID и имя компьютера."; return; }
                    Add(new(id, _label.Text.Trim()));
                }), Margin = Gap() }, 0)), 6));
        manual.Visibility = p.Shared ? Visibility.Visible : Visibility.Collapsed;
        var nav = Pair(Row(Btn("Добавить этот ПК", () => Add(new(p.Installation, p.PC)))), Row(Btn("Отмена", Close, "Quiet"),
            Btn("Сохранить", () => DialogResult = true, "Primary")));
        Content = new Border { Padding = new(22), Child = Layout(heading, Under(Scroll(_rows)),
            Stack(manual, Under(_notice, 5), Under(nav))) };
        Refresh();
    }
    void Add(Computer c)
    {
        if (Result.Any(n => n.Id == c.Id)) { _notice.Text = "Этот ПК уже в списке."; return; }
        if (Result.Count >= 256) { _notice.Text = "В списке уже 256 компьютеров."; return; }
        _notice.Text = ""; Result.Add(c); _guid.Clear(); _label.Clear(); Refresh();
    }
    void Refresh()
    {
        _rows.Children.Clear();
        foreach (var c in Result)
        {
            var info = Stack(Txt(c.Name + (c.Id == _p.Installation ? " (этот ПК)" : ""), 14, "Ink", true), CopyText(c.Id.ToString()));
            _rows.Children.Add(Under(Pair(info, Small("Исключить", () => { Result.Remove(c); Refresh(); })), 9));
        }
        if (Result.Count == 0) _rows.Children.Add(Under(Txt("Список пуст. Охват неполный.", 14, "Amber")));
        if (!_p.Shared) return;
        foreach (var n in _nodes.Where(n => n.Last != null && Result.All(c => c.Id != n.Node.Installation)).DistinctBy(n => n.Node.Installation))
            _rows.Children.Add(Under(Pair(Stack(Txt(n.Last!.PC + " (из папки обмена)", 14, "Blue"),
                CopyText(n.Node.Installation.ToString())), Small("Добавить", () => Add(new(n.Node.Installation, n.Last.PC))))));
    }
}
