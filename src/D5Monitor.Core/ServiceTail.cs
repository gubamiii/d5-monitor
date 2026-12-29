using System.Buffers;
using System.Globalization;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using Microsoft.Win32.SafeHandles;

namespace D5Monitor.Core;

public sealed record ServiceFile(string Path, int Pid, DateTimeOffset Created)
{
    static readonly Regex Name = new(@"\Aservice_(\d{8}-\d{6})\.(\d+)\.log\z",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    public static ServiceFile? Parse(string path)
    {
        var m = Name.Match(System.IO.Path.GetFileName(path));
        if (!m.Success || !int.TryParse(m.Groups[2].Value, out var pid) || pid < 1 ||
            !DateTime.TryParseExact(m.Groups[1].Value, "yyyyMMdd-HHmmss", CultureInfo.InvariantCulture,
                DateTimeStyles.None, out DateTime time) || TimeZoneInfo.Local.IsInvalidTime(time) ||
            TimeZoneInfo.Local.IsAmbiguousTime(time)) return null;
        return new(path, pid, new DateTimeOffset(time, TimeZoneInfo.Local.GetUtcOffset(time)).ToUniversalTime());
    }
    public bool Matches(ProcessInfo process, DateTimeOffset now) => !process.Launcher && process.Pid == Pid &&
        Created >= process.Started.AddSeconds(-2) && Created <= now.AddSeconds(2);
}

// Byte offsets are advanced only for bytes delivered by this reader. A split UTF-8 character or a
// partial verification is kept in RAM only. The active file is closed before the next poll.
internal sealed class ServiceTail : IDisposable
{
    const int MaxLine = 2 * 1024 * 1024;
    internal const int PollBudget = 16 * 1024 * 1024;
    readonly ProcessInfo _process;
    readonly VerifyParser _parser;
    ArrayBufferWriter<byte> _partial = new();
    long _offset;
    bool _discard;
    string _identity = "";
    string _fingerprint = "";
    long _writeTime;
    DateTimeOffset _now;
    DateTimeOffset? _since;
    bool _observed;
    string? _id;
    string? _mailKey;
    bool _mailConflict;
    public bool ChangedAccount { get; private set; }
    public bool Decision { get; private set; }
    public bool CaughtUp { get; private set; }
    public long BytesParsed { get; private set; }

    public ServiceTail(ProcessInfo process)
    {
        _process = process;
        _parser = new(process.Pid, process.Started);
        _parser.Response = (id, when) =>
        {
            if (Decision && _id != id) ChangedAccount = true;
            Decision = true;
            var mail = id == null ? null : _parser.ConfirmedMailKey;
            if (id != null && id == _id)
            {
                if (mail != null && _mailKey != null && mail != _mailKey) _mailConflict = true;
                _mailKey ??= mail;
                return;
            }
            _mailKey = mail;
            _mailConflict = false;
            _id = id;
            _since = id != null ? (when ?? _now) : null;
            _observed = !when.HasValue;
        };
    }
    static string Fingerprint(SafeFileHandle handle, long offset)
    {
        if (offset <= 0) return "";
        int n = (int)Math.Min(offset, 128);
        Span<byte> data = stackalloc byte[n * 2];
        if (RandomAccess.Read(handle, data[..n], 0) != n ||
            RandomAccess.Read(handle, data[n..], offset - n) != n) throw new IOException();
        var result = Convert.ToHexString(SHA256.HashData(data));
        data.Clear();
        return result;
    }
    void ClearPartial()
    {
        _partial.Clear();
        if (_partial.Capacity > 65536) _partial = new();
    }
    void Split(ReadOnlySpan<byte> chunk)
    {
        while (!chunk.IsEmpty)
        {
            int end = chunk.IndexOf((byte)'\n');
            var part = end >= 0 ? chunk[..end] : chunk;
            if (!_discard && _partial.WrittenCount + part.Length > MaxLine)
            {
                _discard = true;
                ClearPartial();
                _parser.Oversize();
            }
            if (!_discard)
            {
                if (end >= 0 && _partial.WrittenCount == 0) _parser.Accept(part, _now);
                else
                {
                    _partial.Write(part);
                    if (end >= 0) { _parser.Accept(_partial.WrittenSpan, _now); ClearPartial(); }
                }
            }
            if (end < 0) break;
            _discard = false;
            chunk = chunk[(end + 1)..];
        }
    }
    // Returning false means a different file or a truncate/rewrite. Caller opens a fresh parser.
    public bool Poll(FileStream stream, DateTimeOffset now, int budget)
    {
        _now = now;
        ChangedAccount = false;
        var info = CheckedFiles.Inspect(stream.SafeFileHandle);
        string id = info.Identity;
        long write = info.LastWrite;
        long length = stream.Length;
        if (_identity.Length > 0 && (_identity != id || _offset > length ||
            (_offset > 0 && (length != _offset || write != _writeTime) &&
             (length == _offset || Fingerprint(stream.SafeFileHandle, _offset) != _fingerprint)))) return false;
        _identity = id;
        _writeTime = write;
        CaughtUp = false;
        if (length == _offset) { CaughtUp = true; return true; }
        if (budget <= 0) return true;
        long stop = Math.Min(length, _offset + budget);
        byte[] buffer = ArrayPool<byte>.Shared.Rent(65536);
        try
        {
            while (_offset < stop)
            {
                int bytes = RandomAccess.Read(stream.SafeFileHandle, buffer.AsSpan(0, (int)Math.Min(stop - _offset, buffer.Length)), _offset);
                if (bytes == 0) throw new IOException();
                Split(buffer.AsSpan(0, bytes));
                _offset += bytes;
                BytesParsed += bytes;
            }
            _fingerprint = Fingerprint(stream.SafeFileHandle, _offset);
            CaughtUp = _offset == length && stream.Length == length;
            return true;
        }
        finally { ArrayPool<byte>.Shared.Return(buffer, clearArray: true); }
    }
    public JournalPosition Position(string path)
    {
        bool pending = _parser.Pending || _parser.Verifying || _partial.WrittenCount != 0 || _discard || !CaughtUp;
        bool safe = _parser.VerifiedPid && !pending;
        return new(path, _identity, _offset, _process.Pid, _process.Started, _parser.Installer,
            safe ? _id : null, safe ? _since : null, _observed, _parser.Successes, _parser.Failures,
            _parser.Attempts, _parser.Messages, _parser.MailSeen, _parser.Confirmations,
            _parser.VerifiedPid, pending, _fingerprint, safe && _parser.SignedOut, _parser.Exits)
        { MailKey = safe ? _mailKey : null, MailConflict = safe && _mailConflict };
    }
    public void Dispose() => _partial.Clear();
}
