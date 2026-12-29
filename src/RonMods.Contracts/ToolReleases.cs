using System.Globalization;
using System.Text.RegularExpressions;

namespace RonMods.Contracts;

/// <summary>The newest official release of UE4SS or ronbank, as GitHub names it now.</summary>
/// <param name="Name">What players call the tool.</param>
/// <param name="Version">From the tag of the release, without the "v".</param>
/// <param name="Sha256">Of the file, as GitHub publishes it; lower case.</param>
/// <param name="IsKnown">
/// Somebody looked at exactly this file. Otherwise it was never tried with this program: the player is asked before it is fetched
/// (<see cref="Question"/>), and handing it to a download means that they agreed.
/// </param>
public sealed record ToolRelease(string Name, string Version, string FileName, string Url, string Sha256, long Size, bool IsKnown)
{
    public string Question() => Trf($"GitHub 上最新的 {Name} 是 {Version}，管理器还没有试过这个版本，不能保证好用。\n下载后会用 GitHub 公布的校验值核对文件。要下载吗？");
}

/// <summary>Version numbers of UE4SS and ronbank.</summary>
public static partial class ToolVersions
{
    /// <summary>
    /// Whether getting the newest release makes sense for somebody who has <paramref name="own"/>. Goes by the version this program knows and asks
    /// nobody. True for a version that says nothing: it may be anything.
    /// </summary>
    public static bool MayBeOlder(string? own, string known) => Number(own) is not { } mine || Number(known) is not { } other || mine < other;

    /// <summary>"4.1" and "4.1.0" are the same; what follows the numbers does not count.</summary>
    private static Version? Number(string? version)
    {
        if (version is null || Numbers().Match(version.Trim()) is not { Success: true } match) return null;
        var parts = match.Groups[1].Value.Split('.').Select(p => int.TryParse(p, NumberStyles.None, CultureInfo.InvariantCulture, out var n) ? n : -1).ToList();
        if (parts.Contains(-1)) return null;
        while (parts.Count < 4) parts.Add(0);
        return new Version(parts[0], parts[1], parts[2], parts[3]);
    }

    [GeneratedRegex(@"^[vV]?(\d+(?:\.\d+){0,3})(?![\d.])")]
    private static partial Regex Numbers();
}
