using D5Monitor.Core;
using System.Text;
using System.Text.Json;

namespace D5Monitor.Tests;

internal static partial class Program
{
    static void ReviewTests()
    {
        Run("An offline notice supersedes an older idle update, including after reload", () =>
        {
            var p = Fixture();
            var active = new Pulse(1, p.Installation, 1, p.Employee, p.PC, Epoch, Observation.Active,
                [new("render-01", Epoch, false)]);
            var off = active with { Updated = Epoch.AddSeconds(4), State = Observation.Offline, Active = [] };
            var f = new Fleet();
            f.Receive(active, Epoch);
            f.Begin(); f.Receive(off, off.Updated);
            var restored = new Fleet();
            restored.Restore(JsonFile.Copy(f.Snapshot));
            foreach (var fleet in new[] { f, restored })
            {
                var old = off with { Updated = Epoch.AddSeconds(3), State = Observation.Idle };
                fleet.Begin(); fleet.Receive(old, Epoch.AddSeconds(5));
                var board = StatusEngine.Calculate(p, Simulation.Catalog, fleet.Views(Epoch.AddSeconds(5), 20), Epoch);
                Eq(0, board.Available);
                True(board.Rows.Any(x => x.Account == "D5 — 01" && x.Kind == Availability.Lost));
                fleet.Begin(); fleet.Receive(off, Epoch.AddSeconds(6));
                True(!fleet.Views(Epoch.AddSeconds(6), 20).Single().Fresh);
                var idle = old with { Updated = Epoch.AddSeconds(7) };
                fleet.Begin(); fleet.Receive(idle, idle.Updated);
                True(fleet.Views(idle.Updated, 20).Single().Fresh);
            }
        });
        Run("A timestamp collision requires a newer status", () =>
        {
            var f = new Fleet();
            var idle = new Pulse(1, Guid.NewGuid(), 1, "Анна", "ПК", Epoch, Observation.Idle, []);
            f.Receive(idle, Epoch);
            f.Begin(); f.Receive(idle with { State = Observation.Unknown }, Epoch);
            f.Begin(); f.Receive(idle, Epoch.AddSeconds(1));
            True(!f.Views(Epoch.AddSeconds(1), 20).Single().Fresh);
            f.Begin(); f.Receive(idle with { Updated = Epoch.AddSeconds(2) }, Epoch.AddSeconds(2));
            True(f.Views(Epoch.AddSeconds(2), 20).Single().Fresh);
        });
        Run("Malformed or duplicate snapshots are rejected as a unit", () =>
        {
            var f = new Fleet();
            var last = new Remembered(new(1, Guid.NewGuid(), 1, "Анна", "ПК", Epoch, Observation.Idle, []), Epoch);
            Throws<InputException>(() => f.Restore([last, last with { Seen = DateTimeOffset.MaxValue }]));
            Eq(0, f.Snapshot.Count);
            Throws<InputException>(() => f.Restore([last, last]));
            Eq(0, f.Snapshot.Count);
        });
        Run("Malformed enum values, invisible labels and incomplete settings fail validation", () =>
        {
            var json = JsonFile.Encode(new Pulse(1, Guid.NewGuid(), 1, "Anna", "P", Epoch, Observation.Idle, []));
            foreach (string value in new[] { "Idle,Idle", "Idle,Unknown", "0", " idle " })
                Throws<JsonException>(() => JsonFile.Decode<Pulse>(Encoding.UTF8.GetBytes(
                    Encoding.UTF8.GetString(json).Replace("\"Idle\"", $"\"{value}\""))));
            True(!Names.Label("ПК\u2028Другой") && !Names.Label("ПК\u2029Другой") && !Names.Label("\u2067ПК"));
            Throws<JsonException>(() => JsonFile.Decode<Profile>("{}"u8));
        });
        Run("After manual logout a partial login or malformed header blocks idle", () =>
        {
            var p = Fixture(); var e = Editor();
            string file = Log(p, e, Meta(e.Pid) + Success() + Click + Clear + Empty + Blank + Cleared);
            using var s = Source(p, [e]);
            True(s.Read(Epoch).SignedOut);
            File.AppendAllText(file, Head[..30]);
            True(s.Read(Epoch.AddSeconds(1)).Uncertain);
            File.AppendAllText(file, Head[30..].Replace("debugstr", "unsupported"));
            True(s.Read(Epoch.AddSeconds(2)).Uncertain);
            File.AppendAllText(file, Success(UserB));
            Eq(UserB, s.Read(Epoch.AddSeconds(3)).Detected.Single().Id);
        });
        Run("A later empty journal cannot carry an old logout into the new file", () =>
        {
            var p = Fixture(); var proc = Editor();
            Log(p, proc, Meta(proc.Pid) + Click + Clear + Empty + Blank + Cleared);
            Log(p, proc, Meta(proc.Pid), Epoch.AddSeconds(4));
            using var src = Source(p, [proc]);
            var report = src.Read(Epoch.AddSeconds(5));
            True(!report.SignedOut && report.Uncertain);
        });
        Run("Profile approval does not travel with copied or edited pointers", () =>
        {
            var p = Fixture();
            var ptr = Path.Combine(Folder("Подтверждение"), "run.pointer.json");
            SettingsStore.Commit(SettingsStore.Prepare(p, ptr, null), true);
            True(SettingsStore.Follow(ptr)!.Value.Trusted);
            string copy = Path.Combine(Path.GetDirectoryName(ptr)!, "copy.pointer.json");
            File.Copy(ptr, copy);
            True(!SettingsStore.Follow(copy)!.Value.Trusted);
            var original = JsonFile.Read<ProfileLink>(ptr);
            JsonFile.Write(ptr, original with { Approval = "not-a-proof" });
            True(!SettingsStore.Follow(ptr)!.Value.Trusted);
            JsonFile.Write(ptr, original with { Format = 1, Approval = "" });
            True(!SettingsStore.Follow(ptr)!.Value.Trusted);
            JsonFile.Write(ptr, original);
            p.Logs = [Folder("Новая папка")];
            JsonFile.Write(p.ConfigFile, p);
            True(!SettingsStore.Follow(ptr)!.Value.Trusted);
        });
        Run("Network consent is scoped to one tree without opening it", () =>
        {
            const string root = @"\\example.invalid\team\monitor";
            var grant = ShareGrant.ForConfirmation(root);
            Eq(root, Paths.Guard(root, grant));
            Eq(root + @"\abc", Paths.Guard(root + @"\abc", grant));
            foreach (var other in new[] { @"\\example.invalid\team", root + "-copy",
                @"\\example.invalid\other", @"\\other.invalid\team\monitor", root + @"\..\else" })
                Throws<InputException>(() => Paths.Guard(other, grant));
            foreach (var path in new[] { @"\\example.invalid\IPC$", @"\\example.invalid\pipe\test",
                @"\\example.invalid@SSL\webdav", @"\\example.invalid\DavWWWRoot", @"C:\AUX .json", "C:\\abc\u202E.exe" })
                Throws<InputException>(() => Paths.IsNetwork(path));
            var p = Fixture();
            Throws<InputException>(() => Paths.Destination(p, root, grant));
        });
        Run("Rollback after failed final linkPath replacement leaves no orphan profile", () =>
        {
            var original = Fixture();
            var ptr = Path.Combine(Folder("Транзакция"), "run.pointer.json");
            var loaded = SettingsStore.Commit(SettingsStore.Prepare(original, ptr, null), true);
            var next = original.Copy();
            next.Root = Folder("Новый профиль");
            var plan = SettingsStore.Prepare(next, ptr, null, loaded.File);
            using (var locked = new FileStream(ptr, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                Throws<InputException>(() => SettingsStore.Commit(plan, true));
                True(!File.Exists(next.ConfigFile) && !File.Exists(next.AccountsFile));
                True(!Directory.EnumerateFiles(next.Root, "*.tmp", SearchOption.AllDirectories).Any());
                var edited = original.Copy();
                edited.Employee = "Ирина";
                var change = SettingsStore.Prepare(edited, ptr, null, original.ConfigFile);
                Throws<InputException>(() => SettingsStore.Commit(change, true));
            }
            var restored = SettingsStore.Follow(ptr)!.Value;
            True(restored.Trusted); Eq(original.Employee, restored.Profile.Employee);
            SettingsStore.Commit(SettingsStore.Prepare(next, ptr, null, loaded.File), true);
            Eq(next.ConfigFile, SettingsStore.Follow(ptr)!.Value.File);
        });
        Run("Export and diagnostic log never overwrite an unrelated file", () =>
        {
            var p = Fixture();
            var dir = Directory.CreateDirectory(p.Dir(Place.Diagnostics)).FullName;
            string file = Path.Combine(dir, "monitor.errors.txt");
            File.WriteAllText(file, "external");
            True(!Diagnostics.Record(p, Diagnostics.Fault.Store, new IOException("NOT_FOR_OUTPUT")));
            Eq("external", File.ReadAllText(file));
            foreach (string name in new[] { "accounts.json", "profile.json", "D5Monitor.pointer.json",
                "demo.profile.json", new NodeId(Guid.NewGuid(), 2).FileName, "other.txt" })
                Throws<InputException>(() => Diagnostics.ReportFile(p, Path.Combine(dir, name)));
            var target = Diagnostics.ReportFile(p, Path.Combine(dir, "отчёт.json"));
            File.WriteAllText(target, "raced");
            Throws<IOException>(() => JsonFile.WriteBytes(target, [], replace: false));
            Throws<InputException>(() => Diagnostics.ReportFile(p, target));
            Eq("raced", File.ReadAllText(target));
        });
        Run("Changing a catalog between review and save discards the plan", () =>
        {
            var p = Fixture();
            string ptr = Path.Combine(Folder("Указатель"), "run.pointer.json");
            var setup = SettingsStore.Commit(SettingsStore.Prepare(p, ptr, null), true);
            var edit = p.Copy(); edit.Employee = "Другая запись";
            var plan = SettingsStore.Prepare(edit, ptr, null, setup.File);
            JsonFile.Write(p.AccountsFile, Simulation.Catalog);
            Throws<InputException>(() => SettingsStore.Commit(plan, true));
            Eq(p.Employee, SettingsStore.Follow(ptr)!.Value.Profile.Employee);
            Throws<InputException>(() => SettingsStore.SaveCatalog(setup, AccountList.Empty));
        });
        Run("A newer log disappearing cannot replay an older signed-out result", () =>
        {
            var p = Fixture(); var e = Editor();
            Log(p, e, Meta(e.Pid) + Click + Clear + Empty + Blank + Cleared);
            string newer = Log(p, e, Meta(e.Pid) + Success(UserB), Epoch.AddSeconds(1));
            using var src = Source(p, [e]);
            Eq(UserB, src.Read(Epoch.AddSeconds(2)).Detected.Single().Id);
            File.Move(newer, newer + ".old");
            var result = src.Read(Epoch.AddSeconds(3));
            True(!result.SignedOut && result.Uncertain);
        });
        Run("Stalled refresh expires peers individually and rejects clock rollback", () =>
        {
            var p = Fixture(Mode.Shared);
            var me = new Pulse(1, p.Installation, 1, "Я", "Первый", Epoch, Observation.Idle, []);
            var peer = me with { Installation = Guid.NewGuid(), Updated = Epoch.AddSeconds(-19), PC = "Второй" };
            p.Expected.Add(new(peer.Installation, peer.PC));
            var settings = new Loaded(p, Simulation.Catalog, p.ConfigFile, null);
            var f = new Fleet(); f.Receive(me, Epoch); f.Receive(peer, Epoch);
            var board = StatusEngine.Calculate(p, settings.Catalog, f.Views(Epoch, 20), Epoch);
            var frame = new Frame(Epoch, board, Inspection.Empty, "", "", []);
            Eq(5, Freshness.Refresh(frame, settings, Epoch, out var deadline).Board.Available);
            Eq(Epoch.AddSeconds(1), deadline);
            var partial = Freshness.Refresh(frame, settings, Epoch.AddSeconds(1), out var next);
            Eq(1, partial.Board.Connected); Eq(0, partial.Board.Available);
            Eq(Epoch.AddSeconds(20), next);
            var stalled = Freshness.Refresh(frame, settings, Epoch.AddSeconds(20), out _);
            Eq(0, stalled.Board.Connected); True(stalled.Inspection.Failed);
            Eq(0, Freshness.Refresh(frame, settings, Epoch.AddSeconds(-10), out _).Board.Available);
        });
        Run("Lost or edited catalog invalidates availability until restored", () =>
        {
            var p = Fixture();
            var ptr = Path.Combine(Folder("Профиль"), "test.pointer.json");
            var loaded = SettingsStore.Commit(SettingsStore.Prepare(p, ptr, null, initial: Simulation.Catalog), true);
            using var s = new MonitorSession(loaded, (x, saved, _) => Source(x, [], saved), 1);
            Eq(5, s.Tick(Epoch).Board.Available);
            var backup = p.AccountsFile + ".backup";
            File.Move(p.AccountsFile, backup);
            Eq(0, s.Tick(Epoch.AddSeconds(1)).Board.Available);
            JsonFile.Write(p.AccountsFile, AccountList.Empty);
            Eq(0, s.Tick(Epoch.AddSeconds(2)).Board.Available);
            File.Move(backup, p.AccountsFile, true);
            Eq(5, s.Tick(Epoch.AddSeconds(3)).Board.Available);
            File.WriteAllText(p.AccountsFile, "{");
            Eq(0, s.Tick(Epoch.AddSeconds(4)).Board.Available);
        });
        Run("No numeric identity or log directory in state, including unbound sessions", () =>
        {
            var p = Fixture(); var e = Editor(); var e2 = Editor(21);
            string ptr = Path.Combine(Folder("Защита"), "run.pointer.json");
            Log(p, e, Meta(e.Pid) + Success(UserA)); Log(p, e2, Meta(e2.Pid) + Success("121299991111"));
            var loaded = SettingsStore.Commit(SettingsStore.Prepare(p, ptr, null, initial: Simulation.Catalog), true);
            using var s = new MonitorSession(loaded, (x, saved, _) => Source(x, [e, e2], saved), 1);
            Eq(1, s.Tick(Epoch).Unbound.Count);
            var cp = JsonFile.Read<Checkpoint>(p.StateFile);
            Eq(2, cp.Positions.Count);
            True(cp.Positions.All(pos => pos.VerifiedId == null && pos.Path == Path.GetFileName(pos.Path)));
            Eq(1, cp.Positions.Count(pos => pos.AccountKey == "render-01"));
            string raw = File.ReadAllText(p.StateFile);
            True(!raw.Contains("\"" + UserA + "\"") && !raw.Contains("121299991111") && !raw.Contains("FICT_"));
        });
        Run("Shared folder changes keep old peer history out of the new workspace", () =>
        {
            var p = Fixture(Mode.Shared);
            var ptr = Path.Combine(Folder("Запуск"), "test.pointer.json");
            var loaded = SettingsStore.Commit(SettingsStore.Prepare(p, ptr, null, initial: Simulation.Catalog), true);
            var remote = new Pulse(1, Guid.NewGuid(), 1, "Анна", "Старый ПК", Epoch, Observation.Active,
                [new("render-01", Epoch, true)]);
            JsonFile.Write(Path.Combine(p.Dir(Place.Exchange), remote.Node.FileName), remote);
            MonitorSession Open(Loaded l) => new(l, (x, saved, _) => Source(x, [], saved), 1);
            using (var first = Open(loaded)) Eq(4, first.Tick(Epoch).Board.Available);
            var changed = p.Copy();
            changed.Overrides[Place.Exchange] = Folder("Другая площадка");
            var next = SettingsStore.Commit(SettingsStore.Prepare(changed, ptr, null, loaded.File), true);
            using var second = Open(next);
            var fresh = second.Tick(Epoch.AddSeconds(2));
            True(!fresh.Board.Nodes.Any(x => x.Node == remote.Node)); Eq(5, fresh.Board.Available);
        });
        Run("Different files for the exact same launch and time require review", () =>
        {
            var p = Fixture(); var a = Editor();
            var first = Log(p, a, Meta(a.Pid) + Success());
            p.Logs.Add(Folder("Другой источник"));
            File.WriteAllText(Path.Combine(p.Logs[1], Path.GetFileName(first)), Meta(a.Pid) + Success(UserB));
            using var s = Source(p, [a]);
            var uncertain = s.Read(Epoch);
            True(uncertain.Uncertain && uncertain.Detected.Count == 0);
        });
        Run("Unknown pointer is kept intact unless the wizard explicitly approves its replacement", () =>
        {
            var p = Fixture();
            var ptr = Path.Combine(Folder("Настройки"), "test.pointer.json");
            File.WriteAllText(ptr, "unrelated");
            var plan = SettingsStore.Prepare(p, ptr, null);
            True(plan.UnknownLink);
            Throws<InputException>(() => SettingsStore.Commit(plan, true));
            Eq("unrelated", File.ReadAllText(ptr));
            True(!File.Exists(p.ConfigFile));
            SettingsStore.Commit(plan, true, replaceUnknownLink: true);
            True(SettingsStore.Follow(ptr)!.Value.Trusted);
        });
        Run("A disappeared source or unapproved directory creation preserves the live profile", () =>
        {
            var p = Fixture();
            var ptr = Path.Combine(Folder("Настройки"), "test.pointer.json");
            var live = SettingsStore.Commit(SettingsStore.Prepare(p, ptr, null), true);
            var modified = p.Copy(); modified.Employee = "Сергей";
            var plan = SettingsStore.Prepare(modified, ptr, null, live.File);
            string backup = modified.Render + ".old";
            File.Move(modified.Render, backup);
            Throws<InputException>(() => SettingsStore.Commit(plan, true));
            File.Move(backup, modified.Render);
            string removed = p.Dir(Place.Export);
            Directory.Delete(removed, false);
            Throws<InputException>(() => SettingsStore.Commit(plan, true));
            True(!Directory.Exists(removed));
            Eq(p.Employee, SettingsStore.Follow(ptr)!.Value.Profile.Employee);
        });
        Run("An offline peer is checkpointed immediately even between heartbeats", () =>
        {
            var p = Fixture(Mode.Shared);
            var ptr = Path.Combine(Folder("Профиль"), "test.pointer.json");
            var loaded = SettingsStore.Commit(SettingsStore.Prepare(p, ptr, null, initial: Simulation.Catalog), true);
            var remote = new Pulse(1, Guid.NewGuid(), 1, "Юлия", "Макет 2", Epoch, Observation.Active,
                [new("render-01", Epoch, true)]);
            string path = Path.Combine(p.Dir(Place.Exchange), remote.Node.FileName);
            JsonFile.Write(path, remote);
            MonitorSession Start() => new(loaded, (x, saved, _) => Source(x, [], saved), 1);
            using (var first = Start())
            {
                Eq(4, first.Tick(Epoch).Board.Available);
                JsonFile.Write(path, remote with { State = Observation.Offline, Active = [], Updated = Epoch.AddSeconds(2) });
                Eq(0, first.Tick(Epoch.AddSeconds(2)).Board.Available);
            }
            JsonFile.Write(path, remote with { State = Observation.Idle, Active = [], Updated = Epoch.AddSeconds(1) });
            using var second = Start();
            var after = second.Tick(Epoch.AddSeconds(3));
            Eq(0, after.Board.Available);
            True(after.Board.Rows.Any(row => row.Employee == "Юлия" && row.Kind == Availability.Lost));
        });
        Run("A lost journal does not resurrect an older exit across monitor restart", () =>
        {
            var p = Fixture(); var e = Editor();
            var ptr = Path.Combine(Folder("Профиль"), "test.pointer.json");
            var loaded = SettingsStore.Commit(SettingsStore.Prepare(p, ptr, null, initial: Simulation.Catalog), true);
            Log(p, e, Meta(e.Pid) + Click + Clear + Empty + Blank + Cleared);
            string next = Log(p, e, Meta(e.Pid) + Success(UserA), Epoch.AddSeconds(1));
            MonitorSession Start() => new(loaded, (x, saved, _) => Source(x, [e], saved), 1);
            using (var first = Start()) Eq(4, first.Tick(Epoch.AddSeconds(2)).Board.Available);
            File.Move(next, next + ".old");
            for (int i = 3; i <= 5; i++)
            {
                using var second = Start();
                Eq(0, second.Tick(Epoch.AddSeconds(i)).Board.Available);
                var state = JsonFile.Read<Checkpoint>(p.StateFile);
                Eq(0, state.Positions.Count);
                Eq(Epoch.AddSeconds(1), state.Heads!.Single().Created);
            }
            Log(p, e, Meta(e.Pid) + Success(UserB), Epoch.AddSeconds(6));
            using var last = Start();
            Eq(UserB, last.Tick(Epoch.AddSeconds(7)).Inspection.Detected.Single().Id);
        });
        Run("Demo refuses a real catalog even with matching aliases", () =>
        {
            var p = Fixture(Mode.Demo);
            var ptr = Path.Combine(Folder("Демо"), "test.pointer.json");
            SettingsStore.Commit(SettingsStore.Prepare(p, ptr, null), true);
            JsonFile.Write(p.AccountsFile, new AccountList(1, [new("render-01", "Посторонний", "110")]));
            Throws<InputException>(() => SettingsStore.Resume(p, p.ConfigFile, null));
            Throws<InputException>(() => SettingsStore.Prepare(p, ptr, null, p.ConfigFile));
        });
        Run("Background pause does not overlap cycles and resumes the same source", () =>
        {
            var p = Fixture();
            var ptr = Path.Combine(Folder("Ожидание"), "test.pointer.json");
            var loaded = SettingsStore.Commit(SettingsStore.Prepare(p, ptr, null), true);
            using var started = new ManualResetEventSlim();
            using var release = new ManualResetEventSlim();
            using var completed = new ManualResetEventSlim();
            int scans = 0;
            using var session = new MonitorSession(loaded, (x, saved, wake) => new D5Source(x, saved, wake, _ =>
            {
                Interlocked.Increment(ref scans); started.Set(); release.Wait(5000);
                return new([], false);
            }), 1);
            session.Changed += _ => completed.Set();
            try
            {
                session.Start(); True(started.Wait(4000));
                True(!session.PauseAsync(TimeSpan.FromMilliseconds(20)).GetAwaiter().GetResult());
                release.Set(); True(completed.Wait(4000));
                True(session.PauseAsync(TimeSpan.FromSeconds(4)).GetAwaiter().GetResult());
                completed.Reset();
                int before = scans; session.Wake(); True(!completed.Wait(100)); Eq(before, scans);
                session.Resume(); True(completed.Wait(4000)); True(scans > before);
            }
            finally
            {
                release.Set();
                True(session.Stop().Wait(4000));
            }
        });
        Run("Quoted and unrelated records cannot impersonate an authentication event", () =>
        {
            foreach (string prefix in new[] { "projectName=\"", "TeamLock] ", "TransferToFusionCB] ", "author=" })
            {
                var parser = new VerifyParser(11, Epoch);
                Feed(parser, Meta(11) + prefix + Success(UserA));
                Eq(0, parser.Successes);
            }
            var old = new VerifyParser(11, Epoch);
            Feed(old, "I" + Epoch.AddMinutes(-60).ToLocalTime().ToString("MMdd HH:mm:ss.ffffff") + " " + Meta(11) + Success());
            True(old.WrongPid && old.Successes == 0);
        });
        Run("Interleaved, corrupt or delayed logout cannot prove idle", () =>
        {
            var parser = new VerifyParser(11, Epoch);
            Feed(parser, Meta(11) + Success() + Click + Clear + Empty + Head +
                "reponsedata: \"invalid\"\n" + Tail.Replace("success", "") + Cleared);
            True(!parser.SignedOut);
            Feed(parser, Click + Clear + Empty + Head + "reponsedata: \"\"\n" + Tail.Replace("success", "") + Cleared);
            True(parser.SignedOut);
            Feed(parser, Success() + Click + Clear + Empty);
            foreach (string line in (Blank + Cleared).Split('\n'))
                parser.Accept(Encoding.UTF8.GetBytes(line), Epoch.AddMinutes(10));
            True(!parser.SignedOut);
        });
        Run("Per-poll byte budget, large records and an incomplete final line", () =>
        {
            var p = Fixture(); var e = Editor(); string log = Log(p, e, Meta(e.Pid) + Success(UserA));
            using (var stream = new FileStream(log, FileMode.Append, FileAccess.Write))
            {
                byte[] large = new byte[1024 * 1024];
                Array.Fill(large, (byte)'x');
                for (int i = 0; i < 17; i++) stream.Write(large);
                stream.WriteByte((byte)'\n');
                stream.Write(Encoding.UTF8.GetBytes(Success(UserB)));
            }
            using var src = Source(p, [e]);
            var initial = src.Read(Epoch);
            True(initial.Uncertain && initial.Detected.Count == 0 && initial.Files.Single().Pending);
            Eq(16L * 1024 * 1024, src.ParsedBytes);
            var complete = src.Read(Epoch.AddSeconds(1));
            Eq(UserB, complete.Detected.Single().Id);
            Eq(new FileInfo(log).Length, src.ParsedBytes);
            File.AppendAllText(log, "unrelated partial");
            True(src.Read(Epoch.AddSeconds(2)).Uncertain);
            File.AppendAllText(log, " record\n");
            Eq(UserB, src.Read(Epoch.AddSeconds(3)).Detected.Single().Id);
        });
        Run("Malformed exchanges cannot grow remembered history without bound", () =>
        {
            var f = new Fleet();
            for (int i = 0; i < 550; i++)
            {
                f.Begin();
                f.Receive(new(1, Guid.NewGuid(), 1, "Тест", "ПК", Epoch, Observation.Idle, []), Epoch);
            }
            Eq(512, f.Snapshot.Count);
            True(f.Views(Epoch, 20).All(n => !n.Fresh));
        });
        Run("An outgoing timestamp rollback never overwrites a newer status", () =>
        {
            var p = Fixture(Mode.Shared);
            string dir = Directory.CreateDirectory(p.Dir(Place.Exchange)).FullName;
            var peer = new Exchange(p, 1, null);
            var active = new Pulse(1, p.Installation, 1, "Юлия", "ПК", Epoch, Observation.Active,
                [new("render-01", Epoch, true)]);
            peer.Publish(active);
            var idle = active with { State = Observation.Idle, Active = [] };
            Throws<InputException>(() => peer.Publish(idle));
            Throws<InputException>(() => peer.Publish(idle with { Updated = Epoch.AddDays(-1) }));
            string file = Path.Combine(dir, active.Node.FileName);
            Eq(Observation.Active, JsonFile.Read<Pulse>(file).State);
            True(peer.Publish(idle with { Updated = Epoch.AddMilliseconds(10) }));
        });
        Run("D5 JSON cannot be used as a monitor profile, link or catalog", () =>
        {
            var p = Fixture();
            var dir = Directory.CreateDirectory(Path.Combine(Folder("Метаданные"), "D5Config")).FullName;
            var file = Path.Combine(dir, "accounts.json");
            JsonFile.Write(file, Simulation.Catalog);
            Throws<InputException>(() => SettingsStore.ReadCatalog(file));
            p.ReadOnlyCatalog = Path.Combine(p.Logs.Single(), "other.json");
            JsonFile.Write(p.ReadOnlyCatalog, Simulation.Catalog);
            Throws<InputException>(() => Paths.CheckLayout(p));
            Throws<InputException>(() => SettingsStore.ReadCatalog(p.ReadOnlyCatalog, p));
            string profile = Path.Combine(dir, "profile.json");
            JsonFile.Write(profile, p);
            Throws<InputException>(() => SettingsStore.ReadProfile(profile));
            Throws<InputException>(() => SettingsStore.Follow(Path.Combine(dir, "x.pointer.json")));
        });
        Run("Diagnostic folder outage queues only safe categories and recovers", () =>
        {
            var p = Fixture();
            var ptr = Path.Combine(Folder("Диагностика"), "test.pointer.json");
            var loaded = SettingsStore.Commit(SettingsStore.Prepare(p, ptr, null), true);
            string dir = p.Dir(Place.Diagnostics);
            Directory.Delete(dir, false);
            using var s = new MonitorSession(loaded, (x, saved, wake) => new D5Source(x, saved, wake, _ =>
                throw new IOException("PRIVATE_FIXTURE")), 1);
            True(s.Tick(Epoch).Error.Contains("диагностики"));
            Directory.CreateDirectory(dir);
            var after = s.Tick(Epoch.AddSeconds(6));
            True(!after.Error.Contains("диагностики")); Eq(0, after.Board.Available);
            s.Tick(Epoch.AddSeconds(12));
            string[] lines = File.ReadAllLines(Path.Combine(dir, "monitor.errors.txt"));
            Eq(1, lines.Length); True(!lines[0].Contains("PRIVATE_FIXTURE") && lines[0].EndsWith("Read IO"));
        });
        Run("A locked then restored shared directory never confirms a free account during outage", () =>
        {
            var p = Fixture(Mode.Shared);
            var ptr = Path.Combine(Folder("Обмен"), "test.pointer.json");
            var loaded = SettingsStore.Commit(SettingsStore.Prepare(p, ptr, null, initial: Simulation.Catalog), true);
            using var s = new MonitorSession(loaded, (x, saved, _) => Source(x, [], saved), 1);
            Eq(5, s.Tick(Epoch).Board.Available);
            var dir = p.Dir(Place.Exchange);
            var original = Directory.GetFiles(dir).Single();
            File.Move(original, original + ".saved");
            File.Move(original + ".saved", Path.Combine(p.Root, "saved-status.json"));
            Directory.Delete(dir, false);
            var missing = s.Tick(Epoch.AddSeconds(5));
            Eq(0, missing.Board.Available); True(missing.Error.Contains(dir));
            Directory.CreateDirectory(dir);
            Eq(5, s.Tick(Epoch.AddSeconds(6)).Board.Available);
            True(File.Exists(original));
        });
        Run("An unreadable rotation and temporary process scan failure cannot revive an earlier logout", () =>
        {
            var p = Fixture();
            var e = Editor();
            var ptr = Path.Combine(Folder("Несколько запусков"), "test.pointer.json");
            var loaded = SettingsStore.Commit(SettingsStore.Prepare(p, ptr, null, initial: Simulation.Catalog), true);
            Log(p, e, Meta(e.Pid) + Click + Clear + Empty + Blank + Cleared);
            string later = Log(p, e, Meta(e.Pid) + Success(), Epoch.AddSeconds(1));
            bool scanFailure = false;
            MonitorSession Start() => new(loaded, (x, saved, wake) => new D5Source(x, saved, wake, _ =>
                scanFailure ? new([], true) : new([e], false)), 1);
            using (var locked = new FileStream(later, FileMode.Open, FileAccess.Read, FileShare.None))
            using (var monitor = Start())
            {
                Eq(0, monitor.Tick(Epoch.AddSeconds(2)).Board.Available);
                scanFailure = true;
                Eq(0, monitor.Tick(Epoch.AddSeconds(3)).Board.Available);
            }
            File.Move(later, later + ".retired");
            scanFailure = false;
            using var next = Start();
            Eq(0, next.Tick(Epoch.AddSeconds(4)).Board.Available);
        });
        Run("Concurrent replacements expose only complete local JSON files", () =>
        {
            var p = Fixture(Mode.Shared);
            string dir = Directory.CreateDirectory(p.Dir(Place.Exchange)).FullName;
            var first = new Pulse(1, p.Installation, 1, "Проверка", "Макет", Epoch, Observation.Idle, []);
            string path = Path.Combine(dir, first.Node.FileName);
            JsonFile.Write(path, first);
            using var ready = new ManualResetEventSlim();
            var writer = Task.Run(() =>
            {
                ready.Wait();
                for (int i = 1; i <= 100; ++i)
                {
                    bool active = i % 2 == 1;
                    JsonFile.Write(path, first with
                    {
                        Updated = Epoch.AddSeconds(i),
                        State = active ? Observation.Active : Observation.Idle,
                        Active = active ? [new("render-01", Epoch, true)] : []
                    });
                }
            });
            try
            {
                ready.Set();
                for (int i = 0; i < 250; i++)
                {
                    var pulse = JsonFile.Read<Pulse>(path).Check(first.Node);
                    int n = (int)(pulse.Updated - Epoch).TotalSeconds;
                    Eq(n % 2, pulse.Active.Count);
                }
            }
            finally { writer.GetAwaiter().GetResult(); }
            Eq(Epoch.AddSeconds(100), JsonFile.Read<Pulse>(path).Updated);
            Eq(1, Directory.GetFiles(dir).Length);
        });
    }
}
