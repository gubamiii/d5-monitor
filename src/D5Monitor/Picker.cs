using System.Diagnostics;

namespace D5Monitor;

internal enum Pick { Directory, Exe, LogOrFolder, Json, Save, Team }

internal sealed class Picker : ThemedWindow
{
    readonly Pick _kind;
    readonly Profile _profile;
    readonly TextBox _address;
    readonly TextBox _name;
    readonly ListBox _entries = new();
    readonly TextBlock _error = Txt("", 13, "Amber");
    readonly WrapPanel _drives = new();
    readonly Button _ok;
    string _folder = "";
    int _version;
    public string? Result { get; private set; }
    sealed record Entry(string FullPath, string Name, bool Folder)
    {
        public override string ToString() => Folder ? "[ Папка ]    " + Name : "                     " + Name;
    }
    Picker(Window owner, Profile p, string initial, Pick kind) :
        base(kind is Pick.Save or Pick.Team ? "Сохранить как…" : "Обзор", 720, 548)
    {
        Owner = owner;
        _profile = p;
        _kind = kind;
        _address = Field(initial, "Открыть папку");
        bool saving = kind is Pick.Save or Pick.Team;
        var prefix = kind == Pick.Team ? "D5Monitor-team-" : "D5Monitor-";
        _name = Field(prefix + DateTime.Now.ToString("yyyyMMdd-HHmmss", System.Globalization.CultureInfo.InvariantCulture) + ".json",
            kind == Pick.Team ? "Имя списка" : "Имя отчёта");
        var what = kind switch
        {
            Pick.Exe => "Файл программы  ·  EXE",
            Pick.Json => "Файл данных  ·  JSON",
            Pick.LogOrFolder => "Папка журналов или отдельный LOG",
            Pick.Save => "Сохранить как…",
            Pick.Team => "Список для команды",
            _ => "Выбор папки"
        };
        _ok = Btn(saving ? "Сохранить" : "Выбрать", async () => await Accept(), "Primary");
        var up = Small("Выше", async () =>
        {
            if (_folder.Length > 0 && Path.GetDirectoryName(_folder) is string parent) await Go(parent);
        });
        var address = Pair(_address, Row(up, Small("Перейти", async () => await Go(_address.Text))));
        _address.KeyDown += async (_, e) => { if (e.Key == Key.Enter) { e.Handled = true; await Go(_address.Text); } };
        _entries.MouseDoubleClick += async (_, _) => await Visit();
        _entries.KeyDown += async (_, e) => { if (e.Key == Key.Enter) { e.Handled = true; await Visit(); } };
        var actions = Row(Btn("Отмена", Close, "Quiet"), _ok);
        var foot = Stack(Under(_error, 6), Under(Pair(saving ? _name :
            Hint(kind == Pick.LogOrFolder || kind == Pick.Directory ? "Двойной щелчок открывает папку." : "Выберите файл из списка."), actions)));
        Content = new Border { Padding = new(22), Child = Layout(
            Stack(Txt(what, 20, "Ink", true), Under(_drives), Under(address, 8)), Under(_entries), foot) };
        Closed += (_, _) => _version++;
        Loaded += async (_, _) =>
        {
            string[] drives = await Task.Run(() => Paths.LocalDrives().ToArray());
            if (!IsVisible) return;
            foreach (string drive in drives)
                _drives.Children.Add(new Border { Margin = new(0, 0, 6, 2), Child = Small(drive, async () => await Go(drive)) });
            if (drives.Length == 0) { _error.Text = "Нет доступных локальных дисков."; return; }
            if (string.IsNullOrWhiteSpace(initial)) initial = drives[0];
            await Go(initial, true);
        };
    }
    async Task Visit()
    {
        if (_entries.SelectedItem is not Entry e) return;
        if (e.Folder) await Go(e.FullPath);
        else await Accept();
    }
    async Task Go(string path, bool closest = false)
    {
        var version = ++_version;
        _ok.IsEnabled = false;
        _error.Text = "Открываем папку…";
        _entries.ItemsSource = null;
        try
        {
            var result = await Task.Run(() =>
            {
                var dir = Paths.LocalOnly(path);
                if (closest)
                    while (!Directory.Exists(dir) && Path.GetDirectoryName(dir) is string parent)
                        dir = Paths.LocalOnly(parent);
                List<Entry> entries = [];
                foreach (var info in new DirectoryInfo(dir).EnumerateFileSystemInfos("*", new EnumerationOptions {
                    RecurseSubdirectories = false, IgnoreInaccessible = false,
                    AttributesToSkip = FileAttributes.ReparsePoint | FileAttributes.Offline | FileAttributes.System }))
                {
                    if (System.Threading.Volatile.Read(ref _version) != version) break;
                    bool folder = (info.Attributes & FileAttributes.Directory) != 0;
                    if (!folder && !Matches(info.Name)) continue;
                    entries.Add(new(info.FullName, info.Name, folder));
                    if (entries.Count == 5000) break;
                }
                return (dir, items: entries.OrderByDescending(x => x.Folder).ThenBy(x => x.Name, StringComparer.CurrentCultureIgnoreCase).ToList());
            });
            if (_version != version) return;
            _folder = _address.Text = result.dir;
            _entries.ItemsSource = result.items;
            _error.Text = result.items.Count == 5000 ? "Показаны первые 5000 записей. Уточните путь вручную." : "";
            _ok.IsEnabled = true;
        }
        catch (Exception e) { if (_version == version) _error.Text = Paths.Error(e); }
    }
    bool Matches(string name) => _kind switch
    {
        Pick.Exe => name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase),
        Pick.Json or Pick.Save or Pick.Team => name.EndsWith(".json", StringComparison.OrdinalIgnoreCase),
        Pick.LogOrFolder => name.EndsWith(".log", StringComparison.OrdinalIgnoreCase),
        _ => false
    };
    async Task Accept()
    {
        if (_folder.Length == 0 || !_ok.IsEnabled) return;
        if (!Paths.Same(_folder, _address.Text.Trim()))
        {
            await Go(_address.Text.Trim());
            return;
        }
        var e = _entries.SelectedItem as Entry;
        var path = e?.FullPath ?? _folder;
        if (_kind is Pick.Json or Pick.Exe && e?.Folder != false)
        {
            if (e != null) await Go(e.FullPath);
            else _error.Text = "Выберите файл.";
            return;
        }
        try
        {
            if (_kind is Pick.Save or Pick.Team)
            {
                if (e?.Folder == true) { await Go(e.FullPath); return; }
                if (string.IsNullOrWhiteSpace(_name.Text) || _name.Text != Path.GetFileName(_name.Text) ||
                    !Matches(_name.Text)) throw new InputException("Введите имя файла с расширением .json.");
                path = Path.Combine(_folder, _name.Text);
                await Task.Run(() => Diagnostics.ReportFile(_profile, path));
            }
            else await Task.Run(() => Paths.LocalOnly(path));
            if (!IsVisible) return;
            Result = path;
            DialogResult = true;
        }
        catch (Exception ex) { _error.Text = Paths.Error(ex); }
    }
    public static string? Select(Window owner, Profile p, string path, Pick kind)
    {
        var window = new Picker(owner, p, path, kind);
        return window.ShowDialog() == true ? window.Result : null;
    }
    // Explorer resolves the initial location before the user can approve it.
    // Never seed the shell with text from an imported profile or a network path.
    // Keep the local-only picker above for offline and demo setups.
    internal static Microsoft.Win32.OpenFolderDialog FolderDialog(string localStart, string title) => new()
    {
        Title = title,
        InitialDirectory = localStart,
        Multiselect = false,
        AddToRecent = false,
        DereferenceLinks = false,
        ClientGuid = new Guid("1b05c59d-9ec7-4b53-a19c-b1c0c53b7250")
    };

    internal static string DialogStart(string path, bool imported)
    {
        if (!imported && path.Length > 0)
        {
            try
            {
                if (!Paths.IsNetwork(path))
                {
                    string local = Paths.LocalOnly(path);
                    if (Directory.Exists(local)) return local;
                    if (File.Exists(local) && Path.GetDirectoryName(local) is string parent) return parent;
                }
            }
            catch (Exception ex) when (ex is InputException or IOException or UnauthorizedAccessException) { }
        }
        return Path.GetPathRoot(Environment.SystemDirectory)!;
    }

    public static async Task<string?> BrowseWindows(Window owner, string path, bool imported, Pick kind,
        bool exchange, bool singleLog)
    {
        string start = await Task.Run(() => DialogStart(path, imported));
        if (!owner.IsVisible) return null;
        string selected;
        if (kind == Pick.Directory || kind == Pick.LogOrFolder && !singleLog)
        {
            string title = exchange ? "Выберите общую папку D5 Monitor" :
                kind == Pick.LogOrFolder ? "Выберите папку журналов" : "Выберите локальную папку";
            var dialog = FolderDialog(start, title);
            if (dialog.ShowDialog(owner) != true) return null;
            selected = dialog.FolderName;
        }
        else
        {
            var file = new Microsoft.Win32.OpenFileDialog
            {
                InitialDirectory = start, DereferenceLinks = false, AddToRecent = false, Multiselect = false,
                CheckFileExists = true, RestoreDirectory = true,
                Filter = kind switch
                {
                    Pick.Exe => "Программа (*.exe)|*.exe",
                    Pick.Json => "Справочник (*.json)|*.json",
                    _ => "Журнал (*.log)|*.log"
                }
            };
            if (file.ShowDialog(owner) != true) return null;
            selected = file.FileName;
        }
        // This only checks syntax and drive type. A selection does not grant network access.
        if (Paths.IsNetwork(selected) && !exchange)
            throw new InputException("Выберите локальный путь. В сети можно хранить только общую папку.");
        return selected;
    }
    public static async Task Open(Window owner, string path, ShareGrant? allowNetwork)
    {
        try
        {
            await Task.Run(() =>
            {
                string safe = Paths.Guard(path, allowNetwork);
                if (!Directory.Exists(safe)) throw new DirectoryNotFoundException();
                var info = new ProcessStartInfo(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows),
                    "explorer.exe")) { UseShellExecute = false };
                info.ArgumentList.Add(safe);
                Process.Start(info)?.Dispose();
            });
        }
        catch (Exception e) { Alert(owner, path + "\n" + Paths.Error(e)); }
    }
}
