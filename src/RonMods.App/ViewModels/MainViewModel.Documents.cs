using CommunityToolkit.Mvvm.Input;

namespace RonMods.App.ViewModels;

public sealed partial class MainViewModel
{
    /// <summary>A link in what an author wrote. The words of a link can say anything, so the address is shown before the browser opens.</summary>
    [RelayCommand]
    private async Task OpenLinkAsync(Uri? page)
    {
        if (page is null || Reading.MarkdownText.PageOf(page.AbsoluteUri) is null) return;
        var address = Reading.MarkdownText.Shown(page);
        if (!await _shell.ConfirmAsync(Tr("打开链接"), Trf($"这个链接是 Mod 作者写的，会用浏览器打开：\n{address}"), Tr("打开"), destructive: false)) return;
        if (!await _shell.OpenLinkAsync(page)) await _shell.ShowErrorAsync(Tr("没能打开链接"), Trf($"没能打开浏览器。地址是：{address}"));
    }

    /// <summary>For a document that the window does not show, or not all of it.</summary>
    [RelayCommand]
    private async Task OpenDocumentAsync()
    {
        if (Detail is not { SelectedDocument: { } document } detail) return;
        try
        {
            if (await _manager.FindDocumentAsync(detail.ModId, document.Path) is not { } file)
                await _shell.ShowErrorAsync(Tr("没能打开说明"), Trf($"在 Mod 库里找不到“{document.Path}”，它可能已经被移走，或者变成了指向别处的链接。"));
            else if (!await _shell.OpenTextAsync(file))
                await _shell.ShowErrorAsync(Tr("没能打开说明"), Trf($"没能用记事本打开。文件在这里：{file}"));
        }
        catch (Exception ex)
        {
            await _shell.ShowErrorAsync(Tr("没能打开说明"), Describe(ex));
        }
    }
}
