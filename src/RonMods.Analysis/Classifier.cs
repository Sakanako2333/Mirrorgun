using System.Text.RegularExpressions;
using RonMods.Contracts;

namespace RonMods.Analysis;

[Flags]
internal enum Note
{
    None = 0,
    Junk = 1 << 0,
    Fomod = 1 << 1,
    IoStore = 1 << 2,
    /// <summary>A copy of a file that ships with the game: a stock pak, or an "original"/backup copy.</summary>
    GameFile = 1 << 3,
    OldVoiceLayout = 1 << 4,
    WavVoice = 1 << 5,
    OldWorldGen = 1 << 6,
    ProjectAsset = 1 << 8,
    ToolSample = 1 << 9,
    PreviewVideo = 1 << 10,
    /// <summary>A script without a folder of its own: UE4SS knows a script mod by its folder name only.</summary>
    NamelessScript = 1 << 11,
    /// <summary>"X (1).pak" beside an "X.pak" of the same size: downloaded twice.</summary>
    SecondDownload = 1 << 12,
}

/// <summary>One archive entry with everything the later steps need.</summary>
internal sealed class Item
{
    public required PackageEntry Entry { get; init; }
    public required string[] Segments { get; init; }
    public required string[] Lower { get; init; }
    public string Path => Entry.Path;
    public string Name => Segments[^1];
    public string LowerName => Lower[^1];
    public string Dir { get; init; } = "";
    public string Extension { get; init; } = "";
    public FileKind Kind { get; set; } = FileKind.Unknown;
    public InstallTarget? Target { get; set; }
    public Note Notes { get; set; }
    /// <summary>Voice character folder the file goes to, when known.</summary>
    public string? Character { get; set; }
    /// <summary>Set for voice files without a character folder: the folder the question is about.</summary>
    public string? LooseVoiceFolder { get; set; }
    /// <summary>Lower-case path in the archive of the script folder this file is part of. Such a folder is never split.</summary>
    public string? ScriptFolder { get; set; }
    /// <summary>Number of path segments of <see cref="ScriptFolder"/>.</summary>
    public int ScriptFolderDepth { get; set; }
    /// <summary>Of a <see cref="FileKind.GameDll"/> or <see cref="FileKind.GameConfig"/>: number of path segments down to the game's folder it is for (Win64, Config). What lies below that is never split.</summary>
    public int GameRootDepth { get; set; }
    /// <summary>See <see cref="ModFile.Refused"/>.</summary>
    public FileRefusal? Refused { get; set; }
    /// <summary>See <see cref="ModFile.AskedPlace"/>.</summary>
    public InstallTarget? AskedPlace { get; set; }
    /// <summary>See <see cref="ModFile.BesideRefused"/>.</summary>
    public string? BesideRefused { get; set; }
    /// <summary>
    /// See <see cref="ModFile.LooksOriginal"/>. Such a file has no <see cref="Target"/> here, so that it has no say in what the mod is; where it
    /// would go stands in the next two.
    /// </summary>
    public bool LooksOriginal { get; set; }
    public InstallTarget? OriginalTarget { get; set; }
    public string? OriginalVoiceFolder { get; set; }
    /// <summary>See <see cref="PlannedFile.BundledScript"/>.</summary>
    public string? BundledScript { get; set; }
    /// <summary>Lay outside the only script folder of the archive and was put into it, see <see cref="FolderlessScript.BringSettingsIn"/>.</summary>
    public bool BroughtIn { get; init; }
    /// <summary>The Scripts/main.lua or dlls/main.dll of its script folder.</summary>
    public bool StartsScript { get; set; }
    public bool IsScript => Kind == FileKind.Ue4ssMod;
}

internal static partial class Classifier
{
    // DLL names Windows loads from the game folder in place of the system one; this is how ReShade, ronbank
    // and similar tools get into the game process.
    public static readonly HashSet<string> ProxyDlls = new(StringComparer.OrdinalIgnoreCase)
    {
        "dxgi.dll", "d3d9.dll", "d3d10.dll", "d3d11.dll", "d3d12.dll", "dinput8.dll", "opengl32.dll", "version.dll",
        "winmm.dll", "winhttp.dll", "dsound.dll", "xinput1_4.dll", "xinput9_1_0.dll",
    };

    private static readonly HashSet<string> ExecutableExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".exe", ".bat", ".cmd", ".com", ".scr", ".msi", ".ps1", ".vbs", ".jar", ".py", ".sh", ".lnk", ".reg", ".dll",
    };

    private static readonly HashSet<string> ArchiveExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".zip", ".7z", ".rar", ".tar", ".gz", ".xz", ".bz2", ".tgz", ".001",
    };

    private static readonly HashSet<string> DocumentExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".txt", ".md", ".pdf", ".rtf", ".doc", ".docx", ".odt", ".nfo", ".html", ".htm", ".url", ".webloc",
        ".png", ".jpg", ".jpeg", ".gif", ".webp", ".bmp", ".ico", ".svg",
        ".mkv", ".mov", ".avi", ".webm",
    };

    private static readonly HashSet<string> ProjectAssetExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".uasset", ".uexp", ".ubulk", ".umap", ".uproject", ".uplugin", ".ufont", ".uptnl",
    };

    private static readonly HashSet<string> InjectorExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".asi", ".addon", ".addon32", ".addon64",
    };

    [GeneratedRegex(@"^.+_WorldGen_\d+\.sav$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex WorldGenName();

    // "Backup", "ORIGINAL_BACKUP", "Fmod(Original Files)", "Original .bank File", "Vanilla game files".
    [GeneratedRegex(@"backup|^bak$|(original|vanilla|stock|unmodded|原版).*(files?|game|备份|文件)|(files?|game).*(original|vanilla|stock|unmodded)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex StockCopyFolder();

    // "Backup", "ORIGINAL_BACKUP", "TOC_backup", "Backup of VO_MOD", "备份". Voices and map caches are only judged by this
    // one: "Original Voices" is a mod that brings old lines back, and "Requesting Backup" is one about radio calls.
    [GeneratedRegex(@"(^|[-_(\[]\s*)((old|original|vanilla|stock|game|my|vo|mod|voices?|audio|sounds?|files?)[\s_-]+)*(back[\s_-]?ups?|bak)([\s_-]+(of|the|original|old|game|vo|mod|voices?|audio|sounds?|saves?|files?|folder|copy))*[\W_\d]*$|备份|備份", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex BackupFolder();

    // Weaker: a folder that is only called "Original" or "Vanilla" may also be a variant of the mod.
    [GeneratedRegex(@"(?<![a-z])(original|vanilla|stock|unmodded)(?![a-z])|原版", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex MaybeStockFolder();

    // "Club-Backup", "ClubOriginal", "Club(OG)", "ClubOG", "ReadyOrNot_StartupMovie_old", "Weapons.bak".
    [GeneratedRegex(@"(?i:[-_ .(](old|og|orig|original|backup|bak)\)?)$|[a-z](Original|Backup|OG)$", RegexOptions.CultureInvariant)]
    private static partial Regex StockCopyStem();

    // The game's own archives: pakchunk0-WindowsNoEditor.pak, pakchunk10optional-Windows_0_P.pak, pakchunk3_s2-Windows.pak.
    [GeneratedRegex(@"^pakchunk\d+(optional|_s\d+)?-Windows(NoEditor)?(_\d+_P)?$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex StockPakStem();

    private static readonly Dictionary<string, string> KnownMovies = new(StringComparer.OrdinalIgnoreCase)
    {
        ["ReadyOrNot_StartupMovie.mp4"] = StartupMovie,
        // A doubled extension is a common packing mistake.
        ["ReadyOrNot_StartupMovie.mp4.mp4"] = StartupMovie,
        ["SinsMoviescreen.mp4"] = "SinsMoviescreen.mp4",
        ["Sins_MovieScreen_Cherade1963_film_B.mp4"] = "Sins_MovieScreen_Cherade1963_film_B.mp4",
        ["RoNLogo.mp4"] = "RoNLogo.mp4",
        ["DLC03_WarMovie.mp4"] = "DLC03_WarMovie.mp4",
    };

    [GeneratedRegex(@"read\s*me|license|licence|changelog|credits?|choose|install|notes?$|必读|说明|自述", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex DocumentLikeName();

    public const string StartupMovie = "ReadyOrNot_StartupMovie.mp4";

    // The names ReShade is used with. Whether a file is ReShade can only be told from its content.
    private static readonly HashSet<string> ReShadeDllNames = new(StringComparer.Ordinal) { "dxgi.dll", "d3d9.dll", "d3d10.dll", "d3d11.dll", "d3d12.dll", "opengl32.dll" };

    /// <summary>A dll that may be ReShade, but was not found to be it.</summary>
    public static bool MayBeReShade(Item item) =>
        item.Kind == FileKind.Injector && (ReShadeDllNames.Contains(item.LowerName) || (item.Extension == ".dll" && item.LowerName.StartsWith("reshade", StringComparison.Ordinal)));

    /// <summary>An extension for a special build of ReShade.</summary>
    public static bool IsReShadeAddOn(Item item) => item.Kind == FileKind.Injector && item.Extension is ".addon" or ".addon32" or ".addon64";

    /// <summary>A dll that starts with the game when it lies beside the game's exe.</summary>
    public static bool IsProxyDll(Item item) => item.Kind == FileKind.Injector && ProxyDlls.Contains(item.LowerName);

    public static List<Item> Classify(PackageListing listing, string modName, out ScriptScan scripts, out string? namedFolder)
    {
        var entries = listing.Entries ?? [];
        var items = new List<Item>(entries.Count);
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var entry in entries)
        {
            var segments = entry.Path.Split('/', StringSplitOptions.RemoveEmptyEntries);
            if (segments.Length == 0 || !seen.Add(entry.Path)) continue;
            var name = segments[^1];
            var dot = name.LastIndexOf('.');
            items.Add(new Item
            {
                Entry = entry,
                Segments = segments,
                Lower = Array.ConvertAll(segments, s => s.ToLowerInvariant()),
                Dir = string.Join('/', segments, 0, segments.Length - 1),
                Extension = dot > 0 ? name[dot..].ToLowerInvariant() : "",
            });
        }

        var bankLoader = BankLoaderPaths(items, listing.RonbankDll);
        var reShade = ReShadeFiles.Find(items, listing, modName).Keys;
        namedFolder = FolderlessScript.AddFolder(items, listing.SourceName, bankLoader, reShade);
        FolderlessScript.BringSettingsIn(items, bankLoader, reShade);
        var context = new Context(items);
        scripts = context.Scripts;
        foreach (var item in items) ClassifyOne(item, context);
        // Inside a script folder it is a file of that mod: the folder stays whole, and the game does not load the dll from there.
        if (!items.Any(i => i.Path == listing.RonbankDll && i.Kind == FileKind.Ue4ssMod))
            foreach (var item in items.Where(i => bankLoader.Contains(i.Path))) Set(item, FileKind.BankLoader);
        PlaceReShade(items, listing, modName);
        GameDlls.Place(items, scripts.GameFolders);
        GameConfigs.Place(items, scripts.HasGameProgram);
        foreach (var item in items.Where(i => i.Kind == FileKind.GameConfig && InStockCopyFolder(i))) MarkGameFile(item);
        DropStockCopiesBesideTheMod(items);
        DropSecondDownloads(items);
        RepairCopyNames(items);
        // Last: it goes by what can be installed.
        RefusedDlls.Settle(items);
        return items;
    }

    /// <summary>Only files nothing else wants: one inside a script folder belongs to that mod, whatever it is.</summary>
    private static void PlaceReShade(List<Item> items, PackageListing listing, string modName)
    {
        var free = items.Where(i => i.Notes == Note.None && i.Kind is FileKind.Injector or FileKind.Config or FileKind.Document or FileKind.Unknown or FileKind.Executable);
        var places = ReShadeFiles.Find(free, listing, modName);
        foreach (var item in items)
        {
            if (!places.TryGetValue(item.Path, out var place)) continue;
            if (place.Target is { } target) SetTarget(item, place.Kind, TargetRoot.Game, target);
            else Set(item, place.Kind);
        }
    }

    /// <summary>ronbank's dll and the settings beside it; empty when the archive has none.</summary>
    private static HashSet<string> BankLoaderPaths(List<Item> items, string? ronbankDll)
    {
        var dll = items.FirstOrDefault(i => i.Path == ronbankDll && i.LowerName == RonbankPaths.DllName);
        if (dll is null) return [];
        var settings = items.Where(i => i.LowerName == RonbankPaths.SettingsName && i.Dir.Equals(dll.Dir, StringComparison.OrdinalIgnoreCase)).MinBy(i => i.Path, StringComparer.Ordinal);
        return settings is null ? [dll.Path] : [dll.Path, settings.Path];
    }

    [GeneratedRegex(@"\s*\(\d+\)(?=\.pak$)", RegexOptions.CultureInvariant)]
    internal static partial Regex SecondDownloadMark();

    /// <summary>The same name and the same content. Where the content is not known, as in a folder, both are installed: one too many does no harm.</summary>
    private static void DropSecondDownloads(List<Item> items)
    {
        var paks = items.Where(i => i.Extension == ".pak" && i.Target is not null).ToList();
        var known = paks.Where(p => p.Entry.Crc is not null).Select(p => (string.Join('/', p.Lower), p.Entry.Size, p.Entry.Crc)).ToHashSet();
        foreach (var pak in paks)
        {
            var path = string.Join('/', pak.Lower);
            var first = SecondDownloadMark().Replace(path, "");
            if (first == path || !known.Contains((first, pak.Entry.Size, pak.Entry.Crc))) continue;
            pak.Target = null;
            pak.Notes |= Note.SecondDownload;
        }
    }

    private static void RepairCopyNames(List<Item> items)
    {
        var paks = items.Where(i => i is { Kind: FileKind.Pak, Target: not null }).ToList();
        var renamed = CopyMarks.Repair(paks.Select(p => p.Target!));
        foreach (var pak in paks) if (renamed.TryGetValue(pak.Target!, out var better)) pak.Target = better;
    }

    /// <summary>
    /// A bank, movie or game setting in a folder just called "Original" or "Vanilla" is the untouched game file when another
    /// folder offers a file for the same place; alone, it may be a variant of the mod and is left as it is.
    /// </summary>
    private static void DropStockCopiesBesideTheMod(List<Item> items)
    {
        var replacements = items.Where(i => i.Target is not null && i.Kind is FileKind.FmodBank or FileKind.Movie or FileKind.GameConfig).ToList();
        if (replacements.Count < 2) return;
        bool InStockFolder(Item item)
        {
            for (var i = 0; i < item.Segments.Length - 1; i++) if (MaybeStockFolder().IsMatch(item.Segments[i])) return true;
            return false;
        }
        foreach (var sameTarget in replacements.GroupBy(i => i.Target!.Key).Where(g => g.Count() > 1))
        {
            var stock = sameTarget.Where(InStockFolder).ToList();
            if (stock.Count == 0 || stock.Count == sameTarget.Count()) continue;
            foreach (var item in stock) MarkGameFile(item);
        }
    }

    private static void MarkGameFile(Item item)
    {
        (item.LooksOriginal, item.OriginalTarget, item.OriginalVoiceFolder) = (item.Target is not null || item.LooseVoiceFolder is not null, item.Target, item.LooseVoiceFolder);
        item.Target = null;
        item.Character = null;
        item.LooseVoiceFolder = null;
        item.Notes = (item.Notes & ~Note.OldVoiceLayout) | Note.GameFile;
    }

    /// <summary>Facts about the whole archive that single files are judged against.</summary>
    private sealed class Context
    {
        public readonly ScriptScan Scripts;
        public readonly HashSet<string> FoldersWithPrograms = new(StringComparer.Ordinal);
        /// <summary>"folder/stem" (lower case) of every .utoc and .ucas.</summary>
        public readonly HashSet<string> IoStoreStems = new(StringComparer.Ordinal);

        public Context(List<Item> items)
        {
            Scripts = new ScriptScan(items.Where(i => !IsJunk(i)).ToList());
            foreach (var item in items)
            {
                var lower = item.Lower;
                var count = lower.Length;
                if (item.Extension is ".exe" or ".py")
                    FoldersWithPrograms.Add(string.Join('/', lower, 0, count - 1));
                if (item.Extension is ".utoc" or ".ucas")
                    IoStoreStems.Add(LowerStemPath(item));
            }
        }
    }

    private static string LowerStemPath(Item item)
    {
        var path = string.Join('/', item.Lower);
        return path[..^item.Extension.Length];
    }

    public static bool IsJunk(Item item) =>
        item.LowerName is ".ds_store" or "thumbs.db" or "desktop.ini" || item.LowerName.StartsWith("._", StringComparison.Ordinal) || IndexOf(item.Lower, item.Lower.Length - 1, "__macosx") >= 0;

    private static void ClassifyOne(Item item, Context context)
    {
        var lower = item.Lower;
        var dirCount = lower.Length - 1;
        var name = item.LowerName;
        var extension = item.Extension;

        if (IsJunk(item))
        {
            Set(item, FileKind.Document, Note.Junk);
            return;
        }
        if (IndexOf(lower, dirCount, "fomod") >= 0)
        {
            Set(item, FileKind.Document, Note.Fomod);
            return;
        }

        // A .pak is never part of a UE4SS script mod, wherever the author put it.
        if (extension == ".pak")
        {
            if (StockPakStem().IsMatch(item.Name[..^4])) Set(item, FileKind.Pak, Note.GameFile);
            else if (context.IoStoreStems.Contains(LowerStemPath(item))) Set(item, FileKind.Unknown, Note.IoStore);
            // BPModLoaderMod finds the content by the file name, so that never changes. It looks in LogicMods and one folder
            // below; a pak that lies deeper moves up. Two that meet there become a choice like any other pair.
            else if (LastIndexOf(lower, dirCount, "logicmods") is var logic && logic >= 0)
                SetTarget(item, FileKind.LogicModPak, TargetRoot.Game, GameFolders.LogicMods + "/" + (dirCount - logic == 2 ? item.Segments[logic + 1] + "/" : "") + item.Name);
            else SetTarget(item, FileKind.Pak, TargetRoot.Game, GameFolders.ManagedPaks + "/" + item.Name);
            if (item.Target is not null && InStockCopyFolder(item)) MarkGameFile(item);
            return;
        }
        if (extension is ".utoc" or ".ucas")
        {
            Set(item, FileKind.Unknown, Note.IoStore);
            return;
        }

        if (context.Scripts.TryClassify(item)) return;
        if (!ProxyDlls.Contains(name) && !name.StartsWith("reshade", StringComparison.Ordinal) && context.Scripts.IsGameFile(item))
        {
            Set(item, FileKind.Unknown, Note.GameFile);
            return;
        }

        // Such a name is one the game does not load, so nothing is lost. Below ModBanks every name is played: "AK_OG.bank" is a gun.
        var stockCopy = extension is ".bank" or ".mp4" && (InStockCopyFolder(item)
            || (StockCopyStem().IsMatch(item.Name[..^extension.Length]) && !item.Lower[..^1].Contains("modbanks")));

        switch (extension)
        {
            case ".bank":
                ClassifyBank(item);
                if (stockCopy) MarkGameFile(item);
                return;
            case ".mp4":
                var lowRes = name.StartsWith("lowres_", StringComparison.Ordinal);
                var startup = name.StartsWith("readyornot_startupmovie", StringComparison.Ordinal);
                if (KnownMovies.TryGetValue(item.Name, out var movieName)) SetTarget(item, FileKind.Movie, TargetRoot.Game, GameFolders.Movies + "/" + movieName);
                else if (lowRes || startup || IndexOf(lower, dirCount, "movies") >= 0) SetTarget(item, FileKind.Movie, TargetRoot.Game, GameFolders.Movies + "/" + item.Name);
                else Set(item, FileKind.Document, Note.PreviewVideo);
                if (stockCopy && item.Kind == FileKind.Movie) MarkGameFile(item);
                return;
            // Sounds beside the game's exe belong to a tool; the game reads no voice there.
            case ".ogg" or ".wav" when dirCount > 0 && lower[dirCount - 1] == "win64":
                Set(item, FileKind.Unknown, Note.ToolSample);
                return;
            case ".ogg" or ".wav":
            case ".csv" when name.StartsWith("sub_", StringComparison.Ordinal):
                ClassifyVoice(item, context);
                if (item.Kind == FileKind.VoiceOver && InBackupFolder(item)) MarkGameFile(item);
                return;
            case ".sav":
                if (WorldGenName().IsMatch(item.Name))
                {
                    SetTarget(item, FileKind.WorldGenSave, TargetRoot.LocalAppData, GameFolders.SaveGames + "/" + item.Name);
                    if (InBackupFolder(item)) MarkGameFile(item);
                }
                else if (name.Contains("worldgen", StringComparison.Ordinal)) Set(item, FileKind.Unknown, Note.OldWorldGen);
                else Set(item, FileKind.PlayerSave);
                return;
            case ".ini":
                Set(item, name.StartsWith("reshade", StringComparison.Ordinal) ? FileKind.Injector : FileKind.Config);
                return;
            case ".dll" when ProxyDlls.Contains(name) || name.StartsWith("reshade", StringComparison.Ordinal):
                Set(item, FileKind.Injector);
                return;
        }

        if (InjectorExtensions.Contains(extension)) Set(item, FileKind.Injector);
        else if (ExecutableExtensions.Contains(extension)) Set(item, FileKind.Executable);
        else if (ArchiveExtensions.Contains(extension)) Set(item, FileKind.NestedArchive);
        else if (DocumentExtensions.Contains(extension)) Set(item, FileKind.Document);
        else if (ProjectAssetExtensions.Contains(extension)) Set(item, FileKind.Unknown, Note.ProjectAsset);
        else if (extension.Length == 0 && DocumentLikeName().IsMatch(name)) Set(item, FileKind.Document);
        else if (extension == ".example" || name.Contains("readme", StringComparison.Ordinal)) Set(item, FileKind.Document);
        else Set(item, FileKind.Unknown);
    }

    private static bool InStockCopyFolder(Item item)
    {
        for (var i = 0; i < item.Segments.Length - 1; i++) if (StockCopyFolder().IsMatch(item.Segments[i])) return true;
        return InBackupFolder(item);
    }

    /// <summary>Number of segments down to the folder whose name says that the files in it are the game's; 0 when it is the name of the file.</summary>
    public static int OriginalFolderDepth(Item item)
    {
        for (var i = 0; i < item.Segments.Length - 1; i++)
            if (StockCopyFolder().IsMatch(item.Segments[i]) || BackupFolder().IsMatch(item.Segments[i]) || MaybeStockFolder().IsMatch(item.Segments[i])) return i + 1;
        return 0;
    }

    private static bool InBackupFolder(Item item)
    {
        for (var i = 0; i < item.Segments.Length - 1; i++) if (BackupFolder().IsMatch(item.Segments[i])) return true;
        return false;
    }

    private static void ClassifyBank(Item item)
    {
        var lower = item.Lower;
        var dirCount = lower.Length - 1;
        var below = item.Name;
        for (var i = dirCount - 2; i >= 0; i--)
        {
            if (lower[i] != "fmod" || lower[i + 1] != "desktop") continue;
            below = string.Join('/', item.Segments, i + 2, item.Segments.Length - i - 2);
            break;
        }
        // "ModBanks/X.bank" packed without the game folders above it.
        if (below == item.Name && LastIndexOf(lower, dirCount, "modbanks") is var modBanks && modBanks >= 0)
            below = string.Join('/', item.Segments, modBanks, item.Segments.Length - modBanks);
        SetTarget(item, FileKind.FmodBank, TargetRoot.Game, GameFolders.Fmod + "/" + below);
    }

    private static void ClassifyVoice(Item item, Context context)
    {
        var lower = item.Lower;
        var segments = item.Segments;
        var dirCount = lower.Length - 1;
        var characterIndex = -1;
        var note = Note.None;

        var anchor = LastIndexOf(lower, dirCount, "vo_mod");
        if (anchor >= 0)
        {
            characterIndex = anchor + 1 < dirCount ? anchor + 1 : -1;
        }
        else
        {
            for (var i = dirCount - 2; i >= 1; i--)
            {
                // Content/VO/<character> was the loose layout before game version 1.3.
                if (lower[i] != "vo" || lower[i - 1] != "content") continue;
                characterIndex = i + 1;
                note = Note.OldVoiceLayout;
                break;
            }
            for (var i = dirCount - 1; i >= 0 && characterIndex < 0; i--)
                if (VoiceCharacters.TryGet(segments[i], out _)) characterIndex = i;

            if (characterIndex < 0 && InsideTool(lower, dirCount, context))
            {
                Set(item, FileKind.Unknown, Note.ToolSample);
                return;
            }
        }

        if (item.Extension == ".wav")
        {
            Set(item, FileKind.Unknown, Note.WavVoice);
            return;
        }

        if (characterIndex < 0)
        {
            item.Kind = FileKind.VoiceOver;
            item.LooseVoiceFolder = item.Dir;
            return;
        }

        var character = VoiceCharacters.TryGet(segments[characterIndex], out var stock) ? stock : segments[characterIndex];
        var below = string.Join('/', segments, characterIndex + 1, segments.Length - characterIndex - 1);
        SetTarget(item, FileKind.VoiceOver, TargetRoot.Game, $"{GameFolders.VoiceMod}/{character}/{below}");
        if (item.Kind != FileKind.VoiceOver) return;
        item.Character = character;
        item.Notes |= note;
    }

    private static bool InsideTool(string[] lower, int dirCount, Context context)
    {
        if (context.FoldersWithPrograms.Count == 0) return false;
        for (var depth = dirCount; depth >= 0; depth--)
            if (context.FoldersWithPrograms.Contains(string.Join('/', lower, 0, depth))) return true;
        return false;
    }

    private static void Set(Item item, FileKind kind, Note note = Note.None)
    {
        item.Kind = kind;
        item.Target = null;
        item.Notes |= note;
    }

    private static void SetTarget(Item item, FileKind kind, TargetRoot root, string relativePath)
    {
        // The listing is validated already; this only guards against a name the target rules still refuse.
        if (SafePath.TryNormalize(relativePath, out var normalized, out _))
        {
            item.Kind = kind;
            item.Target = InstallTarget.Create(root, normalized);
        }
        else
        {
            Set(item, FileKind.Unknown);
        }
    }

    private static int IndexOf(string[] lower, int count, string value)
    {
        for (var i = 0; i < count; i++) if (lower[i] == value) return i;
        return -1;
    }

    private static int LastIndexOf(string[] lower, int count, string value)
    {
        for (var i = count - 1; i >= 0; i--) if (lower[i] == value) return i;
        return -1;
    }
}
