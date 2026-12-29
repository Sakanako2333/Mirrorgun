using System.Collections.Concurrent;
using RonMods.Contracts;

namespace RonMods.Manager;

/// <summary>
/// Everything that is dropped in goes into the library, also what the game cannot use. Whether something of it can go into the game is
/// asked here, when the mod is applied.
/// </summary>
public sealed partial class ModManager
{
    private readonly ConcurrentDictionary<(Guid, DateTimeOffset, bool), string> _whyNothing = new();

    /// <summary>For a mod that never goes into the game as it is; null for all others.</summary>
    private ModBlock? NeverInstalled(ModPackage mod)
    {
        if (!mod.InstallFiles.Any() && VoiceGroups.Waiting(mod).Any())
            return new(BlockReason.NothingToInstall, Tr("里面的语音还没选属于哪个角色，所以没有东西装进游戏。可以在详情的“配置”里选。"));
        if (!HasNothingToInstall(mod)) return null;
        if (mod.PlacesFilesOfTheGame) return new(BlockReason.NothingToInstall, Tr("里面能装的文件和游戏自己的程序打包在一起，现在选的是不装它们，所以没有东西装进游戏。想装它们，可以在详情里改。"));
        return new(BlockReason.NothingToInstall, WhyNothing(mod));
    }

    /// <summary>
    /// Not one that could be installed if its files were there: an older version left out the scripts, or the records were lost and every
    /// file is an unknown one. About those is told elsewhere.
    /// </summary>
    private static bool HasNothingToInstall(ModPackage mod) =>
        mod.Files.Count > 0 && !mod.Files.Any(f => f.InLibrary && f.Target is not null && (f.Selected || !f.LooksOriginal)) && mod.Ue4ss is null && !mod.WaitsForPlace && !LostRecord(mod);

    /// <summary>Put together from the folder alone: what the files are is no longer known.</summary>
    private static bool LostRecord(ModPackage mod) => mod.Files.Count > 0 && mod.Files.All(f => f is { Kind: FileKind.Unknown, Target: null, Selected: true });

    /// <summary>The words of the import window. They are worked out again, because the language may be another one now.</summary>
    private string WhyNothing(ModPackage mod) => _whyNothing.GetOrAdd((mod.Id, mod.ImportedAt, Language.IsEnglish), _ =>
    {
        try
        {
            var files = mod.Files.Where(f => !f.Generated).ToList();
            var analysis = analyzer.Analyze(new PackageListing(mod.Source.OriginalFileName ?? mod.Name, [.. files.Select(f => new PackageEntry(f.LibraryPath, f.Size))], []));
            if (analysis.Issues.FirstOrDefault(i => i.Code == IssueCode.NothingInstallable) is { } why) return why.Message;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            // The general sentence will do.
        }
        return Tr("这个 Mod 里没有本程序能安装的文件，所以没有东西装进游戏。");
    });
}
