using System.Diagnostics;
using System.IO;
using System.Windows.Automation;
using D5Monitor.Core;

namespace D5Monitor.UiTests;

internal static partial class ReleaseSmoke
{
    static void EnterMail()
    {
        using var self = Process.GetCurrentProcess();
        var p = Profile.New();
        p.Root = Path.Combine(Root, "Ввод адресов");
        p.Render = Environment.ProcessPath!;
        string source = Directory.CreateDirectory(Path.Combine(Root, "Источник почты")).FullName;
        p.Logs = [source];
        var json = System.Text.Json.JsonSerializer.Serialize("{\"code\":0,\"success\":true,\"data\":{\"userId\":7788991}}");
        var log = Path.Combine(source, $"service_{self.StartTime:yyyyMMdd-HHmmss}.{self.Id}.log");
        File.WriteAllText(log,$"MiniDumper::MiniDumper] pid : {self.Id}\n"+
            $"LoginFunction::OnVerifyResponse] OnVerifyResponse:goo.gle/debugstr\nusername: \"render01@example.invalid\"\nreponsedata: {json}\n"+
            "LoginFunction::OnVerifyResponse] RETURN CODE: 0 return msg: success\n");
        string pointer = Path.Combine(Root,"импорт.pointer.json");
        SettingsStore.Commit(SettingsStore.Prepare(p,pointer,null),true);
        var child = Start(pointer);
        AutomationElement? Entry() => new[] { Find(child,"AddMailEmpty"), Find(child,"AddMail") }
            .FirstOrDefault(b => b?.Current.IsOffscreen == false && b.Current.IsEnabled);
        Wait("Direct entry is visible before a known account is registered", () =>
            Find(child,"Bind")?.Current.IsOffscreen == false && Entry() != null);
        Invoke(Entry()!);
        Wait("Direct entry opens a multiline field", () => Find(child,"MailInput") != null);
        var box = (ValuePattern)Find(child,"MailInput")!.GetCurrentPattern(ValuePattern.Pattern);
        box.SetValue("render01@example.invalid\r\nrender02@example.invalid\r\nRENDER01@example.invalid\r\n");
        Invoke(Find(child,"AddAddresses")!);
        Wait("One click saves two unique names and discovers the already active verified login", () =>
            SettingsStore.ReadCatalog(p.AccountsFile).Accounts is [{D5Id:"7788991"},{D5Id:""}] &&
            !File.ReadAllText(p.AccountsFile).Contains('@') && Named(child,"Занят") != null &&
            Named(child,"Ожидает входа") != null && Find(child,"MailInput") == null);
        End(child);
        child = Start(pointer);
        Wait("Previously imported addresses survive restart and another address can be entered directly", () =>
            Named(child,"render02") != null && Named(child,"Занят") != null && Entry() != null);
        Invoke(Entry()!);
        Wait("Header opens direct mail input again", () => Find(child,"MailInput") != null);
        ((ValuePattern)Find(child,"MailInput")!.GetCurrentPattern(ValuePattern.Pattern)).SetValue("render03@example.invalid");
        Invoke(Find(child,"AddAddresses")!);
        Wait("Adding one more address preserves the first binding", () =>
            SettingsStore.ReadCatalog(p.AccountsFile).Accounts is [{D5Id:"7788991"},{D5Id:""},{Name:"render03"}] &&
            Named(child,"render03") != null && Named(child,"Занят") != null);
        End(child);
    }
}
