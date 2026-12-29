using System.Runtime.InteropServices;
using System.Buffers;
using System.Text.RegularExpressions;

namespace D5Monitor.Core;

// Capability for one explicitly approved exchange directory. Not deserialized from any profile.
// Mapped letters are bound to their current DOS device, including the redirector's target.
public sealed class ShareGrant
{
    public string Root { get; }
    internal string Target { get; }
    ShareGrant(string root, string target) { Root = root; Target = target; }
    public static ShareGrant ForConfirmation(string root)
    {
        if (!Paths.IsNetwork(root)) throw new InputException("Ожидался сетевой путь обмена.");
        return new(root.TrimEnd('\\'), Paths.NetworkTarget(root));
    }
    public bool Matches(string path) => Paths.Inside(path, Root) &&
        string.Equals(Target, Paths.NetworkTarget(path), StringComparison.OrdinalIgnoreCase);
}

public static class Paths
{
    public static readonly string Local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData,
        Environment.SpecialFolderOption.DoNotVerify);
    public static readonly string Roaming = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData,
        Environment.SpecialFolderOption.DoNotVerify);
    public static readonly string Programs = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles,
        Environment.SpecialFolderOption.DoNotVerify);
    public static readonly string Home = Path.Combine(Local, "D5Monitor");
    public static string LinkFile(bool portable) => Path.Combine(portable ? AppContext.BaseDirectory : Home, "D5Monitor.pointer.json");

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern uint QueryDosDevice(string name, [Out] char[] path, int size);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern uint GetFileAttributesW(string path);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern uint GetLongPathNameW(string path, [Out] char[] longName, uint length);

    static readonly StringComparison Ignore = StringComparison.OrdinalIgnoreCase;
    static readonly char[] InvalidChars = Path.GetInvalidFileNameChars();
    static readonly Regex DeviceName = new(@"^(CON|PRN|AUX|NUL|CONIN\$|CONOUT\$|COM[0-9¹²³]|LPT[0-9¹²³])(\.|$)",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    static bool IsReservedName(string name)
    {
        int dot = name.IndexOf('.');
        return DeviceName.IsMatch(name.AsSpan(0, dot < 0 ? name.Length : dot).TrimEnd());
    }
    public static bool Same(string a, string b) => a.TrimEnd('\\').Equals(b.TrimEnd('\\'), Ignore);
    public static bool Inside(string path, string dir) =>
        Same(path, dir) || path.StartsWith(dir.TrimEnd('\\') + "\\", Ignore);

    // QueryDosDevice only consults the process's device namespace. Never probe a drive root first.
    static string DeviceTarget(string drive)
    {
        char[] buffer = ArrayPool<char>.Shared.Rent(512);
        try
        {
            uint read = QueryDosDevice(drive, buffer, buffer.Length);
            if (read == 0 && Marshal.GetLastPInvokeError() == 122)
            {
                var larger = ArrayPool<char>.Shared.Rent(32768);
                ArrayPool<char>.Shared.Return(buffer, clearArray: true);
                buffer = larger;
                read = QueryDosDevice(drive, buffer, buffer.Length);
            }
            if (read == 0 || read > buffer.Length)
                throw new InputException($"Диск {drive} недоступен. Выберите другой путь.");
            int end = buffer.AsSpan(0, (int)read).IndexOf('\0');
            if (end < 1) throw new InputException("Не удалось определить тип диска.");
            return new string(buffer, 0, end);
        }
        finally { ArrayPool<char>.Shared.Return(buffer, clearArray: true); }
    }
    internal static string NetworkTarget(string path) => path.StartsWith(@"\\", StringComparison.Ordinal)
        ? "UNC" : DeviceTarget(path[..2]);
    static bool NetworkDevice(string drive)
    {
        var target = DeviceTarget(drive);
        if (Regex.IsMatch(target, @"^\\Device\\(HarddiskVolume\d+|CdRom\d+|Floppy\d+|Ramdisk\d*)$",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)) return false;
        if (target.Contains('@') || target.Contains("DavWWWRoot", Ignore))
            throw new InputException("Для обмена нужна обычная общая папка Windows.");
        if (target.StartsWith(@"\Device\LanmanRedirector", Ignore) ||
            target.StartsWith(@"\Device\Mup\", Ignore)) return true;
        throw new InputException($"Диск {drive} перенаправлен или его тип не подтверждён.");
    }
    public static IEnumerable<string> LocalDrives()
    {
        foreach (var drive in Environment.GetLogicalDrives())
        {
            bool local;
            try { local = !NetworkDevice(drive[..2]); } catch { continue; }
            if (local) yield return drive;
        }
    }
    // No filesystem access. In particular, do not call File.Exists, GetFullPath on a UNC or a shell picker here.
    public static bool IsNetwork(string path)
    {
        if (string.IsNullOrWhiteSpace(path) || path.Length > 32000 || path != path.Trim() ||
            path.Contains('/') || path.Any(c => char.IsControl(c) || char.GetUnicodeCategory(c) is
                System.Globalization.UnicodeCategory.Format or System.Globalization.UnicodeCategory.LineSeparator or
                System.Globalization.UnicodeCategory.ParagraphSeparator) ||
            path.StartsWith(@"\\?\", Ignore) || path.StartsWith(@"\\.\", Ignore) ||
            path.StartsWith(@"\??\", Ignore))
            throw new InputException("Укажите полный путь Windows без префиксов устройств.");
        bool unc = path.StartsWith(@"\\", StringComparison.Ordinal);
        if (!unc && !(path.Length >= 3 && char.IsAsciiLetter(path[0]) && path[1] == ':' && path[2] == '\\'))
            throw new InputException("Нужен абсолютный путь с буквой диска.");
        string[] parts = path[(unc ? 2 : 3)..].TrimEnd('\\').Split('\\');
        if (unc && (parts.Length < 2 || parts[0].Contains('@') || parts[0].Contains(' ') ||
            parts[1].Equals("IPC$", Ignore) || parts[1].Equals("pipe", Ignore) ||
            parts[1].Equals("mailslot", Ignore) || parts[1].Equals("DavWWWRoot", Ignore)))
            throw new InputException("Укажите обычную общую папку UNC.");
        if (unc || path.Length > 3)
        {
            foreach (string x in parts)
            {
                if (x.Length is 0 or > 255 || x.EndsWith('.') || x.EndsWith(' ') ||
                    x.IndexOfAny(InvalidChars) >= 0 || IsReservedName(x))
                    throw new InputException("Путь содержит недопустимое имя, точку или спецсимвол.");
                if (x.Equals("OneDrive", Ignore) || x.StartsWith("OneDrive - ", Ignore) ||
                    x.Equals("Dropbox", Ignore) || x.Equals("Google Drive", Ignore) || x.Equals("iCloudDrive", Ignore))
                    throw new InputException("Выберите папку вне облачного хранилища.");
            }
        }
        return unc || NetworkDevice(path[..2]);
    }

    public static string Guard(string path, ShareGrant? grant = null)
    {
        if (IsNetwork(path))
        {
            if (grant == null || !grant.Matches(path))
                throw new InputException("Подтвердите выбранную папку обмена. Путь или подключение могли измениться.");
            return Path.TrimEndingDirectorySeparator(path);
        }
        if (grant != null && Inside(path, grant.Root))
            throw new InputException("Подключение диска изменилось. Подтвердите путь заново.");
        string actual = path[..3];
        bool missing = false;
        foreach (string part in path[3..].Split('\\', StringSplitOptions.RemoveEmptyEntries))
        {
            actual = Path.Combine(actual, part);
            if (missing) continue;
            uint attrs = GetFileAttributesW(@"\\?\" + actual);
            if (attrs == uint.MaxValue)
            {
                int err = Marshal.GetLastWin32Error();
                if (err is 2 or 3) { missing = true; continue; }
                throw new InputException("Не удалось проверить локальный путь. Возможно, нет доступа или диск отключён.");
            }
            if ((attrs & ((uint)FileAttributes.ReparsePoint | (uint)FileAttributes.Offline | 0x40000u | 0x400000u)) != 0)
                throw new InputException("Ссылки, точки подключения и файлы по запросу не разрешены.");
            if (part.Contains('~'))
            {
                var longPath = ArrayPool<char>.Shared.Rent(32768);
                try
                {
                    var requested = @"\\?\" + actual;
                    uint size = GetLongPathNameW(requested, longPath, (uint)longPath.Length);
                    if (size == 0 || size >= longPath.Length ||
                        !requested.AsSpan().Equals(longPath.AsSpan(0, (int)size), Ignore))
                        throw new InputException("Используйте длинное имя папки вместо короткого псевдонима.");
                }
                finally { ArrayPool<char>.Shared.Return(longPath, clearArray: true); }
            }
        }
        return actual;
    }
    public static string LocalOnly(string path) => Guard(path);

    static IEnumerable<string> Protected(Profile? p)
    {
        yield return Path.Combine(Programs, "D5");
        yield return Path.Combine(Roaming, "D5");
        yield return Path.Combine(Local, "D5");
        yield return Path.Combine(Roaming, "D5Config");
        yield return Path.Combine(Roaming, "D5Launcher");
        yield return Path.Combine(Local, "d5_immerse");
        if (p == null) yield break;
        foreach (string exe in new[] { p.Render, p.Launcher }.Where(x => x.Length != 0))
        {
            string? dir = Path.GetDirectoryName(exe);
            if (dir != null) yield return dir;
        }
        foreach (string source in p.Logs.Append(p.LauncherLogs).Where(x => x.Length != 0))
        {
            yield return source;
            if (source.EndsWith(".log", Ignore) && Path.GetDirectoryName(source) is string parent)
                yield return parent;
        }
    }
    static void CheckNotD5(string path, Profile? p)
    {
        if (Protected(p).Any(src => Inside(path, src)) ||
            path.Split('\\').Any(x => x.Equals("D5 Render", Ignore) || x.Equals("D5 Launcher", Ignore)
                || x.Equals("D5Config", Ignore) || x.Equals("d5_immerse", Ignore) || x.Equals("D5Launcher", Ignore)))
            throw new InputException("Выберите папку вне D5 и его журналов.");
    }
    public static string MetadataFile(string path, Profile? profile = null)
    {
        var safe = LocalOnly(path);
        if (!safe.EndsWith(".json", Ignore)) throw new InputException("Выберите файл JSON.");
        CheckNotD5(safe, profile);
        return safe;
    }
    public static string Destination(Profile p, string path, ShareGrant? sharedApproved = null)
    {
        if (sharedApproved != null && (!p.Shared || !Same(p.Dir(Place.Exchange), sharedApproved.Root) ||
            !Inside(path, sharedApproved.Root))) throw new InputException("Выберите подтверждённую папку обмена.");
        string safe = Guard(path, sharedApproved);
        CheckNotD5(safe, p);
        if (p.CatalogLocked && Same(safe, p.ReadOnlyCatalog))
            throw new InputException("Этот справочник открыт только для чтения.");
        return safe;
    }

    public static void CheckLayout(Profile p, ShareGrant? approved = null)
    {
        p.CheckStructure();
        if (!p.Demo)
        {
            if (p.Render.Length == 0 || p.Logs.Count == 0)
                throw new InputException("Выберите EXE редактора и журналы Render. Без них доступно демо.");
            foreach (var exe in new[] { p.Render, p.Launcher }.Where(x => x.Length > 0))
            {
                LocalOnly(exe);
                if (!exe.EndsWith(".exe", Ignore)) throw new InputException("Нужен файл программы .exe.");
            }
            if (Path.GetFileName(p.Render).Equals("D5Launcher.exe", Ignore) ||
                Path.GetFileName(p.Render).Equals(Path.GetFileName(p.Launcher), Ignore))
                throw new InputException("Фоновый Launcher нельзя выбрать в качестве Render.");
            if (p.Launcher.Length > 0 && Discovery.EditorFiles.Contains(Path.GetFileName(p.Launcher),
                    StringComparer.OrdinalIgnoreCase))
                throw new InputException("Для фонового Launcher выберите D5Launcher.exe. Файлы с d5_ относятся к редактору.");
            foreach (var log in p.Logs.Append(p.LauncherLogs).Where(x => x != "")) LocalOnly(log);
            if (p.CatalogLocked) MetadataFile(p.ReadOnlyCatalog, p);
        }
        Destination(p, p.Root);
        foreach (var place in p.Overrides.Keys.Union(p.Destinations()))
        {
            string dir = p.Dir(place);
            try { Destination(p, dir, p.Shared && place == Place.Exchange ? approved : null); }
            catch (InputException ex) { throw new InputException($"{place.Caption()} — {dir}\n{ex.Message}"); }
        }
        if (p.Shared && (p.Destinations().Any(x => x != Place.Exchange && Inside(p.Dir(x), p.Dir(Place.Exchange))) ||
            Inside(p.AccountsFile, p.Dir(Place.Exchange)) ||
            p.Logs.Append(p.LauncherLogs).Append(p.Render).Append(p.Launcher)
                .Any(x => x != "" && Inside(x, p.Dir(Place.Exchange)))))
            throw new InputException("Личные данные нельзя хранить внутри папки обмена.");
        Destination(p, p.ConfigFile);
        if (!p.CatalogLocked) Destination(p, p.AccountsFile);
        Destination(p, p.StateFile);
    }
    public static void CheckRead(string path, bool directoryAllowed = false)
    {
        LocalOnly(path);
        if (directoryAllowed && Directory.Exists(path))
        {
            using var enumerator = Directory.EnumerateFileSystemEntries(path).GetEnumerator();
            enumerator.MoveNext();
            return;
        }
        if (directoryAllowed && !path.EndsWith(".log", Ignore))
            throw new InputException("Выберите существующую папку или файл .log.");
        using var stream = OpenRead(path);
    }

    public static FileStream OpenRead(string path, ShareGrant? network = null) =>
        CheckedFiles.OpenVerifiedPath(Guard(path, network));

    public static void ProbeWrite(Profile profile, string folder, ShareGrant? approved, bool create)
    {
        var net = profile.Shared && Same(profile.Dir(Place.Exchange), folder) ? approved : null;
        string dir = Destination(profile, folder, net);
        if (!Directory.Exists(dir))
        {
            if (!create) throw new DirectoryNotFoundException(folder);
            Directory.CreateDirectory(dir);
        }
        var own = Destination(profile, Path.Combine(dir, $".d5monitor-{Guid.NewGuid():N}.tmp"), net);
        using var probe = new FileStream(own, FileMode.CreateNew, FileAccess.Write, FileShare.None,
            1, FileOptions.DeleteOnClose | FileOptions.WriteThrough);
        probe.WriteByte(1);
        probe.Flush(true);
    }

    public static string Error(Exception e) => e switch
    {
        InputException => e.Message,
        UnauthorizedAccessException => "Нет прав доступа.",
        DirectoryNotFoundException => "Папка не найдена или диск отключён.",
        FileNotFoundException => "Файл не найден.",
        System.Text.Json.JsonException => "Некорректный JSON.",
        IOException => "Ошибка ввода-вывода. Проверьте доступ и блокировку.",
        _ => "Не удалось обработать данные."
    };
}
