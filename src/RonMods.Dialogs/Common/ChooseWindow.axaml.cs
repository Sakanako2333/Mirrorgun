using Avalonia.Controls;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using RonMods.Dialogs.Shell;

namespace RonMods.Dialogs.Common;

/// <summary>Two ways to go on, and the way back.</summary>
public sealed partial class ChooseWindow : DialogWindow
{
    private readonly ChooseViewModel? _model;

    public ChooseWindow() => InitializeComponent();

    public ChooseWindow(ChooseViewModel model) : this()
    {
        _model = model;
        DataContext = model;
        model.CloseRequested += result => Close(result);
    }

    protected override Control? InitialFocus => FirstButton;

    protected override void OnEnter() => _model?.ChooseCommand.Execute(!SecondButton.IsFocused);

    protected override void OnEscape() => Close(null);
}

public sealed partial class ChooseViewModel(string title, string message, string first, string second) : ObservableObject
{
    public string Title { get; } = title;
    public string Message { get; } = message;
    public string First { get; } = first;
    public string Second { get; } = second;

    /// <summary>True = the first, false = the second, null = cancelled.</summary>
    public event Action<bool?>? CloseRequested;

    [RelayCommand]
    private void Choose(bool first) => CloseRequested?.Invoke(first);

    [RelayCommand]
    private void Cancel() => CloseRequested?.Invoke(null);
}
