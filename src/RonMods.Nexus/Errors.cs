using System.Globalization;
using RonMods.Contracts;

namespace RonMods.Nexus;

internal static class Errors
{
    public static NexusException Offline(Exception? inner = null) => new(NexusError.Offline, Tr("连不上 Nexus。请检查网络或代理，然后重试。"), inner);
    public static NexusException Timeout() => new(NexusError.Offline, Tr("Nexus 太久没有回应。请检查网络或代理，稍后重试。"));
    public static NexusException Refused() => new(NexusError.Server, Tr("Nexus 拒绝了这次查询。请稍后重试；如果一直这样，请直接在网页上查看。"));
    public static NexusException ModMissing() => new(NexusError.NotFound, Tr("Nexus 上找不到这个 mod，可能已被隐藏或删除。"));
    public static NexusException Server() => new(NexusError.Server, Tr("Nexus 的服务器出了问题。请稍后重试。"));
    public static NexusException AddressGone() => new(NexusError.Server, Tr("Nexus 的查询接口有变动，暂时查不到信息。请直接在网页上查看，或更新本程序。"));
    public static NexusException BadAnswer() => new(NexusError.Server, Tr("看不懂 Nexus 返回的内容，可能是网络被拦截或 Nexus 有改动。请稍后重试。"));

    public static NexusException RateLimited(TimeSpan wait)
    {
        var minutes = Math.Max(1, (int)Math.Ceiling(wait.TotalMinutes));
        return new(NexusError.RateLimited, Trf(CultureInfo.InvariantCulture, $"对 Nexus 的查询太频繁，已被暂时限制。请过 {minutes} 分钟再试。"));
    }
}
