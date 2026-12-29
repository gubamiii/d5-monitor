using D5Monitor.Core;
using System.IO;
using System.Net.Http;
using System.Security.Cryptography;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;

namespace D5Monitor.UiTests;

internal static partial class Program
{
    static void UpdateChecks(MainWindow main)
    {
        int invoked = 0;
        main.UpdatesRequested += () => invoked++;
        True(invoked == 0, "Opening the monitor does not request updates");
        Press(main,"Updates");
        True(invoked == 1, "Updates has a dedicated button on the main screen");
        main.Width = main.MinWidth;
        Pump();
        True(Tree(main).OfType<Button>().Single(b => AutomationProperties.GetAutomationId(b) == "Updates")
            is { IsVisible: true, ActualWidth: > 24 }, "Update button remains visible at minimum width");
        Shot(main, "minimum");
        main.Width = 1020;
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        UpdateRelease Offer(string version)
        {
            var bytes = JsonFile.Encode(new UpdateRelease.Payload(1, UpdateRelease.Product, version,
                68933030, new string('A',64), 70000000, new string('C',64)));
            return UpdateRelease.Verify(JsonFile.Encode(new UpdateRelease.Envelope(bytes,
                key.SignData(bytes,HashAlgorithmName.SHA256))), key);
        }
        static string Title(Window window) => Tree(window).OfType<TextBlock>()
            .Single(t => AutomationProperties.GetAutomationId(t) == "UpdateTitle").Text;
        static Task Refuse(UpdateRelease _, IProgress<int> __, CancellationToken ___) =>
            throw new Exception("Unexpected installation attempt");
        foreach (var version in new[] { UpdateRelease.Installed.ToString(), "0.5.0" })
        {
            var current = new UpdateWindow(_ => Task.FromResult(Offer(version)), Refuse);
            Show(current);
            True(Title(current) == "Обновлений нет" && !Tree(current).OfType<Button>().Any(b =>
                b.IsVisible && AutomationProperties.GetAutomationId(b) == "UpdateAction"),
                $"No install action for equal/older release {version}");
            Shot(current, "up-to-date");
            Press(current, "UpdateCancel");
        }
        int checks = 0, installs = 0;
        var available = new UpdateWindow(_ => ++checks == 1
            ? Task.FromException<UpdateRelease>(new HttpRequestException("example.invalid/?fixture=not-for-ui"))
            : Task.FromResult(Offer("2.0.0")), (_,_,_) =>
        {
            installs++;
            return Task.FromException(new InvalidDataException("opaque error"));
        });
        Show(available);
        True(!Tree(available).OfType<TextBlock>().Any(x => x.Text.Contains("example.invalid")) &&
            Title(available).Contains("Не удалось"), "Network failure UI does not disclose request details");
        Shot(available,"update-offline",true);
        Press(available,"UpdateAction");
        True(checks == 2 && installs == 0 && Title(available).Contains("2.0.0"), "Retry offers newer version without installing");
        Shot(available, "update-offer", true);
        Press(available,"UpdateAction");
        True(installs == 1 && Title(available) == "Обновление не установлено",
            "A separate click confirms installation, invalid release keeps window intact");
        Shot(available, "update-invalid");
        available.Close();
        bool cancelled = false;
        var loading = new UpdateWindow(async token =>
        {
            try { await Task.Delay(Timeout.Infinite,token); }
            finally { cancelled = token.IsCancellationRequested; }
            return Offer("2.0.0");
        }, Refuse);
        Show(loading);
        Shot(loading,"update-checking");
        Press(loading, "UpdateCancel");
        for (int i = 0; i < 50 && loading.IsVisible; i++) { Thread.Sleep(10); Pump(); }
        True(cancelled && !loading.IsVisible, "Cancelling a pending check closes without installation");
        bool aborted = false;
        var downloading = new UpdateWindow(_ => Task.FromResult(Offer("2.0.0")), async (_, progress,token) =>
        {
            progress.Report(62);
            try { await Task.Delay(Timeout.Infinite, token); }
            finally { aborted = token.IsCancellationRequested; }
        });
        Show(downloading);
        var install = Tree(downloading).OfType<Button>().Single(x => AutomationProperties.GetAutomationId(x) == "UpdateAction");
        install.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Pump();
        True(Tree(downloading).OfType<ProgressBar>().Single().Value == 62 && !install.IsEnabled,
            "Download shows progress and blocks duplicate install");
        Shot(downloading,"update-download",true);
        downloading.Close();
        for (int i = 0; i < 50 && downloading.IsVisible; i++) { Thread.Sleep(10); Pump(); }
        True(aborted && !downloading.IsVisible, "Closing during download cancels the operation");
        SwapChecks();
    }

    static void SwapChecks()
    {
        static void Denied(Action operation)
        {
            try { operation(); }
            catch (Exception ex) when (ex is InputException or InvalidDataException or IOException) { return; }
            throw new Exception("Unsafe installation allowed");
        }
        string dir = Path.Combine(_out,"обновление с пробелами " + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        var target = Path.Combine(dir, UpdateRelease.Executable);
        var stage = new UpdateStage(target, Guid.NewGuid());
        var profile = Profile.New();
        profile.Logs = [dir];
        Denied(() => new UpdateStage(target, Guid.NewGuid(),profile));
        Denied(() => new UpdateStage(Path.Combine(dir,"other.exe"),Guid.NewGuid()));
        Denied(() => new UpdateStage(@"\\example.invalid\test\D5Monitor.exe",Guid.NewGuid()));
        Denied(() => new UpdateStage(Path.Combine(dir,"D5 Render","D5Monitor.exe"),Guid.NewGuid()));
        Denied(() => new UpdateStage(target,Guid.Empty));
        True(UpdateInstaller.RunHelper(["--apply-update"]) != 0, "Invalid helper commands and unsafe installation paths rejected");
        File.Copy(Environment.ProcessPath!, target);
        string userFile = Path.Combine(dir,"profile.json");
        File.WriteAllText(userFile,"untouched");
        stage.Create();
        Denied(stage.Create);
        string unknown = Path.Combine(stage.Folder,"keep.txt");
        File.WriteAllText(unknown,"user file");
        using var dummy = new MemoryStream(File.ReadAllBytes(target));
        string old = UpdateStage.Hash(dummy);
        File.Copy(target,stage.Candidate);
        using (var stream = new FileStream(stage.Candidate,FileMode.Append)) stream.WriteByte(42);
        using var modified = new MemoryStream(File.ReadAllBytes(stage.Candidate));
        string next = UpdateStage.Hash(modified);
        Denied(() => UpdateStage.LockImage(stage.Candidate, old, modified.Length, UpdateRelease.Installed).Dispose());
        UpdateInstaller.Replace(stage.Candidate,stage.Target,stage.Backup);
        True(File.Exists(stage.Backup) && File.ReadAllBytes(target).Length == modified.Length, "Atomic replacement retains previous EXE");
        UpdateInstaller.Restore(stage,old,dummy.Length,next,modified.Length,UpdateRelease.Installed);
        True(File.ReadAllBytes(target).SequenceEqual(dummy.ToArray()) && !File.Exists(stage.Backup),
            "Failed start restores the original executable byte for byte");
        File.Copy(target,stage.Candidate);
        File.Copy(target,stage.Backup);
        stage.Clean(includeHelper:true);
        True(File.Exists(unknown) && File.Exists(stage.Backup) && !File.Exists(stage.Candidate)
            && File.ReadAllText(userFile) == "untouched", "Cleanup preserves profiles, retained backup and unrelated files");
        foreach (var file in new[] { userFile,target,stage.Backup,unknown }) File.Delete(file);
        Directory.Delete(stage.Folder,false);
        Directory.Delete(dir,false);
    }
}
