using System.Globalization;
using RonMods.Contracts;

namespace RonMods.App.ViewModels;

public enum UpdateMark { None, Available, Maybe }

/// <summary>What the detail panel says about a mod's Nexus page.</summary>
/// <param name="FileLine">Facts about the new file, may be empty.</param>
/// <param name="Prominent">Something for the player to do or know: shown at the top of the panel.</param>
public sealed record NexusInfo(bool IsLinked, bool HasUpdate, bool Prominent, bool CanOpen, string Headline, string FileLine, string Advice, string Footnote)
{
    private const int MaxForeignText = 80;

    public bool IsUnlinked => !IsLinked;
    public bool IsPlain => !Prominent;
    public bool HasFileLine => FileLine.Length > 0;
    public bool HasAdvice => Advice.Length > 0;
    public bool HasFootnote => Footnote.Length > 0;

    /// <summary>Only certain updates count as updates; a guess gets its own careful wording.</summary>
    public static UpdateMark MarkOf(ModPackage mod, UpdateInfo? info) => mod.Source.NexusModId is null ? UpdateMark.None : info?.Status switch
    {
        UpdateStatus.UpdateAvailable => UpdateMark.Available,
        UpdateStatus.MaybeNewer => UpdateMark.Maybe,
        _ => UpdateMark.None,
    };

    public static NexusInfo Of(ModPackage mod, UpdateInfo? info)
    {
        if (mod.Source.NexusModId is not { } number)
            return new(false, false, false, false, Tr("还没有关联 Nexus 页面，不能检查更新。"), string.Empty, string.Empty, string.Empty);

        if (info is { Status: UpdateStatus.NotLinked }) info = null;
        var footnote = Trf($"编号 {number.ToString(CultureInfo.InvariantCulture)}") + (info is null ? string.Empty : Trf($" · 上次检查 {Local(info.CheckedAt, "yyyy-MM-dd HH:mm")}"));
        var drop = Tr("下载好后，把压缩包拖进这个窗口就能更新。");
        return info?.Status switch
        {
            UpdateStatus.UpdateAvailable => new(true, true, true, true, UpdateHeadline(mod, info), FileFacts(info.Candidate), drop, footnote),
            UpdateStatus.MaybeNewer => new(true, false, true, true, Tr("可能有新版。"), string.Empty,
                Trf($"页面上有更新的文件，但分不清是不是用来替换你装的这个，请到页面上看一看。{drop}"), footnote),
            UpdateStatus.PageGone => new(true, false, true, false, Tr("Nexus 页面已经被隐藏或删除，查不到更新。"), string.Empty, Tr("已经装好的 mod 不受影响。"), footnote),
            UpdateStatus.UpToDate when info.Current is null => new(true, false, false, true, Tr("没认出你装的是哪个文件，没有发现更新的文件。"), string.Empty, string.Empty, footnote),
            UpdateStatus.UpToDate => new(true, false, false, true, Tr("已是最新。"), string.Empty, string.Empty, footnote),
            _ => new(true, false, false, true, Tr("还没检查过。"), string.Empty, string.Empty, footnote),
        };
    }

    private static string UpdateHeadline(ModPackage mod, UpdateInfo info)
    {
        var there = Clean(info.Candidate?.Version);
        var here = Clean(mod.Version ?? mod.Source.NexusVersion ?? info.Current?.Version);
        if (there.Length > 0 && here.Length == 0) return Trf($"有新版 {there}。");
        // An author may replace the file without raising the version; "1.2, you have 1.2" would only confuse.
        if (there.Length > 0 && !string.Equals(there, here, StringComparison.OrdinalIgnoreCase)) return Trf($"有新版 {there}，你装的是 {here}。");
        return Clean(info.Candidate?.Name) is { Length: > 0 } name ? Trf($"有更新的文件：{name}。") : Tr("有更新的文件。");
    }

    private static string FileFacts(NexusFile? file)
    {
        if (file is null) return string.Empty;
        var date = Trf($"{Local(file.UploadedAt, "yyyy-MM-dd")} 上传");
        return file.Size > 0 ? $"{date} · {Texts.Size(file.Size)}" : date;
    }

    private static string Local(DateTimeOffset time, string format) => time.ToLocalTime().ToString(format, CultureInfo.InvariantCulture);

    /// <summary>Text from Nexus is written by strangers: one line, and not endless.</summary>
    private static string Clean(string? text)
    {
        var line = string.Join(' ', (text ?? string.Empty).Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        return line.Length > MaxForeignText ? line[..MaxForeignText] + "…" : line;
    }
}
