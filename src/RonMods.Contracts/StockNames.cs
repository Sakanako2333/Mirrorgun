using System.Text.RegularExpressions;

namespace RonMods.Contracts;

/// <summary>The one rule for telling the game's own paks from mods by name, for every module.</summary>
public static partial class StockNames
{
    // pakchunk0-Windows, pakchunk12optional-Windows, pakchunk3_s2-Windows. A mod called pakchunk99-Mods_X_P or
    // pakchunk99-Windows_P does not match: after the number and the optional parts the name has to end with "-Windows".
    [GeneratedRegex(@"^pakchunk\d+(optional|_s\d+)*-Windows$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex StockChunk();

    /// <summary>
    /// True for pak, sig, ucas and utoc names that ship with the game. Only meaningful directly in Paks: the same name
    /// in a sub folder is somebody's mod.
    /// </summary>
    public static bool IsStockPak(string fileName) =>
        fileName.StartsWith("global.", StringComparison.OrdinalIgnoreCase) || StockChunk().IsMatch(Path.GetFileNameWithoutExtension(fileName));
}
