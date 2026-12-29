using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using System.Text.Json.Serialization;

namespace D5Monitor.Core;

public enum Mode { Local, Demo, Shared }
public enum TeamMode { Auto, Publish, Personal }
public enum Place { Profile, Catalog, State, Exchange, Diagnostics, Export }

public static class Names
{
    public static string Caption(this Place place) => place switch
    {
        Place.Profile => "Профиль и настройки",
        Place.Catalog => "Справочник",
        Place.State => "Локальное состояние",
        Place.Exchange => "Статусы компьютеров",
        Place.Diagnostics => "Диагностика",
        _ => "Экспорт"
    };
    public static string Caption(this Mode mode) => mode switch
    {
        Mode.Local => "Этот компьютер", Mode.Demo => "Демо", _ => "Общая папка"
    };

    public static bool Label(string? s) => !string.IsNullOrWhiteSpace(s) && s.Length <= 64 &&
        s == s.Trim() && !s.Any(c => @"@\/:<>|""*?".Contains(c)) &&
        !s.EnumerateRunes().Any(r => r == Rune.ReplacementChar || Rune.GetUnicodeCategory(r) is
            UnicodeCategory.Control or UnicodeCategory.Format or UnicodeCategory.LineSeparator or
            UnicodeCategory.ParagraphSeparator);
    public static bool Key(string? key) => key is { Length: > 0 and <= 40 } &&
        Regex.IsMatch(key, @"\A[a-z][a-z0-9_-]{0,39}\z", RegexOptions.CultureInvariant);
    public static bool Id(string? id) => id is { Length: > 0 and <= 128 } &&
        id[0] != '0' && id.All(char.IsAsciiDigit);
    public static string Mask(string id) => id.Length < 5 ? "ID ••••" : "ID ••••" + id[^3..];
    public static string Time(DateTimeOffset t, DateTimeOffset? now = null) =>
        t.ToLocalTime().ToString(t.LocalDateTime.Date == (now ?? DateTimeOffset.Now).LocalDateTime.Date
            ? "HH:mm:ss" : "dd.MM HH:mm", CultureInfo.InvariantCulture);
}

public sealed record Account(string Key, string Name, string D5Id, bool Enabled = true);
public sealed record Computer(Guid Id, string Name);
public sealed record AccountList(int Format, List<Account> Accounts)
{
    public static AccountList Empty => new(1, []);
    public AccountList Check(bool demo = false)
    {
        if (Format != 1 || Accounts is null || Accounts.Count > 1000)
            throw new InputException("Неверный формат справочника.");
        var keys = new HashSet<string>();
        var ids = new HashSet<string>();
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var a in Accounts)
        {
            if (a is null || !Names.Key(a.Key) || !Names.Label(a.Name) || a.D5Id is null ||
                (a.D5Id.Length > 0 && !Names.Id(a.D5Id)))
                throw new InputException("Проверьте ключ, название и числовой ID в справочнике.");
            if (!keys.Add(a.Key) || !names.Add(a.Name) || (a.D5Id.Length > 0 && !ids.Add(a.D5Id)))
                throw new InputException("Названия, ключи и заполненные ID должны быть уникальны.");
        }
        return this;
    }
}
public sealed class InputException(string message) : Exception(message);

public sealed class Profile
{
    [JsonRequired] public int Format { get; set; } = 1;
    [JsonRequired] public Guid Installation { get; set; } = Guid.NewGuid();
    [JsonRequired] public string Machine { get; set; } = Environment.MachineName;
    [JsonRequired] public Mode Mode { get; set; }
    [JsonRequired] public string Employee { get; set; } = Names.Label(Environment.UserName) ? Environment.UserName : "Сотрудник";
    [JsonRequired] public string PC { get; set; } = Environment.MachineName;
    [JsonRequired] public int EverySeconds { get; set; } = 5;
    [JsonRequired] public int TimeoutSeconds { get; set; } = 20;
    [JsonRequired] public bool ErrorLog { get; set; } = true;
    [JsonRequired] public string Render { get; set; } = "";
    [JsonRequired] public string Launcher { get; set; } = "";
    [JsonRequired] public List<string> Logs { get; set; } = [];
    [JsonRequired] public string LauncherLogs { get; set; } = "";
    [JsonRequired] public string ReadOnlyCatalog { get; set; } = "";
    [JsonRequired] public string Root { get; set; } = "";
    [JsonRequired] public Dictionary<Place, string> Overrides { get; set; } = [];
    [JsonRequired] public List<Computer> Expected { get; set; } = [];
    // Omit the old default to keep the approval digest of existing profiles stable.
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public TeamMode Team { get; set; }
    [JsonIgnore] public bool Demo => Mode == Mode.Demo;
    [JsonIgnore] public bool Shared => Mode == Mode.Shared;
    [JsonIgnore] public bool CatalogLocked => ReadOnlyCatalog.Length > 0;
    [JsonIgnore] public string ConfigFile => Path.Combine(Dir(Place.Profile), Demo ? "demo.profile.json" : "profile.json");
    [JsonIgnore] public string AccountsFile => CatalogLocked ? ReadOnlyCatalog :
        Path.Combine(Dir(Place.Catalog), Demo ? "demo.accounts.json" : "accounts.json");
    [JsonIgnore] public string StateFile => Path.Combine(Dir(Place.State), $"{(Demo ? "demo" : "state")}-{Installation:N}.json");

    public string Dir(Place place) => Overrides.TryGetValue(place, out var path) ? path :
        Path.Combine(Root, place == Place.Exchange ? "Status" : place.ToString());
    public IEnumerable<Place> Destinations() => Enum.GetValues<Place>().Where(x =>
        !(x == Place.Catalog && CatalogLocked) && !(x == Place.Diagnostics && !ErrorLog) &&
        !(x == Place.Exchange && Demo));
    public static Profile New(Mode mode = Mode.Local)
    {
        var p = new Profile { Mode = mode, Root = Path.Combine(Paths.Home,
            mode == Mode.Demo ? "Demo" : mode == Mode.Shared ? "Shared" : "Local") };
        p.Expected.Add(new(p.Installation, p.PC));
        if (mode == Mode.Demo)
        {
            p.PC = "Студия 01";
            p.Employee = "Анна";
            p.Expected = Simulation.Members.Select(m => new Computer(m.Id, m.Pc)).ToList();
        }
        return p;
    }
    public void NewInstallation()
    {
        var old = Installation;
        Installation = Guid.NewGuid();
        Team = TeamMode.Auto;
        PC = Machine = Environment.MachineName;
        Employee = New().Employee;
        Expected.RemoveAll(c => c.Id == old);
        if (!Demo) Expected.Insert(0, new(Installation, PC));
    }
    public Profile Copy() => JsonFile.Copy(this);
    public Profile CheckStructure()
    {
        if (!Enum.IsDefined(Team) || !Shared && Team != TeamMode.Auto ||
            Team == TeamMode.Publish && !string.IsNullOrEmpty(ReadOnlyCatalog))
            throw new InputException("Публиковать можно только свой редактируемый список в режиме общей папки.");
        if (Format != 1 || !Enum.IsDefined(Mode) || Installation == Guid.Empty ||
            Overrides is null || Expected is null || Logs is null || Root is null || !Names.Label(Machine) ||
            Render is null || Launcher is null || LauncherLogs is null || ReadOnlyCatalog is null ||
            Overrides.Any(x => !Enum.IsDefined(x.Key) || string.IsNullOrWhiteSpace(x.Value)) ||
            Logs.Count > 32 || Logs.Any(string.IsNullOrWhiteSpace) || Expected.Count > 256 ||
            Expected.Any(c => c is null || c.Id == Guid.Empty || !Names.Label(c.Name)) ||
            Expected.DistinctBy(c => c.Id).Count() != Expected.Count)
            throw new InputException("Профиль повреждён или имеет неизвестную версию.");
        if (!Names.Label(PC) || !Names.Label(Employee))
            throw new InputException("Введите имя и название ПК до 64 знаков без адресов почты и путей.");
        if (EverySeconds is < 1 or > 300 || TimeoutSeconds < 2 * EverySeconds || TimeoutSeconds > 3600)
            throw new InputException("Обновление от 1 до 300 секунд. Потеря связи от двух интервалов до 3600 секунд.");
        if (Demo && (Render != "" || Logs.Count != 0 || Launcher != "" || LauncherLogs != "" || CatalogLocked))
            throw new InputException("Демо работает только с вымышленными данными.");
        return this;
    }
}
