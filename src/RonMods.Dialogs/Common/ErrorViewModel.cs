using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace RonMods.Dialogs.Common;

public sealed partial class ErrorViewModel(string title, string message, Func<string, Task> copyToClipboard) : ObservableObject
{
    public string Title { get; } = title;
    public string Message { get; } = message;

    /// <summary>Title and message together, so that a pasted report makes sense on its own.</summary>
    public string ClipboardText => string.IsNullOrWhiteSpace(Title) ? Message : $"{Title}{Environment.NewLine}{Message}";

    /// <summary>Feedback after pressing 复制; empty until then.</summary>
    [ObservableProperty]
    private string _copyNote = string.Empty;

    public event Action? CloseRequested;

    [RelayCommand]
    private async Task CopyAsync()
    {
        try
        {
            await copyToClipboard(ClipboardText);
            CopyNote = Tr("已复制到剪贴板。");
        }
        catch (Exception)
        {
            // The clipboard can be locked by another program; the text stays selectable as a way out.
            CopyNote = Tr("没能复制到剪贴板。可以用鼠标选中文字，再按 Ctrl+C。");
        }
    }

    [RelayCommand]
    private void Close() => CloseRequested?.Invoke();
}
