using System.Text.Json.Serialization;

namespace D5Monitor.Core;

public enum Observation { Idle, Active, Unknown, Offline }
public sealed record Presence(string Key, DateTimeOffset Since, bool Observed);
public readonly record struct NodeId(Guid Installation, int Session)
{
    public string FileName => $"{Installation:N}.{Session}.json";
    public static NodeId? Parse(string file)
    {
        string[] v = file.Split('.');
        if (v.Length != 3 || v[2] != "json" || !Guid.TryParseExact(v[0], "N", out var id) ||
            id == Guid.Empty || !int.TryParse(v[1], out var s) || s < 0) return null;
        var key = new NodeId(id, s);
        return key.FileName == file ? key : null;
    }
}

// This contract is also the complete allow-list for exchange. Never serialize a source or a profile here.
public sealed record Pulse(int Format, Guid Installation, int Session, string Employee, string PC,
    DateTimeOffset Updated, Observation State, List<Presence> Active)
{
    [JsonIgnore] public NodeId Node => new(Installation, Session);
    public Pulse Check(NodeId expected)
    {
        if (Node != expected || Format != 1 || Installation == Guid.Empty || Session < 0 ||
            !Enum.IsDefined(State) || !Names.Label(Employee) || !Names.Label(PC) ||
            Updated.Offset != TimeSpan.Zero || Updated.Year is < 2000 or > 9998 ||
            Active is null || Active.Count > 256 ||
            Active.Any(a => a is null || !Names.Key(a.Key) || a.Since.Offset != TimeSpan.Zero ||
                a.Since.Year < 2000 || a.Since - Updated > TimeSpan.FromSeconds(2)) ||
            Active.DistinctBy(a => a.Key).Count() != Active.Count ||
            (State == Observation.Active && Active.Count == 0) ||
            (State == Observation.Idle && Active.Count != 0))
            throw new InputException("Некорректный статус компьютера.");
        return this;
    }
}
public sealed record NodeView(NodeId Node, Pulse? Last, bool Fresh, string Problem, DateTimeOffset? Seen = null);
// An outage has its own update time. Retaining the last known occupancy must not lower the
// acceptance threshold for later messages. Optional fields keep version 1 snapshots readable.
public sealed record Remembered(Pulse Pulse, DateTimeOffset Seen, DateTimeOffset? Outage = null, bool Disputed = false)
{
    [JsonIgnore] public DateTimeOffset Latest => Outage ?? Pulse.Updated;
}

public sealed class Fleet
{
    internal const int MaxNodes = 512;
    const int MaxPresences = 8192;
    static readonly TimeSpan Drift = TimeSpan.FromSeconds(5);
    readonly Dictionary<NodeId, Remembered> _last = [];
    readonly Dictionary<NodeId, string> _errors = [];
    readonly HashSet<NodeId> _seen = [];
    int _presences;
    public long Revision { get; private set; }
    public List<Remembered> Snapshot => _last.Values.ToList();

    public void Restore(IEnumerable<Remembered> history)
    {
        var staged = new Dictionary<NodeId, Remembered>();
        int count = 0;
        foreach (var item in history)
        {
            if (item?.Pulse?.Active == null || item.Seen.Offset != TimeSpan.Zero || item.Seen.Year is < 2000 or > 9998 ||
                item.Latest - item.Seen > Drift || item.Latest.Offset != TimeSpan.Zero ||
                (item.Outage.HasValue && (item.Latest <= item.Pulse.Updated || item.Pulse.Active.Count == 0)) ||
                staged.Count >= MaxNodes || !staged.TryAdd(item.Pulse.Node, item))
                throw new InputException("Повреждена история статусов.");
            item.Pulse.Check(item.Pulse.Node);
            if ((count += item.Pulse.Active.Count) > MaxPresences)
                throw new InputException("Слишком много сохранённых сессий.");
        }
        Begin();
        _last.Clear();
        foreach (var pair in staged) _last.Add(pair.Key, pair.Value);
        _presences = count;
        Revision++;
    }

    // Every poll supplies a complete set. A missing file is a failure even inside the heartbeat interval.
    public void Begin()
    {
        _seen.Clear();
        _errors.Clear();
    }
    public void Fail(NodeId node, string message)
    {
        _seen.Add(node);
        _errors[node] = message;
    }
    public void Receive(Pulse next, DateTimeOffset now)
    {
        next.Check(next.Node);
        _seen.Add(next.Node);
        var old = _last.GetValueOrDefault(next.Node);
        if (next.Updated - now > Drift)
        {
            Fail(next.Node, "Проверьте часы ПК");
            return;
        }
        if (old != null)
        {
            if (next.Updated < old.Latest)
            {
                Fail(next.Node, "Получен более старый статус");
                return;
            }
            if (next.Updated == old.Latest)
            {
                bool same = old.Outage.HasValue
                    ? next.State == Observation.Offline && next.Active.Count == 0
                    : next.State == old.Pulse.State && next.PC == old.Pulse.PC &&
                        next.Employee == old.Pulse.Employee && next.Active.SequenceEqual(old.Pulse.Active);
                if (!same && !old.Disputed)
                {
                    _last[next.Node] = old with { Disputed = true };
                    Revision++;
                }
                return; // Reading the same heartbeat again must not renew its lifetime.
            }
            if (next.State == Observation.Offline && next.Active.Count == 0 && old.Pulse.Active.Count > 0)
            {
                if (!old.Outage.HasValue || old.Disputed) Revision++;
                _last[next.Node] = new(old.Pulse, now, next.Updated);
                return;
            }
        }
        int count = _presences - (old?.Pulse.Active.Count ?? 0) + next.Active.Count;
        if ((old == null && _last.Count >= MaxNodes) || count > MaxPresences)
        {
            Fail(next.Node, "Превышен лимит наблюдаемых сессий");
            return;
        }
        if (old == null || old.Outage.HasValue || old.Disputed || old.Pulse.State != next.State ||
            !old.Pulse.Active.SequenceEqual(next.Active) || old.Pulse.Employee != next.Employee || old.Pulse.PC != next.PC)
            Revision++;
        _last[next.Node] = new(next, now);
        _presences = count;
    }
    public List<NodeView> Views(DateTimeOffset now, int timeout)
    {
        var list = new List<NodeView>(_last.Count);
        var limit = TimeSpan.FromSeconds(timeout);
        foreach (var id in _last.Keys.Union(_seen))
        {
            var last = _last.GetValueOrDefault(id);
            var p = last?.Pulse;
            string error = _errors.GetValueOrDefault(id) ?? "";
            if (!_seen.Contains(id)) error = "Сохранённый снимок";
            else if (error.Length == 0 && last != null && p != null)
            {
                if (last.Disputed) error = "Противоречивые данные";
                else if (last.Outage.HasValue || p.State == Observation.Offline) error = "Наблюдение прервано";
                else if (last.Latest - now > Drift || last.Seen - now > Drift) error = "Проверьте часы ПК";
                else if (now - last.Latest >= limit || now - last.Seen >= limit) error = "Данные устарели";
            }
            list.Add(new(id, p, error == "" && p != null, error, last?.Seen));
        }
        return list;
    }
}

public enum Availability { Free, Busy, Conflict, Unknown, Lost, Incomplete, Unbound, Disabled }
public sealed record TableRow(string Account, Availability Kind, string Status, string Employee,
    string PC, string Since, string Updated, string Reason);
public sealed record Board(List<TableRow> Rows, int Available, int Total, int Connected, int Expected,
    bool Complete, string Coverage, string Summary, IReadOnlyList<NodeView> Nodes)
{
    public int Discovered { get; init; }
}

public static class StatusEngine
{
    public static Board Calculate(Profile profile, AccountList catalog, IReadOnlyList<NodeView> nodes,
        DateTimeOffset now, bool exchangeOk = true, IReadOnlySet<string>? seenMailKeys = null)
    {
        var expected = profile.Expected;
        var known = catalog.Accounts.Select(a => a.Key).ToHashSet(StringComparer.Ordinal);
        var present = new HashSet<Guid>();
        var live = new HashSet<Guid>();
        var unknown = new List<NodeView>();
        var lost = new List<NodeView>();
        var unrecognized = new List<NodeView>();
        var byKey = new Dictionary<string, List<(NodeView Node, Presence Session)>>(StringComparer.Ordinal);
        DateTimeOffset? oldest = null;
        bool unmatched = false;
        foreach (var node in nodes)
        {
            present.Add(node.Node.Installation);
            if (node.Fresh && node.Last is { } pulse)
            {
                live.Add(node.Node.Installation);
                if (oldest == null || pulse.Updated < oldest) oldest = pulse.Updated;
                if (pulse.State == Observation.Unknown) unknown.Add(node);
            }
            else lost.Add(node);
            if (node.Last == null) continue;
            bool missingKey = false;
            foreach (var active in node.Last.Active)
            {
                if (!known.Contains(active.Key)) { missingKey = true; continue; }
                if (!byKey.TryGetValue(active.Key, out var group)) byKey.Add(active.Key, group = []);
                group.Add((node, active));
            }
            if (node.Fresh && missingKey)
            {
                unmatched = true;
                if (node.Last.State != Observation.Unknown) unrecognized.Add(node);
            }
        }
        var missing = expected.Where(c => !live.Contains(c.Id)).ToList();
        bool local = profile.Mode == Mode.Local;
        int count = expected.Count - missing.Count;
        bool complete = exchangeOk && expected.Count > 0 && missing.Count == 0 && unknown.Count == 0 &&
            lost.Count == 0 && !unmatched;
        var reasons = new List<string>();
        if (!exchangeOk) reasons.Add("Обмен недоступен");
        if (expected.Count == 0) reasons.Add("Не заданы ожидаемые ПК");
        if (missing.Count > 0) reasons.Add("Нет связи с " + string.Join(", ", missing.Take(4).Select(c => $"«{c.Name}»")));
        if (lost.Any(n => !missing.Any(m => m.Id == n.Node.Installation))) reasons.Add("Есть устаревшие данные");
        if (unknown.Count > 0) reasons.Add("D5 запущен, аккаунт не определён");
        if (unmatched) reasons.Add("Ключи справочников различаются");
        string reason = string.Join(". ", reasons);
        // A fresh peer already contributes occupancy, even before the user chooses
        // to require its presence. Count each installation once across sessions.
        int discovered = profile.Shared ? live.Count - count : 0;
        string coverage = local ? "Только этот ПК" :
            $"На связи {count + discovered} из {expected.Count + discovered} ПК";
        var rows = new List<TableRow>(catalog.Accounts.Count);
        var fallback = oldest == null ? "—" : Names.Time(oldest.Value, now);
        int available = 0;
        foreach (var account in catalog.Accounts)
        {
            string caption = account.Name + (account.Enabled ? "" : " (отключён)");
            if (byKey.TryGetValue(account.Key, out var hits))
            {
                Guid? first = null;
                bool conflict = false;
                foreach (var hit in hits)
                {
                    if (!hit.Node.Fresh) continue;
                    first ??= hit.Node.Node.Installation;
                    if (first != hit.Node.Node.Installation) { conflict = true; break; }
                }
                if (hits.Count > 1 && hits.Exists(x => !x.Node.Fresh))
                    hits.Sort(static (a, b) => b.Node.Fresh.CompareTo(a.Node.Fresh));
                foreach (var (node, a) in hits)
                {
                    var p = node.Last!;
                    var kind = !node.Fresh ? Availability.Lost : conflict ? Availability.Conflict : Availability.Busy;
                    string status = !node.Fresh ? "Был занят, нет связи" : conflict ? "Конфликт" : "Занят";
                    rows.Add(new(caption, kind, status, p.Employee, p.PC,
                        (a.Observed ? "Наблюдается с " : "") + Names.Time(a.Since, now), Names.Time(p.Updated, now),
                        !node.Fresh ? node.Problem + ". Последняя известная сессия." :
                        conflict ? "Один аккаунт подтверждён на разных ПК." : "Сессия подтверждена журналом текущего запуска."));
                }
                continue;
            }
            var (kindEmpty, label, detail) = !account.Enabled
                ? (Availability.Disabled, "Отключён", "Запись отключена в справочнике.")
                : account.D5Id.Length == 0 && MailCatalog.IsMailKey(account.Key) && seenMailKeys?.Contains(account.Key) != true
                ? (Availability.Unbound, "Ожидает входа", "Пока нет подтверждённого входа с этой почтой на подключённых ПК.")
                : account.D5Id.Length == 0 && !MailCatalog.IsMailKey(account.Key)
                ? (Availability.Unbound, "Нет привязки", "Укажите подтверждённый ID в справочнике.")
                : !complete
                ? (Availability.Incomplete, "Нет подтверждения", reason)
                : (Availability.Free, local ? "Не используется на этом ПК" : "Свободен",
                    local ? "Проверен только этот компьютер." : "Все ожидаемые ПК ответили.");
            if (kindEmpty == Availability.Free) available++;
            rows.Add(new(caption, kindEmpty, label, "—", "—", "—", fallback, detail));
        }
        foreach (var n in unknown.Concat(lost).Concat(unrecognized))
        {
            var p = n.Last;
            var name = p?.PC ?? expected.FirstOrDefault(e => e.Id == n.Node.Installation)?.Name ?? "Неизвестный ПК";
            if (!n.Fresh && p?.Active.Any(a => known.Contains(a.Key)) == true) continue;
            rows.Add(new("—", n.Fresh ? Availability.Unknown : Availability.Lost,
                n.Fresh ? "Аккаунт не определён" : "Нет связи", p?.Employee ?? "—", name, "—",
                p == null ? "—" : Names.Time(p.Updated, now), n.Fresh ? reason : n.Problem));
        }
        foreach (var pc in missing.Where(m => !present.Contains(m.Id)))
            rows.Add(new("—", Availability.Lost, "Нет связи", "—", pc.Name, "—", "—", "Ещё не получено данных."));
        if (complete) rows = rows.OrderByDescending(r => r.Kind == Availability.Free).ToList();
        return new(rows, available, catalog.Accounts.Count(a => a.Enabled), count, expected.Count, complete,
            coverage, complete ? (local ? "Наблюдение работает" : "Все ожидаемые ПК на связи") : reason, nodes)
            { Discovered = discovered };
    }
}
