using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace D5Monitor.Core;

public static class JsonFile
{
    // Only the canonical strings written by this application are part of the wire format.
    // JsonStringEnumConverter also accepts comma-separated combinations for non-flags enums.
    sealed class NamedEnum<T> : JsonConverter<T> where T : struct, Enum
    {
        static readonly Dictionary<string, T> Values = Enum.GetValues<T>().ToDictionary(x => x.ToString(), StringComparer.Ordinal);
        public override T Read(ref Utf8JsonReader reader, Type type, JsonSerializerOptions options) =>
            reader.TokenType is JsonTokenType.String or JsonTokenType.PropertyName &&
            reader.GetString() is string key && Values.TryGetValue(key, out var value) ? value : throw new JsonException();
        public override T ReadAsPropertyName(ref Utf8JsonReader reader, Type type, JsonSerializerOptions options) =>
            Read(ref reader, type, options);
        public override void Write(Utf8JsonWriter writer, T value, JsonSerializerOptions options) =>
            writer.WriteStringValue(Enum.GetName(value) ?? throw new JsonException());
        public override void WriteAsPropertyName(Utf8JsonWriter writer, T value, JsonSerializerOptions options) =>
            writer.WritePropertyName(Enum.GetName(value) ?? throw new JsonException());
    }

    static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        MaxDepth = 16,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        RespectNullableAnnotations = true,
        RespectRequiredConstructorParameters = true,
        AllowDuplicateProperties = false,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.Create(
            System.Text.Unicode.UnicodeRanges.BasicLatin, System.Text.Unicode.UnicodeRanges.Cyrillic,
            System.Text.Unicode.UnicodeRanges.GeneralPunctuation),
        WriteIndented = true,
        Converters = { new NamedEnum<Mode>(), new NamedEnum<Place>(), new NamedEnum<Observation>(), new NamedEnum<TeamMode>() }
    };
    public static T Copy<T>(T value) => Decode<T>(Encode(value));
    public static byte[] Encode<T>(T value) => JsonSerializer.SerializeToUtf8Bytes(value, Options);
    public static T Decode<T>(ReadOnlySpan<byte> data)
    {
        if (data.StartsWith(Encoding.UTF8.Preamble)) data = data[3..];
        return JsonSerializer.Deserialize<T>(data, Options) ?? throw new InputException("Данные отсутствуют.");
    }
    public static byte[] Bytes(string path, int max, ShareGrant? network = null)
    {
        using var s = Paths.OpenRead(path, network);
        return ReadBounded(s, max);
    }
    internal static byte[] ReadBounded(FileStream s, int max)
    {
        long size = s.Length;
        if (size > max) throw new InputException("Размер файла превышает лимит.");
        byte[] data = new byte[(int)size];
        s.ReadExactly(data);
        if (s.Length != size) throw new IOException("Файл изменился при чтении.");
        return data;
    }
    public static T Read<T>(string path, int max = 1024 * 1024, ShareGrant? network = null) =>
        Decode<T>(Bytes(path, max, network));

    public static void Write<T>(string path, T value, ShareGrant? network = null, bool replace = true) =>
        WriteBytes(path, Encode(value), network, replace);

    // Windows can briefly reject replacement of a file while a reader is closing it, even
    // with FileShare.Delete. Retry only the atomic rename on the background I/O thread.
    // Never open the destination for truncation and never remove it to force success.
    static void MoveIntoPlace(string temp, string destination, ShareGrant? network, bool replace)
    {
        for (int attempt = 0; ; attempt++)
        {
            try
            {
                File.Move(Paths.Guard(temp, network), Paths.Guard(destination, network), replace);
                return;
            }
            catch (Exception ex) when (replace && attempt < 5 &&
                ex is IOException or UnauthorizedAccessException && (ex.HResult & 0xffff) is 5 or 32 or 33 or 1224)
            {
                Thread.Sleep(8 << attempt); // 248 ms total at most, in addition to the file operations.
            }
        }
    }

    public static void WriteBytes(string path, byte[] data, ShareGrant? network = null, bool replace = true)
    {
        string dest = Paths.Guard(path, network);
        string dir = Path.GetDirectoryName(dest) ?? throw new InputException("Не удалось определить каталог.");
        string tmp = Paths.Guard(Path.Combine(dir, $".d5monitor-{Guid.NewGuid():N}.tmp"), network);
        bool owned = false;
        try
        {
            using (var stream = new FileStream(tmp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                owned = true;
                stream.Write(data);
                stream.Flush(flushToDisk: true);
            }
            MoveIntoPlace(tmp, dest, network, replace);
            owned = false;
        }
        finally
        {
            if (owned)
            {
                try { File.Delete(Paths.Guard(tmp, network)); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InputException) {}
            }
        }
    }
}

public sealed record ProfileLink(int Format, string File, Guid Installation, string Machine, string ConfirmedShare, string Approval = "");
public sealed record Loaded(Profile Profile, AccountList Catalog, string File, ShareGrant? Approved);
public sealed record Plan(Profile Profile, string LinkPath, List<string> Missing, ShareGrant? Approved, AccountList Catalog,
    bool WriteCatalog, bool Existing, byte[]? Before, byte[]? OldPointer, bool UnknownLink = false);

public static class SettingsStore
{
    static T At<T>(string path, Func<T> work)
    {
        try { return work(); }
        catch (Exception e) { throw new InputException($"{path}\n{Paths.Error(e)}"); }
    }

    public static Profile ReadProfile(string file, Profile? context = null) =>
        At(file, () => JsonFile.Read<Profile>(Paths.MetadataFile(file, context)).CheckStructure());

    public static AccountList ReadCatalog(string file, Profile? context = null) =>
        At(file, () => JsonFile.Read<AccountList>(Paths.MetadataFile(file, context)).Check());

    // Read only local configuration here. No imported share is probed on the way to the wizard.
    public static (Profile Profile, string File, bool Trusted, ShareGrant? Approved)? Follow(string linkPath)
    {
        Paths.MetadataFile(linkPath);
        if (!File.Exists(linkPath)) return null;
        var link = At(linkPath, () => JsonFile.Read<ProfileLink>(linkPath, 128 * 1024));
        var fileName = Path.GetFileName(link.File);
        if (!string.Equals(fileName, "profile.json", StringComparison.OrdinalIgnoreCase) &&
            !string.Equals(fileName, "demo.profile.json", StringComparison.OrdinalIgnoreCase))
            throw new InputException("Указатель не ссылается на профиль монитора.");
        var p = ReadProfile(link.File);
        bool trusted = ProfileApproval.Verify(linkPath, link, p, out var grant);
        return (p, link.File, trusted, grant);
    }

    static AccountList ProfileCatalog(Profile p)
    {
        var catalog = ReadCatalog(p.AccountsFile, p);
        if (p.Demo && !catalog.Accounts.SequenceEqual(Simulation.Catalog.Accounts))
            throw new InputException("Выберите отдельный пустой каталог для демо.");
        return catalog;
    }

    static void CheckSources(Profile p)
    {
        if (p.Demo) return;
        foreach (string src in p.Logs.Append(p.LauncherLogs).Where(x => x.Length > 0))
            At(src, () => { Paths.CheckRead(src, true); return true; });
        foreach (string src in new[] { p.Render, p.Launcher }.Where(x => x.Length > 0))
            At(src, () => { Paths.CheckRead(src); return true; });
    }

    public static Loaded Resume(Profile p, string file, ShareGrant? approved)
    {
        Paths.CheckLayout(p, approved);
        foreach (var dest in p.Destinations().Where(x => x != Place.Exchange || !p.Shared))
        {
            string dir = p.Dir(dest);
            if (!Directory.Exists(dir)) throw new InputException($"{dest.Caption()} — {dir}\nПапка недоступна. Выберите другой путь.");
        }
        return new(p, ProfileCatalog(p), file, approved);
    }

    public static Plan Prepare(Profile p, string linkPath, ShareGrant? approved, string? editingFile = null,
        AccountList? initial = null)
    {
        Paths.CheckLayout(p, approved);
        Paths.Destination(p, linkPath);
        if (p.Shared && Paths.Inside(linkPath, p.Dir(Place.Exchange)))
            throw new InputException("Указатель нельзя сохранять в папке обмена.");
        if (new[] { p.ConfigFile, p.AccountsFile, p.StateFile }.Any(f => Paths.Same(f, linkPath)))
            throw new InputException("Для указателя нужен отдельный файл.");
        CheckSources(p);
        var dirs = p.Destinations().Select(p.Dir).Append(Path.GetDirectoryName(linkPath)!)
            .Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        var missing = dirs.Where(dir => !Directory.Exists(dir)).ToList();
        bool existing = File.Exists(p.ConfigFile);
        byte[]? before = null;
        if (existing)
        {
            if (editingFile == null || !Paths.Same(editingFile, p.ConfigFile))
                throw new InputException($"Здесь уже есть профиль. Откройте его или выберите новую папку.\n{p.ConfigFile}");
            before = JsonFile.Bytes(p.ConfigFile, 1024 * 1024);
            JsonFile.Decode<Profile>(before).CheckStructure();
        }
        bool writeCatalog = !p.CatalogLocked && !File.Exists(p.AccountsFile);
        var catalog = writeCatalog ? (p.Demo ? Simulation.Catalog : initial ?? AccountList.Empty).Check()
            : ProfileCatalog(p);
        byte[]? oldPointer = File.Exists(linkPath) ? JsonFile.Bytes(linkPath, 128 * 1024) : null;
        bool unknown = false;
        if (oldPointer != null)
        {
            try
            {
                var old = JsonFile.Decode<ProfileLink>(oldPointer);
                unknown = old.Format is not (1 or 2) || old.Installation == Guid.Empty ||
                    string.IsNullOrWhiteSpace(old.File);
            }
            catch (Exception ex) when (ex is InputException or JsonException) { unknown = true; }
        }
        return new(p, linkPath, missing, approved, catalog, writeCatalog, existing, before, oldPointer, unknown);
    }
    public static Loaded Commit(Plan plan, bool create, bool replaceUnknownLink = false)
    {
        if (plan.UnknownLink && !replaceUnknownLink)
            throw new InputException("Существующий указатель не распознан. Подтвердите его замену.");
        var p = plan.Profile;
        Paths.CheckLayout(p, plan.Approved);
        Paths.Destination(p, plan.LinkPath);
        if (p.Shared && Paths.Inside(plan.LinkPath, p.Dir(Place.Exchange)))
            throw new InputException("Перенесите указатель из папки обмена.");
        if (plan.Missing.Count > 0 && !create) throw new InputException("Создание папок отменено.");
        foreach (string path in p.Destinations().Select(p.Dir).Append(Path.GetDirectoryName(plan.LinkPath)!)
            .Distinct(StringComparer.OrdinalIgnoreCase))
            At(path, () =>
            {
                bool consent = create && plan.Missing.Any(dir => Paths.Same(path, dir));
                Paths.ProbeWrite(p, path, plan.Approved, consent);
                return true;
            });
        CheckSources(p);
        if (p.Team == TeamMode.Publish)
            At(p.Dir(Place.Exchange), () => { new TeamCatalog(p, plan.Approved).ValidatePublisher(); return true; });
        if (plan.Before != null && !plan.Before.SequenceEqual(JsonFile.Bytes(p.ConfigFile, 1024 * 1024)))
            throw new InputException("Профиль изменился. Откройте его повторно.");
        if (plan.OldPointer != null && !plan.OldPointer.SequenceEqual(JsonFile.Bytes(plan.LinkPath, 128 * 1024)))
            throw new InputException("Указатель изменился. Откройте профиль повторно.");
        if (plan.Before == null && File.Exists(p.ConfigFile) || plan.OldPointer == null && File.Exists(plan.LinkPath))
            throw new InputException("Профиль или указатель изменился. Повторите проверку.");
        if (!plan.WriteCatalog && !ReadCatalog(p.AccountsFile).Accounts.SequenceEqual(plan.Catalog.Accounts))
            throw new InputException("Справочник изменился. Повторите проверку.");
        var link = ProfileApproval.Create(plan.LinkPath, p, plan.Approved);
        var next = JsonFile.Encode(p);
        var catalog = plan.WriteCatalog ? JsonFile.Encode(plan.Catalog.Check()) : null;
        var linkBytes = JsonFile.Encode(link);
        if (next.Length > 1024 * 1024 || catalog?.Length > 1024 * 1024 || linkBytes.Length > 128 * 1024)
            throw new InputException("Профиль или справочник превышает допустимый размер.");
        bool catalogWritten = false, profileWritten = false;
        try
        {
            if (catalog != null)
            {
                JsonFile.WriteBytes(p.AccountsFile, catalog, replace: false);
                catalogWritten = true;
            }
            JsonFile.WriteBytes(p.ConfigFile, next, replace: plan.Existing);
            profileWritten = true;
            // Publish the pointer last. An interrupted write cannot select an incomplete profile.
            At(plan.LinkPath, () =>
            {
                JsonFile.WriteBytes(plan.LinkPath, linkBytes, replace: plan.OldPointer != null);
                return true;
            });
        }
        catch
        {
            bool rolledBack = !profileWritten || Undo(p.ConfigFile, next, plan.Before);
            if (catalogWritten && rolledBack) rolledBack = Undo(p.AccountsFile, catalog!, null);
            if (!rolledBack) throw new InputException("Не удалось откатить все изменения. Проверьте папку профиля.\n" + p.ConfigFile);
            throw;
        }
        return new(p, plan.Catalog, p.ConfigFile, plan.Approved);
    }

    // Never delete a pre-existing file or an edited replacement. Only undo our own written bytes.
    static bool Undo(string path, byte[] written, byte[]? original)
    {
        try
        {
            if (!JsonFile.Bytes(path, 1024 * 1024).AsSpan().SequenceEqual(written)) return false;
            if (original != null) JsonFile.WriteBytes(path, original);
            else File.Delete(Paths.LocalOnly(path));
            return true;
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException or InputException) { return false; }
    }

    public static void SaveCatalog(Loaded loaded, AccountList edited)
    {
        if (loaded.Profile.CatalogLocked || loaded.Profile.Demo) throw new InputException("Список открыт только для чтения.");
        var file = Paths.Destination(loaded.Profile, loaded.Profile.AccountsFile);
        var old = ReadCatalog(file);
        if (!old.Accounts.SequenceEqual(loaded.Catalog.Accounts))
            throw new InputException("Список изменён в другом окне. Откройте профиль повторно.");
        byte[] bytes = JsonFile.Encode(edited.Check());
        if (bytes.Length > 1024 * 1024) throw new InputException("Справочник слишком велик.");
        JsonFile.WriteBytes(file, bytes);
    }
}

public static class Diagnostics
{
    public const int MaxBytes = 256 * 1024;
    public enum Fault { Read, Publish, Store, Refresh, Watcher }
    public static string ReportFile(Profile p, string file)
    {
        string safe = Paths.Destination(p, file);
        var name = Path.GetFileName(safe);
        if (!name.EndsWith(".json", StringComparison.OrdinalIgnoreCase) ||
            new[] { "profile.json", "demo.profile.json", "accounts.json", "demo.accounts.json", TeamCatalog.FileName }
                .Contains(name, StringComparer.OrdinalIgnoreCase) ||
            name.EndsWith(".pointer.json", StringComparison.OrdinalIgnoreCase) ||
            NodeId.Parse(name.ToLowerInvariant()) != null || Paths.Same(safe, p.StateFile) ||
            Paths.Inside(safe, p.Dir(Place.Exchange)))
            throw new InputException("Выберите отдельный JSON вне обмена и конфигурации.");
        if (File.Exists(safe) || Directory.Exists(safe))
            throw new InputException("Такое имя уже занято. Выберите другое имя файла.");
        return safe;
    }

    static bool OwnLog(ReadOnlySpan<byte> bytes)
    {
        foreach (var range in bytes.Split((byte)'\n'))
        {
            var line = bytes[range].TrimEnd((byte)'\r');
            if (line.IsEmpty) continue;
            int first = line.IndexOf((byte)' ');
            int last = line.LastIndexOf((byte)' ');
            if (first < 1 || last <= first || line.Length > 96 ||
                !DateTimeOffset.TryParseExact(Encoding.ASCII.GetString(line[..first]), "O",
                    System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out _) ||
                !Enum.GetNames<Fault>().Contains(Encoding.ASCII.GetString(line[(first + 1)..last])) ||
                Encoding.ASCII.GetString(line[(last + 1)..]) is not ("Access" or "Format" or "IO" or "Validation" or "Internal"))
                return false;
        }
        return true;
    }

    internal enum Category { Access, Format, IO, Validation, Internal }
    internal static Category Classify(Exception ex) => ex switch
    {
        UnauthorizedAccessException => Category.Access,
        JsonException => Category.Format,
        IOException => Category.IO,
        InputException => Category.Validation,
        _ => Category.Internal
    };

    public static bool Record(Profile p, Fault code, Exception ex) => Record(p, code, Classify(ex));

    internal static bool Record(Profile p, Fault code, Category category)
    {
        if (!p.ErrorLog) return true;
        try
        {
            var path = Paths.Destination(p, Path.Combine(p.Dir(Place.Diagnostics), p.Demo ? "demo.errors.txt" : "monitor.errors.txt"));
            byte[] line = Encoding.UTF8.GetBytes($"{DateTimeOffset.UtcNow:O} {code} {category}\r\n");
            bool exists = File.Exists(path);
            var bytes = exists ? JsonFile.Bytes(path, MaxBytes) : [];
            if (exists && !OwnLog(bytes)) return false;
            if (bytes.Length + line.Length > MaxBytes) bytes = [];
            JsonFile.WriteBytes(path, [.. bytes, .. line], replace: exists);
            return true;
        }
        catch { return false; }
    }
}
