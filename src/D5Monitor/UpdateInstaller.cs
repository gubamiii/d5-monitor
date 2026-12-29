using System.Diagnostics;
using System.Globalization;
using System.Threading;

namespace D5Monitor;

internal static class UpdateInstaller
{
    internal const string Apply = "--apply-update";
    internal const string Restart = "--after-update";
    const string Ready = "Ready", Proceed = "Proceed", Started = "Started";
    internal sealed record Receipt(UpdateStage Stage, int HelperPid);

    static EventWaitHandle Signal(UpdateStage stage, string name)
    {
        var signal = new EventWaitHandle(false, EventResetMode.ManualReset, stage.Event(name), out bool created);
        if (created) return signal;
        signal.Dispose();
        throw UpdateRelease.Invalid();
    }

    static Process Launch(string exe, params string[] args)
    {
        var launch = new ProcessStartInfo(Paths.LocalOnly(exe))
        {
            UseShellExecute = false, WorkingDirectory = Path.GetDirectoryName(exe)!, CreateNoWindow = true
        };
        foreach (var arg in args) launch.ArgumentList.Add(arg);
        return Process.Start(launch) ?? throw new IOException("Не удалось запустить обновление.");
    }

    static bool WaitForSignal(EventWaitHandle signal, Process process, int seconds, CancellationToken token)
    {
        var time = Stopwatch.StartNew();
        while (time.Elapsed.TotalSeconds < seconds)
        {
            token.ThrowIfCancellationRequested();
            if (signal.WaitOne(120)) return true;
            if (process.HasExited) return signal.WaitOne(0);
        }
        return false;
    }

    // Runs off the dispatcher. The current program stays alive until an independent
    // helper has rechecked both EXEs and is waiting for explicit permission to proceed.
    internal static async Task InstallAsync(UpdateRelease release, Profile? profile, string pointer,
        IProgress<int> progress, CancellationToken token)
    {
        if (release.Version <= UpdateRelease.Installed) throw UpdateRelease.Invalid();
        var stage = new UpdateStage(Environment.ProcessPath!, Guid.NewGuid(), profile);
        stage.CheckInstallation();
        stage.Create();
        bool handedOff = false;
        Process? helper = null;
        try
        {
            await UpdateClient.DownloadAsync(release, stage.Archive, stage.Candidate, progress, token)
                .ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            using (UpdateStage.LockImage(stage.Candidate, release.ExeSha256, release.ExeSize, release.Version)) { }
            stage.CheckOtherInstances();
            stage.PrepareHelper(release);
            using var ready = Signal(stage, Ready);
            using var proceed = Signal(stage, Proceed);
            using var parent = Process.GetCurrentProcess();
            using (var original = UpdateStage.OpenLocked(stage.Target))
            using (UpdateStage.LockImage(stage.Helper, UpdateStage.Hash(original), original.Length, UpdateRelease.Installed))
            {
                token.ThrowIfCancellationRequested();
                helper = Launch(stage.Helper, Apply, parent.Id.ToString(CultureInfo.InvariantCulture),
                    parent.StartTime.ToUniversalTime().Ticks.ToString(CultureInfo.InvariantCulture), "--pointer", pointer);
            }
            if (!WaitForSignal(ready, helper, 30, token)) throw new IOException("Не удалось подготовить обновление.");
            token.ThrowIfCancellationRequested();
            handedOff = proceed.Set();
            if (!handedOff) throw new IOException("Не удалось передать обновление.");
        }
        finally
        {
            if (!handedOff)
            {
                if (helper != null) helper.WaitForExit(5500);
                stage.Clean(includeHelper: true);
            }
            helper?.Dispose();
        }
    }

    internal static int RunHelper(string[] args)
    {
        // Never start the tray, load a profile, or accept a path to an executable here.
        try
        {
            if (args is not [Apply, var processId, var startTime, "--pointer", var pointer]
                || !int.TryParse(processId, NumberStyles.None, CultureInfo.InvariantCulture, out int pid)
                || !long.TryParse(startTime, NumberStyles.None, CultureInfo.InvariantCulture, out long ticks))
                return 2;
            pointer = Startup.ParseLink(["--pointer", pointer]);
            var stage = UpdateStage.FromHelper();
            using var parent = Process.GetProcessById(pid);
            if (parent.StartTime.ToUniversalTime().Ticks != ticks || parent.MainModule?.FileName is not string path
                || !Paths.Same(stage.Target, path)) return 2;
            using var ready = EventWaitHandle.OpenExisting(stage.Event(Ready));
            using var proceed = EventWaitHandle.OpenExisting(stage.Event(Proceed));
            var release = UpdateRelease.Verify(JsonFile.Bytes(stage.Manifest, UpdateRelease.MaxManifest));
            if (release.Version <= UpdateRelease.Installed) return 2;
            string oldHash;
            long oldSize;
            using (var self = UpdateStage.OpenLocked(stage.Helper))
            {
                oldHash = UpdateStage.Hash(self);
                oldSize = self.Length;
            }
            using (UpdateStage.LockImage(stage.Target, oldHash, oldSize, UpdateRelease.Installed))
            using (UpdateStage.LockImage(stage.Candidate, release.ExeSha256, release.ExeSize, release.Version))
            {
                if (parent.HasExited || !ready.Set() || !proceed.WaitOne(5000)) return 2;
            }
            if (!parent.WaitForExit(30000))
            {
                MessageBox.Show("D5 Monitor ещё работает. Обновление отложено.", "D5 Monitor",
                    MessageBoxButton.OK, MessageBoxImage.Warning);
                return 3;
            }
            return ReplaceAndRestart(stage, pointer, release, oldHash, oldSize);
        }
        catch (Exception) { return 2; } // The parent displays one local error if the handshake failed.
    }

    static int ReplaceAndRestart(UpdateStage stage, string pointer, UpdateRelease release, string oldHash, long oldSize)
    {
        try
        {
            stage.CheckOtherInstances();
            using (UpdateStage.LockImage(stage.Target, oldHash, oldSize, UpdateRelease.Installed)) { }
            using (UpdateStage.LockImage(stage.Candidate, release.ExeSha256, release.ExeSize, release.Version)) { }
            if (File.Exists(stage.Backup)) throw UpdateRelease.Invalid();
            Replace(stage.Candidate, stage.Target, stage.Backup);
            bool started = StartAndConfirm(stage, pointer, release.ExeSha256, release.ExeSize, release.Version);
            if (!started)
            {
                // A slow but live instance must never be killed or overwritten.
                ReportBackup(stage);
                return 4;
            }
            try { File.Delete(stage.Backup); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or InputException) { }
            return 0;
        }
        catch (Exception)
        {
            try
            {
                Restore(stage, oldHash, oldSize, release.ExeSha256, release.ExeSize, release.Version);
                if (!StartAndConfirm(stage, pointer, oldHash, oldSize, UpdateRelease.Installed))
                { ReportBackup(stage); return 4; }
                MessageBox.Show("Обновление не установлено. Запущена прежняя версия.", "D5 Monitor",
                    MessageBoxButton.OK, MessageBoxImage.Warning);
            }
            catch (Exception) { ReportBackup(stage); }
            return 3;
        }
        finally { stage.Clean(includeHelper: false); }
    }

    static void ReportBackup(UpdateStage stage)
    {
        string message = "Не удалось подтвердить запуск. Проверьте D5Monitor.exe в папке приложения.";
        if (File.Exists(stage.Backup)) message += "\n\nПредыдущая версия сохранена в\n" + stage.Backup;
        MessageBox.Show(message, "D5 Monitor", MessageBoxButton.OK, MessageBoxImage.Warning);
    }

    internal static void Replace(string source, string destination, string? backup)
    {
        for (int attempt = 0; ; attempt++)
        {
            try
            {
                File.Replace(Paths.LocalOnly(source), Paths.LocalOnly(destination),
                    backup == null ? null : Paths.LocalOnly(backup));
                return;
            }
            catch (Exception e) when (attempt < 6 && e is IOException or UnauthorizedAccessException
                && (e.HResult & 0xFFFF) is 5 or 32 or 33 or 1224 && (backup == null || !File.Exists(backup)))
            { Thread.Sleep(50 << attempt); }
        }
    }

    internal static void Restore(UpdateStage stage, string oldHash, long oldSize,
        string newHash, long newSize, Version newVersion)
    {
        if (File.Exists(stage.Backup))
        {
            using (UpdateStage.LockImage(stage.Backup, oldHash, oldSize, UpdateRelease.Installed)) { }
            if (File.Exists(stage.Target))
            {
                using (UpdateStage.LockImage(stage.Target, newHash, newSize, newVersion)) { }
                Replace(stage.Backup, stage.Target, null);
            }
            else File.Move(stage.Backup, Paths.LocalOnly(stage.Target), overwrite: false);
        }
        using var restored = UpdateStage.LockImage(stage.Target, oldHash, oldSize, UpdateRelease.Installed);
    }

    static bool StartAndConfirm(UpdateStage stage, string pointer, string digest, long size, Version version)
    {
        using var started = Signal(stage, Started);
        using var image = UpdateStage.LockImage(stage.Target, digest, size, version);
        using var child = Launch(stage.Target, Restart, stage.Id.ToString("N"),
            Environment.ProcessId.ToString(CultureInfo.InvariantCulture), "--pointer", pointer);
        if (WaitForSignal(started, child, 60, CancellationToken.None)) return true;
        if (child.HasExited) throw new IOException("Обновлённая программа завершилась до запуска.");
        return false;
    }

    internal static Receipt ReadReceipt(string[] args)
    {
        if (args is not [Restart, var key, var processId, "--pointer", _]
            || !Guid.TryParseExact(key, "N", out var id)
            || !int.TryParse(processId, NumberStyles.None, CultureInfo.InvariantCulture, out int pid))
            throw UpdateRelease.Invalid();
        return new Receipt(new UpdateStage(Environment.ProcessPath!, id), pid);
    }

    // Signal only after a real window has rendered. The running helper cannot delete
    // its own executable, so the new instance removes it after the helper has exited.
    internal static async Task AcknowledgeAsync(Receipt receipt)
    {
        try
        {
            using var helper = Process.GetProcessById(receipt.HelperPid);
            if (helper.MainModule?.FileName is not string path || !Paths.Same(path, receipt.Stage.Helper)) return;
            using (var signal = EventWaitHandle.OpenExisting(receipt.Stage.Event(Started)))
                signal.Set();
            await helper.WaitForExitAsync().ConfigureAwait(false);
            receipt.Stage.Clean(includeHelper: true);
        }
        catch (Exception) { /* A missing helper must not prevent use of the main program. */ }
    }
}
