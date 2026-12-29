using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace RonMods.Dialogs.Common;

/// <summary>One way to go on.</summary>
public sealed partial class ConfirmChoice(string text, string note, Action? changed = null) : ObservableObject
{
    public string Text { get; } = text;
    public string Note { get; } = note;
    [ObservableProperty] private bool _isPicked;
    partial void OnIsPickedChanged(bool value) => changed?.Invoke();
}

public sealed partial class ConfirmViewModel(string title, string message, string confirmText, bool destructive) : ObservableObject
{
    public string Title { get; } = title;
    public string Message { get; } = message;
    public string ConfirmText { get; } = confirmText;

    /// <summary>The action cannot be taken back, so the default button is "取消".</summary>
    public bool Destructive { get; } = destructive;

    /// <summary>Something that can be done along with it. Empty = there is no box.</summary>
    public string Option { get; init; } = string.Empty;
    public string OptionNote { get; init; } = string.Empty;
    public bool HasOption => Option.Length > 0;
    [ObservableProperty] private bool _isOptionTicked;

    /// <summary>One of them has to be picked first.</summary>
    public IReadOnlyList<ConfirmChoice> Choices { get; private set; } = [];
    public bool HasChoices => Choices.Count > 0;

    /// <summary>Any number of them can be ticked.</summary>
    public IReadOnlyList<ConfirmChoice> Items { get; init; } = [];
    public bool HasItems => Items.Count > 0;

    public ConfirmViewModel With(IEnumerable<(string Text, string Note)> choices)
    {
        Choices = [.. choices.Select(c => new ConfirmChoice(c.Text, c.Note, ConfirmCommand.NotifyCanExecuteChanged))];
        return this;
    }

    private bool CanConfirm => !HasChoices || Choices.Any(c => c.IsPicked);

    public event Action<bool>? CloseRequested;

    [RelayCommand(CanExecute = nameof(CanConfirm))]
    private void Confirm() => CloseRequested?.Invoke(true);

    [RelayCommand]
    private void Cancel() => CloseRequested?.Invoke(false);

    /// <summary>Enter presses the default button: the confirming one only when that is harmless.</summary>
    public void PressEnter()
    {
        if (Destructive) Cancel();
        else if (CanConfirm) Confirm();
    }
}
