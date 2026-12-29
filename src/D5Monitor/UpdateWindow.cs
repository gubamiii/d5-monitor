using System.Net;
using System.Net.Http;
using System.Threading;
using System.Windows.Automation;

namespace D5Monitor;

internal sealed class UpdateWindow : ThemedWindow
{
    readonly Func<CancellationToken, Task<UpdateRelease>> _check;
    readonly Func<UpdateRelease, IProgress<int>, CancellationToken, Task> _install;
    readonly TextBlock _title = Id(Txt("Проверяем обновления…", 20, "Ink", true), "UpdateTitle");
    readonly TextBlock _detail = Id(Hint(""), "UpdateDetail");
    readonly ProgressBar _bar = new()
    {
        Minimum = 0, Maximum = 100, Height = 4, Background = ColorOf("Edge"),
        Foreground = ColorOf("Mint"), BorderThickness = new(0), Focusable = false
    };
    readonly Button _primary = Id(Btn("", null, "Primary"), "UpdateAction");
    readonly Button _cancel = Id(Btn("Отмена", null, "Quiet"), "UpdateCancel");
    CancellationTokenSource? _active;
    UpdateRelease? _offer;
    bool _closing;

    internal UpdateWindow(Func<CancellationToken, Task<UpdateRelease>> check,
        Func<UpdateRelease, IProgress<int>, CancellationToken, Task> install)
        : base("Обновления", 486, 232)
    {
        _check = check;
        _install = install;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ResizeMode = ResizeMode.NoResize;
        ShowInTaskbar = false;
        AutomationProperties.SetLiveSetting(_title, AutomationLiveSetting.Polite);
        AutomationProperties.SetName(_bar, "Загрузка обновления");
        var buttons = Row(_cancel, _primary);
        buttons.HorizontalAlignment = HorizontalAlignment.Right;
        Content = new Border
        {
            Padding = new(23, 19, 23, 18),
            Child = Layout(new Border(), Scroll(Stack(_title, Under(_detail, 7), Under(_bar, 18))), Under(buttons, 8))
        };
        _cancel.Click += (_, _) => Close();
        _primary.Click += async (_, _) => await RunAsync(_offer);
        Loaded += async (_, _) => await RunAsync(null);
        Closing += (_, e) =>
        {
            if (_active == null) return;
            e.Cancel = true;
            _closing = true;
            _cancel.IsEnabled = false;
            _title.Text = "Отменяем…";
            _active.Cancel();
        };
    }

    void Display(string title, string detail, string? action = null, bool busy = false, bool warning = false)
    {
        _title.Text = title;
        _title.Foreground = ColorOf(warning ? "Amber" : "Ink");
        _detail.Text = detail;
        _bar.Visibility = busy ? Visibility.Visible : Visibility.Collapsed;
        _bar.IsIndeterminate = busy;
        _cancel.Content = busy || _offer != null ? "Отмена" : "Закрыть";
        _primary.Visibility = action == null ? Visibility.Collapsed : Visibility.Visible;
        _primary.Content = action;
        _primary.IsEnabled = !busy;
        if (!busy) (action == null ? _cancel : _primary).Focus();
    }

    async Task RunAsync(UpdateRelease? offer)
    {
        if (_active != null || _closing) return;
        using var request = new CancellationTokenSource();
        _active = request;
        var token = request.Token;
        bool restart = false;
        try
        {
            if (offer == null)
            {
                Display("Проверяем обновления…", $"D5 Monitor {UpdateRelease.Installed}  ·  GitHub", busy: true);
                var latest = await _check(token);
                token.ThrowIfCancellationRequested();
                if (latest.Version <= UpdateRelease.Installed)
                {
                    Display("Обновлений нет", $"Установлена версия {UpdateRelease.Installed}");
                    return;
                }
                _offer = latest;
                Display($"Доступна версия {latest.Version}",
                    $"Сейчас {UpdateRelease.Installed}  ·  Загрузка {(latest.Size / 1048576d).ToString("0.#", System.Globalization.CultureInfo.GetCultureInfo("ru-RU"))} МБ",
                    "Установить и перезапустить");
                return;
            }
            Display($"Загружаем версию {offer.Version}", "0 %", busy: true);
            _bar.IsIndeterminate = false;
            _bar.Value = 0;
            var progress = new Progress<int>(value =>
            {
                if (_active != request || token.IsCancellationRequested) return;
                _bar.Value = value;
                _detail.Text = $"{value} %";
                if (value == 100)
                    Display("Проверяем файлы…", "После проверки D5 Monitor перезапустится.", busy: true);
            });
            await _install(offer, progress, token);
            restart = true;
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception ex)
        {
            _offer = null;
            Display(offer == null ? "Не удалось проверить обновления" : "Обновление не установлено",
                Describe(ex), "Повторить", warning: true);
        }
        finally
        {
            _active = null;
            if (restart) DialogResult = true;
            else if (_closing) Close();
        }
    }

    internal static string Describe(Exception error) => error switch
    {
        HttpRequestException { StatusCode: HttpStatusCode.NotFound } => "Файл выпуска недоступен на GitHub. Повторите позже.",
        HttpRequestException => "Проверьте доступ к GitHub и повторите попытку.",
        OperationCanceledException or TimeoutException => "Время ожидания истекло. Проверьте подключение и повторите попытку.",
        InvalidDataException or System.Security.Cryptography.CryptographicException =>
            "Файл повреждён или подпись неверна. Установка остановлена.",
        InputException => error.Message,
        UnauthorizedAccessException => "Нет прав на запись. Распакуйте приложение в свою локальную папку.",
        IOException => "Проверьте свободное место и доступ к папке программы.",
        _ => "Попробуйте ещё раз позже."
    };
}
