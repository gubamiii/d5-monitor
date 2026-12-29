namespace D5Monitor.Core;

public enum Scenario { Start, LoginA, SwitchB, Conflict, Close, Disconnect, Reconnect, Unknown, Reset }

public sealed class Simulation
{
    public static readonly (Guid Id, string Name, string Pc)[] Members =
        new[] { "Анна", "Михаил", "София", "Илья" }.Select((string name, int i) =>
            (new Guid($"eee00000-0000-4000-b000-00000000000{i + 1}"), name, $"Студия 0{i + 1}")).ToArray();
    public static AccountList Catalog => new(1, Enumerable.Range(1, 5)
        .Select(n => new Account($"render-{n:00}", $"D5 — {n:00}", $"90000{n:00}")).ToList());

    readonly Fleet _fleet = new();
    readonly Presence?[] _active = new Presence?[4];
    int _offline = -1;
    bool _unknown;
    public string Description { get; private set; } = "";
    public Simulation(DateTimeOffset now) => Apply(Scenario.Start, now);

    public void Apply(Scenario scenario, DateTimeOffset now)
    {
        void Use(int index, int number, int minutes = 0)
        {
            var key = $"render-{number:00}";
            if (_active[index]?.Key != key) _active[index] = new(key, now.AddMinutes(-minutes), false);
        }
        _unknown = false;
        _offline = -1;
        switch (scenario)
        {
            case Scenario.LoginA:
                Use(0, 1); _active[1] = null;
                Description = "Анна вошла в D5 — 01.";
                break;
            case Scenario.SwitchB:
                Use(0, 2); _active[1] = null;
                Description = "Анна сменила аккаунт на D5 — 02 без закрытия редактора.";
                break;
            case Scenario.Conflict:
                Use(0, 2); Use(1, 2);
                Description = "Анна и Михаил используют D5 — 02 на разных ПК.";
                break;
            case Scenario.Close:
                _active[0] = _active[1] = null;
                Description = "Анна и Михаил закрыли редактор. Другие ПК продолжают работу.";
                break;
            case Scenario.Disconnect:
                Use(2, 3, 23);
                Update(now);
                _offline = 2;
                Description = "ПК Софии недоступен. Последняя занятость сохранена.";
                break;
            case Scenario.Reconnect:
                Description = "Все четыре ПК снова передают данные.";
                break;
            case Scenario.Unknown:
                _active[0] = null; _unknown = true;
                Description = "У Анны запущен D5, но подтверждения входа нет.";
                break;
            default:
                Array.Clear(_active);
                Use(2, 3, 23); Use(3, 5, 12);
                Description = "Четыре вымышленных сотрудника. Выберите событие для проверки.";
                break;
        }
    }
    public Fleet Update(DateTimeOffset now)
    {
        _fleet.Begin();
        for (int i = 0; i < Members.Length; i++)
        {
            if (i == _offline) continue;
            var m = Members[i];
            var active = _active[i];
            _fleet.Receive(new(1, m.Id, 1, m.Name, m.Pc, now,
                i == 0 && _unknown ? Observation.Unknown : active == null ? Observation.Idle : Observation.Active,
                active == null ? [] : [active]), now);
        }
        return _fleet;
    }
}
