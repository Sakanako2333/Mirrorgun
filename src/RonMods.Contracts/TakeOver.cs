namespace RonMods.Contracts;

public enum HandPlacedKind { Pak, Script }

/// <param name="Path">Relative to the game folder, '/' separators.</param>
/// <param name="Written">Ticks (UTC). With the size it tells whether the file is still the one the player was shown.</param>
public sealed record HandPlacedFile(string Path, long Size, long Written);

/// <summary>A pak, a folder with paks or a script folder that somebody put into the game without the manager.</summary>
/// <param name="Place">The pak or the folder, relative to the game folder.</param>
/// <param name="Files">Everything that belongs to it: also what lies beside the paks in its folder.</param>
public sealed record HandPlacedMod(HandPlacedKind Kind, string Name, string Place, IReadOnlyList<HandPlacedFile> Files)
{
    /// <summary><see cref="Place"/> is a folder and <see cref="Files"/> is all there is in it.</summary>
    public bool IsWholeFolder { get; init; }
    /// <summary>Has no effect in the game now: a pak with ".disabled" behind its name, or a script that nothing switches on.</summary>
    public bool IsOff { get; init; }
    /// <summary>Name of the mod in the library with the very same content: there is nothing to do any more.</summary>
    public string? SameAs { get; init; }
    public long Size => Files.Sum(f => f.Size);
}

/// <param name="Others">What else is there that does not belong to the game. It cannot be taken over and is gone when the game is restored.</param>
public sealed record TakeOverPlan(IReadOnlyList<HandPlacedMod> Mods, IReadOnlyList<ExtraEntry> Others)
{
    /// <summary>Folders that could not be looked at.</summary>
    public IReadOnlyList<string> Unread { get; init; } = [];
}

/// <summary>What becomes one mod in the library.</summary>
/// <param name="Parts">More than one when the player said that they belong together.</param>
public sealed record TakeOverMod(string Name, IReadOnlyList<HandPlacedMod> Parts)
{
    /// <summary>
    /// The name of a pak or script folder that is in there twice. All paks of a mod go into one folder of the game, and all scripts into one
    /// too, so there is no room for both.
    /// </summary>
    public static string? Clash(IEnumerable<HandPlacedMod> parts)
    {
        static string NameOf(string path) => path[(path.LastIndexOf('/') + 1)..];
        const string off = ".disabled";
        static IEnumerable<string> Names(HandPlacedMod part) => part.Kind == HandPlacedKind.Script ? [NameOf(part.Place)]
            : part.Files.Select(f => NameOf(f.Path)).Select(n => n.EndsWith(".pak" + off, StringComparison.OrdinalIgnoreCase) ? n[..^off.Length] : n).Where(n => n.EndsWith(".pak", StringComparison.OrdinalIgnoreCase));
        return parts.SelectMany(Names).GroupBy(n => n, StringComparer.OrdinalIgnoreCase).FirstOrDefault(g => g.Skip(1).Any())?.Key;
    }
}
