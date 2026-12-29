using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Buffers;
using Microsoft.Win32;
using Microsoft.Win32.SafeHandles;

namespace D5Monitor.Core;

public sealed record Candidates(List<string> Render, List<string> Launcher, List<string> Logs, List<string> LauncherLogs);
public static class Discovery
{
    internal static readonly string[] EditorFiles = ["d5_launcher.exe", "d5_view.exe", "d5_launcher_new.exe", "d5_immerse.exe"];
    public static Candidates Find()
    {
        var found = new Candidates([], [], [], []);
        static void Add(List<string> items, string path, bool directory = false)
        {
            try
            {
                Paths.LocalOnly(path);
                if ((directory ? Directory.Exists(path) : File.Exists(path)) &&
                    !items.Contains(path, StringComparer.OrdinalIgnoreCase)) items.Add(path);
            }
            catch (Exception e) when (e is InputException or IOException or UnauthorizedAccessException) {}
        }
        string config = Path.Combine(Paths.Roaming, "D5Config");
        try
        {
            foreach (var sub in Directory.EnumerateDirectories(Paths.LocalOnly(config)).Take(64))
                Add(found.Logs, Path.Combine(sub, "logs"), true);
        }
        catch (Exception e) when (e is InputException or IOException or UnauthorizedAccessException) {}
        Add(found.Logs, Path.Combine(Paths.Local, "d5_immerse", "Saved", "Logs"), true);
        Add(found.LauncherLogs, Path.Combine(Paths.Roaming, "D5Launcher", "logs"), true);
        var roots = new List<string> { Path.Combine(Paths.Programs, "D5"), Path.Combine(Paths.Roaming, "D5"),
            Path.Combine(Paths.Local, "D5"), Path.Combine(Paths.Local, "Programs", "D5") };
        foreach (var drive in Paths.LocalDrives())
        {
            roots.Add(Path.Combine(drive, "D5"));
            roots.Add(Path.Combine(drive, "Program Files", "D5"));
            roots.Add(Path.Combine(drive, "Program Files (x86)", "D5"));
        }
        foreach (var hive in new[] { Registry.CurrentUser, Registry.LocalMachine })
        foreach (var key in new[] { @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall",
                                    @"SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall" })
        {
            try
            {
                using var parent = hive.OpenSubKey(key);
                foreach (string sub in parent?.GetSubKeyNames() ?? [])
                {
                    using var entry = parent!.OpenSubKey(sub);
                    if (entry?.GetValue("DisplayName") is string title && title.StartsWith("D5 ", StringComparison.OrdinalIgnoreCase)
                        && entry.GetValue("InstallLocation", null, RegistryValueOptions.DoNotExpandEnvironmentNames) is string location)
                        roots.Add(location);
                }
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Security.SecurityException) {}
        }
        foreach (var root in roots.Where(x => !string.IsNullOrWhiteSpace(x)).Distinct(StringComparer.OrdinalIgnoreCase))
        {
            Add(found.Launcher, Path.Combine(root, "D5 Launcher", "D5Launcher.exe"));
            Add(found.Launcher, Path.Combine(root, "D5Launcher.exe"));
            foreach (string folder in new[] { Path.Combine(root, "D5 Render"), root })
            {
                foreach (var file in EditorFiles) Add(found.Render, Path.Combine(folder, file));
                Add(found.Render, Path.Combine(folder, "d5_immerse", "Binaries", "Win64", "d5_immerse.exe"));
            }
        }
        using var current = Process.GetCurrentProcess();
        int session = current.SessionId;
        foreach (string file in EditorFiles.Append("D5Launcher.exe"))
        foreach (var process in Process.GetProcessesByName(Path.GetFileNameWithoutExtension(file)))
        {
            using (process)
                if (ProcessProbe.InSession(process.Id, session) == true && NativeProcess.PathOf(process.Id, out _) is string path)
                    Add(file == "D5Launcher.exe" ? found.Launcher : found.Render, path);
        }
        return found;
    }
}

internal static class NativeProcess
{
    [DllImport("kernel32.dll", SetLastError = true)]
    static extern SafeProcessHandle OpenProcess(uint access, bool inherit, int pid);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern bool QueryFullProcessImageName(SafeProcessHandle handle, int flags, [Out] char[] path, ref int count);

    [DllImport("kernel32.dll", SetLastError = true)]
    static extern bool GetProcessTimes(SafeProcessHandle handle, out long creation, out long exit,
        out long kernel, out long user);

    internal static string? PathOf(int pid, out DateTimeOffset started)
    {
        started = default;
        using var h = OpenProcess(0x1000 /* QUERY_LIMITED_INFORMATION */, false, pid);
        if (h.IsInvalid || !GetProcessTimes(h, out long birth, out _, out _, out _)) return null;
        started = new DateTimeOffset(DateTime.FromFileTimeUtc(birth));
        char[] buffer = ArrayPool<char>.Shared.Rent(512);
        try
        {
            int size = buffer.Length;
            if (QueryFullProcessImageName(h, 0, buffer, ref size)) return new string(buffer, 0, size);
            if (Marshal.GetLastPInvokeError() != 122) return null;
            var larger = ArrayPool<char>.Shared.Rent(32768);
            ArrayPool<char>.Shared.Return(buffer, clearArray: true);
            buffer = larger;
            size = buffer.Length;
            return QueryFullProcessImageName(h, 0, buffer, ref size) ? new string(buffer, 0, size) : null;
        }
        finally { ArrayPool<char>.Shared.Return(buffer, clearArray: true); }
    }
}
