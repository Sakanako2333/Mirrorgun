using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace RonMods.Dialogs.Common;

public sealed partial class PromptViewModel : ObservableObject
{
    private readonly Func<string, string?> _validate;
    private bool _showErrors;

    public PromptViewModel(string title, string label, string initial, string confirmText, Func<string, string?> validate)
    {
        Title = title;
        Label = label;
        ConfirmText = confirmText;
        _validate = validate;
        _text = initial;
        Error = Check(initial);
    }

    public string Title { get; }
    public string Label { get; }
    public string ConfirmText { get; }

    [ObservableProperty]
    private string _text;

    /// <summary>What is wrong with the current text; null when it can be confirmed.</summary>
    public string? Error { get; private set; }

    /// <summary>
    /// The message under the field. Hidden until the user has typed or tried to confirm, so that a dialog which opens
    /// with an empty field does not start with a complaint.
    /// </summary>
    public string? VisibleError => _showErrors ? Error : null;

    public bool HasVisibleError => VisibleError is not null;

    /// <summary>Leading and trailing spaces are never part of the answer.</summary>
    public string Value => (Text ?? string.Empty).Trim();

    public event Action<string?>? CloseRequested;

    [RelayCommand(CanExecute = nameof(CanConfirm))]
    private void Confirm() => CloseRequested?.Invoke(Value);

    [RelayCommand]
    private void Cancel() => CloseRequested?.Invoke(null);

    private bool CanConfirm() => Error is null;

    /// <summary>Enter confirms a valid text; with an invalid one it only brings up the reason.</summary>
    public void PressEnter()
    {
        if (CanConfirm())
        {
            Confirm();
            return;
        }
        _showErrors = true;
        RaiseErrorChanged();
    }

    partial void OnTextChanged(string value)
    {
        _showErrors = true;
        Error = Check(value);
        RaiseErrorChanged();
        ConfirmCommand.NotifyCanExecuteChanged();
    }

    private string? Check(string? text)
    {
        var error = _validate((text ?? string.Empty).Trim());
        return string.IsNullOrWhiteSpace(error) ? null : error;
    }

    private void RaiseErrorChanged()
    {
        OnPropertyChanged(nameof(Error));
        OnPropertyChanged(nameof(VisibleError));
        OnPropertyChanged(nameof(HasVisibleError));
    }
}
