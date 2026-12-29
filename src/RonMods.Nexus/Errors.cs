using System.Globalization;
using RonMods.Contracts;

namespace RonMods.Nexus;

internal static class Errors
{
    public static NexusException Offline(Exception? inner = null) => new(NexusError.Offline, Tr("连不上 Nexus。请检查网络或代理，然后重试。"), inner);
    public static NexusException Timeout() => new(NexusError.Offline, Tr("Nexus 太久没有回应。请检查网络或代理，稍后重试。"));
    public static NexusException Refused() => new(NexusError.Server, Tr("Nexus 拒绝了这次查询。请稍后重试；如果一直这样，请直接在网页上查看。"));
    public static NexusException ModMissing() => new(NexusError.NotFound, Tr("Nexus 上找不到这个 Mod，可能已被隐藏或删除。"));
    public static NexusException Server() => new(NexusError.Server, Tr("Nexus 的服务器出了问题。请稍后重试。"));
    public static NexusException AddressGone() => new(NexusError.Server, Tr("Nexus 的查询接口有变动，暂时查不到信息。请直接在网页上查看，或更新本程序。"));
    public static NexusException BadAnswer() => new(NexusError.Server, Tr("看不懂 Nexus 返回的内容，可能是网络被拦截或 Nexus 有改动。请稍后重试。"));

    public static NexusException LoginNeeded() => new(NexusError.LoginNeeded, Tr("还没有登录 Nexus，或者登录已经失效。请先登录，再到网页上点一次“Mod Manager Download”。"));
    public static NexusException WrongAccount() => new(NexusError.WrongAccount, Tr("这个下载链接属于另一个 Nexus 账号。请让浏览器和本程序登录同一个账号，再到网页上点一次“Mod Manager Download”。"));
    public static NexusException LinkExpired() => new(NexusError.LinkExpired, Tr("这个下载链接已经过期。请到网页上再点一次“Mod Manager Download”。"));
    public static NexusException PremiumOnly() => new(NexusError.PremiumOnly, Tr("只有 Nexus 的 Premium 会员能直接下载。请到网页上点“Mod Manager Download”。"));
    public static NexusException FileMissing() => new(NexusError.NotFound, Tr("Nexus 上找不到这个文件，可能已被作者删除。请到网页上看看有没有别的版本。"));
    public static NexusException DownloadFailed(string why, Exception? inner = null) => new(NexusError.Offline, Trf($"{why}，没有下载成功，什么都没有改动。请到网页上再点一次“Mod Manager Download”，或者用浏览器下载后拖进来。"), inner);
    public static NexusException NoSpace(string file, long needed) => new(NexusError.NotSaved, Trf($"空间不够，没有下载“{file}”。至少需要 {needed / 1048576.0:0.#} MB，请先在存放临时文件的磁盘上腾出地方。"));
    public static NexusException NotSaved(string file, Exception inner) => new(NexusError.NotSaved, Trf($"没能保存“{file}”：{inner.Message}"), inner);

    public static NexusException RateLimited(TimeSpan wait)
    {
        var minutes = Math.Max(1, (int)Math.Ceiling(wait.TotalMinutes));
        return new(NexusError.RateLimited, Trf(CultureInfo.InvariantCulture, $"对 Nexus 的查询太频繁，已被暂时限制。请过 {minutes} 分钟再试。"));
    }
}
