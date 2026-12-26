using System.Globalization;
using RonMods.Contracts;

namespace RonMods.Paks;

/// <summary>
/// Where managed paks live: ~mods/&lt;4 digits&gt;-&lt;mod folder&gt;/&lt;file or sub path&gt;. The fixed-width number is the only
/// part that differs between two mods before the first '-', so it alone decides how their folders sort.
/// </summary>
internal static class ManagedPakLayout
{
    public const int Digits = 4;
    public const int FirstSlot = 1;
    public const int LastSlot = 9999;

    private const string Root = GameFolders.ManagedPaks + "/";

    public static string Folder(int slot, string modFolder) =>
        string.Create(CultureInfo.InvariantCulture, $"{slot:D4}-{modFolder}");

    public static string PathFor(int slot, string modFolder, string rest) => Root + Folder(slot, modFolder) + "/" + rest;

    /// <summary>The part of a planned pak target that comes after ~mods/, or null when it is not below ~mods.</summary>
    public static string? RestOfTarget(InstallTarget target)
    {
        if (target.Root != TargetRoot.Game) return null;
        var path = target.RelativePath;
        return path.Length > Root.Length && path.StartsWith(Root, StringComparison.OrdinalIgnoreCase) ? path[Root.Length..] : null;
    }

    /// <summary>The same path with another slot number, or null when the path does not follow the layout.</summary>
    public static string? WithSlot(string gameRelativePath, int slot)
    {
        var path = gameRelativePath.Replace('\\', '/');
        if (!path.StartsWith(Root, StringComparison.OrdinalIgnoreCase) || path.Length <= Root.Length + Digits) return null;
        var number = path.AsSpan(Root.Length, Digits);
        foreach (var c in number)
        {
            if (!char.IsAsciiDigit(c)) return null;
        }

        if (path[Root.Length + Digits] != '-') return null;
        return string.Concat(path.AsSpan(0, Root.Length), slot.ToString("D4", CultureInfo.InvariantCulture), path.AsSpan(Root.Length + Digits));
    }
}
