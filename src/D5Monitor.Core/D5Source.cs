
using System.ComponentModel;
using System.IO.Enumeration;

namespace D5Monitor.Core;

public sealed class D5Source : ISource
{
    readonly Profile _p;
    readonly Action _wake;
    readonly Func<Profile, ProcessScan> _scan;
    readonly List<JournalPosition> _saved;
    readonly Dictionary<string, FileSystemWatcher> _watchers = new(StringComparer.OrdinalIgnoreCase);
    readonly Dictionary<RunFile, ServiceTail> _tails = [];
    readonly Dictionary<(int Pid, DateTimeOffset Start), Detection> _last = [];
    readonly record struct RunFile(string Name, int Pid, DateTimeOffset Start);
    readonly Dictionary<(int Pid, DateTimeOffset Start), JournalHead> _newest = [];
    public IReadOnlyCollection<JournalHead> Heads => _newest.Values;
    public long JournalRevision { get; private set; }

    public void RestoreHeads(IEnumerable<JournalHead> heads)
    {
        foreach (var head in heads) Remember(head);
    }
    void Remember(JournalHead head)
    {
        var key = (head.Pid, head.Started);
        if (_newest.TryGetValue(key, out var previous))
        {
            if (previous.Created > head.Created ||
                previous.Created == head.Created && (previous.Ambiguous || !head.Ambiguous)) return;
        }
        else if (_newest.Count >= 64) throw new InputException("Слишком много запусков редактора.");
        _newest[key] = head;
        JournalRevision++;
    }
    volatile bool _watchFailed;
    public long ParsedBytes { get; private set; }

    public D5Source(Profile p, List<JournalPosition> saved, Action wake, Func<Profile, ProcessScan>? scan = null)
    {
        if (p.Demo) throw new InputException("В демо наблюдение за D5 недоступно.");
        _p = p; _saved = saved; _wake = wake; _scan = scan ?? ProcessProbe.Scan;
    }
    void Watch(string dir)
    {
        if (_watchers.ContainsKey(dir)) return;
        FileSystemWatcher? watcher = null;
        try
        {
            watcher = new FileSystemWatcher(Paths.LocalOnly(dir), "service_*.log")
            {
                IncludeSubdirectories = false,
                NotifyFilter = NotifyFilters.FileName | NotifyFilters.Size | NotifyFilters.LastWrite | NotifyFilters.CreationTime
            };
            watcher.Changed += Signal;
            watcher.Created += Signal;
            watcher.Deleted += Signal;
            watcher.Renamed += Signal;
            watcher.Error += (_, _) => { _watchFailed = true; _wake(); };
            watcher.EnableRaisingEvents = true;
            _watchers.Add(dir, watcher);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or Win32Exception)
        { watcher?.Dispose(); _watchFailed = true; }
    }
    void Signal(object sender, FileSystemEventArgs args) => _wake();
    void ResetWatchers()
    {
        foreach (var w in _watchers.Values) w.Dispose();
        _watchers.Clear();
    }
    static FileSystemEnumerable<string> ForProcesses(string folder, HashSet<int> pids)
    {
        return new FileSystemEnumerable<string>(folder, static (ref FileSystemEntry item) => item.ToFullPath(),
            new EnumerationOptions { RecurseSubdirectories = false, IgnoreInaccessible = false, AttributesToSkip = 0 })
        {
            ShouldIncludePredicate = (ref FileSystemEntry item) =>
            {
                var name = item.FileName;
                // Filter on the directory entry itself. Avoid allocating paths, regex matches and
                // local time conversions for every previous launch of D5.
                return !item.IsDirectory && name.Length is >= 29 and <= 38 &&
                    name.StartsWith("service_", StringComparison.OrdinalIgnoreCase) && name[23] == '.' &&
                    name.EndsWith(".log", StringComparison.OrdinalIgnoreCase) &&
                    int.TryParse(name[24..^4], out int pid) && pids.Contains(pid);
            }
        };
    }

    public Inspection Read(DateTimeOffset now)
    {
        var scan = _scan(_p);
        var editors = scan.Processes.Where(x => !x.Launcher).ToList();
        List<string> issues = [];
        List<string> hints = [];
        if (scan.Incomplete) issues.Add("Не удалось подтвердить путь или PID редактора.");
        if (_watchFailed)
        {
            _watchFailed = false;
            ResetWatchers();
        }
        if (!File.Exists(Paths.LocalOnly(_p.Render))) issues.Add("Файл Render недоступен — " + _p.Render);
        if (_p.Launcher != "" && !File.Exists(Paths.LocalOnly(_p.Launcher)))
            hints.Add("Не найден Launcher.");
        var pids = editors.Select(e => e.Pid).ToHashSet();
        if (editors.Count > 64) throw new InputException("Слишком много процессов редактора.");
        // Preserve the latest file time across read failures, restarts and repeated empty snapshots.
        // Only a complete process list can prove that the original launch is over.
        if (!scan.Incomplete)
            foreach (var old in _newest.Keys.Where(k => !editors.Any(x => x.Pid == k.Pid && x.Started == k.Start)).ToList())
            {
                _newest.Remove(old);
                JournalRevision++;
            }
        var candidates = new Dictionary<string, ServiceFile>(StringComparer.OrdinalIgnoreCase);
        foreach (var location in _p.Logs)
        {
            try
            {
                string folder = Paths.LocalOnly(location);
                if (Directory.Exists(folder))
                {
                    if (pids.Count == 0)
                    {
                        // Check directory access without walking the history while Render is closed.
                        CheckedFiles.CheckDirectory(folder);
                        continue;
                    }
                    Watch(folder);
                    foreach (string file in ForProcesses(folder, pids))
                    {
                        if (candidates.Count >= 512) throw new InputException("Слишком много журналов в папке.");
                        if (ServiceFile.Parse(file) is { } parsed) candidates[file] = parsed;
                    }
                }
                else if (File.Exists(folder))
                {
                    if (pids.Count == 0) continue;
                    Watch(Path.GetDirectoryName(folder)!);
                    if (ServiceFile.Parse(folder) is { } parsed) candidates[folder] = parsed;
                    else hints.Add("Выбранный файл не является журналом service.");
                }
                else throw new FileNotFoundException();
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InputException)
            { issues.Add("Недоступны журналы — " + location); }
        }
        if (_p.LauncherLogs != "")
        {
            try
            {
                var path = Paths.LocalOnly(_p.LauncherLogs);
                if (!Directory.Exists(path) && !File.Exists(path)) hints.Add("Журналы Launcher недоступны.");
            }
            catch (InputException) { hints.Add("Проверьте локальный путь Launcher."); }
        }
        if (editors.Count == 0 && _watchers.Count != 0) ResetWatchers();
        int budget = ServiceTail.PollBudget;
        var keep = new HashSet<RunFile>();
        var positions = new List<JournalPosition>();
        var detected = new List<Detection>();
        bool uncertain = false;
        bool explicitExit = false;
        int blocked = 0;
        foreach (var proc in editors)
        {
            var launch = (proc.Pid, proc.Started);
            var previous = _last.GetValueOrDefault(launch);
            foreach (var old in _saved.Where(x => x.Pid == proc.Pid && x.Started == proc.Started))
            {
                if (ServiceFile.Parse(Path.GetFileName(old.Path)) is { } history && history.Matches(proc, now))
                    Remember(new(proc.Pid, proc.Started, history.Created));
            }
            JournalPosition? latest = null;
            bool switched = false;
            var matches = candidates.Values.Where(f => f.Matches(proc, now)).OrderByDescending(f => f.Created)
                .Take(2).ToArray();
            if (matches.Length > 0)
            {
                var candidate = matches[0];
                // A rotated or deleted journal must never revive an older logout.
                Remember(new(proc.Pid, proc.Started, candidate.Created,
                    matches.Length == 2 && matches[1].Created == candidate.Created));
                var mostRecent = _newest[launch];
                if (candidate.Created < mostRecent.Created || mostRecent.Ambiguous)
                {
                    uncertain = true;
                    hints.Add("Нельзя однозначно определить последний журнал запуска.");
                    continue;
                }
                var key = new RunFile(candidate.Path.ToUpperInvariant(), proc.Pid, proc.Started);
                keep.Add(key);
                try
                {
                    using var stream = Paths.OpenRead(candidate.Path);
                    if (!_tails.TryGetValue(key, out var tail)) _tails.Add(key, tail = new(proc));
                    long start = tail.BytesParsed;
                    if (!tail.Poll(stream, now, budget))
                    {
                        tail.Dispose();
                        _tails[key] = tail = new(proc);
                        start = 0;
                        tail.Poll(stream, now, budget);
                        previous = null;
                    }
                    budget -= (int)(tail.BytesParsed - start);
                    ParsedBytes += tail.BytesParsed - start;
                    var position = tail.Position(candidate.Path);
                    positions.Add(position);
                    if (!position.PidChecked) { uncertain = true; continue; }
                    latest = position;
                    switched = tail.ChangedAccount;
                }
                catch (Exception ex) when (ex is IOException or Win32Exception or UnauthorizedAccessException or InputException or TimeoutException)
                {
                    if (_tails.Remove(key, out var broken)) broken.Dispose();
                    blocked++;
                    issues.Add("Не удалось прочитать журнал — " + candidate.Path);
                    latest = null;
                }
            }
            if (latest?.VerifiedId is string id && latest.Since is DateTimeOffset since && !latest.Pending)
            {
                var item = new Detection(proc.Pid, id, since, latest.Approximate)
                    { MailKey = latest.MailKey, MailConflict = latest.MailConflict };
                // Never restore an ID from disk. A cold start revalidates the CURRENT process and
                // verification block. A matching checkpoint may only refine the observed time.
                if (!switched && previous?.Id == id && previous.Since < since)
                    item = item with { Since = previous.Since, Observed = previous.Observed };
                else if (previous == null && latest.Approximate && _saved.FirstOrDefault(x =>
                    x.Identity == latest.Identity && x.Pid == proc.Pid && x.Started == proc.Started &&
                    x.VerifiedId == id && x.Offset <= latest.Offset && x.Failures == latest.Failures &&
                    x.Exits == latest.Exits && x.Successes <= latest.Successes &&
                    (x.Offset != latest.Offset || x.Fingerprint == latest.Fingerprint) &&
                    x.Since >= proc.Started && x.Since <= since && x.PidChecked && !x.Pending) is { } old)
                    item = item with { Since = old.Since!.Value };
                _last[launch] = item;
                detected.Add(item);
                int at = positions.IndexOf(latest);
                if (at >= 0) positions[at] = latest with { Since = item.Since, Approximate = item.Observed };
            }
            else if (latest?.SignedOut == true)
            {
                explicitExit = true;
                _last.Remove(launch);
            }
            else
            {
                // The 3.2 editor spawns an engine child. Only skip it if the exact parent is
                // still alive in this install/session and the child has no service log of its own.
                if (matches.Length == 0 && !_newest.ContainsKey(launch) && proc.Name.Equals("d5_immerse.exe", StringComparison.OrdinalIgnoreCase) &&
                    editors.Any(parent => parent.Pid == proc.ParentPid && parent.Started <= proc.Started &&
                        parent.Name.Equals("d5_launcher.exe", StringComparison.OrdinalIgnoreCase))) continue;
                uncertain = true;
                if (latest is { Pending: false }) _last.Remove(launch);
            }
        }
        foreach (var expired in _tails.Keys.Except(keep).ToList())
        {
            _tails[expired].Dispose();
            _tails.Remove(expired);
        }
        foreach (var old in _last.Keys.Where(k => !editors.Any(x => x.Pid == k.Pid && x.Started == k.Start)).ToList())
            _last.Remove(old);
        _saved.Clear();
        if (editors.Count != 0 && positions.Count == 0 && blocked == 0)
            hints.Add("Нет service-журнала с PID и временем текущего запуска.");
        else if (positions.Any(x => !x.PidChecked)) hints.Add("Внутренний PID не подтверждён.");
        if (positions.Any(x => x.Pending)) hints.Add("Чтение продолжается.");
        if (_watchFailed) hints.Add("Проверка по таймеру.");
        return new(scan.Processes, positions, detected, candidates.Count,
            string.Join("\n", issues.Concat(hints).Distinct().Take(5)), uncertain, issues.Count != 0,
            explicitExit && !uncertain && detected.Count == 0 && issues.Count == 0);
    }
    public void Dispose()
    {
        ResetWatchers();
        foreach (var tail in _tails.Values) tail.Dispose();
        _tails.Clear();
    }
}
