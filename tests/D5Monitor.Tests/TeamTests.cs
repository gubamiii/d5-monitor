using D5Monitor.Core;
using System.Text;
using System.Text.Json;

namespace D5Monitor.Tests;

internal static partial class Program
{
    static void TeamTests()
    {
        const string column = "fake-login@example.invalid\nsecond@example.invalid";
        var mail = MailCatalog.Prepare(AccountList.Empty,column).Result;
        var a = mail.Accounts[0] with { Name="Архвиз 1", D5Id=UserA };
        var b = mail.Accounts[1] with { Name="Архвиз 2", D5Id=UserB };
        var local = new AccountList(1,[a,b,new("custom","Личное","123456789")]);
        var changed = new AccountList(1,[a with { Name="Новая студия" },b with { Enabled=false }]);
        static Profile Station(string dir, TeamMode mode=TeamMode.Auto)
        {
            var p = Fixture(Mode.Shared);
            p.Team = mode;
            p.Overrides[Place.Exchange] = dir;
            Directory.CreateDirectory(p.Dir(Place.State));
            return p;
        }
        static string Remote(string folder) => Path.Combine(folder, TeamCatalog.FileName);
        static Loaded Save(Profile profile, AccountList accounts)
        {
            string link = Path.Combine(profile.Root, "local.pointer.json");
            return SettingsStore.Commit(SettingsStore.Prepare(profile, link, null, initial: accounts), true);
        }
        static MonitorSession Start(Loaded loaded, List<ProcessInfo> running, int index=1) =>
            new(loaded,(x,saved,_)=>Source(x,running,saved),index);

        Run("First contact shows the real number of computers without trusting new peers or counting extra sessions twice", () =>
        {
            var p = Fixture(Mode.Shared);
            var self = new Pulse(1,p.Installation,1,"Мира",p.PC,Epoch,Observation.Idle,[]);
            var peer = new Pulse(1,Guid.NewGuid(),1,"Данил","Студия 2",Epoch,Observation.Active,[new(a.Key,Epoch,false)]);
            var second = peer with {Session=2, State=Observation.Idle, Active=[]};
            NodeView Live(Pulse pulse) => new(pulse.Node,pulse,true,"");
            var first = StatusEngine.Calculate(p,local,[Live(self),Live(peer),Live(second)],Epoch);
            Eq("На связи 2 из 2 ПК",first.Coverage);
            Eq(1,first.Discovered); Eq(1,p.Expected.Count);
            True(first.Rows.Any(r=>r.Kind==Availability.Busy && r.Employee=="Данил"));
            p.Expected.Add(new(peer.Installation,peer.PC));
            var known = StatusEngine.Calculate(p,local,[Live(self),Live(peer)],Epoch);
            Eq("На связи 2 из 2 ПК",known.Coverage); Eq(0,known.Discovered);
            var disconnected = StatusEngine.Calculate(p,local,[Live(self)],Epoch);
            Eq("На связи 1 из 2 ПК",disconnected.Coverage); Eq(0,disconnected.Available);
            var other = peer with { Installation=Guid.NewGuid() };
            var partial = StatusEngine.Calculate(p,local,[Live(self),Live(other)],Epoch);
            Eq("На связи 2 из 3 ПК",partial.Coverage); Eq(1,partial.Discovered);
            Eq(0,partial.Available);
        });

        Run("Existing profile approvals remain valid, default readers never publish and local modes have no team access", () =>
        {
            var folder = Folder("Выбор режима");
            var p = Station(folder);
            True(!Encoding.UTF8.GetString(JsonFile.Encode(p)).Contains("\"team\""));
            var loaded = Save(p,local);
            var pointer = Path.Combine(p.Root,"local.pointer.json");
            True(SettingsStore.Follow(pointer) is {Trusted:true});
            using var reader = Start(loaded,[]);
            Eq(3,reader.Tick(Epoch).Board.Total);
            True(!File.Exists(Remote(folder)));
            p.Team=TeamMode.Publish;
            JsonFile.Write(p.ConfigFile,p);
            True(SettingsStore.Follow(pointer) is {Trusted:false});
            p.NewInstallation();
            Eq(TeamMode.Auto,p.Team);
            p.Team=TeamMode.Personal;
            Throws<InputException>(()=>new TeamCatalog(p,null));
            foreach(var mode in new[]{Mode.Local,Mode.Demo})
            {
                var off = Fixture(mode);
                Throws<InputException>(()=>new TeamCatalog(off,null));
                off.Team=TeamMode.Publish;
                Throws<InputException>(()=>off.CheckStructure());
            }
            var unc=Station(@"\\example.invalid\test");
            Throws<InputException>(()=>new TeamCatalog(unc,null));
        });

        Run("Automatic discovery before and after the writer starts, only approved mail rows, stable file between edits", () =>
        {
            var folder=Folder("Публикация");
            var path=Remote(folder);
            var owner=Station(folder,TeamMode.Publish);
            var writer=new TeamCatalog(owner,null);
            var reader=new TeamCatalog(Station(folder),null);
            var initial=reader.Refresh(AccountList.Empty,Epoch);
            True(initial.Healthy && !initial.FromFolder && !File.Exists(path));
            True(writer.Refresh(local,Epoch).Healthy);
            var bytes=File.ReadAllBytes(path);
            var wire=Encoding.UTF8.GetString(bytes);
            foreach(string item in new[]{ "@",UserA,UserB,"123456789","custom","Личное","d5Id","signingKey","bindings","FICT_","example.invalid" })
                True(!wire.Contains(item,StringComparison.OrdinalIgnoreCase),item);
            var verified=TeamCatalog.Verify(bytes).List;
            Eq(2,verified.Accounts.Count); Eq(1L,verified.Revision); Eq(owner.Installation,verified.Owner);
            var received=reader.Refresh(AccountList.Empty,Epoch.AddSeconds(1));
            True(received.Healthy && received.FromFolder);
            True(received.Catalog.Accounts.SequenceEqual(MailCatalog.TeamCopy(local).Accounts));
            for(int i=1;i<=16;i++) True(writer.Refresh(local,Epoch.AddSeconds(i)).Healthy);
            True(bytes.SequenceEqual(File.ReadAllBytes(path)));
            True(!Directory.EnumerateFiles(folder,"*.tmp").Any());
            Eq(1,Directory.GetFiles(folder).Length);
        });

        Run("Connected readers follow create, rename, disable, removal and restart without modifying their own catalog", () =>
        {
            var folder=Folder("Автообновление");
            var p=Station(folder,TeamMode.Publish);
            var q=Station(folder);
            p.Expected=q.Expected=[new(p.Installation,"Редактор"),new(q.Installation,"Участник")];
            var sender=Save(p,local);
            var receiver=Save(q,new AccountList(1,[new("my-local","Старый список",UserA)]));
            var previous=File.ReadAllBytes(q.AccountsFile);
            using var follower=Start(receiver,[],2);
            True(follower.Tick(Epoch).Board.Rows.Any(r=>r.Account=="Старый список"));
            using(var owner=Start(sender,[])) owner.Tick(Epoch.AddSeconds(1));
            var first=follower.Tick(Epoch.AddSeconds(1));
            True(first.Team is {FromFolder:true,Healthy:true});
            Eq(2,first.Board.Total); True(first.Board.Rows.All(r=>r.Account.StartsWith("Архвиз",StringComparison.Ordinal)));
            SettingsStore.SaveCatalog(sender,changed);
            sender=sender with {Catalog=changed};
            using(var owner=Start(sender,[])) owner.Tick(Epoch.AddSeconds(2));
            var next=follower.Tick(Epoch.AddSeconds(2));
            Eq(1,next.Board.Total); Eq(1,next.Board.Rows.Count(r=>r.Kind==Availability.Disabled));
            Eq("Новая студия",next.Board.Rows.First().Account);
            var extra=MailCatalog.Prepare(changed,"third@example.invalid").Result;
            SettingsStore.SaveCatalog(sender,extra); sender=sender with {Catalog=extra};
            using(var owner=Start(sender,[])) owner.Tick(Epoch.AddSeconds(3));
            True(follower.Tick(Epoch.AddSeconds(3)).Board.Rows.Any(r=>r.Account=="third"));
            SettingsStore.SaveCatalog(sender,AccountList.Empty);
            using(var owner=Start(sender with {Catalog=AccountList.Empty},[])) owner.Tick(Epoch.AddSeconds(4));
            var empty=follower.Tick(Epoch.AddSeconds(4));
            True(empty.Team is {FromFolder:true,Healthy:true} && empty.Board.Rows.Count==0);
            Eq(4L,TeamCatalog.Verify(File.ReadAllBytes(Remote(folder))).List.Revision);
            True(previous.SequenceEqual(File.ReadAllBytes(q.AccountsFile)));
            q.Team=TeamMode.Personal;
            using var personal=Start(receiver,[],2);
            True(personal.Tick(Epoch.AddSeconds(5)).Board.Rows.Any(r=>r.Account=="Старый список"));
        });

        Run("Reader recognizes a real-format login, keeps a private local binding and never writes it to the shared list", () =>
        {
            var folder=Folder("Сопоставление");
            var p=Station(folder,TeamMode.Publish); var q=Station(folder);
            p.Expected=q.Expected=[new(p.Installation,"Первый"),new(q.Installation,"Второй")];
            var sender=Save(p,mail); var receiver=Save(q,AccountList.Empty);
            using var owner=Start(sender,[]);
            owner.Tick(Epoch);
            var e=Editor(); var log=Log(q,e,Meta(e.Pid)+Success());
            var before=File.ReadAllBytes(Remote(folder));
            var old=File.ReadAllBytes(q.AccountsFile);
            using(var follower=Start(receiver,[e],2))
            {
                var busy=follower.Tick(Epoch);
                True(busy.Team?.Healthy==true && busy.Unbound.Count==0);
                Eq(Availability.Busy,busy.Board.Rows[0].Kind);
                Eq(UserA,busy.Team!.Catalog.Accounts[0].D5Id);
                Eq(Availability.Busy,owner.Tick(Epoch.AddSeconds(1)).Board.Rows[0].Kind);
            }
            File.WriteAllText(log,Meta(e.Pid)+Head+Data(UserA)+Tail);
            using var restarted=Start(receiver,[e],2);
            Eq(Availability.Busy,restarted.Tick(Epoch.AddSeconds(2)).Board.Rows[0].Kind);
            True(before.SequenceEqual(File.ReadAllBytes(Remote(folder))) && old.SequenceEqual(File.ReadAllBytes(q.AccountsFile)));
            foreach(var file in Directory.EnumerateFiles(folder).Append(q.StateFile))
            {
                var wire=File.ReadAllText(file);
                True(!wire.Contains(UserA) && !wire.Contains('@') && !wire.Contains("FICT_"));
            }
            var cached=File.ReadAllBytes(Directory.GetFiles(q.Dir(Place.State),"*.d5cache").Single());
            True(cached.AsSpan().IndexOf(Encoding.UTF8.GetBytes(UserA))<0);
        });

        Run("Cached team rows survive outages, never offer free places and recover after an atomic replacement", () =>
        {
            var folder=Folder("Нет доступа");
            var p=Station(folder,TeamMode.Publish); var q=Station(folder);
            var sender=Save(p,mail); var receiver=Save(q,mail with {Accounts=[a,b]});
            using var primary=Start(sender,[]);
            primary.Tick(Epoch);
            var path=Remote(folder); var good=File.ReadAllBytes(path);
            using(var reader=Start(receiver,[],2))
            {
                Eq(2,reader.Tick(Epoch).Board.Available);
                using(var lockFile=File.Open(path,FileMode.Open,FileAccess.Read,FileShare.None))
                {
                    var unavailable=reader.Tick(Epoch.AddSeconds(1));
                    True(unavailable.Team is {FromFolder:true,Healthy:false});
                    True(!unavailable.Board.Complete && unavailable.Board.Available==0);
                }
                Eq(2,reader.Tick(Epoch.AddSeconds(2)).Board.Available);
                File.Move(path,path+".offline");
                var lost=reader.Tick(Epoch.AddSeconds(3));
                True(lost.Team is {FromFolder:true,Healthy:false} && lost.Board.Available==0);
            }
            using var again=Start(receiver,[],2);
            var offline=again.Tick(Epoch.AddSeconds(4));
            True(offline.Team is {FromFolder:true,Healthy:false} && offline.Board.Available==0);
            foreach(var invalid in new[]{ "{}"u8.ToArray(), new byte[1024*1024+1],
                Encoding.UTF8.GetBytes(Encoding.UTF8.GetString(good).Replace("fake-login","forged-name")) })
            {
                JsonFile.WriteBytes(path,invalid);
                var frame=again.Tick(Epoch.AddSeconds(5));
                True(frame.Team is {FromFolder:true,Healthy:false} && frame.Board.Available==0);
                True(frame.Board.Rows.Any(r=>r.Account=="fake-login") && !frame.Board.Rows.Any(r=>r.Account=="forged-name"));
            }
            JsonFile.WriteBytes(path,good);
            Eq(2,again.Tick(Epoch.AddSeconds(6)).Board.Available);
        });

        Run("Foreign publisher, old versions and invalid files cannot replace a trusted list, including after a restart", () =>
        {
            var folder=Folder("Версии"); var file=Remote(folder);
            var owner=Station(folder,TeamMode.Publish); var member=Station(folder);
            var w=new TeamCatalog(owner,null);
            var r=new TeamCatalog(member,null);
            True(w.Refresh(local,Epoch).Healthy && r.Refresh(AccountList.Empty,Epoch).Healthy);
            byte[] first=File.ReadAllBytes(file);
            True(w.Refresh(changed,Epoch.AddSeconds(1)).Healthy && r.Refresh(AccountList.Empty,Epoch.AddSeconds(1)).Healthy);
            byte[] current=File.ReadAllBytes(file);
            var rival=Station(folder,TeamMode.Publish);
            True(!new TeamCatalog(rival,null).Refresh(mail,Epoch.AddSeconds(2)).Healthy);
            rival.Installation=owner.Installation;
            True(!new TeamCatalog(rival,null).Refresh(mail,Epoch.AddSeconds(2)).Healthy);
            True(current.SequenceEqual(File.ReadAllBytes(file)));
            var wrongFolder=Folder("Другая команда");
            True(new TeamCatalog(Station(wrongFolder,TeamMode.Publish),null).Refresh(local,Epoch).Healthy);
            foreach(var other in new[]{ first, File.ReadAllBytes(Remote(wrongFolder)), "{}"u8.ToArray() })
            {
                JsonFile.WriteBytes(file,other);
                var stale=new TeamCatalog(member,null).Refresh(AccountList.Empty,Epoch.AddSeconds(3));
                True(stale.FromFolder && !stale.Healthy && stale.Catalog.Accounts[0].Name=="Новая студия");
                True(!new TeamCatalog(owner,null).Refresh(local,Epoch.AddSeconds(3)).Healthy);
                True(other.SequenceEqual(File.ReadAllBytes(file)));
            }
            member.Overrides[Place.Exchange]=wrongFolder;
            var moved=new TeamCatalog(member,null).Refresh(AccountList.Empty,Epoch.AddSeconds(4));
            True(moved.FromFolder && moved.Healthy && moved.Catalog.Accounts[0].Name=="Архвиз 1");
        });

        Run("Simultaneous first publications pick just one owner and a second writer cannot win a retry", () =>
        {
            var folder=Folder("Одновременная публикация");
            var writers=Enumerable.Range(0,4).Select(_=>Station(folder,TeamMode.Publish)).ToArray();
            using var start=new ManualResetEventSlim(false);
            var tasks=writers.Select(p=>Task.Run(()=>
            {
                var sync=new TeamCatalog(p,null);
                start.Wait();
                return sync.Refresh(local,Epoch);
            })).ToArray();
            start.Set();
            Task.WaitAll(tasks);
            Eq(1,tasks.Count(t=>t.Result.Healthy));
            var owner=TeamCatalog.Verify(File.ReadAllBytes(Remote(folder))).List.Owner;
            Eq(owner,writers[Array.FindIndex(tasks,t=>t.Result.Healthy)].Installation);
            foreach(var p in writers)
                Eq(p.Installation==owner,new TeamCatalog(p,null).Refresh(changed,Epoch.AddSeconds(1)).Healthy);
            Eq(1,Directory.GetFiles(folder).Length);
        });

        Run("Trying to take over an occupied folder leaves the old pointer, profile and both lists intact", () =>
        {
            var folder=Folder("Основной ПК");
            var p=Station(folder,TeamMode.Publish);
            var prior=Save(p,mail);
            using(var owner=Start(prior,[])) owner.Tick(Epoch);
            var q=Station(folder);
            var loaded=Save(q,local);
            var link=Path.Combine(q.Root,"local.pointer.json");
            var files=new[] {loaded.File,link,q.AccountsFile,Remote(folder)};
            var old=files.Select(File.ReadAllBytes).ToArray();
            var conflicting=q.Copy(); conflicting.Team=TeamMode.Publish;
            Throws<InputException>(()=> SettingsStore.Commit(SettingsStore.Prepare(conflicting,link,null,loaded.File),true));
            for(int i=0;i<files.Length;i++) True(old[i].SequenceEqual(File.ReadAllBytes(files[i])));
            True(SettingsStore.Follow(link) is {Trusted:true, Profile.Team:TeamMode.Auto});
            var original=SettingsStore.Prepare(p,Path.Combine(p.Root,"local.pointer.json"),null,prior.File);
            SettingsStore.Commit(original,true);
            True(new TeamCatalog(p,null).Refresh(mail,Epoch.AddSeconds(1)).Healthy);
        });

        Run("A corrupt or missing owner cache never causes the existing list to be overwritten", () =>
        {
            var folder=Folder("Ключ владельца");
            var p=Station(folder,TeamMode.Publish);
            True(new TeamCatalog(p,null).Refresh(local,Epoch).Healthy);
            var cache=Directory.GetFiles(p.Dir(Place.State),"*.d5cache").Single();
            var original=File.ReadAllBytes(Remote(folder));
            var copy=File.ReadAllBytes(cache);
            File.WriteAllBytes(cache,[1,2,3,4]);
            True(!new TeamCatalog(p,null).Refresh(changed,Epoch.AddSeconds(1)).Healthy);
            File.Move(cache,cache+".invalid");
            True(!new TeamCatalog(p,null).Refresh(changed,Epoch.AddSeconds(2)).Healthy);
            True(original.SequenceEqual(File.ReadAllBytes(Remote(folder))));
            File.WriteAllBytes(cache,copy);
            True(new TeamCatalog(p,null).Refresh(changed,Epoch.AddSeconds(3)).Healthy);
            Eq(2L,TeamCatalog.Verify(File.ReadAllBytes(Remote(folder))).List.Revision);
        });

        Run("1000 long international labels fit the signed document, its protected cache and a cold reader", () =>
        {
            var folder=Folder("Много записей");
            var p=Station(folder,TeamMode.Publish); var q=Station(folder);
            var bulk=MailCatalog.Prepare(AccountList.Empty,string.Join('\n',Enumerable.Range(1,1000)
                .Select(i=>$"user{i}@example.invalid"))).Result;
            for(int n=0;n<bulk.Accounts.Count;n++)
                bulk.Accounts[n]=bulk.Accounts[n] with {Name=new string('計',59)+n.ToString(System.Globalization.CultureInfo.InvariantCulture)};
            True(new TeamCatalog(p,null).Refresh(bulk,Epoch).Healthy);
            var reader=new TeamCatalog(q,null);
            True(reader.Refresh(AccountList.Empty,Epoch).Catalog.Accounts.SequenceEqual(bulk.Accounts));
            True(new TeamCatalog(q,null).Cached(AccountList.Empty).Accounts.SequenceEqual(bulk.Accounts));
            True(new FileInfo(Remote(folder)).Length<1024*1024);
        });

        Run("Untrusted extra fields, raw IDs, duplicate keys and oversized team documents are rejected", () =>
        {
            var folder=Folder("Формат");
            True(new TeamCatalog(Station(folder,TeamMode.Publish),null).Refresh(mail,Epoch).Healthy);
            var good=File.ReadAllBytes(Remote(folder));
            var packet=TeamCatalog.Verify(good);
            var list=packet.List;
            Throws<JsonException>(()=>TeamCatalog.Verify(Encoding.UTF8.GetBytes(Encoding.UTF8.GetString(good)
                .Replace("\"enabled\": true", "\"d5Id\": \"9000001\", \"enabled\": true"))));
            foreach(var wrong in new[]
            {
                list with {Owner=Guid.Empty},list with {Revision=0},list with {Format=2},
                list with {Accounts=[new(a.Key,"x@example.invalid",true)]},
                list with {Accounts=[new(a.Key,@"C:\unsafe",true)]},
                list with {Accounts=[new("manual","Свой",true)]},
                list with {Accounts=[list.Accounts[0],list.Accounts[0]]},
                list with {Accounts=[new(a.Key,"Студия",true),new(b.Key,"СТУДИЯ",true)]},
                list with {Accounts=Enumerable.Repeat(list.Accounts[0],1001).ToList()}
            }) Throws<InputException>(()=>TeamCatalog.Verify(JsonFile.Encode(packet with {List=wrong})));
            Throws<InputException>(()=>TeamCatalog.Verify(new byte[1024*1024+1]));
        });
    }
}
