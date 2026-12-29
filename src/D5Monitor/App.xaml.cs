using Forms = System.Windows.Forms;
using System.Windows.Threading;
using System.Drawing;

namespace D5Monitor;

public sealed partial class App : Application, IDisposable
{
    MainWindow _window = null!;
    MonitorSession? _session;
    Loaded? _data;
    Wizard? _wizard;
    DiagnosticsWindow? _diagnostic;
    UpdateWindow? _updater;
    UpdateInstaller.Receipt? _receipt;
    SingleInstance? _instance;
    SingleInstance? _entry;
    Forms.NotifyIcon? _tray;
    Icon? _icon;
    string _pointer = "";
    bool _exiting;
    bool _disposed;
    bool _opening;
    bool _exitPending;
    Profile? _recovered;
    string? _origin;
    string _notice = "";
    bool _openPending;

    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        if (e.Args is [UpdateInstaller.Apply, ..])
        {
            Shutdown(UpdateInstaller.RunHelper(e.Args));
            return;
        }
        DispatcherUnhandledException += ReportError;
        _window = new MainWindow();
        MainWindow = _window;
        _window.ContentRendered += OnRendered;
        _window.UpdatesRequested += ShowUpdates;
        _window.Settings += ShowSettings;
        _window.CatalogRequested += ShowCatalog;
        _window.MailRequested += AddMail;
        _window.ComputersRequested += ShowComputers;
        _window.DiagnosticsRequested += ShowDiagnostics;
        _window.DemoRequested += s => _session?.Simulate(s);
        _window.RefreshRequested += () => _session?.Wake();
        _window.Exit += Quit;
        _window.Displayed += frame =>
        {
            _diagnostic?.Update(frame);
            if (_tray != null && _data != null)
                _tray.Text = $"D5 Monitor · {_data.Profile.Mode.Caption()} · доступно {frame.Board.Available}";
        };
        try
        {
            if (e.Args is [UpdateInstaller.Restart, ..]) _receipt = UpdateInstaller.ReadReceipt(e.Args);
            _pointer = D5Monitor.Startup.ParseLink(_receipt == null ? e.Args : e.Args[3..]);
            _entry = new SingleInstance("pointer|" + _pointer, ActivateCurrent);
            if (!_entry.Primary) { Quit(); return; }
            MakeTray();
            _opening = true;
            try
            {
                var previous = await Task.Run(() => SettingsStore.Follow(_pointer));
                if (previous is { } prior)
                {
                    _recovered = prior.Profile; _origin = prior.File;
                    if (prior.Trusted)
                    {
                        var loaded = await Task.Run(() => SettingsStore.Resume(prior.Profile, prior.File,
                            prior.Approved));
                        var lease = new SingleInstance(loaded.Profile.Installation.ToString(), ActivateCurrent);
                        if (!lease.Primary) { lease.Dispose(); Quit(); return; }
                        _instance = lease;
                        await RunMonitor(loaded);
                        _recovered = null; _origin = null;
                        if (!e.Args.Contains("--tray") || _openPending) _window.BringBack();
                        return;
                    }
                    _notice = "Проверьте перенесённый профиль и пути. Наблюдение ещё не начато.";
                }
            }
            catch (Exception ex)
            {
                _notice = "Не удалось восстановить профиль. Откройте существующий или создайте новый.\n" + Paths.Error(ex);
            }
            finally { _opening = false; }
            if (_exitPending) { Quit(); return; }
            ShowSettings(0);
            if (!_exiting && _data == null) _window.BringBack();
        }
        catch (Exception ex)
        {
            Alert(_window, Paths.Error(ex), "Ошибка запуска");
            Quit();
        }
    }

    void OnRendered(object? sender, EventArgs e)
    {
        if (_receipt is not { } receipt) return;
        _receipt = null;
        _ = Task.Run(() => UpdateInstaller.AcknowledgeAsync(receipt));
    }

    void ActivateCurrent() => Dispatcher.BeginInvoke(() =>
    {
        _openPending = true;
        if (Windows.OfType<Window>().LastOrDefault(w => w.IsVisible && w != _window) is { } modal)
        {
            if (modal.WindowState == WindowState.Minimized) modal.WindowState = WindowState.Normal;
            modal.Activate();
        }
        else _window.BringBack();
    });

    void MakeTray()
    {
        using var stream = GetResourceStream(new Uri("pack://application:,,,/D5Monitor;component/monitor.ico")).Stream;
        _icon = new Icon(stream, 32, 32);
        var menu = new Forms.ContextMenuStrip();
        void Item(Forms.ToolStripItemCollection items, string title, Action action)
        {
            var item = new Forms.ToolStripMenuItem(title);
            item.Click += (_, _) => Dispatcher.BeginInvoke(action);
            items.Add(item);
        }
        Item(menu.Items, "Открыть", ActivateCurrent);
        var setup = new Forms.ToolStripMenuItem("Настройки");
        Item(setup.DropDownItems, "Пути", () => ShowSettings(0));
        Item(setup.DropDownItems, "Справочник", ShowCatalog);
        Item(setup.DropDownItems, "Ожидаемые ПК", ShowComputers);
        menu.Items.Add(setup);
        Item(menu.Items, "Диагностика", ShowDiagnostics);
        Item(menu.Items, "Проверить обновления", ShowUpdates);
        menu.Items.Add(new Forms.ToolStripSeparator());
        Item(menu.Items, "Выход", Quit);
        _tray = new Forms.NotifyIcon { Visible = true, Icon = _icon, Text = "D5 Monitor", ContextMenuStrip = menu };
        _tray.DoubleClick += (_, _) => ActivateCurrent();
    }

    bool OtherDialog()
    {
        if (_opening || Windows.OfType<Window>().Any(w => w != _window && w.IsVisible))
        { ActivateCurrent(); return true; }
        return false;
    }
    void ShowSettings(int step)
    {
        if (OtherDialog() || _exiting) return;
        var active = _session;
        if (active != null) active.EditingCatalog = true;
        try
        {
            _wizard = new Wizard(_pointer, Apply, active?.Settings ?? _data, _notice, _recovered, _origin, step);
            _wizard.ContentRendered += OnRendered;
            if (_window.IsVisible) _wizard.Owner = _window;
            _wizard.ShowDialog();
        }
        finally
        {
            _wizard = null;
            if (active != null && active == _session) { active.EditingCatalog = false; active.Wake(); }
        }
        if (_data != null && !_exiting) _window.BringBack();
    }

    async Task Apply(Plan plan, bool create, bool? startup)
    {
        bool replace = plan.UnknownLink && _wizard != null &&
            Confirm(_wizard, "Заменить повреждённый указатель?", plan.LinkPath, "Заменить");
        if (plan.UnknownLink && !replace)
            throw new InputException("Указатель не изменён. Проверьте путь в настройках.");
        string key = plan.Profile.Installation.ToString();
        SingleInstance? next = null;
        if (_instance?.Key != key)
        {
            next = new SingleInstance(key, ActivateCurrent);
            if (!next.Primary)
            {
                next.Dispose();
                throw new InputException("Эта установка уже открыта. Переключитесь в её окно или создайте новый ID.");
            }
        }
        try
        {
            var data = new Loaded(plan.Profile, plan.Catalog, plan.Profile.ConfigFile, plan.Approved);
            await RunMonitor(data, () => SettingsStore.Commit(plan, create, replace));
            if (next != null)
            {
                _instance?.Dispose();
                _instance = next;
                next = null;
            }
            _notice = ""; _origin = null; _recovered = null;
            if (startup.HasValue)
            {
                try { D5Monitor.Startup.Set(_pointer, startup.Value); }
                catch (Exception e) { Alert(_wizard!, "Профиль сохранён. Автозапуск не изменён.\n" + Paths.Error(e)); }
            }
        }
        finally { next?.Dispose(); }
    }
    async Task RunMonitor(Loaded data, Action? save = null)
    {
        if (_exiting) throw new InputException("Монитор завершает работу.");
        _opening = true;
        var old = _session;
        MonitorSession? next = null;
        bool paused = false;
        try
        {
            if (old != null)
            {
                paused = await old.PauseAsync(TimeSpan.FromSeconds(4));
                if (!paused) throw new InputException("Предыдущая проверка ещё идёт. Настройки не изменены. Повторите сохранение.");
            }
            // Construct a passive reader first. Nothing has been persisted yet and no log is open.
            next = await Task.Run(() => new MonitorSession(data,
                (p, saved, wake) => new D5Source(p, saved, wake)));
            if (save != null) await Task.Run(save);
            if (old != null)
            {
                await old.Stop();
                paused = false;
                old.Dispose();
            }
            _session = next;
            _data = data;
            _window.SetProfile(data);
            if (_tray != null) _tray.Text = "D5 Monitor · Проверка…";
            Frame? pending = null;
            next.Changed += frame =>
            {
                // A slow dispatcher needs the latest snapshot only. Do not accumulate callbacks
                // carrying previous user IDs and stale availability while the UI is busy.
                if (System.Threading.Interlocked.Exchange(ref pending, frame) != null) return;
                Dispatcher.BeginInvoke(DispatcherPriority.Background, () =>
                {
                    var current = System.Threading.Interlocked.Exchange(ref pending, null);
                    if (current != null && _session == next && !_exiting)
                    {
                        if (!ReferenceEquals(_data, next.Settings))
                        {
                            _data = next.Settings;
                            _window.RefreshCatalog(_data);
                        }
                        _window.Render(current);
                    }
                });
            };
            next.Start();
        }
        finally
        {
            if (next != _session) next?.Dispose();
            if (paused) old!.Resume();
            _opening = false;
            if (_exitPending) _ = Dispatcher.BeginInvoke(Quit);
        }
    }

    void ShowCatalog() => EditAccounts(false);
    void AddMail() => EditAccounts(true);

    async void EditAccounts(bool addMail)
    {
        if (_data == null) { ShowSettings(0); return; }
        if (OtherDialog()) return;
        _window.BringBack();
        var active = _session;
        if (active != null) active.EditingCatalog = true;
        try
        {
            var old = active?.Settings ?? _data;
            var frame = _window.Current;
            bool fromFolder = frame?.Team?.FromFolder == true;
            bool locked = old.Profile.CatalogLocked || old.Profile.Demo || fromFolder;
            var live = frame?.Inspection is { Failed: false, Uncertain: false, SignedOut: false } inspection
                ? inspection.Detected : [];
            AccountList next;
            if (addMail && !locked)
            {
                var import = new MailImportWindow(_window, old.Catalog, live);
                if (import.ShowDialog() != true || import.Result == null) return;
                next = import.Result;
            }
            else
            {
                var d = new DirectoryWindow(_window, fromFolder ? frame!.Team!.Catalog : old.Catalog,
                    frame?.Unbound ?? [], locked, live, frame?.SeenMailKeys, old.Profile, fromFolder);
                if (d.ShowDialog() != true) return;
                next = d.Result;
            }
            await RunMonitor(old with { Catalog = next }, () => SettingsStore.SaveCatalog(old, next));
        }
        catch (Exception e) { Alert(_window, Paths.Error(e)); }
        finally
        {
            if (active != null && active == _session) { active.EditingCatalog = false; active.Wake(); }
        }
    }
    async void ShowComputers()
    {
        if (_data == null) { ShowSettings(0); return; }
        if (OtherDialog()) return;
        _window.BringBack();
        if (_data.Profile.Demo)
        {
            Alert(_window, "В демо участвуют четыре вымышленных ПК. Используйте кнопки потери и восстановления связи.", "Охват демо");
            return;
        }
        var dlg = new ComputersWindow(_window, _data.Profile, _window.Current?.Board.Nodes ?? []);
        if (dlg.ShowDialog() != true) return;
        try
        {
            var p = _data.Profile.Copy();
            p.Expected = dlg.Result;
            var source = _data;
            _opening = true;
            var plan = await Task.Run(() => SettingsStore.Prepare(p, _pointer, source.Approved, source.File));
            if (plan.Missing.Count > 0) throw new InputException("Часть папок недоступна. Проверьте настройки путей.");
            await Apply(plan, false, null);
        }
        catch (Exception e) { Alert(_window, Paths.Error(e)); }
        finally
        {
            _opening = false;
            if (_exitPending) _ = Dispatcher.BeginInvoke(Quit);
        }
    }
    void ShowDiagnostics()
    {
        if (_data == null) { ShowSettings(0); return; }
        if (OtherDialog()) return;
        _window.BringBack();
        _diagnostic = new DiagnosticsWindow(_window, _data, _window.Current, () => _session?.Wake());
        _diagnostic.ShowDialog();
        _diagnostic = null;
    }

    void ShowUpdates()
    {
        if (_exiting || OtherDialog()) return;
        _window.BringBack();
        _updater = new UpdateWindow(UpdateClient.CheckAsync, (release, progress, token) =>
            Task.Run(() => UpdateInstaller.InstallAsync(release, _data?.Profile ?? _recovered, _pointer, progress, token),
                token)) { Owner = _window };
        bool restart;
        try { restart = _updater.ShowDialog() == true; }
        finally { _updater = null; }
        if (restart || _exitPending) Quit();
    }

    async void Quit()
    {
        if (_exiting) return;
        if (_opening) { _exitPending = true; return; }
        if (_updater != null) { _exitPending = true; _updater.Close(); return; }
        _exiting = true;
        _window.ExitRequested = true;
        if (_session != null)
        {
            var stop = _session.Stop();
            if (await Task.WhenAny(stop, Task.Delay(2000)) == stop)
            {
                try { await stop; }
                catch (Exception) { /* Already shutting down. */ }
                _session.Dispose();
            }
        }
        Shutdown();
    }
    protected override void OnExit(ExitEventArgs e)
    {
        Dispose();
        base.OnExit(e);
    }
    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _session?.Dispose();
        _tray?.ContextMenuStrip?.Dispose();
        _tray?.Dispose();
        _icon?.Dispose();
        _instance?.Dispose();
        _entry?.Dispose();
        GC.SuppressFinalize(this);
    }
    void ReportError(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        e.Handled = true;
        if (!_exiting)
        {
            var owner = Windows.OfType<Window>().LastOrDefault(w => w.IsVisible) ?? _window;
            Alert(owner, Paths.Error(e.Exception), "Действие не выполнено");
        }
    }
}
