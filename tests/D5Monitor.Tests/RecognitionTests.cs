using D5Monitor.Core;
using System.Diagnostics;
using System.Text;
using System.Text.Json;

namespace D5Monitor.Tests;

internal static partial class Program
{
    const string UserA = "9000001", UserB = "9000002";
    const string Head = "test.cpp:4] LoginFunction::OnVerifyResponse] OnVerifyResponse:goo.gle/debugstr\n";
    const string Tail = "test.cpp:8] LoginFunction::OnVerifyResponse] RETURN CODE: 0 return msg: success\n";
    const string ResponseEnd = "test.cpp:11] LoginFunction::OnVerifyResponse] CMsgVerifyTokenResponse reponse end : goo.gle/debugstr\n";
    const string Email = "username: \"fake-login@example.invalid\"\n";
    const string Invalid = "[LoginDiag] VerifyToken local invalid.\n";
    const string Hints = "[LoginDiag] d5VerifyToken send response to view.\n" +
        "[LoginDiag] responseEmpty=0 tokenStatus=0\nCVerifyToken::MessageHandleImp] verify token usrname: fake-login@example.invalid\n";

    static string Meta(int pid) => $"MiniDumper::MiniDumper] pid : {pid}\nInstallerVersion: 3.1.1.0758\n";
    static string Data(string id, bool success = true, int code = 0)
    {
        string json = "{\"data\":{\"userId\":" + id + ",\"username\":\"not-an-id\",\"password\":\"FICT_PASS_431\",\"token\":\"FICT_TOKEN_716\"}," +
            $"\"success\":{(success ? "true" : "false")},\"code\":{code},\"msg\":\"success\"}}";
        return "reponsedata: " + JsonSerializer.Serialize(json).Replace("\\u0022", "\\\"") + "\n";
    }
    static string Success(string id = UserA) => Head + "uuid: \"example\"\n" + Email + Data(id) + Tail;
    static ProcessInfo Editor(int pid = 1701, DateTimeOffset? start = null) =>
        new(pid, "example.exe", start ?? Epoch, "3.1.1.0758", false);
    static string Log(Profile p, ProcessInfo editor, string content, DateTimeOffset? fileTime = null)
    {
        string stamp = (fileTime ?? editor.Started).ToLocalTime().ToString("yyyyMMdd-HHmmss");
        var path = Path.Combine(p.Logs[0], $"service_{stamp}.{editor.Pid}.log");
        File.WriteAllText(path, content, new UTF8Encoding(false));
        return path;
    }
    static D5Source Source(Profile p, List<ProcessInfo> processes, List<JournalPosition>? saved = null) =>
        new(p, saved ?? [], () => {}, _ => new([.. processes], false));
    static void Feed(VerifyParser parser, string text)
    {
        foreach (var line in text.Split('\n')) parser.Accept(Encoding.UTF8.GetBytes(line), Epoch.AddMinutes(1));
    }

    static partial void AdditionalTests()
    {
        Run("3.1.1: four successful responses with end markers retain the current editor and mail binding", () =>
        {
            var p = Fixture();
            var launcher = Editor(1600) with { Name = "D5Launcher.exe", Launcher = true };
            var editor = Editor() with { Name = "d5_launcher.exe", ParentPid = launcher.Pid };
            var engine = Editor(1702) with { Name = "d5_immerse.exe", ParentPid = editor.Pid };
            var catalog = MailCatalog.Prepare(AccountList.Empty, "fake-login@example.invalid").Result;
            string block = Hints + Success() + "\n\n" + ResponseEnd;
            var path = Log(p, editor, Meta(editor.Pid) + string.Concat(Enumerable.Repeat(block, 4)));
            using var source = Source(p, [launcher, editor, engine]);
            var result = source.Read(Epoch);
            var journal = result.Files.Single();
            Eq(4, journal.Messages); Eq(4, journal.Successes); Eq(0, journal.Exits);
            Eq(1, result.Detected.Count); True(!result.Uncertain);
            var pulse = Recognizer.ToPulse(p, catalog, 1, result, Epoch);
            Eq(Observation.Active, pulse.State);
            Eq(catalog.Accounts.Single().Key, pulse.Active.Single().Key);
            File.AppendAllText(path, block.Replace("debugstr", "debugonly").Replace("\n", "\r\n"));
            var repeated = source.Read(Epoch.AddSeconds(5));
            Eq(Epoch, repeated.Detected.Single().Since);
            Eq(5, repeated.Files.Single().Successes);
        });
        Run("3.1.1: an appended end marker preserves a good result, never repairs an invalid one", () =>
        {
            var p = Fixture(); var e = Editor();
            var file = Log(p, e, Meta(e.Pid) + Success());
            using var source = Source(p, [e]);
            Eq(UserA, source.Read(Epoch).Detected.Single().Id);
            File.AppendAllText(file, ResponseEnd[..30]);
            True(source.Read(Epoch.AddSeconds(1)).Uncertain);
            File.AppendAllText(file, ResponseEnd[30..]);
            Eq(UserA, source.Read(Epoch.AddSeconds(2)).Detected.Single().Id);
            File.AppendAllText(file, Invalid + ResponseEnd);
            Eq(0, source.Read(Epoch.AddSeconds(3)).Detected.Count);
            File.AppendAllText(file, Success(UserB) + ResponseEnd);
            Eq(UserB, source.Read(Epoch.AddSeconds(4)).Detected.Single().Id);
        });
        Run("End markers alone, inside a block, echoed or malformed cannot confirm or retain an account", () =>
        {
            foreach (string text in new[] {
                ResponseEnd, Success() + Head + Data(UserB) + ResponseEnd + Tail,
                Success() + Head + Data(UserB, false) + Tail + ResponseEnd,
                Success() + Head + Data(UserB) + Tail.Replace("success", "") + ResponseEnd,
                Success() + ResponseEnd.Replace("debugstr", "unknown"),
                Success() + ResponseEnd.TrimEnd() + " bad suffix\n",
                Success() + ResponseEnd + ResponseEnd,
                Success() + Hints + ResponseEnd,
                Success() + "TeamLock " + ResponseEnd,
                Success() + "LoginFunction::OnVerifyResponse] unexpected " + ResponseEnd,
                Success() + Invalid + ResponseEnd })
            {
                var parser = new VerifyParser(1701, Epoch);
                string? active = null;
                parser.Response = (id, _) => active = id;
                Feed(parser, Meta(1701) + text);
                True(active == null && !parser.SignedOut);
            }
        });
        Run("An optional end marker neither replaces logout evidence nor prevents a verified sign-out", () =>
        {
            var parser = new VerifyParser(1701, Epoch);
            Feed(parser, Meta(1701) + Success() + ResponseEnd + Click + Clear + Empty + Blank + ResponseEnd);
            True(!parser.SignedOut); Eq(0, parser.Exits);
            Feed(parser, Cleared);
            True(parser.SignedOut); Eq(1, parser.Exits);
            Feed(parser, Success(UserB) + ResponseEnd);
            True(!parser.SignedOut); Eq(2, parser.Successes);
        });
        Run("Allow-list: attempts and other identities do not authenticate", () =>
        {
            var parser = new VerifyParser(1701, Epoch);
            int received = 0;
            parser.Response = (id, _) => { if (id != null) received++; };
            Feed(parser, Meta(1701) + Hints + Email + Data("555") + Tail +
                "TeamLock favoriteUserId: 410 CheckWorkSetLocked CheckCentre\n" +
                "TransferToFusionCB d5.CMessageLoginInfo\nlist {\nuserId: 1\nusername: \"fake-team@example.invalid\"\n}\n");
            Eq(0, received); Eq(1, parser.Attempts); Eq(2, parser.Confirmations);
            Eq("3.1.1.0758", parser.Installer);
            True(!parser.MailSeen);
            Feed(parser, Success().Replace("debugstr", "debugonly"));
            Eq(1, received); True(parser.MailSeen);
        });
        Run("Errors: blank return / invalid JSON / nonzero / false / unrelated / invalid token", () =>
        {
            foreach (var body in new[] { Head + Data(UserA) + Tail.Replace("success", ""),
                Head + "reponsedata: \"not json\"\n" + Tail, Head + Data(UserA, false) + Tail,
                Head + Data(UserA, true, 7) + Tail, Head + Data("0") + Tail,
                Head + Data("-1") + Tail, Head + Data("null") + Tail, Head + Data("1.1") + Tail,
                Head + Data(UserA) + Data(UserB) + Tail, Head + Data(UserA) + "TeamLock] xxx\n" + Tail,
                Head + Data(UserA) + Head + Tail, Head + Data(UserA) + Tail.Replace("CODE: 0", "CODE: 1"),
                Head + Data(UserA) + Tail.Replace("success", "successful"), Head + Data(UserA) + Invalid + Tail })
            {
                var parser = new VerifyParser(1701, Epoch);
                Feed(parser, Meta(1701) + body);
                Eq(0, parser.Successes);
            }
        });
        Run("Stable ID longer than Int64 / both headers / contextual email", () =>
        {
            const string wide = "1222333444555666777888999000";
            var parser = new VerifyParser(1701, Epoch);
            string? id = null;
            parser.Response = (n, _) => id = n;
            Feed(parser, Meta(1701) + Success(wide));
            Eq(wide, id);
            Feed(parser, Success("\"1657\"").Replace("debugstr", "debugonly"));
            Eq("1657", id); Eq(2, parser.Successes);
        });
        Run("Current process required: old email, recycled PID, incorrect internal PID and launcher", () =>
        {
            var p = Fixture();
            var e = Editor();
            var running = new List<ProcessInfo> { e };
            Log(p, e, Meta(e.Pid) + Success() + Email, Epoch.AddDays(-1));
            using var s = Source(p, running);
            var r = s.Read(Epoch);
            True(r.Uncertain); Eq(0, r.Detected.Count); Eq(0L, s.ParsedBytes);
            Log(p, e, Meta(12) + Success());
            Eq(0, s.Read(Epoch).Detected.Count);
            running.Clear();
            running.Add(e with { Launcher = true });
            var launcher = s.Read(Epoch);
            Eq(Observation.Idle, Recognizer.ToPulse(p, Simulation.Catalog, 1, launcher, Epoch).State);
            Eq(0, launcher.Detected.Count);
        });
        Run("Timestamp before current run is not evidence; exact time is retained", () =>
        {
            var p = Fixture(); var e = Editor();
            string Stamp(DateTimeOffset t) => "I" + t.ToLocalTime().ToString("MMdd HH:mm:ss.ffffff") + " 123 ";
            string file = Log(p, e, Meta(e.Pid) + Stamp(Epoch.AddMinutes(-16)) + Success());
            using var s = Source(p, [e]);
            True(s.Read(Epoch).Uncertain);
            File.AppendAllText(file, Stamp(Epoch.AddSeconds(2)) + Success());
            var d = s.Read(Epoch.AddMinutes(1)).Detected.Single();
            Eq(Epoch.AddSeconds(2), d.Since); True(!d.Observed);
        });
        Run("Split CRLF, partial block, append only, repeat login, A to B, invalidation", () =>
        {
            var p = Fixture(); var e = Editor();
            var path = Log(p, e, Meta(e.Pid) + Hints + Head + Email + Data(UserA)[..13]);
            using var s = Source(p, [e]);
            True(s.Read(Epoch).Uncertain); long first = s.ParsedBytes;
            True(s.Read(Epoch.AddSeconds(2)).Uncertain); Eq(first, s.ParsedBytes);
            File.AppendAllText(path, Data(UserA)[13..] + Tail.TrimEnd() + "\r");
            Eq(0, s.Read(Epoch.AddSeconds(3)).Detected.Count);
            File.AppendAllText(path, "\n");
            var a = s.Read(Epoch.AddSeconds(4)).Detected.Single();
            Eq(UserA, a.Id); Eq(Epoch.AddSeconds(4), a.Since);
            Eq(new FileInfo(path).Length, s.ParsedBytes);
            File.AppendAllText(path, Success() + "project owner mail: unrelated@example.invalid\n");
            Eq(a.Since, s.Read(Epoch.AddSeconds(5)).Detected.Single().Since);
            File.AppendAllText(path, Success(UserB));
            var b = s.Read(Epoch.AddSeconds(6)).Detected.Single();
            Eq(UserB, b.Id); Eq(Epoch.AddSeconds(6), b.Since);
            File.AppendAllText(path, Invalid);
            var invalid = s.Read(Epoch.AddSeconds(7));
            True(invalid.Uncertain && invalid.Detected.Count == 0);
            File.AppendAllText(path, Success() + Head + Data(UserA) + Tail.Replace("success","") +
                "[LoginDiag] VerifyToken clears token because accountType is invalid.\n");
            Eq(0, s.Read(Epoch.AddSeconds(8)).Detected.Count);
        });
        Run("Log rotation: rename, replace, truncate and new journal", () =>
        {
            var p = Fixture(); var e = Editor();
            string path = Log(p, e, Meta(e.Pid) + Success());
            using var s = Source(p, [e]);
            Eq(UserA, s.Read(Epoch).Detected.Single().Id);
            File.Move(path, path + ".old");
            True(s.Read(Epoch.AddSeconds(1)).Uncertain);
            Log(p, e, Meta(e.Pid) + Success(UserB));
            Eq(UserB, s.Read(Epoch.AddSeconds(2)).Detected.Single().Id);
            File.WriteAllText(path, Meta(e.Pid));
            True(s.Read(Epoch.AddSeconds(3)).Uncertain);
            File.AppendAllText(path, Success());
            Eq(UserA, s.Read(Epoch.AddSeconds(4)).Detected.Single().Id);
            Log(p, e, Meta(e.Pid) + Success(UserB), Epoch.AddSeconds(5));
            Eq(UserB, s.Read(Epoch.AddSeconds(6)).Detected.Single().Id);
        });
        Run("Locked writer and restoration, no editing the original", () =>
        {
            var p = Fixture(); var e = Editor();
            string path = Log(p, e, Meta(e.Pid) + Success());
            byte[] before = File.ReadAllBytes(path);
            using var s = Source(p, [e]);
            using (var locked = new FileStream(path, FileMode.Open, FileAccess.Write, FileShare.None))
                True(s.Read(Epoch).Failed);
            Eq(UserA, s.Read(Epoch.AddSeconds(1)).Detected.Single().Id);
            True(File.ReadAllBytes(path).SequenceEqual(before));
        });
        Run("Two scenes, all-night render, final exit, unrecognized ID", () =>
        {
            var p = Fixture(); var a = Editor(); var b = Editor(1702);
            var list = new List<ProcessInfo>{ a, b };
            Log(p,a,Meta(a.Pid)+Success()); Log(p,b,Meta(b.Pid)+Success());
            using var s = Source(p,list);
            Pulse Get(int h) => Recognizer.ToPulse(p, Simulation.Catalog, 1, s.Read(Epoch.AddHours(h)), Epoch.AddHours(h));
            Eq(1, Get(0).Active.Count);
            list.Remove(a);
            Eq(Observation.Active, Get(10).State);
            Eq(Observation.Unknown, Recognizer.ToPulse(p, AccountList.Empty, 1, s.Read(Epoch.AddHours(10)), Epoch.AddHours(10)).State);
            list.Clear(); Eq(Observation.Idle, Get(10).State);
        });
        Run("Monitor closure while busy, restart and simulated PC reboot, no fixture secrets", () =>
        {
            var p = Fixture(); var e = Editor();
            var running = new List<ProcessInfo> { e };
            Log(p,e,Meta(e.Pid)+Success());
            var loaded = SettingsStore.Commit(SettingsStore.Prepare(p, Path.Combine(Folder("Указатель"), "p.json"),
                null, initial: Simulation.Catalog), true);
            MonitorSession Start() => new(loaded, (profile, saved, _) => Source(profile, running, saved), 1);
            using (var s = Start()) Eq(4, s.Tick(Epoch).Board.Available);
            using (var s = Start())
            {
                var next = s.Tick(Epoch.AddMinutes(30));
                Eq(Epoch, next.Inspection.Detected.Single().Since);
                Eq(4, next.Board.Available);
            }
            running[0] = e with { Started = Epoch.AddHours(1) };
            using (var s = Start())
            {
                Eq(0, s.Tick(Epoch.AddHours(1)).Board.Available);
                running.Clear(); Eq(5, s.Tick(Epoch.AddHours(1).AddSeconds(1)).Board.Available);
            }
            foreach (var file in Directory.EnumerateFiles(p.Root, "*", SearchOption.AllDirectories))
            {
                string body = File.ReadAllText(file);
                foreach (var token in new[] { "FICT_PASS", "FICT_TOKEN", "fake-login", "reponsedata", "example.invalid" })
                    True(!body.Contains(token));
            }
        });
        Run("Windows process metadata and watcher using only a child test program", () =>
        {
            var p = Fixture();
            p.Render = Path.Combine(AppContext.BaseDirectory, "D5Monitor.Tests.exe");
            using var child = Process.Start(new ProcessStartInfo(p.Render, "fixture")
            {
                CreateNoWindow = true, RedirectStandardInput = true, UseShellExecute = false
            })!;
            try
            {
                var e = ProcessProbe.Scan(p).Processes.Single(x => x.Pid == child.Id);
                using var signal = new ManualResetEventSlim();
                using var s = new D5Source(p, [], () => signal.Set(), _ => new([e],false));
                True(s.Read(DateTimeOffset.UtcNow).Uncertain);
                Log(p, e, Meta(e.Pid) + Success());
                True(signal.Wait(2500), "FileSystemWatcher failed to signal");
                Eq(UserA, s.Read(DateTimeOffset.UtcNow).Detected.Single().Id);
            }
            finally { child.StandardInput.WriteLine(); child.WaitForExit(5000); }
        });
        ExtraEdgeCases();
    }
    static partial void ExtraEdgeCases();
}
