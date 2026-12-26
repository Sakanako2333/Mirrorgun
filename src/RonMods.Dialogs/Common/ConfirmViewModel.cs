using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace RonMods.Dialogs.Common;

public sealed partial class ConfirmViewModel(string title, string message, string confirmText, bool destructive) : ObservableObject
{
    public string Title { get; } = title;
    public string Message { get; } = message;
    public string ConfirmText { get; } = confirmText;

    /// <summary>The action cannot be taken back, so the default button is "取消".</summary>
    public bool Destructive { get; } = destructive;

    public event Action<bool>? CloseRequested;

    [RelayCommand]
    private void Confirm() => CloseRequested?.Invoke(true);

    [RelayCommand]
    private void Cancel() => CloseRequested?.Invoke(false);

    /// <summary>Enter presses the default button: the confirming one only when that is harmless.</summary>
    public void PressEnter()
    {
        if (Destructive) Cancel();
        else Confirm();
    }
}
