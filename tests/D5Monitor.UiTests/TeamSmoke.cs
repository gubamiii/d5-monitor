using D5Monitor.Core;
using System.Diagnostics;
using System.IO;
using System.Windows.Automation;

namespace D5Monitor.UiTests;

internal static partial class ReleaseSmoke
{
    static string WriteRender311Journal(string folder, string address)
    {
        using var self = Process.GetCurrentProcess();
        string path = Path.Combine(folder, $"service_{self.StartTime:yyyyMMdd-HHmmss}.{self.Id}.log");
        var json = System.Text.Json.JsonSerializer.Serialize("{\"code\":0,\"success\":true,\"data\":{\"userId\":8432107}}");
        var response = "LoginFunction::OnVerifyResponse] OnVerifyResponse:goo.gle/debugstr\n"+
            $"username: \"{address}\"\nreponsedata: {json}\n"+
            "LoginFunction::OnVerifyResponse] RETURN CODE: 0 return msg: success\n"+
            "LoginFunction::OnVerifyResponse] CMsgVerifyTokenResponse reponse end : goo.gle/debugstr\n";
        File.WriteAllText(path, $"MiniDumper::MiniDumper] pid : {self.Id}\nInstallerVersion: 3.1.1.0758\n"+
            string.Concat(Enumerable.Repeat(response, 4)));
        return path;
    }

    // Use two independently running Windows programs and one temporary local
    // folder. All steps that connect to that folder go through the normal wizard.
    static void TeamFolder()
    {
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
        WriteRender311Journal(source, "render41@example.invalid");
        static void Set(Process child,string id,string path) =>
            ((ValuePattern)Find(child,id)!.GetCurrentPattern(ValuePattern.Pattern)).SetValue(path);

        void SelectInExplorer(Process child)
        {
            string Value() => ((ValuePattern)Find(child,"ExchangePath")!.GetCurrentPattern(ValuePattern.Pattern)).Current.Value;
            // UI Automation can expose a Win32 modal as an owned child of the WPF window.
            AutomationElement? Dialog() => FindProperty(child,AutomationElement.ClassNameProperty,"#32770") ??
                AutomationElement.RootElement.FindFirst(TreeScope.Children,new AndCondition(
                    new PropertyCondition(AutomationElement.ProcessIdProperty,child.Id),
                    new PropertyCondition(AutomationElement.ClassNameProperty,"#32770")));
            AutomationElement? Command(string id) => Dialog()?.FindFirst(TreeScope.Descendants,new AndCondition(
                new PropertyCondition(AutomationElement.ControlTypeProperty,ControlType.Button),
                new PropertyCondition(AutomationElement.AutomationIdProperty,id)));
            // The picker is seeded with a private temporary directory. No real
            // folders, address bar history or network resources are selected.
            Set(child,"ExchangePath",sandbox);
            Invoke(Find(child,"BrowseExchange")!);
            Wait("Browse opens the Windows folder dialog owned by this EXE",()=>Command("2")!=null);
            Invoke(Command("2")!);
            Wait("Cancelling Explorer leaves the draft unchanged",()=>Dialog()==null && Value()==sandbox);
            Invoke(Find(child,"BrowseExchange")!);
            AutomationElement? DirectoryItem() => Dialog()?.FindFirst(TreeScope.Descendants,new AndCondition(
                new PropertyCondition(AutomationElement.ControlTypeProperty,ControlType.ListItem),
                new PropertyCondition(AutomationElement.NameProperty,Path.GetFileName(folder))));
            Wait("Explorer lists the isolated team folder",()=>DirectoryItem()!=null && Command("1")!=null);
            ((SelectionItemPattern)DirectoryItem()!.GetCurrentPattern(SelectionItemPattern.Pattern)).Select();
            Invoke(Command("1")!);
            Wait("Windows returns the selected folder to the correct field",()=>Dialog()==null && Value()==folder);
            Invoke(Find(child,"ExchangeActions")!);
            Wait("Extra folder commands are in the path menu",()=>Named(child,"Проверить запись")!=null &&
                Named(child,"Открыть в Проводнике")!=null);
            Invoke(Named(child,"Проверить запись")!);
            Wait("The optional write check succeeds and removes its file",()=>
                Named(child,"Запись доступна. Временный файл удалён.")!=null && !Directory.EnumerateFileSystemEntries(folder).Any());
        }

        void Connect(Process child, bool publish)
        {
            if (publish)
            {
                Wait("The user with a local catalog opens settings",()=>Find(child,"Settings")?.Current.IsEnabled==true);
                Invoke(Find(child,"Settings")!);
            }
            Wait("The folder mode is available",()=>Find(child,"ModeShared")!=null);
            Invoke(Find(child,"ModeShared")!);
            Invoke(Find(child,"Next")!);
            if (!publish)
            {
                AutomationElement? Field(string label) => Window(child)?.FindFirst(TreeScope.Descendants,new AndCondition(
                    new PropertyCondition(AutomationElement.ControlTypeProperty,ControlType.Edit),
                    new PropertyCondition(AutomationElement.NameProperty,label)));
                Wait("A first-time colleague has only the required local D5 fields to fill",()=>
                    Field("D5 Render (.exe)")?.Current.IsOffscreen==false && Field("Журналы D5 Render")?.Current.IsOffscreen==false &&
                    Find(child,"Discover")!=null && !File.Exists(pointerB));
                ((ValuePattern)Field("D5 Render (.exe)")!.GetCurrentPattern(ValuePattern.Pattern)).SetValue(b.Render);
                ((ValuePattern)Field("Журналы D5 Render")!.GetCurrentPattern(ValuePattern.Pattern)).SetValue(source);
                Invoke(Find(child,"Next")!);
            }
            Wait(publish ? "Configured D5 skips source selection" : "The new setup reaches the team page",()=>
                Find(child,"ExchangePath")?.Current.IsOffscreen==false && Find(child,"TeamMode")!=null);
            // Set a private test root before allowing any path validation.
            var expand=(ExpandCollapsePattern)Find(child,"StorageOptions")!.GetCurrentPattern(ExpandCollapsePattern.Pattern);
            expand.Expand();
            Wait("Advanced settings retain the local root",()=>Find(child,"DataRoot")?.Current.IsOffscreen==false);
            Set(child,"DataRoot",publish ? Path.Combine(sandbox,"Основной ПК") : b.Root);
            expand.Collapse();
            if (publish)
            {
                Set(child,"ExchangePath",folder);
                var role=(ExpandCollapsePattern)Find(child,"TeamMode")!.GetCurrentPattern(ExpandCollapsePattern.Pattern);
                role.Expand();
                AutomationElement? PublishOption() => Find(child,"TeamMode")!.FindFirst(TreeScope.Descendants,
                    new PropertyCondition(AutomationElement.AutomationIdProperty,"TeamPublish"));
                Wait("Sharing roles are in one drop-down",()=>PublishOption()?.TryGetCurrentPattern(SelectionItemPattern.Pattern,out _) == true);
                ((SelectionItemPattern)PublishOption()!.GetCurrentPattern(SelectionItemPattern.Pattern)).Select();
                if (role.Current.ExpandCollapseState!=ExpandCollapseState.Collapsed) role.Collapse();
            }
            else
            {
                Set(child,"Employee",b.Employee);
                Set(child,"ComputerName",b.PC);
                SelectInExplorer(child);
            }
            Invoke(Find(child,"Next")!);
            Wait("Review selected team path",()=>Find(child,"Next")?.Current.Name=="Сохранить и начать");
            Invoke(Find(child,"Next")!);
            Wait("New profile asks before creating the private folders",()=>Find(child,"Confirm")?.Current.Name=="Создать");
            Invoke(Find(child,"Confirm")!);
            Wait("Folder settings committed with the selected role",()=>
                Find(child,"Next")==null && SettingsStore.Follow(publish?pointerA:pointerB) is {Trusted:true} saved &&
                saved.Profile.Team==(publish?TeamMode.Publish:TeamMode.Auto) && saved.Profile.Dir(Place.Exchange)==folder);
        }

        var receiver=Start(pointerB);
        Connect(receiver,false);
        b=SettingsStore.Follow(pointerB)!.Value.Profile;
        Wait("Empty shared folder stays unpublished until the owner opts in",()=>
            !File.Exists(shared) && Named(receiver,"Ждём список из общей папки. Проверьте настройки на основном ПК.")!=null &&
            Find(receiver,"Bind")?.Current.IsOffscreen!=false && Find(receiver,"AddMail")?.Current.IsOffscreen!=false);
        var owner=Start(pointerA);
        Connect(owner,true);
        Wait("Addresses entered locally are published once on switching to the shared profile",()=>
            File.Exists(shared) && TeamCatalog.Verify(File.ReadAllBytes(shared)).List.Accounts.Count==2 &&
            original.SequenceEqual(File.ReadAllBytes(a.AccountsFile)));
        Wait("A running subscriber recognizes the login immediately, no file selection or second import",()=>
            Named(receiver,"render41")!=null && Named(receiver,"render42")!=null && Named(receiver,"Занят")!=null &&
            Named(receiver,"Ожидает входа")!=null && Find(receiver,"AddMail")?.Current.IsOffscreen!=false);
        Wait("The owner sees the other computer's occupied account",()=>Named(owner,"Занят")!=null);
        Wait("Both sides already see two computers without a manual ID",()=>
            Named(owner,"На связи 2 из 2 ПК  ·  Основной ПК")!=null && Named(receiver,"На связи 2 из 2 ПК  ·  Список из папки")!=null);
        void AddPeer(Process child,string pointer,Guid peer)
        {
            Invoke(Find(child,"Computers")!);
            string add="AddComputer-"+peer.ToString("N");
            Wait("Discovered PC offered by name",()=>Find(child,add)!=null);
            Invoke(Find(child,add)!);
            Wait("Requested PC selected",()=>Find(child,add)==null && Find(child,"SaveComputers")!=null);
            Invoke(Find(child,"SaveComputers")!);
            Wait("Remembered two-PC roster survives the settings change",()=>Find(child,"SaveComputers")==null &&
                SettingsStore.Follow(pointer)?.Profile.Expected.Any(c=>c.Id==peer)==true && Named(child,"Занят")!=null);
        }
        AddPeer(owner,pointerA,b.Installation);
        AddPeer(receiver,pointerB,SettingsStore.Follow(pointerA)!.Value.Profile.Installation);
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
