using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Media;

namespace RonMods.Dialogs.Shell;

/// <summary>What stands between two "**" is red and bold: the few words nobody may read over. A screen reader gets the plain text.</summary>
public sealed class AlarmText : TextBlock
{
    public static readonly StyledProperty<string?> MarkedProperty = AvaloniaProperty.Register<AlarmText, string?>(nameof(Marked));

    public string? Marked { get => GetValue(MarkedProperty); set => SetValue(MarkedProperty, value); }

    protected override Type StyleKeyOverride => typeof(TextBlock);

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property != MarkedProperty) return;
        Inlines ??= [];
        Inlines.Clear();
        foreach (var (index, part) in (Marked ?? string.Empty).Split("**").Index())
        {
            if (part.Length == 0) continue;
            var run = new Run(part);
            if (index % 2 == 1)
            {
                run.FontWeight = FontWeight.Bold;
                run[!TextElement.ForegroundProperty] = this.GetResourceObservable("DangerBrush").ToBinding();
            }
            Inlines.Add(run);
        }
        Avalonia.Automation.AutomationProperties.SetName(this, (Marked ?? string.Empty).Replace("**", string.Empty, StringComparison.Ordinal));
    }
}
