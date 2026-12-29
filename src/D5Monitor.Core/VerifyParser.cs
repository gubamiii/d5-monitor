using System.Buffers;
using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace D5Monitor.Core;

// One parser per file AND launch. No project, team or library records are identity sources.
public sealed class VerifyParser(int pid, DateTimeOffset started)
{
    static readonly Regex Header = new(@"LoginFunction::OnVerifyResponse\]\s*OnVerifyResponse:\s*goo\.gle/debug[A-Za-z]{3,12}\s*$",
        RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100));
    static readonly Regex Return = new(@"LoginFunction::OnVerifyResponse\]\s*RETURN CODE:\s*0\s+return msg:\s*success\s*$",
        RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100));
    // D5 3.1.1 spells this "reponse". Match the entire event from its first marker.
    static readonly Regex EndMarker = new(@"\ALoginFunction::OnVerifyResponse\]\s*CMsgVerifyTokenResponse reponse end\s*:\s*goo\.gle/debug(?:str|only)\s*\z",
        RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100));
    static readonly Regex Pid = new(@"MiniDumper::MiniDumper\]\s*pid\s*:\s*([0-9]+)\b",
        RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100));
    static readonly Regex Version = new(@"\bInstallerVersion:\s*([0-9]+(?:\.[0-9]+){1,5})\b",
        RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100));
    static readonly Regex Mail = new(@"^\s*username:\s*""([^\s""@]+@[^\s""@]+)""\s*$",
        RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100));
    static readonly Regex Stamp = new(
        @"^\s*\[?[IWEF]?(?:(?<year>20[0-9]{2})[-/]?)?(?<md>[01]\d[-/]?[0-3]\d)[ T-](?<clock>\d\d:\d\d:\d\d)(?:[.,](?<fraction>\d{1,7}))?",
        RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100));
    static readonly JsonDocumentOptions DocOptions = new() { MaxDepth = 48, AllowDuplicateProperties = false };

    // A failed verification alone is ambiguous. For an explicit sign-out require the complete
    // sequence seen in 3.2: user action, logout handler, empty credentials, blank return and clear.
    static readonly Regex LogoutHandler = new(@"LoginFunction::[A-Za-z]*logout[A-Za-z]*\]\s*\[LoginDiag\]",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100));
    static readonly Regex BlankReturn = new(@"LoginFunction::OnVerifyResponse\]\s*RETURN CODE:\s*0\s+return msg:\s*$",
        RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100));
    int _exitPhase, _exitLines;
    DateTimeOffset _exitStarted;
    public bool Verifying { get; private set; }
    public bool SignedOut { get; private set; }
    public int Exits { get; private set; }

    string? _candidate;
    string? _mailKey;
    int _mailLine;
    bool _multipleAddresses;
    internal string? ConfirmedMailKey { get; private set; }
    bool _data, _mail, _badTime, _nonemptyData, _expectEnd;
    int _lines;
    DateTimeOffset? _when;
    public int Successes { get; private set; }
    public int Failures { get; private set; }
    public int Messages { get; private set; }
    public int Attempts { get; private set; }
    public int Confirmations { get; private set; }
    public bool MailSeen { get; private set; }
    public bool VerifiedPid { get; private set; }
    public bool WrongPid { get; private set; }
    public string Installer { get; private set; } = "";
    public bool Pending { get; private set; }
    public Action<string?, DateTimeOffset?>? Response { get; set; }

    static string? ExtractId(ReadOnlySpan<byte> payload)
    {
        // Unescape in a cleared buffer, without keeping the response in an immutable .NET string.
        var rented = ArrayPool<byte>.Shared.Rent(payload.Length);
        try
        {
            var reader = new Utf8JsonReader(payload);
            if (!reader.Read() || reader.TokenType != JsonTokenType.String) return null;
            int size = reader.CopyString(rented);
            if (reader.Read()) return null;
            using var doc = JsonDocument.Parse(rented.AsMemory(0, size), DocOptions);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object ||
                !root.TryGetProperty("code", out var code) || code.ValueKind != JsonValueKind.Number ||
                !code.TryGetInt32(out var n) || n != 0 ||
                !root.TryGetProperty("success", out var success) || success.ValueKind != JsonValueKind.True ||
                !root.TryGetProperty("data", out var data) || data.ValueKind != JsonValueKind.Object ||
                !data.TryGetProperty("userId", out var value)) return null;
            string? raw = value.ValueKind switch
            {
                JsonValueKind.Number => value.GetRawText(),
                JsonValueKind.String => value.GetString(),
                _ => null
            };
            return Names.Id(raw) ? raw : null;
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or ArgumentException) { return null; }
        finally { ArrayPool<byte>.Shared.Return(rented, clearArray: true); }
    }

    DateTimeOffset? ReadStamp(string line, DateTimeOffset now)
    {
        var m = Stamp.Match(line);
        if (!m.Success) return null;
        string year = m.Groups["year"].Success ? m.Groups["year"].Value : started.LocalDateTime.Year.ToString("0000", CultureInfo.InvariantCulture);
        var stamp = year + m.Groups["md"].Value.Replace("-", "").Replace("/", "") +
            m.Groups["clock"].Value + "." + m.Groups["fraction"].Value.PadRight(7, '0');
        if (!DateTime.TryParseExact(stamp, "yyyyMMddHH:mm:ss.fffffff", CultureInfo.InvariantCulture,
            DateTimeStyles.None, out var dt)) { _badTime = true; return null; }
        if (!m.Groups["year"].Success && started.LocalDateTime.Month == 12 && dt.Month == 1) dt = dt.AddYears(1);
        if (TimeZoneInfo.Local.IsInvalidTime(dt) || TimeZoneInfo.Local.IsAmbiguousTime(dt))
        { _badTime = true; return null; }
        var candidate = new DateTimeOffset(dt, TimeZoneInfo.Local.GetUtcOffset(dt)).ToUniversalTime();
        if (candidate < started.AddSeconds(-2) || candidate > now.AddSeconds(2)) { _badTime = true; return null; }
        return candidate > now ? now : candidate;
    }

    public void Oversize()
    {
        if (Pending || SignedOut || _exitPhase != 0 || Verifying) Reject();
    }
    void Finish()
    {
        Pending = Verifying = _expectEnd = false;
        _candidate = null; _when = null; _mail = _data = _badTime = _nonemptyData = false;
        _mailKey = ConfirmedMailKey = null;
        _mailLine = 0;
        _multipleAddresses = false;
        _lines = 0;
    }
    void Reject(int nextPhase = 0)
    {
        _exitPhase = nextPhase;
        SignedOut = false;
        if (Pending) Failures++;
        Response?.Invoke(null, null);
        Finish();
    }

    // An echoed response inside another record is not a D5 event. Accept bare events and
    // GLOG-like prefixes, without tying the parser to a particular source line number.
    static bool IsEvent(ReadOnlySpan<byte> line, ReadOnlySpan<byte> marker)
    {
        int position = line.IndexOf(marker);
        if (position < 0) return false;
        var prefix = line[..position];
        if (prefix.IndexOfAny((byte)'"', (byte)'{', (byte)'=') >= 0 ||
            prefix.IndexOf("TeamLock"u8) >= 0 || prefix.IndexOf("TransferTo"u8) >= 0 ||
            prefix.IndexOf("CMessageLoginInfo"u8) >= 0) return false;
        return position == 0 || prefix[^1] is (byte)' ' or (byte)'\t' or (byte)'[' or (byte)']';
    }

    public void Accept(ReadOnlySpan<byte> bytes, DateTimeOffset now)
    {
        if (WrongPid) return;
        if (_exitPhase != 0 && (++_exitLines > 100 || now < _exitStarted || now - _exitStarted > TimeSpan.FromMinutes(2)))
            _exitPhase = 0;
        while (bytes.Length > 0 && (bytes[0] is (byte)' ' or (byte)'\t')) bytes = bytes[1..];
        if (bytes.EndsWith("\r"u8)) bytes = bytes[..^1];
        if (bytes.StartsWith(Encoding.UTF8.Preamble)) bytes = bytes[3..];
        if (Pending && ++_lines > 32) Reject();
        if (bytes.StartsWith("reponsedata:"u8))
        {
            if (Pending)
            {
                if (_data) { Reject(); return; }
                if (_mailLine != _lines - 1) _mailKey = null;
                var payload = bytes["reponsedata:"u8.Length..].Trim((byte)' ');
                _nonemptyData = !payload.IsEmpty && !payload.SequenceEqual("\"\""u8);
                _candidate = ExtractId(payload);
                _data = true;
            }
            return;
        }
        // Other large records may include unrelated project contents. Do not materialize them as text.
        if (bytes.Length > 8192) { Oversize(); return; }
        if (bytes.IsEmpty) return;
        if (IsEvent(bytes, "MiniDumper::MiniDumper]"u8))
        {
            string pidLine = Encoding.UTF8.GetString(bytes);
            var m = Pid.Match(pidLine);
            if (m.Success)
            {
                if (VerifiedPid) Reject();
                _ = ReadStamp(pidLine, now);
                WrongPid = _badTime || !int.TryParse(m.Groups[1].Value, out int value) || value != pid;
                VerifiedPid = !WrongPid;
                if (WrongPid) Reject();
            }
            return;
        }
        if (bytes.IndexOf("InstallerVersion:"u8) >= 0)
        {
            var m = Version.Match(Encoding.UTF8.GetString(bytes));
            if (m.Success && m.Groups[1].Length <= 40) Installer = m.Groups[1].Value;
            return;
        }
        if (!VerifiedPid) return;
        if (bytes.IndexOf("verify token usrname:"u8) >= 0)
        {
            SignedOut = false;
            _exitPhase = 0;
            Attempts++;
            if (Pending) Reject();
            _expectEnd = false;
            Verifying = true;
            return;
        }
        if (bytes.IndexOf("[LoginDiag]"u8) >= 0)
        {
            if (IsEvent(bytes, "LoginFunction::"u8))
            {
                var marker = Encoding.UTF8.GetString(bytes);
                if (LogoutHandler.IsMatch(marker))
                {
                    if (marker.Contains("click", StringComparison.OrdinalIgnoreCase))
                    {
                        _exitPhase = 1;
                        _exitStarted = now;
                        _exitLines = 0;
                    }
                    else if (_exitPhase == 1 && marker.Contains("LoginFunction::Logout]", StringComparison.OrdinalIgnoreCase)
                        && marker.Contains("begin", StringComparison.OrdinalIgnoreCase) && marker.Contains("clear", StringComparison.OrdinalIgnoreCase))
                    {
                        Reject(2);
                    }
                    return;
                }
            }
            if (_exitPhase == 2 && bytes.IndexOf("VerifyToken local invalid"u8) >= 0 &&
                bytes.IndexOf("tokenEmpty=1"u8) >= 0)
            {
                Reject(3);
                return;
            }
            bool cleared = bytes.IndexOf("VerifyToken clears token because accountType is invalid"u8) >= 0;
            if (_exitPhase == 4 && cleared)
            {
                Reject();
                SignedOut = true;
                Exits++;
                return;
            }
            if (cleared ||
                bytes.IndexOf("VerifyToken local invalid"u8) >= 0 || bytes.IndexOf("responseEmpty=1"u8) >= 0 ||
                bytes.IndexOf("tokenEmpty=1"u8) >= 0)
            {
                Reject();
                return;
            }
            if (bytes.IndexOf("d5VerifyToken send response to view."u8) >= 0 ||
                bytes.IndexOf("responseEmpty=0"u8) >= 0 || bytes.IndexOf("tokenStatus=0"u8) >= 0)
            {
                Confirmations++;
                if (SignedOut) Reject();
            }
        }
        if (bytes.IndexOf("LoginFunction::OnVerifyResponse]"u8) >= 0)
        {
            if (!IsEvent(bytes, "LoginFunction::OnVerifyResponse]"u8)) { Reject(); return; }
            string line = Encoding.UTF8.GetString(bytes);
            // Some builds log a separate footer after RETURN CODE. It carries no
            // identity and can only close one already completed response.
            if (_expectEnd && EndMarker.IsMatch(line.AsSpan(line.IndexOf("LoginFunction::OnVerifyResponse]", StringComparison.Ordinal))))
            {
                _expectEnd = false;
                return;
            }
            if (Header.IsMatch(line))
            {
                if (Pending) Reject();
                _expectEnd = false;
                if (_exitPhase != 3) _exitPhase = 0;
                SignedOut = false;
                Pending = true; Messages++;
                _when = ReadStamp(line, now);
                return;
            }
            if (bytes.IndexOf("RETURN CODE:"u8) >= 0)
            {
                if (!Pending) { Reject(); return; }
                var completion = ReadStamp(line, now);
                if (completion != null && _when != null &&
                    (completion < _when.Value.AddSeconds(-1) || completion > _when.Value.AddMinutes(2))) _badTime = true;
                if (Return.IsMatch(line) && _data && _candidate != null && !_badTime)
                {
                    _exitPhase = 0;
                    Successes++; MailSeen |= _mail;
                    // This value exists only during the callback for the same successful response.
                    ConfirmedMailKey = _multipleAddresses ? null : _mailKey;
                    Response?.Invoke(_candidate, _when ?? completion);
                    Finish();
                    _expectEnd = true;
                }
                else
                {
                    Reject(_exitPhase == 3 && !_nonemptyData && !_badTime && BlankReturn.IsMatch(line) ? 4 : 0);
                    _expectEnd = _exitPhase == 4;
                }
                return;
            }
            // An unrecognized response may be a new session in a newer log format.
            Reject();
            return;
        }
        if (!Pending) return;
        if (bytes.StartsWith("username:"u8))
        {
            // Only a single username immediately before reponsedata can accompany a
            // verified userId. Never use an attempt, project author or nested username.
            if (_data || _mailLine != 0) _multipleAddresses = true;
            _mailLine = _lines;
            var match = Mail.Match(Encoding.UTF8.GetString(bytes));
            _mail = match.Success && match.Groups[1].Length <= 320;
            _mailKey = _mail && !_multipleAddresses ? MailCatalog.Key(match.Groups[1].Value, out _) : null;
            return;
        }
        if (bytes.StartsWith("uuid:"u8)) return;
        // A new log entry or another protobuf response cannot finish the open verification.
        if (bytes.IndexOf("] "u8) >= 0 || bytes.IndexOf("TransferTo"u8) >= 0 || bytes.StartsWith("list {"u8) ||
            bytes.IndexOf("TeamLock"u8) >= 0 || bytes.IndexOf("CMessageLoginInfo"u8) >= 0) Reject();
    }
}
