using Microsoft.Win32;
using System.Security.Cryptography;
using System.Text;

namespace D5Monitor;

internal static class Startup
{
    const string Key = @"Software\Microsoft\Windows\CurrentVersion\Run";
    static string Name(string pointer) => "D5Monitor-" + Convert.ToHexString(SHA256.HashData(
        Encoding.UTF8.GetBytes(pointer.ToUpperInvariant())))[..16];
    public static string ParseLink(IReadOnlyList<string> args)
    {
        bool portable = false;
        string? link = null;
        for (int i = 0; i < args.Count; i++)
        {
            switch (args[i])
            {
                case "--tray": break;
                case "--portable" when link == null && !portable: portable = true; break;
                case "--pointer" when link == null && !portable && i + 1 < args.Count: link = args[++i]; break;
                default: throw new InputException("Проверьте параметры запуска и путь к профилю.");
            }
        }
        var path = Paths.LocalOnly(link ?? Paths.LinkFile(portable));
        if (!path.EndsWith(".pointer.json", StringComparison.OrdinalIgnoreCase))
            throw new InputException("Указатель должен иметь расширение .pointer.json.");
        return path;
    }

    public static bool Enabled(string pointer)
    {
        try { using var key = Registry.CurrentUser.OpenSubKey(Key); return key?.GetValue(Name(pointer), null, RegistryValueOptions.DoNotExpandEnvironmentNames) is string; }
        catch { return false; }
    }
    // Only called on an explicit checkbox change, never on profile import or normal startup.
    public static void Set(string pointer, bool on)
    {
        using var key = Registry.CurrentUser.CreateSubKey(Key, true);
        if (on)
        {
            var exe = Paths.LocalOnly(Environment.ProcessPath!);
            key.SetValue(Name(pointer), $"\"{exe}\" --pointer \"{Paths.LocalOnly(pointer)}\" --tray");
        }
        else key.DeleteValue(Name(pointer), false);
    }
}
