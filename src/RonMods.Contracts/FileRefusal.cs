namespace RonMods.Contracts;

public enum RefusalReason
{
    /// <summary>The name belongs to UE4SS, ReShade or ronbank (<see cref="GameDllPaths.Reserved"/>).</summary>
    ReservedName,
    /// <summary>A library that the game itself brings (<see cref="GameDllPaths.IsOfTheGame"/>).</summary>
    OfTheGame,
    /// <summary>
    /// Goes beside the game's exe, but the archive does not say in which folder. The player may, see <see cref="ModFile.AskedPlace"/>; until then
    /// the whole mod stays out (<see cref="ModPackage.WaitsForPlace"/>). Without such a place only the file does.
    /// </summary>
    PlaceUnknown,
    /// <summary>The archive names its place, but brings the game's own program too: the author may have packed the whole folder. The player decides, see <see cref="ModFile.AskedPlace"/>.</summary>
    WithTheGame,
    /// <summary>A tool of the author with an exe of its own uses it. Nothing for the game, so nobody is asked and nothing is missing.</summary>
    OfATool,
}

/// <summary>
/// Why a file that the mod needs in the game is not put there. Everything in an archive is imported; this is found on import and kept with
/// the file. The rest of the mod is installed, and the player hears about it. A mod from an older version has no such marks.
/// </summary>
/// <param name="OnlyAPart">It lies in an optional part. Then nobody is asked before the mod is enabled.</param>
public sealed record FileRefusal(RefusalReason Reason, bool OnlyAPart);

/// <summary>The words about it, in the import window, in the list and in the details.</summary>
public static class Refusals
{
    private const int MaxNames = 4;

    /// <summary>Which files and why, without a full stop. Empty when there are none.</summary>
    /// <param name="onlyAPart">About optional parts, or about the rest.</param>
    public static string Why(IEnumerable<(string Path, FileRefusal? Refused)> files, bool onlyAPart)
    {
        var names = files.Where(f => f.Refused is { } r && r.OnlyAPart == onlyAPart).Select(f => (Name: f.Path[(f.Path.LastIndexOf('/') + 1)..], f.Refused!.Reason))
            .DistinctBy(f => (f.Name.ToLowerInvariant(), f.Reason)).ToList();
        var why = names.Where(f => f.Reason == RefusalReason.ReservedName).Select(f => GameDllPaths.Reserved.TryGetValue(f.Name, out var tool)
                ? Trf($"{f.Name} 这个文件名归 {tool} 用，装上会和它冲突") : Trf($"{f.Name} 这个文件名归别的工具用，装上会和它冲突")).Take(MaxNames).ToList();
        void Add(RefusalReason reason, Func<string, string> say)
        {
            if (names.Where(f => f.Reason == reason).Select(f => f.Name).Take(MaxNames).ToList() is { Count: > 0 } some) why.Add(say(string.Join(Tr("、"), some)));
        }
        Add(RefusalReason.OfTheGame, n => Trf($"{n} 是游戏自己的文件，本程序不替换它"));
        Add(RefusalReason.PlaceUnknown, n => Trf($"{n} 要放在游戏程序旁边，但压缩包里没有写明放在哪个文件夹（要在 ReadyOrNot\\Binaries\\Win64 里才认得出）"));
        Add(RefusalReason.WithTheGame, n => Trf($"{n} 和游戏自己的程序打包在一起，作者可能把整个游戏文件夹都放进来了，分不清是不是 mod 需要的"));
        Add(RefusalReason.OfATool, n => Trf($"{n} 旁边有 exe，是作者附带的工具自己用的，不用装进游戏"));
        return string.Join(Tr("；"), why);
    }

    // One that the player gave a place is in the game.
    private static string Why(IEnumerable<ModFile> files, bool onlyAPart) => Why(files.Where(f => f.Target is null).Select(f => (f.LibraryPath, f.Refused)), onlyAPart);

    /// <summary>For files of the main part that are left out while the rest is installed; null when there is none.</summary>
    public static string? LeftOut(IEnumerable<ModFile> files) => Why(files, false) is { Length: > 0 } why
        ? Trf($"{why}。所以没有装进游戏，其他文件照常安装。没有它，mod 可能不能正常使用；需要的话请按作者的说明手动安装。") : null;

    /// <summary>Names of the dlls whose place only the player can say.</summary>
    public static string Unplaced(ModPackage mod) => string.Join(Tr("、"), mod.Files.Where(f => f is { AskedPlace: not null, Refused: not null })
        .Select(f => f.LibraryPath[(f.LibraryPath.LastIndexOf('/') + 1)..]).Distinct(StringComparer.OrdinalIgnoreCase).Take(MaxNames));

    /// <summary>What to say about a mod with files that are not installed, one entry each.</summary>
    public static IEnumerable<string> Remarks(ModPackage mod) => mod.WaitsForPlace
        ? [Trf($"压缩包里没有写明 {Unplaced(mod)} 放在哪个文件夹，所以整个 mod 都不会装进游戏。启用时会问你放哪里。")]
        : new[] { LeftOut(mod.Files), PartLeftOut(mod.Files) }.OfType<string>();

    /// <summary>For files in optional parts that are left out; null when there is none.</summary>
    public static string? PartLeftOut(IEnumerable<ModFile> files) => Why(files.Where(f => f.Refused is not { Reason: RefusalReason.OfATool }), true) is { Length: > 0 } why ? Trf($"可选的部分里有装不了的文件：{why}。主要部分照常安装。") : null;

    /// <summary>For <see cref="ModFile.BesideRefused"/>.</summary>
    public static string Names(IEnumerable<string> files) => string.Join('/', files.Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.OrdinalIgnoreCase).Take(MaxNames));

    /// <summary>The remark beside an option; empty when there is nothing to say about its files.</summary>
    /// <param name="files"><see cref="ModFile.BesideRefused"/> and <see cref="ModFile.LooksOriginal"/> of each.</param>
    public static string Remark(IEnumerable<(string? Beside, bool LooksOriginal)> files)
    {
        var all = files.ToList();
        return Beside(all.Select(f => f.Beside)) + (all.Exists(f => f.LooksOriginal) ? Tr("看起来是原版备份，一般不用装。") : string.Empty);
    }

    private static string Beside(IEnumerable<string?> marks) => marks.OfType<string>().SelectMany(m => m.Split('/')).Distinct(StringComparer.OrdinalIgnoreCase).ToList() is { Count: > 0 } dlls
        ? Trf($"作者把它和 {string.Join(Tr("、"), dlls)} 放在一起，这个 dll 装不了，所以可能没有效果。") : string.Empty;
}
