using System.Diagnostics;
using System.Security.Cryptography;

namespace D5Monitor.Core;

public sealed record ProcessInfo(int Pid, string Name, DateTimeOffset Started, string Version, bool Launcher,
    int ParentPid = 0, bool HasWindow = false);
public sealed record JournalPosition(string Path, string Identity, long Offset, int Pid, DateTimeOffset Started,
    string Version, string? VerifiedId, DateTimeOffset? Since, bool Approximate, int Successes, int Failures,
    int Attempts, int Messages, bool MailSeen, int Confirmations, bool PidChecked, bool Pending, string Fingerprint,
    bool SignedOut = false, int Exits = 0, string? AccountKey = null)
{
    [System.Text.Json.Serialization.JsonIgnore] internal string? MailKey { get; init; }
    [System.Text.Json.Serialization.JsonIgnore] internal bool MailConflict { get; init; }
}
public sealed record Detection(int Pid, string Id, DateTimeOffset Since, bool Observed)
{
    [System.Text.Json.Serialization.JsonIgnore] internal string? MailKey { get; init; }
    [System.Text.Json.Serialization.JsonIgnore] internal bool MailConflict { get; init; }
}
public sealed record Inspection(List<ProcessInfo> Processes, List<JournalPosition> Files, List<Detection> Detected,
    int Candidates, string Note, bool Uncertain, bool Failed, bool SignedOut = false)
{
    public static Inspection Empty => new([], [], [], 0, "", false, false);
}
public sealed record JournalHead(int Pid, DateTimeOffset Started, DateTimeOffset Created, bool Ambiguous = false);
public interface ISource : IDisposable
{
    Inspection Read(DateTimeOffset now);
    void RestoreHeads(IEnumerable<JournalHead> heads);
    IReadOnlyCollection<JournalHead> Heads { get; }
    long JournalRevision { get; }
}
public sealed record Checkpoint(int Format, Guid Installation, DateTimeOffset Updated, List<Remembered> History,
    List<JournalPosition> Positions, string? ExchangeScope = null, List<JournalHead>? Heads = null,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    List<string>? SeenMailKeys = null);
public sealed record Frame(DateTimeOffset Timestamp, Board Board, Inspection Inspection, string Error,
    string DemoMessage, List<string> Unbound)
{
    internal IReadOnlySet<string>? SeenMailKeys { get; init; }
    internal bool MailConflict { get; init; }
    internal TeamView? Team { get; init; }
}

public static class Recognizer
{
    public static Pulse ToPulse(Profile p, AccountList catalog, int session, Inspection read, DateTimeOffset now)
    {
        var matches = MailBindings.Resolve(catalog, read);
        return BuildPulse(p, matches.Catalog, session, matches.Filter(read), now);
    }

    internal static Pulse BuildPulse(Profile p, AccountList catalog, int session, Inspection read, DateTimeOffset now)
    {
        List<Presence> presence = [];
        bool uncertain = read.Uncertain;
        foreach (var d in read.Detected.OrderBy(d => d.Since))
        {
            var account = catalog.Accounts.FirstOrDefault(a => a.D5Id == d.Id);
            if (account == null) { uncertain = true; continue; }
            if (!presence.Any(a => a.Key == account.Key)) presence.Add(new(account.Key, d.Since, d.Observed));
        }
        bool running = read.Processes.Any(x => !x.Launcher);
        var state = read.Failed && presence.Count == 0 ? Observation.Offline :
            uncertain || read.Failed || (running && presence.Count == 0 && !read.SignedOut) ? Observation.Unknown :
            presence.Count > 0 ? Observation.Active : Observation.Idle;
        return new Pulse(1, p.Installation, session, p.Employee, p.PC, now, state, presence).Check(new(p.Installation, session));
    }
}

public sealed class MonitorSession : IDisposable
{
    volatile Loaded _settings;
    readonly Profile _p;
    readonly int _session;
    readonly Fleet _fleet = new();
    readonly Simulation? _demo;
    readonly Exchange? _exchange;
    readonly TeamCatalog? _team;
    TeamView? _activeTeam;
    AccountList? _indexed;
    readonly ISource? _source;
    readonly Queue<Scenario> _events = new();
    readonly object _gate = new();
    readonly SemaphoreSlim _wake = new(0, 1);
    readonly SemaphoreSlim _cycle = new(1, 1);
    readonly string? _scope;
    Dictionary<string, string> _keys = new(StringComparer.Ordinal);
    HashSet<string> _imported = new(StringComparer.Ordinal);
    HashSet<string> _seenMailKeys = new(StringComparer.Ordinal);
    DateTimeOffset _lastBindFailure;
    volatile bool _editing;
    public bool EditingCatalog { get => _editing; set => _editing = value; }
    DateTimeOffset _catalogChecked;
    DateTime _catalogWrite;
    long _catalogSize = -1;
    bool _catalogOk;
    bool _stateWriteFailed, _localWriteFailed, _diagnosticsFailed;
    readonly CancellationTokenSource _cancel = new();
    readonly HashSet<Diagnostics.Fault> _lastFaults = [];
    readonly HashSet<Diagnostics.Fault> _faults = [];
    readonly Dictionary<Diagnostics.Fault, Diagnostics.Category> _pendingLog = [];
    DateTimeOffset _lastLogAttempt;
    readonly List<string> _warnings = [];
    Task? _work;
    DateTimeOffset _saved;
    long _savedRevision = -1, _savedJournalRevision = -1;
    bool _disposed;
    bool _checkpointBad;
    public event Action<Frame>? Changed;
    public Loaded Settings => _settings;

    public MonitorSession(Loaded settings, Func<Profile, List<JournalPosition>, Action, ISource> factory, int? session = null)
    {
        _settings = settings;
        _p = settings.Profile;
        using var current = Process.GetCurrentProcess();
        _session = session ?? current.SessionId;
        if (_p.Demo)
        {
            _demo = new(DateTimeOffset.UtcNow);
            return;
        }
        if (_p.Shared)
        {
            _exchange = new(_p, _session, settings.Approved);
            _scope = TeamCatalog.Scope(_p, settings.Approved);
            if (_p.Team != TeamMode.Personal) _team = new(_p, settings.Approved);
        }
        List<JournalPosition> positions = [];
        List<JournalHead> heads = [];
        try
        {
            if (File.Exists(Paths.LocalOnly(_p.StateFile)))
            {
                var cp = JsonFile.Read<Checkpoint>(_p.StateFile, 8 * 1024 * 1024);
                if (cp.Format != 1 || cp.Installation != _p.Installation || cp.History.Count > Fleet.MaxNodes ||
                    cp.Updated.Offset != TimeSpan.Zero || cp.Updated.Year < 2000 ||
                    cp.Updated - DateTimeOffset.UtcNow > TimeSpan.FromSeconds(5) ||
                    cp.Heads is { Count: > 64 } || cp.SeenMailKeys is { Count: > 1000 } ||
                    cp.SeenMailKeys?.Any(k => !MailCatalog.IsMailKey(k)) == true ||
                    cp.Heads?.Any(h => h == null || h.Pid < 1 || h.Started.Year < 2000 ||
                        h.Started.Offset != TimeSpan.Zero || h.Created.Offset != TimeSpan.Zero ||
                        h.Started - h.Created > TimeSpan.FromSeconds(2) || h.Created - cp.Updated > TimeSpan.FromSeconds(2)) == true ||
                    cp.Positions.Count > 512 || cp.History.Any(h => h?.Pulse == null || h.Seen > cp.Updated) ||
                    cp.Positions.Any(x => x == null || x.Offset < 0 || x.Pid < 1 || x.Started.Offset != TimeSpan.Zero ||
                        x.Started > cp.Updated.AddSeconds(2) || x.Since > cp.Updated.AddSeconds(2) ||
                        x.AccountKey != null && !Names.Key(x.AccountKey)))
                    throw new InputException("Некорректный снимок.");
                // Earlier versions stored an ID and a full path. Only an already-bound alias is
                // used in new snapshots. A restored position never proves login or supplies a path to open.
                var savedCatalog = _team?.Cached(settings.Catalog) ?? settings.Catalog;
                positions = cp.Positions.Select(x => x with
                {
                    VerifiedId = x.AccountKey == null ? x.VerifiedId :
                        savedCatalog.Accounts.FirstOrDefault(a => a.Key == x.AccountKey)?.D5Id
                }).ToList();
                heads = cp.Heads ?? [];
                _fleet.Restore(cp.History.Where(x => _p.Shared && (cp.ExchangeScope == null || cp.ExchangeScope == _scope) ||
                    (x.Pulse.Installation == _p.Installation && x.Pulse.Session == _session)));
                if (_p.Shared && cp.ExchangeScope == _scope && cp.SeenMailKeys != null)
                    _seenMailKeys.UnionWith(cp.SeenMailKeys);
            }
        }
        catch (Exception) { _checkpointBad = true; positions = []; heads = []; }
        _source = factory(_p, positions, Wake);
        _source.RestoreHeads(heads);
    }

    public void Start() => _work ??= Task.Run(Loop);
    public void Wake()
    {
        try { if (_wake.CurrentCount == 0) _wake.Release(); }
        catch (Exception e) when (e is ObjectDisposedException or SemaphoreFullException) {}
    }
    public void Simulate(Scenario action)
    {
        if (!_p.Demo) return;
        lock (_gate) _events.Enqueue(action);
        Wake();
    }
    // A settings change acquires the boundary between two complete I/O cycles.
    // On failure the same reader can resume, including its partial verification data.
    public Task<bool> PauseAsync(TimeSpan timeout) => _cycle.WaitAsync(timeout, _cancel.Token);
    public void Resume()
    {
        _cycle.Release();
        Wake();
    }

    public async Task Stop()
    {
        await _cancel.CancelAsync().ConfigureAwait(false);
        if (_work is not null) await _work.ConfigureAwait(false);
    }
    async Task Loop()
    {
        try
        {
            while (!_cancel.IsCancellationRequested)
            {
                await _cycle.WaitAsync(_cancel.Token).ConfigureAwait(false);
                long start = Stopwatch.GetTimestamp();
                try
                {
                    var frame = Tick(DateTimeOffset.UtcNow);
                    if (!_cancel.IsCancellationRequested) Changed?.Invoke(frame);
                }
                catch (Exception e)
                {
                    Log(Diagnostics.Fault.Refresh, e);
                    FlushDiagnostics(DateTimeOffset.UtcNow);
                    _fleet.Begin();
                    Changed?.Invoke(new(DateTimeOffset.UtcNow, StatusEngine.Calculate(_p, _activeTeam?.Catalog ?? _settings.Catalog,
                        _fleet.Views(DateTimeOffset.UtcNow, _p.TimeoutSeconds), DateTimeOffset.UtcNow, false),
                        Inspection.Empty, "Наблюдение прервано. " + Paths.Error(e), "", []) { Team = _activeTeam });
                }
                finally { _cycle.Release(); }
                int delay = Math.Max(50, 1000 - (int)Stopwatch.GetElapsedTime(start).TotalMilliseconds);
                if (await _wake.WaitAsync(delay, _cancel.Token).ConfigureAwait(false) && !_p.Demo)
                {
                    int remaining = 250 - (int)Stopwatch.GetElapsedTime(start).TotalMilliseconds;
                    if (remaining > 0) await Task.Delay(remaining, _cancel.Token).ConfigureAwait(false);
                    while (_wake.Wait(0)) {}
                }
            }
        }
        catch (OperationCanceledException) when (_cancel.IsCancellationRequested) {}
    }
    void Log(Diagnostics.Fault kind, Exception e)
    {
        if (_p.ErrorLog && _faults.Add(kind) && !_lastFaults.Contains(kind))
            _pendingLog[kind] = Diagnostics.Classify(e);
    }

    void FlushDiagnostics(DateTimeOffset now)
    {
        _lastFaults.Clear();
        _lastFaults.UnionWith(_faults);
        _faults.Clear();
        if (_pendingLog.Count == 0) return;
        if (_diagnosticsFailed && now >= _lastLogAttempt && (now - _lastLogAttempt).TotalSeconds < 5) return;
        _lastLogAttempt = now;
        foreach (var (fault, category) in _pendingLog.ToArray())
            if (Diagnostics.Record(_p, fault, category)) _pendingLog.Remove(fault);
        _diagnosticsFailed = _pendingLog.Count > 0;
    }

    bool CatalogCurrent(DateTimeOffset now)
    {
        try
        {
            var file = new FileInfo(Paths.LocalOnly(_p.AccountsFile));
            if (!file.Exists) return _catalogOk = false;
            if (!_catalogOk || file.LastWriteTimeUtc != _catalogWrite || file.Length != _catalogSize ||
                now < _catalogChecked || (now - _catalogChecked).TotalSeconds >= Math.Min(5, _p.EverySeconds))
            {
                _catalogOk = SettingsStore.ReadCatalog(file.FullName).Accounts.SequenceEqual(_settings.Catalog.Accounts);
                _catalogWrite = file.LastWriteTimeUtc;
                _catalogSize = file.Length;
                _catalogChecked = now;
            }
            return _catalogOk;
        }
        catch (Exception ex) when (ex is InputException or IOException or UnauthorizedAccessException)
        {
            Log(Diagnostics.Fault.Read, ex);
            return _catalogOk = false;
        }
    }

    JournalPosition ForDisk(JournalPosition pos) => pos with
    {
        Path = Path.GetFileName(pos.Path),
        AccountKey = pos.VerifiedId == null ? null : _keys.GetValueOrDefault(pos.VerifiedId),
        VerifiedId = null, MailKey = null, MailConflict = false
    };

    // The local list remains the source of settings and edits. The team view only
    // replaces the rows used to recognize and present sessions on a subscriber.
    void IndexCatalog(AccountList catalog)
    {
        if (ReferenceEquals(_indexed, catalog)) return;
        _keys = catalog.Accounts.Where(a => a.D5Id.Length > 0)
            .ToDictionary(a => a.D5Id, a => a.Key, StringComparer.Ordinal);
        _imported = catalog.Accounts.Where(a => MailCatalog.IsMailKey(a.Key))
            .Select(a => a.Key).ToHashSet(StringComparer.Ordinal);
        if (_seenMailKeys.Any(k => !_imported.Contains(k)))
            _seenMailKeys = _seenMailKeys.Where(_imported.Contains).ToHashSet(StringComparer.Ordinal);
        _indexed = catalog;
    }

    bool SaveBindings(AccountList original, AccountList next, DateTimeOffset now)
    {
        bool subscribed = _activeTeam?.FromFolder == true;
        if (ReferenceEquals(next, original) || !subscribed && (_p.CatalogLocked || _editing)) return true;
        if (now >= _lastBindFailure && now - _lastBindFailure < TimeSpan.FromSeconds(5)) return false;
        try
        {
            if (subscribed) _team!.Remember(next);
            else
            {
                SettingsStore.SaveCatalog(_settings, next);
                _settings = _settings with { Catalog = next };
                _catalogChecked = default;
            }
            _lastBindFailure = default;
            return true;
        }
        catch (Exception ex) when (ex is InputException or IOException or UnauthorizedAccessException or CryptographicException)
        {
            _lastBindFailure = now;
            Log(Diagnostics.Fault.Store, ex);
            return false;
        }
    }

    // Once a configured peer reports an active imported alias, other stations can
    // follow it after logout without receiving its numeric ID. Never learn an ID
    // or a new catalog entry from a peer, an outage or restored history alone.
    void RememberAliases(IReadOnlyList<NodeView> nodes)
    {
        if (!_p.Shared || _imported.Count == 0) return;
        HashSet<string>? added = null;
        foreach (var node in nodes)
        {
            if (!node.Fresh || node.Last is not { State: Observation.Active } live ||
                !_p.Expected.Exists(e => e.Id == live.Installation)) continue;
            foreach (var entry in live.Active)
            {
                if (!_imported.Contains(entry.Key) || _seenMailKeys.Contains(entry.Key)) continue;
                (added ??= new(_seenMailKeys, StringComparer.Ordinal)).Add(entry.Key);
            }
        }
        if (added == null) return;
        _seenMailKeys = added;
        _savedRevision = -1;
    }

    // Called by the single background consumer. Tests supply a deterministic UTC clock.
    public Frame Tick(DateTimeOffset now)
    {
        if (_demo != null)
        {
            lock (_gate) while (_events.TryDequeue(out var action)) _demo.Apply(action, now);
            var simulated = _demo.Update(now).Views(now, _p.TimeoutSeconds);
            return new(now, StatusEngine.Calculate(_p, _settings.Catalog, simulated, now),
                Inspection.Empty, "", _demo.Description, []);
        }
        _warnings.Clear();
        _fleet.Begin();
        Inspection report;
        try { report = _source!.Read(now); }
        catch (Exception e)
        {
            Log(Diagnostics.Fault.Read, e);
            report = Inspection.Empty with { Failed = true, Note = Paths.Error(e) };
        }
        if (report.Failed)
        {
            _warnings.Add(report.Note);
            if (!_faults.Contains(Diagnostics.Fault.Read)) Log(Diagnostics.Fault.Read, new IOException());
        }
        bool catalogOk = CatalogCurrent(now);
        if (!catalogOk)
        {
            _warnings.Add("Справочник недоступен или изменён. Проверьте путь — " + _p.AccountsFile);
            report = report with { Failed = true, SignedOut = false, Detected = [] };
        }
        _activeTeam = _team?.Refresh(_settings.Catalog, now, catalogOk && !_cancel.IsCancellationRequested);
        bool ready = _activeTeam?.Healthy != false;
        if (!ready)
        {
            _warnings.Add(_activeTeam!.Problem);
            // Keep recognized active sessions visible without learning or advertising
            // availability against an unavailable or unverified list.
            report = report with { Failed = true, SignedOut = false };
        }
        var catalog = _activeTeam?.Catalog ?? _settings.Catalog;
        var matches = MailBindings.Resolve(catalog, report);
        if (matches.Conflicts != null)
            _warnings.Add("Почта и ID не совпадают. Проверьте записи в справочнике.");
        if (!SaveBindings(catalog, matches.Catalog, now))
        {
            _warnings.Add("Не удалось сохранить ID. Проверьте доступ к справочнику.");
            report = report with { Uncertain = true };
        }
        if (_activeTeam != null) _activeTeam = _activeTeam with { Catalog = matches.Catalog };
        IndexCatalog(matches.Catalog);
        var pulse = Recognizer.BuildPulse(_p, matches.Catalog, _session, matches.Filter(report), now);
        _fleet.Receive(pulse, now);
        bool connected = ready;
        if (_exchange != null && !_cancel.IsCancellationRequested)
        {
            try { _exchange.Publish(pulse); }
            catch (Exception e)
            {
                connected = false;
                Log(Diagnostics.Fault.Publish, e);
                _warnings.Add("Ошибка отправки — " + _p.Dir(Place.Exchange));
            }
            try { if (!_cancel.IsCancellationRequested) _exchange.ReadPeers(_fleet, now); }
            catch (Exception e)
            {
                connected = false;
                Log(Diagnostics.Fault.Read, e);
                _warnings.Add("Нет доступа к статусам — " + _p.Dir(Place.Exchange));
            }
        }
        var views = _fleet.Views(now, _p.TimeoutSeconds);
        RememberAliases(views);
        if (_checkpointBad) _warnings.Add("Снимок повреждён. Начата повторная проверка.");
        if (!_cancel.IsCancellationRequested && (_savedRevision != _fleet.Revision ||
            _savedJournalRevision != _source!.JournalRevision ||
            (now - _saved).TotalSeconds >= _p.EverySeconds || now < _saved))
        {
            if (!_p.Shared)
            {
                try
                {
                    string file = Path.Combine(_p.Dir(Place.Exchange), pulse.Node.FileName);
                    JsonFile.Write(Paths.Destination(_p, file), pulse);
                    _localWriteFailed = false;
                }
                catch (Exception e)
                {
                    _localWriteFailed = true;
                    Log(Diagnostics.Fault.Publish, e);
                }
            }
            try
            {
                var cp = new Checkpoint(1, _p.Installation, now, _fleet.Snapshot,
                    report.Files.Select(ForDisk).ToList(), _scope, [.. _source!.Heads],
                    _seenMailKeys.Count == 0 ? null : [.. _seenMailKeys]);
                var encoded = JsonFile.Encode(cp);
                if (encoded.Length > 8 * 1024 * 1024) throw new InputException("Снимок слишком велик.");
                JsonFile.WriteBytes(Paths.Destination(_p, _p.StateFile), encoded);
                _stateWriteFailed = false;
                _saved = now;
                _savedRevision = _fleet.Revision;
                _savedJournalRevision = _source.JournalRevision;
                _checkpointBad = false;
            }
            catch (Exception e)
            {
                _stateWriteFailed = true;
                Log(Diagnostics.Fault.Store, e);
            }
        }
        if (_localWriteFailed) _warnings.Add("Нет записи локального статуса — " + _p.Dir(Place.Exchange));
        if (_stateWriteFailed) _warnings.Add("Нет записи состояния — " + _p.Dir(Place.State));
        FlushDiagnostics(now);
        if (_diagnosticsFailed) _warnings.Add("Нет записи диагностики — " + _p.Dir(Place.Diagnostics));
        var board = StatusEngine.Calculate(_p, matches.Catalog, views, now, connected, _seenMailKeys);
        return new(now, board, report, string.Join(" · ", _warnings),
            "", report.Detected.Select(d => d.Id).Distinct().Where(id =>
                !matches.Catalog.Accounts.Exists(a => a.D5Id == id) && matches.Conflicts?.Contains(id) != true).ToList())
            { SeenMailKeys = _seenMailKeys, MailConflict = matches.Conflicts != null, Team = _activeTeam };
    }
    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _cancel.Cancel();
        if (_work is { IsCompleted: false } work)
            _ = work.ContinueWith(_ => ReleaseResources(), TaskScheduler.Default);
        else ReleaseResources();
    }
    void ReleaseResources()
    {
        _source?.Dispose();
        _wake.Dispose();
        _cycle.Dispose();
        _cancel.Dispose();
    }
}
