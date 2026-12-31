using RonMods.Contracts;

namespace RonMods.App.ViewModels;

/// <summary>A pak nobody could look into: "no conflict" says nothing about it.</summary>
/// <param name="Mod">Null when it was put into the game by hand.</param>
internal sealed record UnreadPak(ModPackage? Mod, string File, string Reason)
{
    public static IReadOnlyList<UnreadPak> In(ManagerState state) => [.. state.Conflicts.Unreadable.Select(pak =>
    {
        var path = pak.FilePath.Replace('\\', '/');
        var mods = state.LibraryRoot.Replace('\\', '/').TrimEnd('/') + "/mods/";
        var folder = path.StartsWith(mods, StringComparison.OrdinalIgnoreCase) ? path[mods.Length..].Split('/')[0] : null;
        return new UnreadPak(folder is null ? null : state.Mods.FirstOrDefault(m => m.Mod.FolderName.Equals(folder, StringComparison.OrdinalIgnoreCase))?.Mod, Texts.FileName(path), pak.Error ?? string.Empty);
    })];

    /// <summary>For the list of all of them.</summary>
    public string Line => Trf($"{File}（{Mod?.Name ?? Tr("不是本工具安装的")}）：{Reason}");
}
