using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace D5Monitor.Core;

// This is the entire wire format for the shared list. It deliberately has no D5 ID,
// paths, profile settings, commands or raw email fields.
internal sealed record TeamRow(string Key, string Name, bool Enabled);
internal sealed record TeamList(int Format, Guid Owner, long Revision, byte[] PublicKey, List<TeamRow> Accounts);
internal sealed record SignedTeam(TeamList List, byte[] Signature);

internal sealed record TeamView(AccountList Catalog, bool FromFolder, string Problem = "")
{
    internal bool Healthy => Problem.Length == 0;
}

// A share has one publisher. Creation is exclusive. A subsequent write requires
// the exact signing key of the accepted list. Readers trust the first valid file
// in the approved folder, then pin its publisher, key and revision locally.
internal sealed class TeamCatalog
{
    internal const string FileName = "D5Monitor-team.json";
    const int MaxBytes = 1024 * 1024;
    sealed record Binding(string Key, string Id);
    sealed record LocalCopy(SignedTeam? Last, byte[]? ProtectedKey, List<Binding> Bindings);

    readonly Profile _p;
    readonly ShareGrant? _network;
    readonly string _remote, _cache;
    readonly byte[] _entropy;
    LocalCopy? _store;
    AccountList? _copy;
    SignedTeam? _checked;
    string _stamp = "";
    DateTimeOffset _checkedAt;
    AccountList? _publishedSource;
    List<TeamRow>? _publicRows;

    internal TeamCatalog(Profile p, ShareGrant? network)
    {
        if (!p.Shared || p.Team == TeamMode.Personal || p.Team == TeamMode.Publish && p.CatalogLocked)
            throw new InputException("Обмен списком выключен.");
        _p = p;
        _network = network;
        var folder = Paths.Destination(p, p.Dir(Place.Exchange), network);
        _remote = Path.Combine(folder, FileName);
        string scope = Scope(p, network);
        _cache = Path.Combine(p.Dir(Place.State), $"team-{p.Installation:N}-{scope[..24]}.d5cache");
        _entropy = Encoding.UTF8.GetBytes($"D5Monitor/Team/v1\n{p.Installation:N}\n{scope}");
        // No network access or file creation in the constructor. RunMonitor also
        // constructs readers before settings have been committed.
        if (Paths.Inside(_cache, folder)) throw new InputException("Выберите отдельную локальную папку состояния.");
    }

    internal static string Scope(Profile p, ShareGrant? network) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(
            p.Dir(Place.Exchange).TrimEnd('\\').ToUpperInvariant() + "\n" + network?.Target)));

    static InputException Invalid() => new("Общий список не прошёл проверку.");
    static InputException OtherOwner() => new("Список уже ведут на другом ПК. Вернитесь на шаг «Команда» и выберите «Получать список из папки».");

    internal static SignedTeam Verify(ReadOnlySpan<byte> bytes)
    {
        if (bytes.Length is 0 or > MaxBytes) throw Invalid();
        var signed = JsonFile.Decode<SignedTeam>(bytes);
        var list = signed.List;
        if (list == null || list.Format != 1 || list.Owner == Guid.Empty || list.Revision < 1 ||
            list.Accounts is not { Count: <= 1000 } || list.PublicKey is not { Length: 64 } ||
            signed.Signature is not { Length: 64 }) throw Invalid();
        HashSet<string> keys = new(StringComparer.Ordinal);
        HashSet<string> names = new(StringComparer.OrdinalIgnoreCase);
        foreach (var a in list.Accounts)
            if (a == null || !MailCatalog.IsMailKey(a.Key) || !Names.Label(a.Name) ||
                !keys.Add(a.Key) || !names.Add(a.Name)) throw Invalid();
        using var verifier = ECDsa.Create(new ECParameters
        {
            Curve = ECCurve.NamedCurves.nistP256,
            Q = new ECPoint { X = list.PublicKey[..32], Y = list.PublicKey[32..] }
        });
        if (!verifier.VerifyData(JsonFile.Encode(list), signed.Signature, HashAlgorithmName.SHA256)) throw Invalid();
        return signed;
    }

    // Only the local, user-protected cache can contain a signing key or numeric
    // bindings. Never deserialize LocalCopy from the share.
    LocalCopy Load()
    {
        byte[] cipher;
        try { cipher = JsonFile.Bytes(Paths.LocalOnly(_cache), 2 * MaxBytes); }
        catch (FileNotFoundException) { return new(null, null, []); }
        byte[] plain = ProtectedData.Unprotect(cipher, _entropy, DataProtectionScope.CurrentUser);
        try
        {
            var state = JsonFile.Decode<LocalCopy>(plain);
            if (state.Last != null) Verify(JsonFile.Encode(state.Last));
            if (state.Bindings is not {Count: <= 1000} || state.Bindings.Any(b => b == null ||
                !MailCatalog.IsMailKey(b.Key) || !Names.Id(b.Id)) ||
                state.Bindings.DistinctBy(b => b.Id).Count() != state.Bindings.Count ||
                state.Bindings.DistinctBy(b => b.Key).Count() != state.Bindings.Count) throw Invalid();
            return state;
        }
        finally { CryptographicOperations.ZeroMemory(plain); }
    }

    void Save(LocalCopy state, bool create = false)
    {
        var path = Paths.Destination(_p, _cache);
        var plain = JsonFile.Encode(state);
        try
        {
            var cipher = ProtectedData.Protect(plain, _entropy, DataProtectionScope.CurrentUser);
            if (cipher.Length > 2 * MaxBytes) throw Invalid();
            JsonFile.WriteBytes(path, cipher, replace: !create);
            _store = state;
        }
        finally { CryptographicOperations.ZeroMemory(plain); }
    }

    SignedTeam? Read(DateTimeOffset now)
    {
        FileStream stream;
        try { stream = Paths.OpenRead(_remote, _network); }
        catch (FileNotFoundException) { _checked = null; return null; }
        using (stream)
        {
            var info = CheckedFiles.Inspect(stream.SafeFileHandle);
            string stamp = $"{info.Identity}/{info.LastWrite}/{stream.Length}";
            if (_checked != null && stamp == _stamp && now >= _checkedAt &&
                now - _checkedAt < TimeSpan.FromSeconds(15)) return _checked;
            _checked = null;
            var next = Verify(JsonFile.ReadBounded(stream, MaxBytes));
            _stamp = stamp;
            _checkedAt = now;
            return _checked = next;
        }
    }

    static void CheckContinuity(SignedTeam? last, SignedTeam next)
    {
        if (last == null || ReferenceEquals(last, next)) return;
        var a = last.List;
        var b = next.List;
        if (a.Owner != b.Owner || !a.PublicKey.AsSpan().SequenceEqual(b.PublicKey))
            throw new InputException("Сменился владелец общего списка. Проверьте папку с администратором.");
        if (b.Revision < a.Revision || b.Revision == a.Revision &&
            !last.Signature.AsSpan().SequenceEqual(next.Signature))
            throw new InputException("Версия общего списка устарела или противоречит сохранённой.");
    }

    static byte[] PublicKey(ECDsa signing)
    {
        var q = signing.ExportParameters(false).Q;
        return [.. q.X!, .. q.Y!];
    }

    ECDsa Signer(byte[]? protectedKey)
    {
        var signer = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        try
        {
            if (protectedKey != null)
            {
                byte[] key = ProtectedData.Unprotect(protectedKey, _entropy, DataProtectionScope.CurrentUser);
                try
                {
                    signer.ImportPkcs8PrivateKey(key, out int used);
                    if (used != key.Length || signer.KeySize != 256) throw Invalid();
                }
                finally { CryptographicOperations.ZeroMemory(key); }
            }
            return signer;
        }
        catch { signer.Dispose(); throw; }
    }

    // Called after path confirmation, before committing any changed settings. Even
    // if a publisher appears afterwards, the first write still uses CreateNew.
    internal void ValidatePublisher()
    {
        if (_p.Team != TeamMode.Publish) throw Invalid();
        var state = Load();
        var current = Read(DateTimeOffset.UtcNow);
        if (current != null) CheckContinuity(state.Last, current);
        var owner = current ?? state.Last;
        if (owner == null) return;
        if (owner.List.Owner != _p.Installation || state.ProtectedKey == null) throw OtherOwner();
        using var signer = Signer(state.ProtectedKey);
        if (!owner.List.PublicKey.AsSpan().SequenceEqual(PublicKey(signer))) throw OtherOwner();
    }

    // Reading the private cache is independent of the network. A checkpoint may
    // restore an earlier start time only after the current login was reverified.
    internal AccountList Cached(AccountList local)
    {
        if (_p.Team != TeamMode.Auto) return local;
        _store ??= Load();
        if (_store.Last == null) return local;
        return _copy ??= Materialize(_store.Last.List, _store.Bindings, local);
    }

    // One writer only. A second installation cannot replace a list even if it
    // selects "Publish" at exactly the same time as the first.
    SignedTeam Publish(LocalCopy state, SignedTeam? current, AccountList local)
    {
        if ((current ?? state.Last) is { } known &&
            (state.ProtectedKey == null || known.List.Owner != _p.Installation)) throw OtherOwner();
        if (!ReferenceEquals(_publishedSource, local))
        {
            _publicRows = local.Check().Accounts.Where(a => MailCatalog.IsMailKey(a.Key))
                .Select(a => new TeamRow(a.Key, a.Name, a.Enabled)).ToList();
            _publishedSource = local;
        }
        if (current != null && state.Last != null && current.List.Revision == state.Last.List.Revision &&
            state.Last.List.Owner == _p.Installation && current.List.Accounts.SequenceEqual(_publicRows!))
            return current;
        using var signer = Signer(state.ProtectedKey);
        var pub = PublicKey(signer);
        if ((current ?? state.Last) is { } previousOwner &&
            !previousOwner.List.PublicKey.AsSpan().SequenceEqual(pub)) throw OtherOwner();
        if (current != null && current.List.Accounts.SequenceEqual(_publicRows!)) return current;
        if (state.ProtectedKey == null)
        {
            // Reserve local ownership first. A crash before publication can then retry
            // without losing the key for a successfully created shared file.
            if (state.Last != null) throw OtherOwner();
            byte[] key = signer.ExportPkcs8PrivateKey();
            try { state = state with { ProtectedKey = ProtectedData.Protect(key, _entropy, DataProtectionScope.CurrentUser) }; }
            finally { CryptographicOperations.ZeroMemory(key); }
            Save(state, create: true);
        }
        var previous = current?.List.Revision ?? state.Last?.List.Revision ?? 0;
        var list = new TeamList(1, _p.Installation, checked(previous + 1), pub, _publicRows!);
        var packet = new SignedTeam(list, signer.SignData(JsonFile.Encode(list), HashAlgorithmName.SHA256));
        var bytes = JsonFile.Encode(packet);
        Verify(bytes);
        var file = Paths.Destination(_p, _remote, _network);
        JsonFile.WriteBytes(file, bytes, _network, replace: current != null);
        _checked = null;
        return packet;
    }

    static AccountList Materialize(TeamList list, List<Binding> bindings, AccountList local)
    {
        var localIds = local.Accounts.Where(a => a.D5Id.Length > 0 && MailCatalog.IsMailKey(a.Key))
            .ToDictionary(a => a.Key, a => a.D5Id, StringComparer.Ordinal);
        foreach (var binding in bindings)
        {
            if (localIds.TryGetValue(binding.Key, out string? id) && id != binding.Id)
                throw new InputException("Локальная привязка отличается от сохранённой. Проверьте D5 ID.");
            localIds[binding.Key] = binding.Id;
        }
        return new AccountList(1, list.Accounts.Select(a =>
            new Account(a.Key, a.Name, localIds.GetValueOrDefault(a.Key, ""), a.Enabled)).ToList()).Check();
    }

    void Accept(SignedTeam next, AccountList local)
    {
        var state = _store!;
        if (state.Last != null && state.Last.List.Revision == next.List.Revision) return;
        var keys = next.List.Accounts.Select(a => a.Key).ToHashSet(StringComparer.Ordinal);
        var retained = state.Bindings.Where(b => keys.Contains(b.Key)).ToList();
        var copy = Materialize(next.List, retained, local);
        Save(state with { Last = next, Bindings = retained }, create: state.Last == null && state.ProtectedKey == null);
        _copy = copy;
    }

    internal void Remember(AccountList recognized)
    {
        if (_p.Team != TeamMode.Auto || _store?.Last == null || _copy == null) throw Invalid();
        if (ReferenceEquals(_copy, recognized)) return;
        if (_copy.Accounts.Count != recognized.Accounts.Count) throw Invalid();
        for (int i = 0; i < _copy.Accounts.Count; i++)
        {
            var old = _copy.Accounts[i];
            var next = recognized.Accounts[i];
            if (old != next && (old.D5Id != "" || !Names.Id(next.D5Id) || old with { D5Id = next.D5Id } != next))
                throw Invalid();
        }
        var ids = recognized.Check().Accounts.Where(a => a.D5Id != "").Select(a => new Binding(a.Key, a.D5Id)).ToList();
        Save(_store with { Bindings = ids });
        _copy = recognized;
    }

    internal TeamView Refresh(AccountList local, DateTimeOffset now, bool allowPublish = true)
    {
        bool publish = _p.Team == TeamMode.Publish;
        try
        {
            _store ??= Load();
            if (!publish) _ = Cached(local);
            var next = Read(now);
            if (next != null) CheckContinuity(_store.Last, next);
            if (publish)
            {
                if (!allowPublish) throw new InputException("Публикация приостановлена. Проверьте локальный список.");
                next = Publish(_store, next, local);
            }
            if (next != null) Accept(next, local);
            else if (_store.Last != null) throw new InputException("Общий список не найден.");
            return !publish && _copy != null ? new(_copy, true) : new(local, false);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InputException or
            CryptographicException or JsonException or ArgumentException or OverflowException)
        {
            _checked = null;
            string message = ex is InputException ? ex.Message : publish
                ? "Не удалось обновить общий список." : "Общий список недоступен или повреждён.";
            bool cached = !publish && _copy != null;
            return new(cached ? _copy! : local, cached,
                message + (cached ? " Показана последняя проверенная копия." : ""));
        }
    }
}
