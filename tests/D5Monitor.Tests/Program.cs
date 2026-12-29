using D5Monitor.Core;
using System.Text;
using System.Text.Json;

namespace D5Monitor.Tests;

internal static partial class Program
{
    static readonly DateTimeOffset Epoch = new(2026, 5, 2, 8, 0, 0, TimeSpan.Zero);
    static readonly string Sandbox = Path.Combine(Path.GetTempPath(), "D5MonitorTests-" + Guid.NewGuid().ToString("N"));
    static int passed, failed;
    static void Run(string name, Action test)
    {
        try { test(); passed++; Console.WriteLine("PASS " + name); }
        catch (Exception ex) { failed++; Console.WriteLine($"FAIL {name}\n{ex}"); }
    }
    static void True(bool condition, string message = "Condition is false")
    {
        if (!condition) throw new Exception(message);
    }
    static void Eq<T>(T expected, T real)
    {
        if (!EqualityComparer<T>.Default.Equals(expected, real)) throw new Exception($"Expected {expected}, got {real}");
    }
    static void Throws<T>(Action test) where T : Exception
    {
        try { test(); } catch (T) { return; }
        throw new Exception("Expected " + typeof(T).Name);
    }
    static string Folder(string name)
    {
        string dir = Path.Combine(Sandbox, $"{name} {Guid.NewGuid():N}");
        Directory.CreateDirectory(dir);
        return dir;
    }
    static Profile Fixture(Mode mode = Mode.Local)
    {
        var p = Profile.New(mode);
        p.Root = Folder("Данные и настройки");
        p.PC = "Макет 01";
        p.Employee = "Вера";
        if (!p.Demo)
        {
            var dir = Folder("Пример D5");
            p.Render = Path.Combine(dir, "example.exe");
            File.WriteAllBytes(p.Render, []);
            p.Logs = [Directory.CreateDirectory(Path.Combine(dir, "logs")).FullName];
        }
        return p;
    }

    static int Main(string[] args)
    {
        Console.OutputEncoding = Encoding.UTF8;
        if (args is ["fixture"]) { Console.ReadLine(); return 0; }
        Directory.CreateDirectory(Paths.LocalOnly(Sandbox));
        try
        {
            if (args is ["--measure"]) { MeasurePerformance(); return 0; }
            if (args is ["--verify-release", var proof, var archive, var exe])
            { VerifyRelease(proof, archive, exe); return 0; }
            if (args is ["--verify-github", var localProof, var localExe])
            { VerifyGitHub(localProof, localExe).GetAwaiter().GetResult(); return 0; }
            if (args.Length != 0) return 2;
            BoardTests();
            PathTests();
            AdditionalTests();
            ReviewTests();
            MailTests();
            TeamTests();
            UpdateTests();
            Console.WriteLine($"{passed} passed, {failed} failed");
            return failed == 0 ? 0 : 1;
        }
        finally
        {
            if (Directory.Exists(Sandbox) && Path.GetDirectoryName(Sandbox) == Path.TrimEndingDirectorySeparator(Path.GetTempPath())
                && Path.GetFileName(Sandbox).StartsWith("D5MonitorTests-", StringComparison.Ordinal))
                Directory.Delete(Sandbox, true);
        }
    }
    static partial void AdditionalTests();

    static void BoardTests()
    {
        Run("Demo: four PCs / A / B / conflict / close / stale / recover / unknown", () =>
        {
            var demo = new Simulation(Epoch);
            var p = Profile.New(Mode.Demo);
            var t = Epoch;
            Board Do(Scenario s)
            {
                t = t.AddSeconds(1); demo.Apply(s, t);
                return StatusEngine.Calculate(p, Simulation.Catalog, demo.Update(t).Views(t, 20), t);
            }
            Eq(3, Do(Scenario.Start).Available);
            Eq("Анна", Do(Scenario.LoginA).Rows.First(r => r.Account == "D5 — 01").Employee);
            Eq(Availability.Free, Do(Scenario.SwitchB).Rows.First(r => r.Account == "D5 — 01").Kind);
            Eq(2, Do(Scenario.Conflict).Rows.Count(r => r.Kind == Availability.Conflict));
            Eq(3, Do(Scenario.Close).Available);
            var lost = Do(Scenario.Disconnect);
            Eq(3, lost.Connected); Eq(0, lost.Available);
            True(lost.Rows.Any(r => r.Kind == Availability.Lost && r.Employee == "София"));
            True(lost.Rows.Any(r => r.Kind == Availability.Busy));
            Eq(3, Do(Scenario.Reconnect).Available);
            Eq(0, Do(Scenario.Unknown).Available);
            p.Expected.Clear();
            Eq(0, Do(Scenario.Start).Available);
        });
        Run("Heartbeat: timeout boundary / future / rollback / recovery", () =>
        {
            var f = new Fleet();
            var p = new Pulse(1, Guid.NewGuid(), 1, "Алла", "ПК", Epoch, Observation.Active, [new("a", Epoch, true)]);
            f.Receive(p, Epoch);
            f.Receive(p, Epoch.AddSeconds(18));
            True(f.Views(Epoch.AddSeconds(19), 20).Single().Fresh);
            True(!f.Views(Epoch.AddSeconds(20), 20).Single().Fresh);
            f.Begin(); f.Receive(p with { Updated = Epoch.AddSeconds(200) }, Epoch.AddSeconds(21));
            True(!f.Views(Epoch.AddSeconds(21), 20).Single().Fresh);
            f.Begin(); f.Receive(p with { Updated = Epoch.AddSeconds(22) }, Epoch.AddSeconds(22));
            True(f.Views(Epoch.AddSeconds(22), 20).Single().Fresh);
            f.Begin(); f.Receive(p, Epoch.AddSeconds(23));
            True(!f.Views(Epoch.AddSeconds(23), 20).Single().Fresh);
            Eq(Epoch.AddSeconds(22), f.Snapshot.Single().Pulse.Updated);
        });
        Run("No sessions: local wording / disabled / unbound / empty catalog", () =>
        {
            var p = Profile.New();
            var f = new Fleet();
            f.Receive(new(1, p.Installation, 1, "Лена", "ПК", Epoch, Observation.Idle, []), Epoch);
            var c = new AccountList(1, [new("a", "А", "1"), new("b", "Б", "", false), new("c", "В", "")]);
            var board = StatusEngine.Calculate(p, c, f.Views(Epoch, 20), Epoch);
            Eq(1, board.Available);
            Eq("Не используется на этом ПК", board.Rows.First().Status);
            Eq(0, StatusEngine.Calculate(p, AccountList.Empty, f.Views(Epoch, 20), Epoch).Rows.Count);
        });
        Run("Two publishers, damaged JSON, temporary file, recovery and privacy", () =>
        {
            var p = Fixture(Mode.Shared);
            var q = Fixture(Mode.Shared);
            q.Overrides[Place.Exchange] = Directory.CreateDirectory(p.Dir(Place.Exchange)).FullName;
            var e = new Exchange(p, 1, null);
            var other = new Exchange(q, 2, null);
            var pulse = new Pulse(1, p.Installation, 1, p.Employee, p.PC, Epoch, Observation.Active, [new("alias", Epoch, true)]);
            True(e.Publish(pulse));
            True(!e.Publish(pulse with { Updated = Epoch.AddSeconds(4) }));
            True(e.Publish(pulse with { Updated = Epoch.AddSeconds(5) }));
            True(other.Publish(pulse with { Installation = q.Installation, Session = 2 }));
            var f = new Fleet();
            other.ReadPeers(f, Epoch.AddSeconds(6));
            Eq(1, f.Views(Epoch.AddSeconds(6), 20).Count);
            var file = Path.Combine(p.Dir(Place.Exchange), pulse.Node.FileName);
            var raw = File.ReadAllText(file);
            True(!raw.Contains("D5Id") && !raw.Contains("path") && !raw.Contains('@'));
            File.WriteAllText(file + ".tmp", "{!");
            File.WriteAllText(file, "{");
            f.Begin(); other.ReadPeers(f, Epoch.AddSeconds(7));
            True(!f.Views(Epoch.AddSeconds(7), 20).Single().Fresh);
            Eq("alias", f.Snapshot.Single().Pulse.Active.Single().Key);
            e.Publish(pulse with { Updated = Epoch.AddSeconds(8), State = Observation.Idle, Active = [] });
            f.Begin(); other.ReadPeers(f, Epoch.AddSeconds(8));
            True(f.Views(Epoch.AddSeconds(8), 20).Single().Fresh);
            File.WriteAllText(file, raw.Insert(1, "\"path\":\"never open\","));
            f.Begin(); other.ReadPeers(f, Epoch.AddSeconds(9));
            True(!f.Views(Epoch.AddSeconds(9), 20).Single().Fresh);
        });
    }

    static void PathTests()
    {
        Run("Cyrillic / independent folders / reopen / old files retained", () =>
        {
            var p = Fixture();
            var pointer = Path.Combine(Folder("Запуск"), "pointer.json");
            p.Overrides[Place.Export] = Folder("Отчёты");
            var first = SettingsStore.Commit(SettingsStore.Prepare(p, pointer, null), true);
            var read = SettingsStore.Follow(pointer)!.Value;
            True(read.Trusted);
            var loaded = SettingsStore.Resume(read.Profile, read.File, null);
            Eq(p.Installation, loaded.Profile.Installation);
            string old = p.ConfigFile;
            var moved = loaded.Profile.Copy();
            moved.Root = Folder("Вторая папка");
            SettingsStore.Commit(SettingsStore.Prepare(moved, pointer, null, read.File), true);
            Eq(moved.ConfigFile, SettingsStore.Follow(pointer)!.Value.File);
            Eq(p.Dir(Place.Export), moved.Dir(Place.Export));
            True(File.Exists(old));
            Throws<InputException>(() => SettingsStore.Prepare(moved, pointer, null));
            True(!Directory.EnumerateFiles(moved.Root, "*.tmp", SearchOption.AllDirectories).Any());
        });
        Run("Failed write leaves prior configuration and unrelated file intact", () =>
        {
            var p = Fixture();
            var pointer = Path.Combine(Folder("Пуск"), "pointer.json");
            var first = SettingsStore.Commit(SettingsStore.Prepare(p, pointer, null), true);
            var next = p.Copy();
            next.Root = Folder("Другое место");
            string occupied = next.Dir(Place.State);
            File.WriteAllText(occupied, "occupied");
            Throws<InputException>(() => SettingsStore.Commit(SettingsStore.Prepare(next, pointer, null, first.File), true));
            Eq("occupied", File.ReadAllText(occupied));
            Eq(p.ConfigFile, SettingsStore.Follow(pointer)!.Value.File);
        });
        Run("Damaged profile / invalid catalog / read-only catalog", () =>
        {
            var p = Fixture();
            var pointer = Path.Combine(Folder("Пуск"), "pointer.json");
            p.ReadOnlyCatalog = Path.Combine(Folder("Справочник"), "my.json");
            File.WriteAllText(p.ReadOnlyCatalog, "{");
            Throws<InputException>(() => SettingsStore.Prepare(p, pointer, null));
            JsonFile.Write(p.ReadOnlyCatalog, Simulation.Catalog);
            var x = SettingsStore.Commit(SettingsStore.Prepare(p, pointer, null), true);
            Throws<InputException>(() => SettingsStore.SaveCatalog(x, AccountList.Empty));
            File.WriteAllText(p.ConfigFile, "false");
            Throws<InputException>(() => SettingsStore.Follow(pointer));
        });
        Run("UNC / device namespace / alternate streams / D5 destination protection", () =>
        {
            foreach (var s in new[] { @"\\example.invalid\share\x", @"\\?\UNC\example.invalid\share",
                @"\\.\pipe\test", @"C:\..\example", @"C:\temp\file:stream", "file://example.invalid", @"C:\NUL.log" })
                Throws<InputException>(() => Paths.LocalOnly(s));
            var p = Fixture();
            p.Overrides[Place.State] = Path.Combine(p.Logs[0], "test");
            Throws<InputException>(() => Paths.CheckLayout(p));
            p.Overrides[Place.State] = @"\\example.invalid\share";
            Throws<InputException>(() => Paths.CheckLayout(p, ShareGrant.ForConfirmation(@"\\example.invalid\share")));
            p = Fixture(Mode.Shared);
            p.Overrides[Place.Exchange] = @"\\example.invalid\share";
            Throws<InputException>(() => Paths.CheckLayout(p, null));
            Paths.CheckLayout(p, ShareGrant.ForConfirmation(@"\\example.invalid\share")); // lexical validation only
        });
        Run("Demo cannot open external sources or publish", () =>
        {
            var p = Fixture(Mode.Demo);
            var data = SettingsStore.Commit(SettingsStore.Prepare(p, Path.Combine(Folder("Демо"), "p.json"), null), true);
            using var s = new MonitorSession(data, (_,_,_) => throw new Exception());
            Eq(4, s.Tick(DateTimeOffset.UtcNow.AddSeconds(1)).Board.Connected);
            True(!Directory.Exists(p.Dir(Place.Exchange)));
            p.Logs.Add(@"\\example.invalid\share");
            Throws<InputException>(() => Paths.CheckLayout(p));
            Throws<InputException>(() => new Exchange(p, 1, null));
        });
    }
}
