using D5Monitor.Core;
using System.Diagnostics;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Windows.Automation;

namespace D5Monitor.UiTests;

internal static partial class ReleaseSmoke
{
    // Explicit, isolated integration test. The supplied previous build must understand
    // this update protocol. A live previous release uses GitHub only after the UI click.
    public static int Upgrade(string previous, string current, bool rollback, bool team, bool recognition)
    {
        static string Hash(string path)
        {
            using var stream = File.OpenRead(path);
            return Convert.ToHexString(SHA256.HashData(stream));
        }
        try
        {
            string folder = Directory.CreateDirectory(Paths.LocalOnly(Path.Combine(Root, "Версия с пробелами"))).FullName;
            _exe = Path.Combine(folder, UpdateRelease.Executable);
            previous = Paths.LocalOnly(Path.GetFullPath(previous));
            current = Paths.LocalOnly(Path.GetFullPath(current));
            string oldHash = Hash(previous), newHash = Hash(current);
            if (oldHash == newHash) throw new InvalidOperationException("Expected different test builds");
            File.Copy(previous, _exe);
            var profile = Profile.New(team ? Mode.Shared : Mode.Demo);
            profile.Root = Path.Combine(Root, "До обновления");
            string? journal = null, journalHash = null;
            if (team)
            {
                profile.PC = "Проверка обновления"; profile.Employee = "Анна";
                profile.Logs = [Directory.CreateDirectory(Path.Combine(Root, "Тестовые журналы")).FullName];
                if (recognition)
                {
                    profile.Render = Environment.ProcessPath!;
                    journal = WriteRender311Journal(profile.Logs[0], "render99@example.invalid");
                    journalHash = Hash(journal);
                }
                else
                {
                    profile.Render = Path.Combine(Directory.CreateDirectory(Path.Combine(Root, "Тестовый редактор")).FullName,
                        "test-render.exe");
                    File.WriteAllBytes(profile.Render, []);
                }
            }
            string pointer = rollback ? Path.Combine(folder, "D5Monitor.pointer.json") : Path.Combine(Root,"указатель теста.pointer.json");
            var stored = SettingsStore.Commit(SettingsStore.Prepare(profile,pointer,null),true);
            string settingsHash = Hash(stored.File), pointerHash = Hash(pointer), catalogHash = Hash(profile.AccountsFile);
            if (team)
            {
                var admin = Profile.New(Mode.Shared);
                admin.Root = Path.Combine(Root,"Новая команда");
                admin.Overrides[Place.Exchange] = profile.Dir(Place.Exchange);
                admin.Team=TeamMode.Publish;
                Directory.CreateDirectory(admin.Dir(Place.State));
                var entered = MailCatalog.Prepare(AccountList.Empty,"render99@example.invalid").Result;
                if (!new TeamCatalog(admin,null).Refresh(entered,DateTimeOffset.UtcNow).Healthy)
                    throw new Exception("Test team unavailable");
            }
            var initial = Start(rollback ? null : pointer);
            bool hadSharedList = FileVersionInfo.GetVersionInfo(previous) is { FileMajorPart: > 1 } or
                { FileMajorPart: 1, FileMinorPart: >= 4 };
            Wait("Old version opened the isolated profile", () => team
                ? (hadSharedList ? Named(initial,"render99") != null :
                    Named(initial,"Справочник пока пуст") != null && Named(initial,"render99") == null)
                : Find(initial, "DemoConflict") != null);
            if (recognition)
                Wait("1.5.0 loses the active account after the verification footer", () =>
                    Named(initial, "Аккаунт не определён") != null && Named(initial, "Занят") == null);
            Invoke(Find(initial, "Updates")!);
            string State() => $"{Find(initial, "UpdateTitle")?.Current.Name} {Find(initial, "UpdateDetail")?.Current.Name}";
            Wait("Update screen offers the new release", () =>
            {
                if (Find(initial, "UpdateAction")?.Current.Name == "Повторить") throw new Exception(State());
                return Find(initial, "UpdateAction")?.Current.Name == "Установить и перезапустить";
            }, 45);
            if (oldHash != Hash(_exe)) throw new Exception("Checks must not install");
            // Retain this test instance's activation handle until the candidate tries
            // to claim it. This makes the candidate exit before rendering a window.
            string suffix = Convert.ToHexString(SHA256.HashData(
                Encoding.UTF8.GetBytes(("pointer|" + pointer).ToUpperInvariant())));
            using var block = rollback ? EventWaitHandle.OpenExisting(@"Local\D5Monitor." + suffix) : null;
            Invoke(Find(initial, "UpdateAction")!);
            Wait("Old version handed off and exited normally", () =>
            {
                if (initial.HasExited) return initial.ExitCode == 0;
                if (Find(initial, "UpdateAction")?.Current.Name == "Повторить") throw new Exception(State());
                return false;
            }, 660);
            if (block != null)
            {
                if (!block.WaitOne(60000)) throw new Exception("Candidate never attempted to restart");
                block.Dispose();
                Console.WriteLine("PASS Candidate stopped before window confirmation");
                Wait("Rollback notice shown by this test's helper", () =>
                {
                    var helper = TestProcess(folder, helper:true);
                    if (helper == null || Window(helper) is not { } window) return false;
                    var ok = window.FindFirst(TreeScope.Descendants, new PropertyCondition(
                        AutomationElement.ControlTypeProperty,ControlType.Button));
                    if (ok == null) return false;
                    Invoke(ok);
                    return true;
                }, 75);
            }
            Process? restarted = null;
            Wait(team ? "Upgraded subscriber loads the team without reconfiguring the existing profile" :
                "Relaunched app restored the same demo profile", () =>
            {
                restarted ??= TestProcess(folder,helper:false);
                return restarted != null && (team ? Named(restarted,"render99") != null : Find(restarted, "DemoConflict") != null);
            }, 75);
            Wait("Helper and staging directory removed", () =>
                !Directory.EnumerateDirectories(folder, UpdateStage.Prefix + "*").Any(), 20);
            Wait("Installed binary and unchanged trusted pointer and profile verified", () =>
                Hash(_exe) == (rollback ? oldHash : newHash) && Hash(pointer) == pointerHash && Hash(stored.File) == settingsHash
                && Hash(profile.AccountsFile) == catalogHash && SettingsStore.Follow(pointer) is { Trusted:true } saved && saved.Profile.Installation == profile.Installation);
            if (recognition)
                Wait("The same still-running editor and unchanged journal show one occupied account after upgrading", () =>
                    Hash(journal!) == journalHash && Named(restarted!, "Занят") != null &&
                    Named(restarted!, "Аккаунт не определён") == null && Named(restarted!, "Ожидает входа") == null);
            Invoke(Find(restarted!, team ? "Accounts" : "DemoConflict")!);
            Wait("Relaunched monitor still responds to input", () =>
                Named(restarted!, team ? "Из общей папки · только чтение" : "Конфликт") != null);
            Console.WriteLine(rollback ? "PASS End-to-end rollback" : "PASS End-to-end upgrade");
            return 0;
        }
        catch (Exception e) { Console.WriteLine(e); return 1; }
        finally
        {
            foreach (var child in Children) { End(child); child.Dispose(); }
            if (Directory.Exists(Root) && Path.GetDirectoryName(Root) == Path.TrimEndingDirectorySeparator(Path.GetTempPath())
                && Path.GetFileName(Root).StartsWith("D5Monitor-Smoke-",StringComparison.Ordinal)
                && Paths.LocalOnly(Root) == Root)
            {
                try { Directory.Delete(Root, true); }
                catch (IOException) { Console.WriteLine("Test files still in use: " + Root); }
                catch (UnauthorizedAccessException) { Console.WriteLine("Test files still in use: " + Root); }
            }
        }
    }

    static Process? TestProcess(string folder, bool helper)
    {
        Process? match = null;
        foreach (var p in Process.GetProcessesByName("D5Monitor"))
        {
            try
            {
                if (p.MainModule?.FileName is not string path || !Paths.Inside(path,folder)) continue;
                if (helper)
                {
                    string dir = Path.GetDirectoryName(path)!;
                    if (Path.GetDirectoryName(dir) != folder || !Path.GetFileName(dir).StartsWith(UpdateStage.Prefix,StringComparison.Ordinal)
                        || !Guid.TryParseExact(Path.GetFileName(dir)[UpdateStage.Prefix.Length..],"N",out _)) continue;
                }
                else if (!Paths.Same(_exe,path)) continue;
                match = Children.FirstOrDefault(c => c.Id == p.Id && !c.HasExited);
                if (match == null) { match = p; Children.Add(p); }
            }
            catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException) { }
            finally { if (!ReferenceEquals(match,p)) p.Dispose(); }
        }
        return match;
    }
}
