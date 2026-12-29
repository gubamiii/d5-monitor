using System.Diagnostics;
using System.Security.Cryptography;

namespace D5Monitor;

// All names are derived from our own EXE and a fresh operation ID.
// No arguments or release metadata may select a replacement target.
internal sealed class UpdateStage
{
    internal const string Prefix = ".d5-update-";
    internal Guid Id { get; }
    internal string Target { get; }
    internal string Folder { get; }
    internal string Helper => Child(UpdateRelease.Executable);
    internal string Candidate => Child("next.exe");
    internal string Backup => Child("previous.exe");
    internal string Manifest => Child(UpdateRelease.Manifest);
    internal string Archive => Child("download.zip");
    internal string Event(string name) => $@"Local\D5Monitor.Update.{Id:N}.{name}";

    internal UpdateStage(string target, Guid id, Profile? profile = null)
    {
        if (id == Guid.Empty || !string.Equals(Path.GetFileName(target), UpdateRelease.Executable,
                StringComparison.OrdinalIgnoreCase))
            throw new InputException("Верните программе имя D5Monitor.exe и попробуйте снова.");
        Id = id;
        var settings = profile ?? Profile.New();
        Target = Paths.Destination(settings, target);
        Folder = Paths.Destination(settings, Path.Combine(Path.GetDirectoryName(Target)!, Prefix + id.ToString("N")));
        if (settings.Shared && Paths.Inside(Target, settings.Dir(Place.Exchange)))
            throw new InputException("Перенесите D5 Monitor из папки обмена в личную локальную папку.");
    }

    string Child(string file) => Paths.LocalOnly(Path.Combine(Folder, file));

    internal static UpdateStage FromHelper()
    {
        var path = Paths.LocalOnly(Environment.ProcessPath!);
        var dir = new DirectoryInfo(Path.GetDirectoryName(path)!);
        if (!dir.Name.StartsWith(Prefix, StringComparison.Ordinal) || dir.Parent == null
            || !Guid.TryParseExact(dir.Name.AsSpan(Prefix.Length), "N", out var id)) throw UpdateRelease.Invalid();
        var stage = new UpdateStage(Path.Combine(dir.Parent.FullName, UpdateRelease.Executable), id);
        if (!Paths.Same(stage.Helper, path)) throw UpdateRelease.Invalid();
        return stage;
    }

    internal static FileStream OpenLocked(string path)
    {
        var stream = CheckedFiles.OpenVerifiedPath(Paths.LocalOnly(path), FileShare.Read);
        try
        {
            if (CheckedFiles.Inspect(stream.SafeFileHandle).Links != 1) throw UpdateRelease.Invalid();
            return stream;
        }
        catch { stream.Dispose(); throw; }
    }

    internal static string Hash(Stream stream) => Convert.ToHexString(SHA256.HashData(stream));

    internal static FileStream LockImage(string path, string digest, long expectedSize, Version version)
    {
        var file = OpenLocked(path);
        try
        {
            if (file.Length != expectedSize || Hash(file) != digest) throw UpdateRelease.Invalid();
            var info = FileVersionInfo.GetVersionInfo(path);
            if (new Version(info.FileMajorPart, info.FileMinorPart, info.FileBuildPart) != version
                || info.FilePrivatePart != 0) throw UpdateRelease.Invalid();
            return file;
        }
        catch { file.Dispose(); throw; }
    }

    internal void CheckInstallation()
    {
        using var current = OpenLocked(Target);
        if (current.Length is < 1024 * 1024 or > UpdateRelease.MaxExecutable)
            throw new InputException("Установка доступна в автономной сборке D5 Monitor.");
        CheckOtherInstances();
    }

    internal void CheckOtherInstances()
    {
        var processes = Process.GetProcessesByName("D5Monitor");
        try
        {
            foreach (var process in processes)
            {
                if (process.Id == Environment.ProcessId) continue;
                try
                {
                    if (process.MainModule?.FileName is string path && Paths.Same(Target, path))
                        throw new InputException("Закройте остальные экземпляры D5 Monitor из этой папки и повторите установку.");
                }
                catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception)
                { /* An exited/inaccessible process cannot be identified. Windows still enforces the image lock. */ }
            }
        }
        finally { foreach (var process in processes) process.Dispose(); }
    }

    internal void Create()
    {
        if (Directory.Exists(Folder)) throw UpdateRelease.Invalid();
        Directory.CreateDirectory(Folder);
        CheckedFiles.CheckDirectory(Folder);
    }

    internal void PrepareHelper(UpdateRelease release)
    {
        using (var file = new FileStream(Manifest, FileMode.CreateNew, FileAccess.Write, FileShare.None))
        {
            file.Write(release.Proof.Span);
            file.Flush(true);
        }
        using var current = OpenLocked(Target);
        using var helper = new FileStream(Helper, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        current.CopyTo(helper);
        helper.Flush(true);
    }

    // Only the files owned by this transaction. Never recursively delete a folder, a
    // profile, or the rollback copy. A retained previous.exe is for manual recovery.
    internal void Clean(bool includeHelper)
    {
        foreach (string name in new[] { "next.exe", UpdateRelease.Manifest, "download.zip", UpdateRelease.Executable })
        {
            if (!includeHelper && name == UpdateRelease.Executable) continue;
            try { File.Delete(Child(name)); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or InputException) { }
        }
        try { Directory.Delete(Paths.LocalOnly(Folder), recursive: false); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InputException) { }
    }
}
