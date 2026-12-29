namespace D5Monitor;

internal sealed class DirectoryWindow : ThemedWindow
{
    readonly List<Account> _items;
    readonly bool _locked;
    readonly ListBox _list = new();
    readonly TextBox _name = Field("", "Название аккаунта");
    readonly TextBox _key = Field("", "Общий ключ");
    readonly TextBox _id = Field("", "Подтверждённый D5 ID");
    readonly TextBlock _notice = Txt("", 13, "Amber");
    readonly CheckBox _enabled;
    readonly Button _apply;
    bool _changing;
    int _index = -1;
    string _newKey = "";
    public AccountList Result => new(1, [.. _items]);
    public DirectoryWindow(Window owner, AccountList current, IEnumerable<string> unbound, bool readOnly)
        : base("Справочник", 780, 590)
    {
        Owner = owner;
        _items = [.. current.Accounts];
        _locked = readOnly;
        _name.MaxLength = 64;
        _key.MaxLength = 40;
        _id.MaxLength = 128;
        _enabled = Check("Включён", true, _ => {});
        _apply = Btn("Добавить", Apply);
        var editor = Stack(Txt("Название", 13, "Muted"), Under(_name, 5),
            Under(Hint("Ключ для обмена")), Under(_key, 5),
            Under(Hint("Подтверждённый D5 ID")), Under(_id, 5), _enabled);
        var ids = new WrapPanel();
        foreach (var id in unbound.Distinct())
        {
            var button = Small("Привязать " + Names.Mask(id), () => { _id.Text = id; _id.Focus(); });
            button.Margin = new(0, 0, 6, 5);
            ids.Children.Add(button);
        }
        if (ids.Children.Count > 0 && !_locked) editor.Children.Add(Under(ids));
        editor.Children.Add(Under(Row(_apply, Btn("Новая запись", () => SwitchTo(-1), "Quiet"))));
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
        var footer = Pair(Hint(_locked ? "Только чтение" :
            "На всех ПК используйте одинаковые ключи."), Row(Btn("Отмена", Close, "Quiet"), save));
        var heading = Stack(Txt("Аккаунты", 20, "Ink", true));
        Content = new Border { Padding = new(22), Child = Layout(heading, Under(Columns((_list, 1), (Scroll(editor), 1.25)), 18), Under(footer, 16)) };
        Refresh(); Edit(_locked && _items.Count > 0 ? 0 : -1);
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
        foreach (var a in _items)
            _list.Items.Add(Stack(Txt(a.Name, 14, a.Enabled ? "Ink" : "Muted", true),
                Under(Hint(a.Key + "  ·  " + (a.Enabled ? a.D5Id == "" ? "Нет привязки" : Names.Mask(a.D5Id) : "Отключён")), 4)));
        _changing = false;
    }
    void Edit(int index)
    {
        _changing = true;
        _index = index;
        _list.SelectedIndex = index;
        if (index < 0)
        {
            var keys = _items.Select(item => item.Key).ToHashSet(StringComparer.Ordinal);
            int number = 1;
            while (keys.Contains($"render-{number:00}")) number++;
            _newKey = $"render-{number:00}";
        }
        var a = index >= 0 ? _items[index] : new Account(_newKey, "", "");
        _name.Text = a.Name;
        _key.Text = a.Key;
        _id.Text = a.D5Id;
        _enabled.IsChecked = a.Enabled;
        _apply.Content = index >= 0 ? "Применить" : "Добавить";
        _notice.Text = "";
        _changing = false;
    }
    void Apply() { if (ApplyChanges()) Edit(-1); }
    bool ApplyChanges()
    {
        try
        {
            Account a = new(_key.Text.Trim(), _name.Text.Trim(), _id.Text.Trim(), _enabled.IsChecked == true);
            if (!Names.Key(a.Key)) throw new InputException("Ключ должен начинаться с латинской буквы. Используйте строчные a–z, цифры, дефис и подчёркивание.");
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
