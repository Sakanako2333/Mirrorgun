using RonMods.Contracts;

namespace RonMods.App.ViewModels;

// "Mod Manager Download": the browser hands over a link at any moment. One download at a time, each ends in the import window.
public sealed partial class MainViewModel
{
    /// <summary>Another program receives the links now; told once.</summary>
    public bool NexusLinksWereTaken { get; init; }

    /// <summary>Whether "Mod Manager Download" comes here right now. Null in ordinary builds.</summary>
    public Func<bool>? TakesNexusLinks { get; init; }

    private readonly Queue<string> _links = new();
    private bool _takingLinks;

    /// <summary>Waits for whatever is going on. The same link again is a second click.</summary>
    public async Task OpenLinkAsync(string link)
    {
        if (_disposed || _links.Contains(link)) return;
        _links.Enqueue(link);
        if (_takingLinks) return;
        _takingLinks = true;
        try
        {
            while (_links.TryPeek(out var next))
            {
                while (_exclusive && _exclusiveDone is { } running) await running.Task;
                if (_disposed) return;
                try { await ExclusiveAsync(() => DownloadAsync(next)); }
                finally { _links.Dequeue(); }
            }
        }
        finally { _takingLinks = false; }
    }

    private async Task DownloadAsync(string text)
    {
        if (!HasGame)
        {
            await _shell.ShowErrorAsync(Tr("现在还不能下载"), ShowUnreachable
                ? Tr("现在读不到游戏文件夹。能读到以后，请到网页上再点一次“Mod Manager Download”。")
                : Tr("先选择游戏文件夹，再到网页上点一次“Mod Manager Download”。"));
            return;
        }
        if (_manager.ParseDownloadLink(text) is not { } link)
        {
            await _shell.ShowErrorAsync(Tr("没有下载"), Tr("这个链接不是 Ready or Not 的单个 mod 文件，也没有找到能打开它的其他程序。什么都没有改动。"));
            return;
        }
        string? path = null;
        if (!await RunBusyAsync(Tr("正在向 Nexus 询问下载地址…"), Tr("没有下载成功"), cancellable: true,
            async (progress, ct) => path = await _manager.DownloadFromNexusAsync(link, progress, ct)) || path is null) return;
        if (await ImportCoreAsync([path])) _manager.DiscardDownload(path);
        else ResultText = Append(ResultText, Trf($"下载的文件还在 {path}，想导入时把它拖进来。放一周没有用到会自动删除。"));
    }
}
