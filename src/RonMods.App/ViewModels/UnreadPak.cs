using RonMods.Contracts;

namespace RonMods.App.ViewModels;

/// <summary>A pak nobody could look into: "no conflict" says nothing about it.</summary>
/// <param name="Mod">Null when it was put into the game by hand.</param>
internal sealed record UnreadPak(ModPackage? Mod, string File, string Reason)
{
    public static IReadOnlyList<UnreadPak> In(ManagerState state) => [.. state.Conflicts.Unreadable.Select(pak =>
        new UnreadPak(ModOf(state, pak), Texts.FileName(pak.FilePath.Replace('\\', '/')), pak.Error ?? string.Empty))];

    private static ModPackage? ModOf(ManagerState state, PakInfo pak)
    {
        var path = pak.FilePath.Replace('\\', '/');
        var mods = state.LibraryRoot.Replace('\\', '/').TrimEnd('/') + "/mods/";
        if (!path.StartsWith(mods, StringComparison.OrdinalIgnoreCase)) return null;
        var folder = path[mods.Length..].Split('/')[0];
        return state.Mods.FirstOrDefault(m => m.Mod.FolderName.Equals(folder, StringComparison.OrdinalIgnoreCase))?.Mod;
    }

    /// <summary>What there is to say in the details of one mod: about the paks nobody could look into, and about those that do not name all of their files.</summary>
    public static IReadOnlyList<string> About(ManagerState state, Guid mod)
    {
        var lines = In(state).Where(p => p.Mod?.Id == mod).Select(p => Trf($"{p.File}：{p.Reason}")).ToList();
        var partly = state.Conflicts.PartlyKnown.Select(p => (Pak: p, Of: ModOf(state, p))).ToList();
        var mine = partly.Where(p => p.Of?.Id == mod).Select(p => Texts.FileName(p.Pak.FilePath)).ToList();
        // One line for all of them: it is the same for each.
        if (mine.Count > 0)
            lines.Add(Trf($"有 {Texts.Count(mine.Count)} 个 pak 没有保存全部文件名（{Texts.Names(mine)}）。和其他 Mod 都比过了，只有和同样没保存的（{Texts.Names([.. partly.Where(p => p.Of?.Id != mod).Select(p => p.Of?.Name ?? Texts.FileName(p.Pak.FilePath)).Distinct()])}）之间，可能还有没查出来的。"));
        return lines;
    }

    /// <summary>For the list of all of them.</summary>
    public string Line => Trf($"{File}（{Mod?.Name ?? Tr("不是本工具安装的")}）：{Reason}");
}
