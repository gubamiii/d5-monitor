using System.Diagnostics;
using System.IO;
using System.Windows.Automation;
using D5Monitor.Core;

namespace D5Monitor.UiTests;

internal static partial class ReleaseSmoke
{
    static readonly List<Process> Children = [];
    static readonly string Root = Path.Combine(Path.GetTempPath(), $"D5Monitor-Smoke-{Guid.NewGuid():N}");
    static string _exe = "";

    static Process Start(string? pointer, bool tray = false, string? executable = null)
    {
        var start = new ProcessStartInfo(executable ?? _exe) { UseShellExecute = false, CreateNoWindow = true, WindowStyle = ProcessWindowStyle.Hidden };
        if (pointer == null) start.ArgumentList.Add("--portable");
        else
        {
            start.ArgumentList.Add("--pointer");
            start.ArgumentList.Add(pointer);
        }
        if (tray) start.ArgumentList.Add("--tray");
        start.Environment["DOTNET_BUNDLE_EXTRACT_BASE_DIR"] = Path.Combine(Root, "runtime");
        start.Environment["DOTNET_ROOT"] = Path.Combine(Root, "no-installed-runtime");
        start.Environment["DOTNET_ROOT_X64"] = start.Environment["DOTNET_ROOT"];
        var p = Process.Start(start)!;
        Children.Add(p);
        return p;
    }
    static void End(Process p)
    {
        if (!Children.Contains(p)) throw new InvalidOperationException();
        if (!p.HasExited) p.Kill(); // Simulate loss of this test instance only.
        p.WaitForExit(5000);
    }
    static void Wait(string name, Func<bool> condition, int seconds = 18)
    {
        var timer = Stopwatch.StartNew();
        Exception? error = null;
        while (timer.Elapsed.TotalSeconds < seconds)
        {
            try { if (condition()) { Console.WriteLine("PASS " + name); return; } }
            catch (Exception ex) when (ex is ElementNotAvailableException or IOException or InvalidOperationException) { error = ex; }
            Thread.Sleep(150);
        }
        throw new Exception($"Timeout {name}. Child states: " + string.Join(", ", Children.Select(c =>
            c.HasExited ? $"exit {c.ExitCode}" : c.MainWindowTitle)), error);
    }
    static AutomationElement? Window(Process process)
    {
        process.Refresh();
        return AutomationElement.RootElement.FindFirst(TreeScope.Children,
            new PropertyCondition(AutomationElement.ProcessIdProperty, process.Id));
    }
    static AutomationElement? Find(Process process, string id)
        => FindProperty(process, AutomationElement.AutomationIdProperty, id);
    static AutomationElement? Named(Process process, string name)
        => FindProperty(process, AutomationElement.NameProperty, name);
    static AutomationElement? FindProperty(Process process, AutomationProperty attribute, string value)
    {
        var parents = AutomationElement.RootElement.FindAll(TreeScope.Children,
            new PropertyCondition(AutomationElement.ProcessIdProperty, process.Id));
        foreach (AutomationElement parent in parents)
        {
            var result = parent.FindFirst(TreeScope.Descendants,
                new PropertyCondition(attribute, value));
            if (result != null) return result;
        }
        return null;
    }
    static void Invoke(AutomationElement element) => ((InvokePattern)element.GetCurrentPattern(InvokePattern.Pattern)).Invoke();
    static void CleanStart()
    {
        var pointer = Path.Combine(Root, "первый запуск.pointer.json");
        using var firstRun = new FirstStart(Start(pointer));
        var primary = firstRun.Child;
        Wait("Published EXE, clean profile, wizard visible", () => Find(primary, "ModeLocal") != null);
        Invoke(Find(primary, "Cancel")!);
        Wait("Cancel, no pointer, settings still accessible", () => !File.Exists(pointer) && Find(primary,"Settings") != null);
        Wait("Update button available without a D5 profile", () => Find(primary, "Updates")?.Current.Name == "Обновления");
        ((WindowPattern)Window(primary)!.GetCurrentPattern(WindowPattern.Pattern)).Close();
        Wait("Hidden in tray", () => Window(primary) == null && !primary.HasExited);
        var second = Start(pointer);
        Wait("Second launch activates first window", () => second.HasExited && second.ExitCode == 0 && Find(primary,"Settings") != null);
        Invoke(Find(primary,"Settings")!);
        Wait("Settings reopen wizard", () => Find(primary,"ModeDemo") != null);
        Invoke(Find(primary, "ModeDemo")!);
        Wait("Demo mode picked", () => Find(primary, "Next")?.Current.IsEnabled == true);
        Invoke(Find(primary,"Next")!);
        Wait("Demo sources opened", () => Find(primary,"ModeDemo") == null);
        Invoke(Find(primary,"Next")!);
        Wait("Root editor available", () => Find(primary,"DataRoot") != null);
        string data = Path.Combine(Root, "Первый запуск с пробелами");
        var input = (ValuePattern)Find(primary,"DataRoot")!.GetCurrentPattern(ValuePattern.Pattern);
        input.SetValue(data);
        if (input.Current.Value != data) throw new Exception("Wrong root");
        Invoke(Find(primary,"Next")!);
        Wait("Paths validated, review displayed", () => Find(primary,"Next")?.Current.Name == "Сохранить и начать");
        Invoke(Find(primary,"Next")!);
        Wait("Asks to create selected folders", () => Find(primary,"Confirm")?.Current.Name == "Создать");
        Invoke(Find(primary,"Confirm")!);
        Wait("First wizard saves and starts the actual simulator", () =>
            File.Exists(pointer) && SettingsStore.Follow(pointer)?.Profile.Root == data && Find(primary,"DemoLoginA") != null);
    }
    sealed record FirstStart(Process Child) : IDisposable
    {
        public void Dispose() => End(Child);
    }
    static void DemoStart()
    {
        var pointer = Path.Combine(Root, "демо.pointer.json");
        var profile = Profile.New(Mode.Demo);
        profile.Root = Path.Combine(Root,"Демо");
        SettingsStore.Commit(SettingsStore.Prepare(profile, pointer, null), true);
        var p = Start(pointer);
        Wait("Published EXE restores demo", () => Find(p,"DemoConflict") != null);
        Invoke(Find(p, "DemoConflict")!);
        Wait("Published EXE renders conflict", () => Window(p)?.FindAll(TreeScope.Descendants,
            new PropertyCondition(AutomationElement.NameProperty, "Конфликт")).Count >= 3);
        End(p);
    }
    static void PortableAndRecovery()
    {
        string folder = Directory.CreateDirectory(Path.Combine(Root, "Переносной монитор")).FullName;
        string exe = Path.Combine(folder, "D5Monitor.exe");
        File.Copy(_exe, exe);
        string link = Path.Combine(folder, "D5Monitor.pointer.json");
        var profile = Profile.New(Mode.Demo);
        profile.Root = Path.Combine(Root, "Демо до переноса");
        var previous = SettingsStore.Commit(SettingsStore.Prepare(profile, link, null), true);
        var child = Start(null, executable: exe);
        Wait("Portable EXE finds the local pointer beside the program", () => Find(child, "DemoConflict") != null);
        Invoke(Find(child, "Settings")!);
        Wait("Reopen live profile without closing monitor", () => Find(child, "ModeDemo") != null);
        Invoke(Find(child, "Next")!);
        Wait("Live profile sources", () => Find(child, "ModeDemo") == null && Find(child, "Next") != null);
        Invoke(Find(child, "Next")!);
        Wait("Live profile path field", () => Find(child, "DataRoot") != null);
        string nextRoot = Path.Combine(Root, "Демо после переноса");
        ((ValuePattern)Find(child, "DataRoot")!.GetCurrentPattern(ValuePattern.Pattern)).SetValue(nextRoot);
        Invoke(Find(child, "Next")!);
        Wait("Review live change", () => Find(child, "Next")?.Current.Name == "Сохранить и начать");
        Invoke(Find(child, "Next")!);
        Wait("Confirm only missing directories", () => Find(child, "Confirm")?.Current.Name == "Создать");
        Invoke(Find(child, "Confirm")!);
        Wait("Safe hot switch keeps the previous profile and the same process", () =>
            Find(child, "Next") == null && !child.HasExited && File.Exists(previous.File) &&
            SettingsStore.Follow(link) is { Trusted: true } restored && restored.Profile.Root == nextRoot &&
            Named(child, "Доступно 3 из 5") != null);
        End(child);

        var altered = Profile.New(Mode.Shared);
        altered.Root = Path.Combine(Root, "Проверка доверия");
        altered.Render = Environment.ProcessPath!;
        altered.Logs = [Directory.CreateDirectory(Path.Combine(Root, "Проверяемый источник")).FullName];
        SettingsStore.Commit(SettingsStore.Prepare(altered, link, null), true);
        altered.Employee = "Изменение вне мастера";
        JsonFile.Write(altered.ConfigFile, altered);
        child = Start(null, true, exe);
        Wait("Unapproved profile returns to wizard before any status or snapshot", () =>
            Find(child, "ModeShared") != null && !File.Exists(altered.StateFile) &&
            !Directory.EnumerateFiles(altered.Dir(Place.Exchange)).Any());
        Invoke(Find(child, "Cancel")!);
        Wait("Cancel of unapproved startup leaves monitor off", () =>
            Named(child, "Наблюдение выключено") != null && !File.Exists(altered.StateFile));
        End(child);
    }
    static void FirstBinding()
    {
        using var self = Process.GetCurrentProcess();
        var p = Profile.New();
        p.Root = Path.Combine(Root,"Локальный профиль");
        p.Render = Environment.ProcessPath!;
        p.Launcher = Path.Combine(Root,"Имитатор","test-helper.exe");
        Directory.CreateDirectory(Path.GetDirectoryName(p.Launcher)!);
        File.WriteAllBytes(p.Launcher, []);
        string source = Directory.CreateDirectory(Path.Combine(Root,"Локальный источник")).FullName;
        p.Logs = [source];
        var json = System.Text.Json.JsonSerializer.Serialize("{\"code\":0,\"success\":true,\"data\":{\"userId\":92345826}}");
        string log = Path.Combine(source, $"service_{self.StartTime:yyyyMMdd-HHmmss}.{self.Id}.log");
        File.WriteAllText(log,$"MiniDumper::MiniDumper] pid : {self.Id}\n"+
            $"LoginFunction::OnVerifyResponse] OnVerifyResponse:goo.gle/debugstr\nreponsedata: {json}\n"+
            "LoginFunction::OnVerifyResponse] RETURN CODE: 0 return msg: success\n");
        string pointer = Path.Combine(Root,"привязка.pointer.json");
        SettingsStore.Commit(SettingsStore.Prepare(p,pointer,null),true);
        var child = Start(pointer);
        Wait("New ID appears without a catalog", () => Find(child,"Bind")?.Current.IsOffscreen == false);
        Invoke(Find(child,"Bind")!);
        Wait("Binder shows a masked verified ID", () => Named(child,"Привязать ID ••••826") != null);
        Invoke(Named(child,"Привязать ID ••••826")!);
        const string accountName = "Архитектура 01";
        var name = (ValuePattern)Named(child,"Название аккаунта")!.GetCurrentPattern(ValuePattern.Pattern);
        name.SetValue(accountName);
        Invoke(Find(child,"SaveAccounts")!);
        Wait("Saving local alias directly updates the busy row", () =>
            SettingsStore.ReadCatalog(p.AccountsFile).Accounts.SingleOrDefault()?.D5Id == "92345826" &&
            Named(child,accountName) != null && Named(child,"Занят") != null);
        File.AppendAllText(log,"[LoginDiag] VerifyToken local invalid.\n");
        Wait("Uncertain session removes the busy row but cannot free an account", () =>
            Named(child,"Нет подтверждения") != null && Named(child,"Занят") == null &&
            Named(child,"Не используется на этом ПК") == null);
        File.AppendAllText(log,
            $"LoginFunction::OnVerifyResponse] OnVerifyResponse:goo.gle/debugstr\nusername: \"render10@example.invalid\"\nreponsedata: {json}\n"+
            "LoginFunction::OnVerifyResponse] RETURN CODE: 0 return msg: success\n");
        Wait("Same ID verifies again with a mailbox", () => Named(child,"Занят") != null);
        Invoke(Find(child,"AddMail")!);
        Wait("Existing named ID offers direct mail entry", () => Find(child,"MailInput") != null);
        ((ValuePattern)Find(child,"MailInput")!.GetCurrentPattern(ValuePattern.Pattern)).SetValue("render10@example.invalid");
        Invoke(Find(child,"AddAddresses")!);
        Wait("Changing a manual key requires confirmation", () => Find(child,"Confirm")?.Current.Name == "Связать" &&
            SettingsStore.ReadCatalog(p.AccountsFile).Accounts.Single().Key == "render-01");
        Invoke(Find(child,"Confirm")!);
        Wait("Linking the verified mailbox retains the user's prior ID and name exactly once", () =>
            SettingsStore.ReadCatalog(p.AccountsFile).Accounts is [{D5Id:"92345826",Name:accountName} known] &&
            MailCatalog.IsMailKey(known.Key) && Named(child,accountName) != null && Named(child,"Занят") != null);
        End(child);
    }
    static void SharedInstances(bool byMail = false)
    {
        string work = Directory.CreateDirectory(Path.Combine(Root, byMail ? "По адресу" : "По ID")).FullName;
        const string address = "render31@example.invalid";
        var team = MailCatalog.Prepare(AccountList.Empty, address + "\nrender32@example.invalid").Result;
        var activeKey = byMail ? team.Accounts[0].Key : "a";
        var a = Profile.New(Mode.Shared); var b = Profile.New(Mode.Shared);
        var expected = new List<Computer>{ new(a.Installation, "Макет 1"), new(b.Installation, "Макет 2") };
        using var self = Process.GetCurrentProcess();
        string exchange = Path.Combine(work, "Статусы");
        string SetUp(Profile p, int index)
        {
            p.Employee = index == 1 ? "Мира" : "Данил";
            p.PC = expected[index-1].Name;
            p.Expected = expected;
            p.EverySeconds = 1; p.TimeoutSeconds = 4;
            p.Root = Path.Combine(work, "Профиль " + index);
            p.Render = Environment.ProcessPath!;
            p.Launcher = Path.Combine(work,"Фон", "test-launcher.exe");
            Directory.CreateDirectory(Path.GetDirectoryName(p.Launcher)!);
            File.WriteAllBytes(p.Launcher, []);
            p.Overrides[Place.Exchange] = exchange;
            string source = Directory.CreateDirectory(Path.Combine(work,"Журналы " + index)).FullName;
            p.Logs = [source];
            string json = System.Text.Json.JsonSerializer.Serialize("{\"code\":0,\"success\":true,\"data\":{\"userId\":8671234,\"extra\":\"FICT_TOKEN\"}}");
            File.WriteAllText(Path.Combine(source, $"service_{self.StartTime:yyyyMMdd-HHmmss}.{self.Id}.log"),
                $"MiniDumper::MiniDumper] pid : {self.Id}\nLoginFunction::OnVerifyResponse] OnVerifyResponse:goo.gle/debugonly\n"+
                (byMail ? $"username: \"{address}\"\n" : "") +
                $"reponsedata: {json}\nLoginFunction::OnVerifyResponse] RETURN CODE: 0 return msg: success\n");
            string pointer = Path.Combine(work, $"проба{index}.pointer.json");
            if (byMail && index == 1)
            {
                var file = Path.Combine(work,"team.json");
                MailCatalog.Export(p,team,file);
                p.ReadOnlyCatalog = file;
            }
            AccountList catalog = byMail ? team : new(1,[new("a","А","8671234"),new("b","Б","9000012")]);
            SettingsStore.Commit(SettingsStore.Prepare(p,pointer,null,initial:catalog),true);
            return pointer;
        }
        string first = SetUp(a,1), second = SetUp(b,2);
        var pa = Start(first,true); var pb = Start(second,true);
        string FileFor(Profile p) => Path.Combine(exchange, new NodeId(p.Installation,self.SessionId).FileName);
        Pulse Read(Profile p) => JsonFile.Read<Pulse>(FileFor(p));
        Wait("Two published EXEs, two profiles, two independent files", () =>
            File.Exists(FileFor(a)) && File.Exists(FileFor(b)) && new[] { a,b }.All(p => Read(p).Active.Single().Key == activeKey));
        if (byMail)
            Wait("Both stations recognize mail logins, only the editable list learns the numeric ID", () =>
                SettingsStore.ReadCatalog(a.AccountsFile).Accounts[0].D5Id == "" &&
                SettingsStore.ReadCatalog(b.AccountsFile).Accounts[0].D5Id == "8671234");
        Wait("Both processes read the peer and detect conflict", () =>
        {
            return new[] { a,b }.All(profile =>
            {
                var cp = JsonFile.Read<Checkpoint>(profile.StateFile);
                var fleet = new Fleet();
                foreach (var remember in cp.History) fleet.Receive(remember.Pulse,DateTimeOffset.UtcNow);
                var board = StatusEngine.Calculate(profile, SettingsStore.ReadCatalog(profile.AccountsFile),
                    fleet.Views(DateTimeOffset.UtcNow,4), DateTimeOffset.UtcNow);
                return board.Rows.Count(r => r.Kind == Availability.Conflict) == 2;
            });
        });
        Wait("No address, display name, numeric D5 ID, token or source path in exchange", () =>
            Directory.EnumerateFiles(exchange, "*.json").Select(File.ReadAllText).All(t =>
                !t.Contains('@') && !t.Contains("render31") && !t.Contains("8671234") && !t.Contains("FICT_TOKEN") && !t.Contains(":\\\\")));
        End(pb);
        var old = Read(b);
        Wait("Peer lost while editor stays open, last busy still cached", () =>
        {
            var cp = JsonFile.Read<Checkpoint>(a.StateFile);
            return cp.Updated >= old.Updated.AddSeconds(4) &&
                cp.History.Any(h => h.Pulse.Installation == b.Installation && h.Pulse.Active.Count == 1 && h.Pulse.Updated == old.Updated);
        });
        pb = Start(second,true);
        Wait("Restart with same profile, editor still open and heartbeat recovered", () =>
        {
            var cp = JsonFile.Read<Checkpoint>(a.StateFile);
            return cp.History.Any(h => h.Pulse.Installation == b.Installation && h.Pulse.Updated > old.Updated && h.Pulse.Active.Single().Since == old.Active.Single().Since);
        });
        End(pb); End(pa);
    }
    public static int Run(string exe, bool teamOnly = false)
    {
        try
        {
            _exe = Paths.LocalOnly(Path.GetFullPath(exe));
            Directory.CreateDirectory(Paths.LocalOnly(Root));
            if (!teamOnly)
            {
                CleanStart();
                DemoStart();
                PortableAndRecovery();
                FirstBinding();
                EnterMail();
                SharedInstances();
                SharedInstances(byMail:true);
            }
            TeamFolder();
            Console.WriteLine("Release smoke tests passed"); return 0;
        }
        catch (Exception e) { Console.WriteLine(e); return 1; }
        finally
        {
            foreach (var p in Children) { End(p); p.Dispose(); }
            if (Directory.Exists(Root) && Path.GetDirectoryName(Root) == Path.TrimEndingDirectorySeparator(Path.GetTempPath())
                && Path.GetFileName(Root).StartsWith("D5Monitor-Smoke-", StringComparison.Ordinal))
                Directory.Delete(Root, true);
        }
    }
}
