using RonMods.Contracts;

namespace RonMods.Paks;

/// <summary>
/// A script folder (Mods/&lt;name&gt;) belongs to one mod as a whole. Planner and conflict detector must agree on which
/// files that covers, so both ask here. Mods/shared is not one: libraries of several mods live side by side in it.
/// </summary>
internal static class ScriptFolder
{
    /// <summary>The folder the file is in, relative to the game folder; null when the file stands for itself.</summary>
    public static InstallTarget? Of(FileKind kind, InstallTarget target)
    {
        if (kind != FileKind.Ue4ssMod || Ue4ssPaths.PathInModFolder(target) is not { } inside) return null;
        return InstallTarget.Create(target.Root, target.RelativePath[..^(inside.Length + 1)]);
    }
}
