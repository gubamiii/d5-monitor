namespace D5Monitor.Core;

public sealed class Exchange
{
    readonly Profile _p;
    readonly ShareGrant? _network;
    readonly string _dir;
    readonly NodeId _me;
    Pulse? _sent;
    public Exchange(Profile p, int session, ShareGrant? approved)
    {
        if (p.Mode != Mode.Shared) throw new InputException("Обмен выключен.");
        _p = p;
        _network = approved;
        _dir = Paths.Destination(p, p.Dir(Place.Exchange), approved);
        _me = new(p.Installation, session);
    }

    public bool Publish(Pulse pulse)
    {
        pulse.Check(_me);
        if (_sent != null)
        {
            bool same = pulse.State == _sent.State && pulse.Employee == _sent.Employee &&
                pulse.PC == _sent.PC && _sent.Active.SequenceEqual(pulse.Active);
            if (pulse.Updated < _sent.Updated || !same && pulse.Updated == _sent.Updated)
                throw new InputException("Проверьте системное время. Предыдущее сообщение обмена новее.");
            if (same && pulse.Updated - _sent.Updated < TimeSpan.FromSeconds(_p.EverySeconds)) return false;
        }
        var path = Paths.Destination(_p, Path.Combine(_dir, _me.FileName), _network);
        JsonFile.Write(path, pulse, _network);
        _sent = pulse;
        return true;
    }

    public void ReadPeers(Fleet fleet, DateTimeOffset now)
    {
        int count = 0;
        var directory = Paths.Guard(_dir, _network);
        foreach (var path in Directory.EnumerateFiles(directory, "*.json", SearchOption.TopDirectoryOnly))
        {
            if (string.Equals(Path.GetFileName(path), TeamCatalog.FileName, StringComparison.OrdinalIgnoreCase)) continue;
            if (++count > Fleet.MaxNodes) throw new InputException("Слишком много файлов обмена.");
            if (NodeId.Parse(Path.GetFileName(path)) is not NodeId node || node == _me) continue;
            try
            {
                // The only permitted child name is generated here, never read from JSON.
                var child = Path.Combine(directory, node.FileName);
                var pulse = JsonFile.Read<Pulse>(child, 65536, _network);
                if (pulse.Node != node) throw new InputException("ID отправителя не совпадает с именем файла.");
                fleet.Receive(pulse, now);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or
                System.Text.Json.JsonException or InputException or ArgumentException or OverflowException)
            {
                fleet.Fail(node, "Статус недоступен или повреждён");
            }
        }
    }
}
