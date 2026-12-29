using System.Runtime.InteropServices;

namespace D5Monitor;

internal sealed class DiagnosticsWindow : ThemedWindow
{
    readonly TextBlock _result = Txt("", 16, "Ink", true);
    readonly TextBlock _processes = Txt("", 14);
    readonly TextBlock _counts = Txt("", 14, "Muted");
    readonly TextBlock _detail = Txt("", 14, "Muted");
    readonly TextBlock _change = Txt("", 14, "Mint");
    readonly TextBlock _message = Txt("", 14, "Amber");
    readonly Loaded _data;
    readonly Action _refresh;
    readonly TextBlock _baselineLabel = Hint("Снимите точку перед входом или выходом в D5.");
    Frame? _frame;
    Frame? _baseline;
    public DiagnosticsWindow(Window owner, Loaded data, Frame? frame, Action refresh) : base("Диагностика", 766, 596)
    {
        Owner = owner; _data = data; _refresh = refresh;
        var header = Stack(Txt("Проверить определение аккаунта", 20, "Ink", true),
            Under(Hint($"Windows, сборка {Environment.OSVersion.Version.Build}   /   {RuntimeInformation.OSArchitecture}   /   {RuntimeInformation.FrameworkDescription}"), 5));
        var body = Stack(Under(Card(Stack(_result, Under(_processes, 8), Under(_counts, 8), Under(_message, 6))), 16));
        var capture = Btn("Снять точку", () =>
        {
            _baseline = _frame;
            if (_baseline == null) return;
            _baselineLabel.Text = $"Точка сравнения в {Names.Time(_baseline.Timestamp)}.";
            _change.Text = "Ожидание следующей проверки…";
        });
        capture.IsEnabled = !data.Profile.Demo;
        body.Children.Add(Under(Pair(Txt("Сравнение до и после", 16, "Ink", true), Row(capture,
            Btn("Проверить сейчас", refresh, "Primary"))), 18));
        body.Children.Add(Under(_baselineLabel, 6));
        body.Children.Add(Under(_change));
        body.Children.Add(Under(Hint("После выхода без записи в журнале статус может остаться прежним.")));
        var details = Stack(_detail, Under(Hint("Профиль")), CopyText(data.File),
            Under(Hint("ID установки")), CopyText(data.Profile.Installation.ToString()));
        details.Visibility = Visibility.Collapsed;
        var expand = Btn("Технические сведения");
        expand.HorizontalAlignment = HorizontalAlignment.Left;
        expand.Click += (_, _) =>
        {
            bool open = details.Visibility == Visibility.Visible;
            details.Visibility = open ? Visibility.Collapsed : Visibility.Visible;
            expand.Content = open ? "Технические сведения" : "Скрыть подробности";
        };
        body.Children.Add(Under(expand, 14));
        body.Children.Add(Under(details));
        var foot = Pair(Hint("Обезличенный отчёт"), Row(
            Btn("Сохранить как…", async () => await Export()), Btn("Закрыть", Close, "Primary")));
        Content = new Border { Padding = new(22), Child = Layout(header, Scroll(body), Under(foot, 16)) };
        if (frame != null) Update(frame);
        else _result.Text = "Ожидаем первую проверку…";
    }

    static int Editors(Inspection i) => i.Processes.Count(p => !p.Launcher);
    static int Launchers(Inspection i) => i.Processes.Count(p => p.Launcher);
    static string Recognition(Inspection i) => i.Failed ? "Источник недоступен" :
        Editors(i) == 0 ? "D5 Render закрыт" :
        i.SignedOut ? "Выполнен выход из аккаунта" :
        i.Detected.Count == 0 ? "D5 запущен, аккаунт не определён" :
        i.Uncertain ? "Подтверждена часть сессий" : "Аккаунт подтверждён";
    public void Update(Frame frame)
    {
        _frame = frame;
        if (_data.Profile.Demo)
        {
            _result.Text = "Демо   /   реальные журналы не читаются";
            _counts.Text = frame.DemoMessage;
            _processes.Text = frame.Board.Coverage;
            return;
        }
        var info = frame.Inspection;
        _result.Text = Recognition(info);
        _result.Foreground = ColorOf(info.Failed || info.Uncertain ? "Amber" : "Mint");
        var launchers = info.Processes.Where(x => x.Launcher).ToList();
        var versions = info.Files.Select(x => x.Version).Where(x => x != "").Distinct().ToList();
        string render = versions.Count == 0 ? "" : "D5 Render " + string.Join(", ", versions) + "\n";
        string launcher = launchers.Count == 0 ? "Launcher не запущен" :
            $"Launcher {launchers[0].Version} " + (launchers.Any(x => x.HasWindow) ? "открыт" : "в фоне")
            + $" с {Names.Time(launchers.Min(x => x.Started))}";
        _processes.Text = render + launcher;
        _counts.Text = info.Files.Count == 0 ? "" :
            $"Успешных проверок — {info.Files.Sum(x => x.Successes)} из {info.Files.Sum(x => x.Messages)}. " +
            $"Выходов — {info.Files.Sum(x => x.Exits)}.";
        var lines = info.Processes.Where(x => !x.Launcher)
            .Select(x => $"{x.Name}   PID {x.Pid}   с {Names.Time(x.Started)}   файл {x.Version}").ToList();
        lines.Add($"Фоновых процессов Launcher — {launchers.Count(x => !x.HasWindow)}");
        lines.Add($"Журналов текущих PID — {info.Candidates}, проверено по PID — {info.Files.Count(x => x.PidChecked)}");
        lines.Add($"Попыток — {info.Files.Sum(x => x.Attempts)}, признаков LoginDiag — {info.Files.Sum(x => x.Confirmations)}");
        lines.Add($"Подтверждённых ID — {info.Detected.DistinctBy(x => x.Id).Count()}, без привязки — {frame.Unbound.Count}");
        _detail.Text = string.Join("\n", lines);
        _message.Text = string.Join("\n", new[] { info.Note, frame.Error }.Where(s => s != "").Distinct());
        if (_baseline == null) return;
        var before = _baseline.Inspection;
        int Added(Func<JournalPosition, int> n) => info.Files.Sum(x =>
        {
            var old = before.Files.FirstOrDefault(v => v.Identity == x.Identity && v.Started == x.Started);
            return Math.Max(0, n(x) - (old == null ? 0 : n(old)));
        });
        var a = before.Detected.Select(x => x.Id).ToHashSet();
        var b = info.Detected.Select(x => x.Id).ToHashSet();
        string change = a.SetEquals(b) ? "Состав ID прежний" : a.Count == 0 ? "Появился ID" :
            b.Count == 0 ? "Подтверждение исчезло" : "Состав ID изменился";
        _change.Text = $"Render {Editors(before)} → {Editors(info)}     /     Launcher {Launchers(before)} → {Launchers(info)}" +
            $"\nНовых ответов — {Added(x => x.Messages)}     /     Успешных — {Added(x => x.Successes)}     /     {change}";
    }

    internal static byte[] Report(Frame frame, Profile p)
    {
        var i = frame.Inspection;
        return JsonFile.Encode(new
        {
            format = 1, utc = frame.Timestamp, demo = p.Demo,
            systemBuild = Environment.OSVersion.Version.Build, runtime = Environment.Version.ToString(),
            renderCount = Editors(i), launcherCount = Launchers(i),
            versions = i.Files.Select(x => x.Version).Where(s => System.Text.RegularExpressions.Regex.IsMatch(s,
                @"\A[0-9.]{1,40}\z")).Distinct().ToArray(),
            matched = i.Files.Count(x => x.PidChecked), verified = i.Files.Sum(x => x.Successes),
            incomplete = i.Files.Sum(x => x.Failures), ambiguous = i.Uncertain, failed = i.Failed,
            distinctAccounts = i.Detected.DistinctBy(x => x.Id).Count(),
            expected = frame.Board.Expected, online = frame.Board.Connected
        });
    }
    async Task Export()
    {
        if (_frame == null) return;
        var p = _data.Profile;
        var snapshot = Report(_frame, p);
        string? file = Picker.Select(this, p, p.Dir(Place.Export), Pick.Save);
        if (file == null) return;
        try
        {
            await Task.Run(() => JsonFile.WriteBytes(Diagnostics.ReportFile(p, file), snapshot, replace: false));
            Alert(this, file, "Отчёт сохранён");
        }
        catch (Exception e) { Alert(this, file + "\n" + Paths.Error(e)); }
    }
}
