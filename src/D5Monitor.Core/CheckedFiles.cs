using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

[assembly: DefaultDllImportSearchPaths(DllImportSearchPath.System32)]

namespace D5Monitor.Core;

internal static class CheckedFiles
{
    [StructLayout(LayoutKind.Sequential)]
    internal struct Info
    {
        public uint Attr;
        public System.Runtime.InteropServices.ComTypes.FILETIME Creation, Access, Written;
        public uint Volume, SizeHigh, SizeLow, Links, IndexHigh, IndexLow;
        internal readonly string Identity =>
            $"{Volume:X8}-{IndexHigh:X8}{IndexLow:X8}-{Creation.dwHighDateTime:X8}{Creation.dwLowDateTime:X8}";
        internal readonly long LastWrite => ((long)Written.dwHighDateTime << 32) | (uint)Written.dwLowDateTime;
    }
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    static extern SafeFileHandle CreateFileW(string file, uint access, FileShare share, IntPtr security,
        FileMode disposition, uint flags, IntPtr template);
    [DllImport("kernel32.dll", SetLastError = true)]
    static extern bool GetFileInformationByHandle(SafeFileHandle handle, out Info info);
    [DllImport("kernel32.dll")]
    static extern uint GetFileType(SafeFileHandle handle);

    internal static Info Inspect(SafeFileHandle handle)
    {
        if (!GetFileInformationByHandle(handle, out var info)) throw new IOException("Нет сведений о файле.");
        return info;
    }

    internal static void CheckDirectory(string path)
    {
        const uint listDirectory = 1, backupSemantics = 0x02000000, openReparsePoint = 0x00200000;
        using var handle = CreateFileW(@"\\?\" + Paths.LocalOnly(path), listDirectory,
            FileShare.ReadWrite | FileShare.Delete, IntPtr.Zero, FileMode.Open,
            backupSemantics | openReparsePoint, IntPtr.Zero);
        if (handle.IsInvalid) throw new IOException("Не удалось открыть папку.");
        var attrs = (FileAttributes)Inspect(handle).Attr;
        if ((attrs & (FileAttributes.Directory | FileAttributes.ReparsePoint | FileAttributes.Offline)) != FileAttributes.Directory)
            throw new InputException("Выберите локальный каталог без перенаправлений.");
    }

    // Only after Paths.Guard has checked the containing path. Open the leaf itself and
    // validate that same handle before consuming any bytes, even if a directory entry changed.
    internal static FileStream OpenVerifiedPath(string path, FileShare share = FileShare.ReadWrite | FileShare.Delete)
    {
        const uint genericRead = 0x80000000;
        const uint openReparsePoint = 0x00200000, sequentialScan = 0x08000000, noRecall = 0x00100000;
        const uint forbidden = (uint)(FileAttributes.ReparsePoint | FileAttributes.Offline | FileAttributes.Directory)
            | 0x40000u | 0x400000u;
        var extended = path.StartsWith(@"\\", StringComparison.Ordinal) ? @"\\?\UNC\" + path[2..] : @"\\?\" + path;
        var handle = CreateFileW(extended, genericRead, share,
            IntPtr.Zero, FileMode.Open, openReparsePoint | sequentialScan | noRecall, IntPtr.Zero);
        try
        {
            if (handle.IsInvalid)
                throw Marshal.GetLastPInvokeError() switch
                {
                    2 => new FileNotFoundException(),
                    3 => new DirectoryNotFoundException(),
                    5 => new UnauthorizedAccessException(),
                    _ => new IOException("Файл недоступен.")
                };
            if (GetFileType(handle) != 1 || (Inspect(handle).Attr & forbidden) != 0)
                throw new InputException("Нужен обычный файл без перенаправлений.");
            return new FileStream(handle, FileAccess.Read, bufferSize: 1, isAsync: false);
        }
        catch { handle.Dispose(); throw; }
    }
}
