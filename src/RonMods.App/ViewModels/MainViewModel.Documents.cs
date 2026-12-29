using CommunityToolkit.Mvvm.Input;

namespace RonMods.App.ViewModels;

public sealed partial class MainViewModel
{
    /// <summary>For a document that the window does not show, or not all of it.</summary>
    [RelayCommand]
    private async Task OpenDocumentAsync()
    {
        if (Detail is not { SelectedDocument: { } document } detail) return;
        try
        {
            if (await _manager.FindDocumentAsync(detail.ModId, document.Path) is not { } file)
                await _shell.ShowErrorAsync(Tr("没能打开说明"), Trf($"在 mod 库里找不到“{document.Path}”，它可能已经被移走，或者变成了指向别处的链接。"));
            else if (!await _shell.OpenTextAsync(file))
                await _shell.ShowErrorAsync(Tr("没能打开说明"), Trf($"没能用记事本打开。文件在这里：{file}"));
        }
        catch (Exception ex)
        {
            await _shell.ShowErrorAsync(Tr("没能打开说明"), Describe(ex));
        }
    }
}
