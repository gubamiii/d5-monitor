using D5Monitor.Core;
using System.Diagnostics;
using System.IO;
using System.Windows.Automation;

namespace D5Monitor.UiTests;

internal static partial class ReleaseSmoke
{
    // Use two independently running Windows programs and one temporary local
    // folder. All steps that connect to that folder go through the normal wizard.
    static void TeamFolder()
    {
        using var self = Process.GetCurrentProcess();
        string sandbox = Directory.CreateDirectory(Path.Combine(Root,"Список по папке")).FullName;
        string folder = Directory.CreateDirectory(Path.Combine(sandbox,"Общий каталог")).FullName;
        string shared = Path.Combine(folder, TeamCatalog.FileName);
        string pointerA = Path.Combine(sandbox,"А.pointer.json");
        string pointerB = Path.Combine(sandbox,"Б.pointer.json");
        var a = Profile.New();
        a.Root = Path.Combine(sandbox,"Домашний список");
        a.Employee = "Мира"; a.PC = "Публикация";
        a.Logs = [Directory.CreateDirectory(Path.Combine(sandbox,"Журналы А")).FullName];
        a.Render = Path.Combine(Directory.CreateDirectory(Path.Combine(sandbox,"Макет А")).FullName,"mock-render.exe");
        File.WriteAllBytes(a.Render, []);
        var initial = MailCatalog.Prepare(AccountList.Empty,"render41@example.invalid\nrender42@example.invalid").Result;
        var local = SettingsStore.Commit(SettingsStore.Prepare(a,pointerA,null,initial:initial),true);
        var original=File.ReadAllBytes(local.Profile.AccountsFile);

        var b = Profile.New(Mode.Shared);
        b.Root = Path.Combine(sandbox,"Получатель");
        b.Employee="Данил"; b.PC="Получатель";
        b.Render=Environment.ProcessPath!;
        string source = Directory.CreateDirectory(Path.Combine(sandbox,"Журналы Б")).FullName;
        b.Logs=[source];
        var json=System.Text.Json.JsonSerializer.Serialize("{\"code\":0,\"success\":true,\"data\":{\"userId\":8432107}}");
        File.WriteAllText(Path.Combine(source,$"service_{self.StartTime:yyyyMMdd-HHmmss}.{self.Id}.log"),
            $"MiniDumper::MiniDumper] pid : {self.Id}\nLoginFunction::OnVerifyResponse] OnVerifyResponse:goo.gle/debugstr\n"+
            $"username: \"render41@example.invalid\"\nreponsedata: {json}\n"+
            "LoginFunction::OnVerifyResponse] RETURN CODE: 0 return msg: success\n");
        SettingsStore.Commit(SettingsStore.Prepare(b,pointerB,null),true);

        static void Set(Process child,string id,string path) =>
            ((ValuePattern)Find(child,id)!.GetCurrentPattern(ValuePattern.Pattern)).SetValue(path);

        void Connect(Process child, bool publish)
        {
            Wait("A clean isolated instance opens its own settings",()=>Find(child,"Settings")?.Current.IsEnabled==true);
            Invoke(Find(child,"Settings")!);
            Wait("The folder mode is available",()=>Find(child,"ModeShared")!=null);
            Invoke(Find(child,"ModeShared")!);
            Invoke(Find(child,"Next")!);
            Wait("Local D5 sources retained",()=>Find(child,"Discover")!=null);
            Invoke(Find(child,"Next")!);
            Wait("Exchange path is available on step 3 without advanced options",()=>
                Find(child,"ExchangePath")?.Current.IsOffscreen==false && Find(child,"TeamAuto")!=null);
            // Set a private test root before allowing any path validation.
            if (publish) Set(child,"DataRoot",Path.Combine(sandbox,"Основной ПК"));
            Set(child,"ExchangePath",folder);
            if (publish) Invoke(Find(child,"TeamPublish")!);
            Invoke(Find(child,"Next")!);
            Wait("Review selected team path",()=>Find(child,"Next")?.Current.Name=="Сохранить и начать");
            Invoke(Find(child,"Next")!);
            if (publish)
            {
                Wait("New publisher creates only its local test directories",()=>Find(child,"Confirm")?.Current.Name=="Создать");
                Invoke(Find(child,"Confirm")!);
            }
            Wait("Folder settings committed with the selected role",()=>
                Find(child,"Next")==null && SettingsStore.Follow(publish?pointerA:pointerB) is {Trusted:true} saved &&
                saved.Profile.Team==(publish?TeamMode.Publish:TeamMode.Auto) && saved.Profile.Dir(Place.Exchange)==folder);
        }

        var receiver=Start(pointerB);
        Connect(receiver,false);
        Wait("Empty shared folder stays unpublished until the owner opts in",()=>
            !File.Exists(shared) && Find(receiver,"Bind")?.Current.IsOffscreen==false);
        var owner=Start(pointerA);
        Connect(owner,true);
        Wait("Addresses entered locally are published once on switching to the shared profile",()=>
            File.Exists(shared) && TeamCatalog.Verify(File.ReadAllBytes(shared)).List.Accounts.Count==2 &&
            original.SequenceEqual(File.ReadAllBytes(a.AccountsFile)));
        Wait("A running subscriber recognizes the login immediately, no file selection or second import",()=>
            Named(receiver,"render41")!=null && Named(receiver,"render42")!=null && Named(receiver,"Занят")!=null &&
            Named(receiver,"Ожидает входа")!=null && Find(receiver,"AddMail")?.Current.IsOffscreen!=false);
        Wait("The owner sees the other computer's occupied account",()=>Named(owner,"Занят")!=null);
        Invoke(Find(owner,"AddMail")!);
        Wait("Only the owner edits the synced catalog",()=>Find(owner,"MailInput")!=null);
        Set(owner,"MailInput","render43@example.invalid");
        Invoke(Find(owner,"AddAddresses")!);
        Wait("Adding mail on the owner updates the live second table without restart",()=>
            Named(receiver,"render43")!=null && TeamCatalog.Verify(File.ReadAllBytes(shared)).List.Revision==2 &&
            SettingsStore.ReadCatalog(b.AccountsFile).Accounts.Count==0);
        Invoke(Find(receiver,"Accounts")!);
        Wait("Reader opens a view-only team catalog",()=>Named(receiver,"Из общей папки · только чтение")!=null &&
            Find(receiver,"SaveAccounts")?.Current.Name=="Закрыть");
        Invoke(Find(receiver,"SaveAccounts")!);
        Wait("Reader catalog closes",()=>Find(receiver,"SaveAccounts")==null);
        End(owner);
        End(receiver);
        receiver=Start(pointerB);
        Wait("Subscriber restarts independently with no publisher process",()=>Named(receiver,"render43")!=null &&
            Named(receiver,"Занят")!=null && SettingsStore.ReadCatalog(b.AccountsFile).Accounts.Count==0);
        End(receiver);
        var payload=File.ReadAllText(shared);
        if (payload.Contains('@') || payload.Contains("8432107") || payload.Contains("d5Id") ||
            payload.Contains("protectedKey") || payload.Contains("bindings")) throw new Exception("Unexpected shared fields");
        Console.WriteLine("PASS Shared team file contains only public catalog data and signature");
    }
}
