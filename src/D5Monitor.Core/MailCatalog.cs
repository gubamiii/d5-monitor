using System.Globalization;
using System.Buffers;
using System.Security.Cryptography;
using System.Text;

namespace D5Monitor.Core;

// The exchange key is an alias, not a secret. It is intentionally stable across
// installations and input order. Anyone who already knows an address can test it.
internal static class MailCatalog
{
    internal const int MaxInput = 260000;
    const string Prefix = "m1-";
    static readonly SearchValues<char> Hex = SearchValues.Create("0123456789abcdef");
    static readonly IdnMapping Domains = new() { UseStd3AsciiRules = true };

    internal static bool IsMailKey(string? key) => key is { Length: 35 }
        && key.StartsWith(Prefix, StringComparison.Ordinal)
        && key.AsSpan(Prefix.Length).IndexOfAnyExcept(Hex) < 0;

    // Accept one ordinary mailbox, never display names, extra columns or a list of credentials.
    // The local part doubles as a proposed private display name. No provider-specific
    // transformations: dots and +suffixes are significant.
    internal static string? Key(string address, out string name)
    {
        name = "";
        if (address.Length is < 5 or > 254) return null;
        int split = address.IndexOf('@');
        if (split is < 1 or > 64 || split != address.LastIndexOf('@') || split == address.Length - 1) return null;
        string local = address[..split], domain = address[(split + 1)..];
        if (local[0] == '.' || local[^1] == '.' || local.Contains("..", StringComparison.Ordinal) ||
            local.Any(c => !char.IsLetterOrDigit(c) && c is not ('.' or '_' or '-' or '+' or '%')) ||
            !domain.Contains('.') || domain.Any(c => !char.IsLetterOrDigit(c) && c is not ('.' or '-'))) return null;
        try
        {
            domain = Domains.GetAscii(domain).ToLowerInvariant();
            local = local.Normalize(NormalizationForm.FormC);
        }
        catch (ArgumentException) { return null; }
        int bytes = Encoding.UTF8.GetByteCount(local);
        if (bytes > 64 || bytes + domain.Length + 1 > 254) return null;
        string[] labels = domain.Split('.');
        if (labels.Length < 2 || labels[^1].Length < 2 || !labels[^1].Any(char.IsAsciiLetter) ||
            labels.Any(s => s.Length is 0 or > 63 || s[0] == '-' || s[^1] == '-')) return null;
        name = local;
        byte[] input = Encoding.UTF8.GetBytes("D5Monitor/mail/v1\n" + local.ToLowerInvariant() + "@" + domain);
        try { return Prefix + Convert.ToHexStringLower(SHA256.HashData(input).AsSpan(0, 16)); }
        finally { CryptographicOperations.ZeroMemory(input); }
    }

    internal sealed record Plan(AccountList Result, int Added, int Skipped, List<string> Reconciled);

    // Explicit, local export. A portable list contains only entries that work
    // without distributing the user's numeric ID mapping or source column.
    internal static AccountList TeamCopy(AccountList source)
    {
        var rows = source.Check().Accounts.Where(a => IsMailKey(a.Key))
            .Select(a => new Account(a.Key, a.Name, "", a.Enabled)).ToList();
        if (rows.Count == 0) throw new InputException("Сначала импортируйте адреса.");
        return new AccountList(1, rows).Check();
    }

    internal static void Export(Profile profile, AccountList source, string destination)
    {
        if (profile.Demo) throw new InputException("Экспорт из демо отключён.");
        string file = Diagnostics.ReportFile(profile, destination);
        JsonFile.Write(file, TeamCopy(source), replace: false);
    }

    internal static (Account Manual, Account Pending)? FindMerge(IReadOnlyList<Detection> live, List<Account> rows)
    {
        foreach (var item in live)
        {
            if (item.MailKey == null || UniqueId(live, item.MailKey) != item.Id) continue;
            var pending = rows.Find(a => a.Key == item.MailKey && a.D5Id == "");
            var manual = rows.Find(a => a.D5Id == item.Id && !IsMailKey(a.Key));
            if (pending != null && manual != null && pending.Enabled == manual.Enabled) return (manual, pending);
        }
        return null;
    }

    static string Unique(string name, HashSet<string> existing, Dictionary<string, int> suffixes)
    {
        if (existing.Add(name)) return name;
        for (int i = suffixes.GetValueOrDefault(name, 2); ; i++)
        {
            var suffix = " (" + i.ToString(CultureInfo.InvariantCulture) + ")";
            var next = name[..Math.Min(name.Length, 64 - suffix.Length)] + suffix;
            if (existing.Add(next))
            {
                suffixes[name] = i + 1;
                return next;
            }
        }
    }

    internal static void ValidatePaste(string text) => Parse(text);

    static List<(string Key, string Name, string DomainLabel, int Line)> Parse(string input)
    {
        if (input.Length > MaxInput) throw new InputException("Слишком большой список. Добавляйте до 1000 адресов за раз.");
        if (input.Contains('\t')) throw new InputException("Скопируйте только столбец почты. Другие столбцы не принимаются.");
        List<(string, string, string, int)> result = [];
        int lineNumber = 0;
        foreach (var raw in input.AsSpan().EnumerateLines())
        {
            lineNumber++;
            var line = raw.Trim(' ');
            if (line.IsEmpty) continue;
            if (Key(line.ToString(), out var name) is not string key)
                throw new InputException($"Строка {lineNumber}. Нужен один адрес без пароля и других данных.");
            if (result.Count >= 1000) throw new InputException("За раз можно добавить до 1000 адресов.");
            var domain = line[(line.IndexOf('@') + 1)..];
            result.Add((key, name, domain[..domain.IndexOf('.')].ToString().ToLowerInvariant(), lineNumber));
        }
        if (result.Count == 0) throw new InputException("Введите хотя бы один адрес.");
        return result;
    }

    internal static Plan Prepare(AccountList current, string input, IReadOnlyList<Detection>? live = null)
    {
        current.Check();
        var rows = new List<Account>(current.Accounts);
        var names = rows.Select(a => a.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var existing = rows.ToDictionary(a => a.Key, StringComparer.Ordinal);
        var entered = new HashSet<string>(StringComparer.Ordinal);
        var suffixes = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var inputRows = Parse(input);
        // Distinguish e.g. two studios using the same login without storing the full address.
        var ambiguous = inputRows.DistinctBy(x => x.Key).GroupBy(x => x.Name, StringComparer.OrdinalIgnoreCase)
            .Where(g => g.Count() > 1).Select(g => g.Key).ToHashSet(StringComparer.OrdinalIgnoreCase);
        List<string> reconciled = [];
        int skipped = 0, added = 0;
        foreach (var (key, name, domainLabel, lineNumber) in inputRows)
        {
            if (!entered.Add(key)) { skipped++; continue; }

            existing.TryGetValue(key, out var same);
            // An ID already named manually must not become two different accounts.
            // A key change is offered only for a unique verified pair and explicitly
            // confirmed by the user before saving. Conflicting IDs are never reassigned.
            if (live != null && UniqueId(live, key) is string id &&
                rows.Find(a => a.D5Id == id) is { } manual && manual.Key != key &&
                !IsMailKey(manual.Key) && (same == null || same.D5Id == ""))
            {
                if (same != null)
                {
                    if (same.Enabled != manual.Enabled)
                        throw new InputException($"Строка {lineNumber}. Сначала проверьте включение совпавших записей.");
                    rows.Remove(same);
                    names.Remove(same.Name);
                }
                var matched = manual with { Key = key };
                rows[rows.IndexOf(manual)] = matched;
                existing[key] = matched;
                reconciled.Add(manual.Name);
                continue;
            }
            if (same != null) { skipped++; continue; }
            if (rows.Count >= 1000) throw new InputException("В справочнике помещается до 1000 аккаунтов. Список не изменён.");
            string label = name;
            if (ambiguous.Contains(name) || names.Contains(name))
            {
                var domain = domainLabel[..Math.Min(domainLabel.Length, 24)];
                label = name[..Math.Min(name.Length, 61 - domain.Length)] + " · " + domain;
            }
            rows.Add(new(key, Unique(label, names, suffixes), ""));
            added++;
        }
        return new(new AccountList(1, rows).Check(), added, skipped, reconciled);
    }

    static string? UniqueId(IReadOnlyList<Detection> live, string key)
    {
        string? match = null;
        foreach (var d in live)
        {
            if (d.MailKey != key) continue;
            if (d.MailConflict || (match != null && match != d.Id)) return null;
            match = d.Id;
        }
        if (match == null || live.Any(d => d.Id == match && (d.MailConflict ||
            d.MailKey != null && d.MailKey != key))) return null;
        return match;
    }
}
