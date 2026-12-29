using System.ComponentModel;

namespace D5Monitor;

// One cheap model per row. WPF only creates cell controls for rows near the viewport.
internal sealed class RowSlot(TableRow row) : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;
    public TableRow Value { get; private set; } = row;

    public void Update(TableRow next)
    {
        if (Value == next) return;
        Value = next;
        PropertyChanged?.Invoke(this, new(nameof(Value)));
    }
}

internal sealed class StatusCells : Decorator
{
    public static readonly DependencyProperty ValueProperty = DependencyProperty.Register(
        nameof(Value), typeof(TableRow), typeof(StatusCells),
        new PropertyMetadata(null, static (target, e) =>
            ((StatusCells)target).Show((TableRow?)e.OldValue, (TableRow?)e.NewValue)));
    public TableRow? Value
    {
        get => (TableRow?)GetValue(ValueProperty);
        set => SetValue(ValueProperty, value);
    }
    void Show(TableRow? old, TableRow? next)
    {
        if (next != null && old != null && Child is Border { Child: Grid grid } &&
            (old with { Updated = next.Updated }) == next)
        {
            // A heartbeat normally changes just the last cell.
            var time = (TextBlock)grid.Children[5];
            time.Text = next.Updated;
            time.Foreground = ColorOf(next.Updated == "—" ? "Dash" : "Muted");
            return;
        }
        Child = next == null ? null : MainWindow.DataRow(next);
    }
}
