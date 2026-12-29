using D5Monitor.Core;
using System.Text;

namespace D5Monitor.Tests;

internal static partial class Program
{
    static void MailTests()
    {
        const string first = "fake-login@example.invalid";
        const string second = "studio+2@example.invalid";
        string list = first + "\r\n" + second + "\r\n";
        var catalog = MailCatalog.Prepare(AccountList.Empty, list).Result;
        var a = catalog.Accounts[0];
        var b = catalog.Accounts[1];
        var pair = new Detection(1701, UserA, Epoch, false) { MailKey = a.Key };
        static Inspection Seen(params Detection[] items) =>
            new([Editor()], [], [.. items], 1, "", false, false);
        static Loaded Save(Profile profile, AccountList accounts)
        {
            string link = Path.Combine(profile.Root, "local.pointer.json");
            return SettingsStore.Commit(SettingsStore.Prepare(profile, link, null, initial: accounts), true);
        }
        Run("Mail column normalizes case, whitespace, CRLF and duplicate addresses across different orders", () =>
        {
            var order = MailCatalog.Prepare(AccountList.Empty,
                " \n " + second.ToUpperInvariant() + "  \r\n\r" + first + "\n" + first);
            Eq(2, order.Added); Eq(1, order.Skipped);
            Eq(a.Key, order.Result.Accounts[1].Key);
            Eq(b.Key, order.Result.Accounts[0].Key);
            True(Names.Key(a.Key) && MailCatalog.IsMailKey(a.Key) && a.Key != b.Key);
            var repeat = MailCatalog.Prepare(catalog, list.ToUpperInvariant());
            Eq(2,repeat.Skipped); Eq(0,repeat.Added);
            True(repeat.Result.Accounts.SequenceEqual(catalog.Accounts));
            True(!Encoding.UTF8.GetString(JsonFile.Encode(catalog)).Contains('@'));
        });
        Run("Distinct domains, dots, plus tags and internationalized domains retain correct identities", () =>
        {
            var rows = MailCatalog.Prepare(AccountList.Empty,
                "a@studio.invalid\na@example.invalid\na.b@studio.invalid\nab@studio.invalid\nab+x@studio.invalid\nтест@пример.рф\n").Result;
            Eq(6,rows.Accounts.DistinctBy(x => x.Key).Count());
            Eq(6,rows.Accounts.DistinctBy(x => x.Name).Count());
            var reversed = MailCatalog.Prepare(AccountList.Empty,"a@example.invalid\na@studio.invalid").Result;
            Eq(rows.Accounts[0],reversed.Accounts[1]); Eq(rows.Accounts[1],reversed.Accounts[0]);
            Eq("a · studio",rows.Accounts[0].Name);
            Eq("a · example",rows.Accounts[1].Name);
            var sameName = MailCatalog.Prepare(AccountList.Empty, string.Join('\n', Enumerable.Range(1,1000)
                .Select(i => $"{new string('a',64)}@sub.domain{i}.invalid"))).Result;
            Eq(1000,sameName.Accounts.DistinctBy(x=>x.Name).Count());
            Eq(MailCatalog.Key("ТЕСТ@ПРИМЕР.РФ",out _), MailCatalog.Key("тест@xn--e1afmkfd.xn--p1ai",out _));
        });
        Run("Password columns, CSV pairs, misleading display names and invalid rows reject the entire batch", () =>
        {
            foreach (var bad in new[] { first + "\tFICT_PASSWORD", first + ":FICT_PASSWORD", first + ";FICT_PASSWORD",
                first + ",FICT_PASSWORD",first + " FICT_PASSWORD", "Full Name <" + first + ">", "not-mail",
                "a b@example.invalid", "a@a", "foo..bar@example.invalid","a@.example.invalid",
                "a@bad_.invalid","=x@example.invalid",first + "\t", "a@x..com", "mail@example.invalid\u202e",
                "x@domain.invalid|other", "x@@example.invalid", "a@foo.bar:88" })
            {
                try { MailCatalog.Prepare(catalog,"third@example.invalid\n" + bad); throw new Exception("Invalid row accepted"); }
                catch (InputException ex) { True(!ex.Message.Contains('@') && !ex.Message.Contains("FICT_PASSWORD")); }
                Throws<InputException>(() => MailCatalog.ValidatePaste(bad));
            }
            Eq(2,catalog.Accounts.Count);
            Throws<InputException>(() => MailCatalog.Prepare(catalog, " \n "));
            Throws<InputException>(() => MailCatalog.Prepare(catalog, new string('a', MailCatalog.MaxInput+1)));
        });
        Run("Up to 1000 imported rows, bounded collision-free names and stable catalog round-trip", () =>
        {
            string col = string.Join('\n',Enumerable.Range(1,1000).Select(i=>$"user{i}@example.invalid"));
            var all = MailCatalog.Prepare(AccountList.Empty,col);
            Eq(1000,all.Added);
            Throws<InputException>(() => MailCatalog.Prepare(all.Result,first));
            Throws<InputException>(() => MailCatalog.Prepare(AccountList.Empty,col + "\n" + first));
            True(JsonFile.Copy(all.Result).Check().Accounts.SequenceEqual(all.Result.Accounts));
        });
        Run("Import reconciles a verified manual account only after confirmation and retains its local name", () =>
        {
            var manual = new Account("render-01","Студия",UserA,false);
            var old = new AccountList(1,[manual]);
            var preview = MailCatalog.Prepare(old, list, [pair]);
            Eq(1, preview.Added); Eq(1, preview.Reconciled.Count); Eq(2,preview.Result.Accounts.Count);
            Eq(manual,old.Accounts[0]);
            Eq(manual with {Key=a.Key},preview.Result.Accounts[0]);
            Eq(0,MailCatalog.Prepare(old,first,[pair,pair with {Id=UserB}]).Reconciled.Count);
            Eq(0,MailCatalog.Prepare(old,first,[pair with {MailConflict=true}]).Reconciled.Count);
        });
        Run("Only one adjacent address inside the successful block can bind an imported account", () =>
        {
            foreach (var log in new[] { Hints + Head + Data(UserA) + Tail,
                Email + Head + Data(UserA) + Tail, Head + Email + Email + Data(UserA) + Tail,
                Head + Email + "something_else\n" + Data(UserA) + Tail, Head + Data(UserA) + Email + Tail,
                Head + Email + Data(UserA,false) + Tail, Head + Email + Data(UserA) + Tail.Replace("success",""),
                Head + Email + Data(UserA) + Invalid + Tail, "TransferToFusionCB\n" + Email + Data(UserA) + Tail,
                Head + Email.Replace(first, "author@example.invalid") + Data(UserA) + Tail })
            {
                var p = Fixture();
                var e = Editor();
                Log(p,e,Meta(e.Pid)+log);
                using var source = Source(p,[e]);
                var pulse = Recognizer.ToPulse(p,catalog,1,source.Read(Epoch),Epoch);
                Eq(0,pulse.Active.Count); Eq(Observation.Unknown,pulse.State);
            }
        });
        Run("Same verified pair in both supported response formats, unchanged time and no carry to another ID", () =>
        {
            var p = Fixture(); var e = Editor();
            string path = Log(p,e,Meta(e.Pid) + Success().Replace("debugstr","debugonly"));
            using var source = Source(p,[e]);
            var result = source.Read(Epoch);
            Eq(a.Key,result.Detected.Single().MailKey);
            Eq(a.Key,Recognizer.ToPulse(p,catalog,1,result,Epoch).Active.Single().Key);
            File.AppendAllText(path,Head + Data(UserA) + Tail);
            var repeat = source.Read(Epoch.AddSeconds(1)).Detected.Single();
            Eq(a.Key,repeat.MailKey); Eq(Epoch,repeat.Since);
            File.AppendAllText(path,Head + Data(UserB) + Tail);
            var next = source.Read(Epoch.AddSeconds(2)).Detected.Single();
            Eq(UserB,next.Id); True(next.MailKey == null);
            True(!Encoding.UTF8.GetString(JsonFile.Encode(result)).Contains(a.Key));
        });
        Run("A repeated verification may add mail for the same ID but conflicting addresses stop recognition", () =>
        {
            var p = Fixture(); var e = Editor();
            var log = Log(p,e,Meta(e.Pid) + Head + Data(UserA) + Tail);
            using var source = Source(p,[e]);
            var before = source.Read(Epoch);
            True(before.Detected.Single().MailKey == null);
            File.AppendAllText(log,Success());
            var verified = source.Read(Epoch.AddSeconds(1));
            Eq(a.Key,verified.Detected.Single().MailKey);
            Eq(Epoch,verified.Detected.Single().Since);
            File.AppendAllText(log,Success().Replace(first, second));
            var conflict = source.Read(Epoch.AddSeconds(2));
            True(conflict.Detected.Single().MailConflict);
            Eq(Observation.Unknown,Recognizer.ToPulse(p,catalog,1,conflict,Epoch.AddSeconds(2)).State);
            True(ReferenceEquals(catalog,MailBindings.Resolve(catalog,conflict).Catalog));
            File.AppendAllText(log,Invalid + Success(UserB).Replace(first,second));
            var switched = source.Read(Epoch.AddSeconds(3));
            Eq(b.Key,switched.Detected.Single().MailKey);
            True(!switched.Detected.Single().MailConflict);
            Eq(UserB,MailBindings.Resolve(catalog,switched).Catalog.Accounts[1].D5Id);
        });
        Run("Contradictory addresses or IDs produce unknown, without reassignment or a free slot", () =>
        {
            var p = Fixture();
            var manual = new AccountList(1,[new("manual","Студия",UserA), a, b]);
            var bound = new AccountList(1,[a with {D5Id=UserB}, b]);
            foreach (var (original,observation) in new[] {
                (manual,Seen(pair)),(bound,Seen(pair)),(catalog,Seen(pair,pair with {Id=UserB})),
                (catalog,Seen(pair,pair with {MailKey=b.Key})),(catalog,Seen(pair with {MailConflict=true})) })
            {
                var decision = MailBindings.Resolve(original,observation);
                True(decision.Conflicts != null && ReferenceEquals(original,decision.Catalog));
                var pulse = Recognizer.ToPulse(p,original,1,observation,Epoch);
                Eq(Observation.Unknown,pulse.State); Eq(0,pulse.Active.Count);
                Eq(0,StatusEngine.Calculate(p,original,[new(pulse.Node,pulse,true,"")],Epoch).Available);
            }
            var merged = MailCatalog.Prepare(manual,first,[pair]);
            Eq(2,merged.Result.Accounts.Count); Eq(a.Key,merged.Result.Accounts[0].Key);
            Eq("Студия",merged.Result.Accounts[0].Name);
            Eq(UserA,merged.Result.Accounts[0].D5Id);
            Eq(3,manual.Accounts.Count);
        });
        Run("Pending imported accounts never increase availability until confirmed", () =>
        {
            var p = Fixture();
            var pulse = Recognizer.ToPulse(p,catalog,1,Inspection.Empty,Epoch);
            var board = StatusEngine.Calculate(p,catalog,[new(pulse.Node,pulse,true,"")],Epoch);
            Eq(0,board.Available); True(board.Rows.All(x=>x.Status=="Ожидает входа"));
            foreach (var bad in new[] { Seen(pair) with {Uncertain=true}, Seen(pair) with {Failed=true} })
                True(ReferenceEquals(catalog,MailBindings.Resolve(catalog,bad).Catalog));
        });
        Run("Normal sign-in learns only the numeric ID locally, then ID-only rechecks work after restart", () =>
        {
            var p = Fixture();
            var loaded = Save(p,catalog);
            var e = Editor();
            var file = Log(p,e,Meta(e.Pid)+Success());
            using (var session = new MonitorSession(loaded,(x,saved,_)=>Source(x,[e],saved),1))
            {
                session.EditingCatalog = true;
                var frame = session.Tick(Epoch);
                Eq(Availability.Busy,frame.Board.Rows[0].Kind);
                Eq("", SettingsStore.ReadCatalog(p.AccountsFile).Accounts[0].D5Id);
                session.EditingCatalog = false;
                var accepted = session.Tick(Epoch.AddSeconds(1));
                Eq(0,accepted.Unbound.Count); Eq(UserA,session.Settings.Catalog.Accounts[0].D5Id);
                Eq(UserA,SettingsStore.ReadCatalog(p.AccountsFile).Accounts[0].D5Id);
                True(!File.ReadAllText(p.AccountsFile).Contains('@'));
                foreach(string path in Directory.GetFiles(p.Dir(Place.Exchange)).Append(p.StateFile))
                {
                    string json = File.ReadAllText(path);
                    True(!json.Contains(UserA) && !json.Contains("FICT_") && !json.Contains('@') && !json.Contains("fake-login"));
                }
            }
            File.WriteAllText(file,Meta(e.Pid)+Head+Data(UserA)+Tail);
            var resumed = SettingsStore.Resume(p,loaded.File,null);
            using var again = new MonitorSession(resumed,(x,saved,_)=>Source(x,[e],saved),1);
            Eq(Availability.Busy,again.Tick(Epoch.AddSeconds(2)).Board.Rows[0].Kind);
        });
        Run("Team list exports just names and alias settings, protects reserved paths and never overwrites", () =>
        {
            var p = Fixture();
            var manual = new Account("manual","Вручную",UserB);
            var original = new AccountList(1,[manual, a with { D5Id=UserA, Name="Студия 1" }, b with { Enabled=false }]);
            Save(p,original);
            var target = Path.Combine(p.Dir(Place.Export),"team.json");
            MailCatalog.Export(p,original,target);
            var text = File.ReadAllText(target);
            True(!text.Contains(UserA) && !text.Contains(UserB) && !text.Contains('@') && !text.Contains("manual"));
            var copy = SettingsStore.ReadCatalog(target);
            Eq(2,copy.Accounts.Count); Eq(a with { Name="Студия 1" },copy.Accounts.First());
            Eq(b with { Enabled=false },copy.Accounts.Last());
            Eq(a.Key,Recognizer.ToPulse(p,copy,1,Seen(pair),Epoch).Active.Single().Key);
            Throws<InputException>(()=>MailCatalog.Export(p,catalog,target));
            Eq(text,File.ReadAllText(target));
            Throws<InputException>(()=>MailCatalog.Export(p,catalog,p.AccountsFile));
            Throws<InputException>(()=>MailCatalog.Export(p,catalog,Path.Combine(p.Dir(Place.Exchange),"team.json")));
            Throws<InputException>(()=>MailCatalog.Export(p,catalog,Path.Combine(p.Logs[0],"team.json")));
            Throws<InputException>(()=>MailCatalog.TeamCopy(new AccountList(1,[manual])));
            Throws<InputException>(()=>MailCatalog.Export(Profile.New(Mode.Demo),catalog,target));
        });
        Run("A read-only list recognizes the current confirmed pair without modifying its file", () =>
        {
            var p = Fixture();
            p.ReadOnlyCatalog = Path.Combine(Folder("ready"),"catalog.json");
            JsonFile.Write(p.ReadOnlyCatalog,catalog);
            var old = File.ReadAllBytes(p.ReadOnlyCatalog);
            var loaded = Save(p,catalog);
            var e = Editor();
            Log(p,e,Meta(e.Pid)+Success());
            using var session = new MonitorSession(loaded,(x,saved,_)=>Source(x,[e],saved),1);
            var frame = session.Tick(Epoch);
            Eq(Availability.Busy,frame.Board.Rows[0].Kind);
            Eq(0,frame.Unbound.Count); True(old.SequenceEqual(File.ReadAllBytes(p.ReadOnlyCatalog)));
        });
        Run("Two stations, opposite import order, one live login, peer logout and reboot without sharing a numeric ID", () =>
        {
            var left=Fixture(Mode.Shared); var right=Fixture(Mode.Shared);
            left.PC="Слева"; right.PC="Справа";
            left.Expected=right.Expected=[new(left.Installation,left.PC),new(right.Installation,right.PC)];
            left.Overrides[Place.Exchange]=right.Overrides[Place.Exchange]=Folder("Статусы команды");
            var sender=Save(left,catalog);
            var receiver=Save(right, MailCatalog.Prepare(AccountList.Empty,second+"\n"+first.ToUpperInvariant()).Result);
            var e = Editor(); List<ProcessInfo> running=[e];
            Log(left,e,Meta(e.Pid)+Success());
            using var one = new MonitorSession(sender,(x,saved,_)=>Source(x,running,saved),1);
            using (var two = new MonitorSession(receiver,(x,saved,_)=>Source(x,[],saved),2))
            {
                one.Tick(Epoch);
                var busy=two.Tick(Epoch);
                Eq(Availability.Busy,busy.Board.Rows.Single(r=>r.PC==left.PC).Kind);
                True(busy.Board.Complete && busy.Board.Available==0);
                running.Clear();
                one.Tick(Epoch.AddSeconds(1));
                var idle = two.Tick(Epoch.AddSeconds(1));
                Eq(1,idle.Board.Available);
                Eq(1,idle.Board.Rows.Count(x=>x.Status=="Ожидает входа"));
                True(!File.ReadAllText(right.AccountsFile).Contains(UserA));
                foreach(var file in Directory.GetFiles(left.Dir(Place.Exchange)).Append(right.StateFile))
                {
                    string data=File.ReadAllText(file);
                    True(!data.Contains("fake-login",StringComparison.OrdinalIgnoreCase) && !data.Contains(UserA)
                        && !data.Contains('@') && !data.Contains("FICT_"));
                }
            }
            using var restarted = new MonitorSession(receiver,(x,saved,_)=>Source(x,[],saved),2);
            Eq(1,restarted.Tick(Epoch.AddSeconds(2)).Board.Available);
            Eq(0,restarted.Tick(Epoch.AddMinutes(2)).Board.Available);
        });
    }
}
