using D5Monitor.Core;
using System.Text;
using System.Text.Json;

namespace D5Monitor.Tests;

internal static partial class Program
{
    const string Click = "LoginFunction::ExampleLogoutClick] [LoginDiag] click\n";
    const string Clear = "LoginFunction::Logout] [LoginDiag] begin clear\n";
    const string Empty = "LoginFunction::Test] [LoginDiag] VerifyToken local invalid. tokenEmpty=1\n";
    const string Cleared = "LoginFunction::Test] [LoginDiag] VerifyToken clears token because accountType is invalid.\n";
    static readonly string Blank = Head + Tail.Replace("success", "");
    static partial void ExtraEdgeCases()
    {
        Run("Render and background launcher cannot be confused in setup", () =>
        {
            var p = Fixture();
            p.Launcher = Path.Combine(p.Logs[0], "d5_launcher.exe");
            Throws<InputException>(() => Paths.CheckLayout(p));
            p.Launcher = "";
            p.Render = Path.Combine(p.Logs[0], "D5Launcher.exe");
            Throws<InputException>(() => Paths.CheckLayout(p));
        });
        Run("A local shared profile changed to UNC cannot auto-resume", () =>
        {
            var p = Fixture(Mode.Shared);
            string pointer = Path.Combine(Folder("Указатель"), "demo.pointer.json");
            SettingsStore.Commit(SettingsStore.Prepare(p,pointer,null),true);
            True(SettingsStore.Follow(pointer)!.Value.Trusted);
            p.Overrides[Place.Exchange] = @"\\example.invalid\never-open";
            JsonFile.Write(p.ConfigFile,p);
            True(!SettingsStore.Follow(pointer)!.Value.Trusted);
            Throws<InputException>(() => SettingsStore.Resume(p,p.ConfigFile,null));
        });
        Run("3.2-shaped header and manual logout, then login without restart", () =>
        {
            var p = Fixture(); var e = Editor();
            string file = Log(p,e,Meta(e.Pid)+Success().Replace("debugstr","debugabcde    "));
            using var source = Source(p,[e]);
            Inspection before = source.Read(Epoch);
            Eq(UserA, before.Detected.Single().Id);
            File.AppendAllText(file,Click + Clear + Empty + Blank + Cleared);
            var after = source.Read(Epoch.AddSeconds(10));
            True(after.SignedOut); Eq(1, after.Files.Single().Exits);
            Eq(Observation.Idle, Recognizer.ToPulse(p, Simulation.Catalog,1,after,Epoch.AddSeconds(10)).State);
            File.AppendAllText(file, Hints + Success());
            after = source.Read(Epoch.AddSeconds(20)); True(!after.SignedOut);
            Eq(UserA, after.Detected.Single().Id); Eq(Epoch.AddSeconds(20),after.Detected.Single().Since);
        });
        Run("Each missing exit signal keeps an ambiguous failed login ambiguous", () =>
        {
            var steps = new[] { Click, Clear, Empty, Blank, Cleared };
            for (int i = 0; i < steps.Length; i++)
            {
                var parser = new VerifyParser(12,Epoch);
                Feed(parser,Meta(12) + Success() + string.Join("",steps.Where((_,j)=>j!=i)));
                True(!parser.SignedOut);
            }
            var parser2 = new VerifyParser(12,Epoch);
            Feed(parser2,Meta(12)+Click+Clear+new string('\n',102)+Empty+Blank+Cleared);
            True(!parser2.SignedOut);
        });
        Run("Engine child vs unrelated or orphaned engine", () =>
        {
            var p = Fixture();
            var parent = Editor() with {Name="d5_launcher.exe"};
            var child = Editor(41) with { Name="d5_immerse.exe", ParentPid=parent.Pid };
            var processes = new List<ProcessInfo>{parent,child};
            Log(p,parent,Meta(parent.Pid)+Success());
            using var src = Source(p,processes);
            True(!src.Read(Epoch).Uncertain);
            processes[1] = child with { ParentPid=1 };
            True(src.Read(Epoch).Uncertain);
            processes.Remove(parent);
            True(src.Read(Epoch).Uncertain);
            processes.Clear(); processes.Add(child with { Name="D5Launcher.exe",Launcher=true });
            Eq(Observation.Idle, Recognizer.ToPulse(p,Simulation.Catalog,1,src.Read(Epoch),Epoch).State);
        });
        Run("Corrupt, alien and oversized exchange data fail closed", () =>
        {
            var p = Fixture(Mode.Shared);
            string dir = Directory.CreateDirectory(p.Dir(Place.Exchange)).FullName;
            var peer = new NodeId(Guid.NewGuid(),5);
            var path = Path.Combine(dir, peer.FileName);
            var store = new Exchange(p,1,null);
            var fleet = new Fleet();
            var pulse = new Pulse(1,peer.Installation,5,"Даша","ПК",Epoch,Observation.Active,[new("a",Epoch,true)]);
            foreach(var bytes in new byte[][] {
                new byte[65537], Encoding.UTF8.GetBytes("{}"), Encoding.UTF8.GetBytes("null"),
                JsonFile.Encode(pulse with { Installation=Guid.NewGuid() }), JsonFile.Encode(pulse with { Employee=@"\\invalid\share" }),
                JsonFile.Encode(pulse with { Active = [new("../computer",Epoch,true)] }),
                JsonFile.Encode(pulse with { Employee="fake@example.invalid" }), JsonFile.Encode(pulse with {Format=31}),
                JsonFile.Encode(pulse with {Active=[null!]}) })
            {
                File.WriteAllBytes(path, bytes);
                fleet.Begin(); store.ReadPeers(fleet,Epoch);
                True(!fleet.Views(Epoch,20).Single().Fresh);
            }
            JsonFile.Write(path,pulse);
            fleet.Begin(); store.ReadPeers(fleet,Epoch);
            True(fleet.Views(Epoch,20).Single().Fresh);
        });
        Run("Invalid snapshot never creates a busy or free proof", () =>
        {
            var p = Fixture(); var e = Editor();
            var loaded = SettingsStore.Commit(SettingsStore.Prepare(p,Path.Combine(Folder("Данные"),"test.json"),
                null, initial:Simulation.Catalog),true);
            File.WriteAllText(p.StateFile,"{");
            using var s = new MonitorSession(loaded,(x,saved,_)=>Source(x,[e],saved),1);
            var next = s.Tick(Epoch);
            True(!next.Board.Complete); Eq(0,next.Board.Available);
            True(next.Error.Contains("повреждён"));
            Eq(1,JsonFile.Read<Checkpoint>(p.StateFile).Format);
        });
        Run("Journal append across multi-byte boundaries and duplicate payload fields", () =>
        {
            var p = Fixture(); var e = Editor();
            var file = Log(p,e,Meta(e.Pid));
            var bytes = Encoding.UTF8.GetBytes(Head+"username: \"тест@example.invalid\"\n"+Data(UserA)+Tail);
            int i = Array.IndexOf(bytes,(byte)0xD1);
            using var s = Source(p,[e]);
            using var fs = new FileStream(file,FileMode.Append,FileAccess.Write,FileShare.ReadWrite|FileShare.Delete);
            fs.Write(bytes.AsSpan(0,i+1)); fs.Flush();
            True(s.Read(Epoch).Uncertain);
            fs.Write(bytes.AsSpan(i+1)); fs.Flush();
            True(s.Read(Epoch.AddSeconds(1)).Files.Single().MailSeen);
            var bad = Head+"reponsedata: "+JsonSerializer.Serialize("{\"code\":2,\"code\":0,\"success\":true,\"data\":{\"userId\":12}}")+"\n"+Tail;
            fs.Write(Encoding.UTF8.GetBytes(bad)); fs.Flush();
            True(s.Read(Epoch.AddSeconds(2)).Uncertain);
        });
        Run("No raw exception details in bounded diagnostic log; opt-out works", () =>
        {
            var p = Fixture();
            var dir = Directory.CreateDirectory(p.Dir(Place.Diagnostics)).FullName;
            var file = Path.Combine(dir, "monitor.errors.txt");
            var line = $"{Epoch:O} Read IO\r\n";
            File.WriteAllText(file, string.Concat(Enumerable.Repeat(line, Diagnostics.MaxBytes / line.Length)));
            True(Diagnostics.Record(p,Diagnostics.Fault.Read,new IOException("FAKE_TOKEN_VALUE")));
            True(new FileInfo(file).Length < 1024);
            True(!File.ReadAllText(file).Contains("FAKE_TOKEN"));
            p.ErrorLog=false;
            var initial = File.ReadAllBytes(file);
            Diagnostics.Record(p,Diagnostics.Fault.Read,new IOException());
            True(initial.SequenceEqual(File.ReadAllBytes(file)));
        });
        Run("Missing drive and changed computer require review", () =>
        {
            var p = Fixture();
            string pointer=Path.Combine(Folder("Связь"),"test.json");
            SettingsStore.Commit(SettingsStore.Prepare(p,pointer,null),true);
            p.Machine="TEST-MOVED-PC";
            JsonFile.Write(p.ConfigFile,p);
            var restored=SettingsStore.Follow(pointer)!.Value;
            True(!restored.Trusted);
            var old=p.Installation;
            p.NewInstallation(); True(old!=p.Installation && p.Expected.All(x=>x.Id!=old));
            var unused=Enumerable.Range('D',23).Select(n=>$"{(char)n}:\\")
                .Except(Environment.GetLogicalDrives(),StringComparer.OrdinalIgnoreCase).FirstOrDefault();
            if(unused!=null) Throws<InputException>(()=>Paths.LocalOnly(unused+"Missing"));
        });
    }
}
