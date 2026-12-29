using System.Windows.Automation;

namespace D5Monitor;

internal sealed class MailImportWindow : ThemedWindow
{
    readonly AccountList _current;
    readonly IReadOnlyList<Detection> _live;
    readonly TextBox _input = Id(new TextBox(), "MailInput");
    readonly TextBlock _error = Id(Txt("", 14, "Amber"), "ImportError");
    internal AccountList? Result { get; private set; }

    internal MailImportWindow(Window owner, AccountList current, IReadOnlyList<Detection> live)
        : base("Добавить по почте", 530, 420)
    {
        Owner = owner;
        _current = current;
        _live = live;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        MinWidth = Math.Min(460, Width);
        MinHeight = Math.Min(380, Height);
        _input.AcceptsReturn = true;
        _input.AcceptsTab = false;
        _input.AllowDrop = false;
        _input.IsUndoEnabled = false;
        _input.TextWrapping = TextWrapping.NoWrap;
        _input.HorizontalScrollBarVisibility = ScrollBarVisibility.Auto;
        _input.VerticalContentAlignment = VerticalAlignment.Top;
        _input.VerticalScrollBarVisibility = ScrollBarVisibility.Auto;
        _input.MaxLength = MailCatalog.MaxInput;
        _input.TextChanged += (_, _) => _error.Text = "";
        AutomationProperties.SetName(_input, "Адреса почты");
        AutomationProperties.SetLiveSetting(_error, AutomationLiveSetting.Polite);
        DataObject.AddPastingHandler(_input, OnPaste);
        var add = Id(Btn("Добавить", Add, "Primary"), "AddAddresses");
        var buttons = Row(Btn("Отмена", Close, "Quiet"), add);
        buttons.HorizontalAlignment = HorizontalAlignment.Right;
        Content = new Border
        {
            Padding = new(23, 18, 23, 20),
            Child = Layout(Stack(Txt("Адреса почты", 21, "Ink", true),
                    Under(Hint("По одному в строке. Можно вставить столбец без паролей."), 6)),
                Under(_input, 14), Stack(Under(_error, 8), Under(buttons, 9)))
        };
        Loaded += (_, _) => _input.Focus();
        Closed += (_, _) => _input.Clear();
        _input.PreviewKeyDown += (_, e) =>
        {
            if (e.Key != Key.Enter || Keyboard.Modifiers != ModifierKeys.Control) return;
            e.Handled = true;
            Add();
        };
    }

    void OnPaste(object sender, DataObjectPastingEventArgs e)
    {
        // Only accept plain text from a deliberate paste. Validate all rows before
        // text enters the editor. Do not retain, echo or select just the first column.
        try
        {
            if (e.IsDragDrop || !e.SourceDataObject.GetDataPresent(DataFormats.UnicodeText, false)
                || e.SourceDataObject.GetData(DataFormats.UnicodeText, false) is not string text)
                throw new InputException("Скопируйте один столбец адресов как текст.");
            if (_input.Text.Length - _input.SelectionLength + text.Length > MailCatalog.MaxInput)
                throw new InputException("Слишком большой список. Добавляйте до 1000 адресов за раз.");
            MailCatalog.ValidatePaste(text);
            e.DataObject = new DataObject(DataFormats.UnicodeText, text);
            e.FormatToApply = DataFormats.UnicodeText;
        }
        catch (Exception ex)
        {
            e.CancelCommand();
            _error.Text = ex is InputException ? ex.Message : "Не удалось вставить текст. Скопируйте адреса ещё раз.";
        }
    }

    void Add()
    {
        try
        {
            var plan = MailCatalog.Prepare(_current, _input.Text, _live);
            if (plan.Added == 0 && plan.Reconciled.Count == 0)
            {
                _error.Text = "Все адреса уже есть в списке.";
                _input.SelectAll();
                _input.Focus();
                return;
            }
            if (plan.Reconciled.Count > 0)
            {
                var names = string.Join(", ", plan.Reconciled.Take(3).Select(n => $"«{n}»"));
                if (plan.Reconciled.Count > 3) names += $" и ещё {plan.Reconciled.Count - 3}";
                if (!Confirm(this, "Связать с существующей записью?",
                    $"D5 подтвердил совпадение по ID для {names}.\n\n" +
                    "Название и ID сохранятся. Код для команды будет создан по почте.", "Связать")) return;
            }
            Result = plan.Result;
            DialogResult = true;
        }
        catch (InputException ex) { _error.Text = ex.Message; _input.Focus(); }
    }
}
