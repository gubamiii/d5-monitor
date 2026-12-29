using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.ComponentModel;
using System.Text.RegularExpressions;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace D5Monitor.Core;

public sealed record ProcessScan(List<ProcessInfo> Processes, bool Incomplete);

public static class ProcessProbe
{
    static readonly StringComparer Ignore = StringComparer.OrdinalIgnoreCase;

    [InlineArray(260)]
    struct ImageName { private ushort _first; }

    [StructLayout(LayoutKind.Sequential)]
    struct ProcessEntry
    {
        public uint Size, Count, Id;
        public UIntPtr Heap;
        public uint Module, Threads, Parent;
        public int Priority;
        public uint Flags;
        public ImageName Name;
    }
    [DllImport("kernel32.dll", SetLastError = true)]
    static extern SafeFileHandle CreateToolhelp32Snapshot(uint flags, uint processId);
    [DllImport("kernel32.dll", ExactSpelling = true, SetLastError = true)]
    static extern bool Process32FirstW(SafeFileHandle handle, ref ProcessEntry item);
    [DllImport("kernel32.dll", ExactSpelling = true, SetLastError = true)]
    static extern bool Process32NextW(SafeFileHandle handle, ref ProcessEntry item);

    [DllImport("kernel32.dll", SetLastError = true)]
    static extern bool ProcessIdToSessionId(uint processId, out uint sessionId);

    // Check session only after matching an executable name. No modules, arguments, windows
    // or other details of unrelated processes are read.
    internal static bool? InSession(int pid, int current) =>
        ProcessIdToSessionId((uint)pid, out var session) ? session == current : null;

    static string InstallRoot(string exe)
    {
        string folder = Path.GetDirectoryName(exe)!;
        const string tail = @"\d5_immerse\Binaries\Win64";
        return folder.EndsWith(tail, StringComparison.OrdinalIgnoreCase) ? folder[..^tail.Length] : folder;
    }

    public static ProcessScan Scan(Profile p)
    {
        var editors = new HashSet<string>(Ignore) { Paths.LocalOnly(p.Render) };
        if (Discovery.EditorFiles.Contains(Path.GetFileName(p.Render), Ignore))
        {
            var root = InstallRoot(p.Render);
            foreach (string file in Discovery.EditorFiles) editors.Add(Path.Combine(root, file));
            editors.Add(Path.Combine(root, "d5_immerse", "Binaries", "Win64", "d5_immerse.exe"));
        }
        var launcher = p.Launcher.Length > 0 ? Paths.LocalOnly(p.Launcher)
            : Path.Combine(Paths.Programs, "D5", "D5 Launcher", "D5Launcher.exe");
        var editorNames = new HashSet<string>(Discovery.EditorFiles, Ignore) { Path.GetFileName(p.Render) };
        var names = editorNames.GetAlternateLookup<ReadOnlySpan<char>>();
        string launcherName = Path.GetFileName(launcher);
        bool incomplete = false;
        var found = new List<ProcessInfo>();
        var versions = new Dictionary<string, string>(Ignore);
        using var own = Process.GetCurrentProcess();
        int session = own.SessionId;

        // A single snapshot covers every supported spelling and the engine's parent PID.
        using var snapshot = CreateToolhelp32Snapshot(2 /* TH32CS_SNAPPROCESS */, 0);
        var entry = new ProcessEntry { Size = (uint)Marshal.SizeOf<ProcessEntry>() };
        if (snapshot.IsInvalid || !Process32FirstW(snapshot, ref entry)) return new([], true);
        do
        {
            var name = MemoryMarshal.Cast<ushort, char>((ReadOnlySpan<ushort>)entry.Name);
            int end = name.IndexOf('\0');
            if (end < 0) continue;
            name = name[..end];
            bool editor = names.Contains(name);
            if (!editor && !name.Equals(launcherName, StringComparison.OrdinalIgnoreCase)) continue;
            int pid = (int)entry.Id;
            bool? local = InSession(pid, session);
            if (local is not true)
            {
                if (editor && local == null) incomplete = true;
                continue;
            }
            try
            {
                var path = NativeProcess.PathOf(pid, out var start);
                if (path == null || !name.Equals(Path.GetFileName(path), StringComparison.OrdinalIgnoreCase) ||
                    (editor ? !editors.Contains(path) : !Ignore.Equals(path, launcher)))
                {
                    incomplete |= editor;
                    continue;
                }
                if (!versions.TryGetValue(path, out string? version))
                {
                    version = "—";
                    try
                    {
                        var raw = FileVersionInfo.GetVersionInfo(Paths.LocalOnly(path)).FileVersion ?? "";
                        var match = Regex.Match(raw, @"\b\d+(?:\.\d+){1,5}\b", RegexOptions.CultureInvariant,
                            TimeSpan.FromMilliseconds(100));
                        if (match.Success && match.Length <= 40) version = match.Value;
                    }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or
                        Win32Exception or InputException or TimeoutException or ArgumentException) {}
                    versions.Add(path, version);
                }
                bool hasWindow = false;
                if (!editor)
                {
                    using var process = Process.GetProcessById(pid);
                    hasWindow = process.MainWindowHandle != IntPtr.Zero;
                }
                found.Add(new(pid, Path.GetFileName(path), start, version, !editor, (int)entry.Parent, hasWindow));
            }
            catch (Exception ex) when (ex is InvalidOperationException or Win32Exception or ArgumentException)
            { incomplete |= editor; }
        } while (Process32NextW(snapshot, ref entry));
        if (Marshal.GetLastWin32Error() != 18 /* ERROR_NO_MORE_FILES */) incomplete = true;
        found.Sort(static (left, right) => left.Pid.CompareTo(right.Pid));
        return new(found, incomplete);
    }
}
