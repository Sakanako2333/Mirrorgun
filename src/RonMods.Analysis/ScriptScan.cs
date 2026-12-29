using System.Text.RegularExpressions;
using RonMods.Contracts;

namespace RonMods.Analysis;

/// <summary>
/// Finds UE4SS itself and the script folders in an archive. Works on the whole listing, because a single path often
/// does not show what it is: "Foo/config.lua" is part of a script mod only because of "Foo/Scripts/main.lua".
/// </summary>
internal sealed partial class ScriptScan
{
    private const string Dll = "ue4ss.dll";
    private const string ProxyDll = "dwmapi.dll";
    private const string Settings = "ue4ss-settings.ini";

    private static readonly HashSet<string> CoreFiles = new(StringComparer.Ordinal) { ProxyDll, Dll, "ue4ss.pdb", "ue4ss.log", Settings, "xinput1_3.dll" };
    private static readonly HashSet<string> LayoutFiles = new(StringComparer.Ordinal) { "membervariablelayout.ini", "vtablelayout.ini" };
    // A folder of this name is where a script folder belongs, not a script folder.
    private static readonly HashSet<string> NoScriptFolderNames = new(StringComparer.Ordinal) { "mods", "ue4ss", "win64", "binaries", "readyornot" };
    // Written by a running UE4SS, or left out of the official download for players.
    private static readonly HashSet<string> NotForPlayers = new(StringComparer.Ordinal)
    {
        "cache", "liveview", "cxxheaderdump", "docs", "customgameconfigs", "mapgenbp", "default_uvtd_configs", "membervarlayouttemplates", "vtablelayouttemplates",
    };

    [GeneratedRegex(@"^(read\s*me|changelog)|licen[sc]e|\.(md|html?|pdf|log|dmp)$|^imgui\.ini$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex NotNeededByLoader();

    [GeneratedRegex(@"^ReadyOrNot.*-Shipping\.exe$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    public static partial Regex GameProgram();

    private sealed record Candidate(string Folder, Ue4ssLayout Layout, Item? DllFile, Item? ProxyFile, Item? SettingsFile)
    {
        /// <summary>The proxy of 3.0.1 only looks beside itself, so with the new layout it never finds UE4SS.</summary>
        public bool ProxyFits => ProxyFile is null || Layout == Ue4ssLayout.Old || ProxyFile.Entry.Size != Ue4ssPaths.KnownReleases.First(r => r.Layout == Ue4ssLayout.Old).ProxySize;
        public bool Complete => DllFile is not null && ProxyFile is not null && SettingsFile is not null && ProxyFits;
        public string? Version => DllFile is null ? null : Ue4ssPaths.VersionOfDll(DllFile.Entry.Size);
    }

    private readonly HashSet<string> _scriptFolders = new(StringComparer.Ordinal);
    private readonly HashSet<string> _namelessFolders = new(StringComparer.Ordinal);
    /// <summary>Mods folders whose place says what they are, and those that are known by what is in them.</summary>
    private readonly HashSet<string> _sureModsFolders = new(StringComparer.Ordinal);
    private readonly HashSet<string> _likelyModsFolders = new(StringComparer.Ordinal);
    private readonly HashSet<string> _ue4ssFolders = new(StringComparer.Ordinal);
    private readonly HashSet<string> _gameFolders = new(StringComparer.Ordinal);
    private readonly List<Candidate> _loaders = [];

    public bool HasGameProgram => _gameFolders.Count > 0;
    /// <summary>Where the game's exe lies, in lower case.</summary>
    public IReadOnlySet<string> GameFolders => _gameFolders;

    public ScriptScan(List<Item> items)
    {
        // First file per folder and name; the order of the listing must not matter.
        var byFolder = new Dictionary<(string Folder, string Name), Item>();
        foreach (var item in items.OrderBy(i => i.Path, StringComparer.Ordinal))
        {
            var lower = item.Lower;
            var dirCount = lower.Length - 1;
            if (item.LowerName is Dll or ProxyDll or Settings) byFolder.TryAdd((LowerFolder(item, dirCount), item.LowerName), item);
            if (GameProgram().IsMatch(item.Name)) _gameFolders.Add(LowerFolder(item, dirCount));
            if (IsStart(lower, dirCount - 1))
            {
                var folder = LowerFolder(item, dirCount - 1);
                if (IsNamelessStart(lower)) _namelessFolders.Add(folder);
                else _scriptFolders.Add(folder);
            }
            for (var i = 1; i < dirCount; i++)
                if (lower[i] == "mods" && lower[i - 1] is "ue4ss" or "win64") _sureModsFolders.Add(LowerFolder(item, i + 1));
        }
        Item? At(string folder, string name) => byFolder.GetValueOrDefault((folder, name));

        foreach (var (key, dll) in byFolder.Where(f => f.Key.Name == Dll))
        {
            var folder = key.Folder;
            var inNamedFolder = LastSegment(folder) == "ue4ss";
            var beside = At(folder, ProxyDll);
            var layout = beside is null && inNamedFolder ? Ue4ssLayout.New : Ue4ssLayout.Old;
            _loaders.Add(new Candidate(folder, layout, dll, layout == Ue4ssLayout.Old ? beside : At(Parent(folder), ProxyDll), At(folder, Settings)));
        }
        foreach (var (key, proxy) in byFolder.Where(f => f.Key.Name == ProxyDll))
        {
            if (_loaders.Any(l => l.ProxyFile == proxy)) continue;
            var below = Combine(key.Folder, "ue4ss");
            var isNew = items.Any(i => Below(i, below) is not null);
            _loaders.Add(new Candidate(isNew ? below : key.Folder, isNew ? Ue4ssLayout.New : Ue4ssLayout.Old, null, proxy, At(isNew ? below : key.Folder, Settings)));
        }

        foreach (var loader in _loaders) _sureModsFolders.Add(Combine(loader.Folder, "mods"));
        foreach (var folder in _scriptFolders)
            if (LastSegment(Parent(folder)) == "mods") _likelyModsFolders.Add(Parent(folder));
        foreach (var folder in _sureModsFolders.Select(Parent).Concat(byFolder.Keys.Select(k => k.Name == ProxyDll ? Combine(k.Folder, "ue4ss") : k.Folder)))
            if (LastSegment(folder) == "ue4ss") _ue4ssFolders.Add(folder);
    }

    /// <summary>Classifies a file that belongs to UE4SS or to a script folder. Paks are never passed in.</summary>
    public bool TryClassify(Item item)
    {
        var lower = item.Lower;
        var dirCount = lower.Length - 1;

        if (_namelessFolders.Count > 0 && IsNameless(item, dirCount))
        {
            item.Kind = FileKind.Unknown;
            item.Notes |= Note.NamelessScript;
            return true;
        }

        // A Mods folder in the right place wins; otherwise the outermost folder counts, so that a script folder stays whole.
        for (var depth = 1; depth <= dirCount; depth++)
            if (lower[depth - 1] == "mods" && _sureModsFolders.Contains(LowerFolder(item, depth))) return InMods(item, depth, dirCount);
        for (var depth = 1; depth <= dirCount; depth++)
        {
            var folder = LowerFolder(item, depth);
            if (_likelyModsFolders.Contains(folder)) return InMods(item, depth, dirCount);
            if (_scriptFolders.Contains(folder)) return InMods(item, depth - 1, dirCount);
        }

        var isCore = CoreFiles.Contains(item.LowerName);
        for (var depth = dirCount; depth > 0 && !isCore; depth--) isCore = _ue4ssFolders.Contains(LowerFolder(item, depth));
        foreach (var loader in _loaders)
        {
            if (isCore) break;
            if (loader.Layout != Ue4ssLayout.Old || Below(item, loader.Folder) is not { } rest) continue;
            isCore = LayoutFiles.Contains(rest.ToLowerInvariant()) || rest.StartsWith("UE4SS_Signatures/", StringComparison.OrdinalIgnoreCase);
        }
        if (isCore) item.Kind = FileKind.Ue4ssCore;
        return isCore;
    }

    /// <summary>A program or library of the game itself, from an archive that brings the game's exe.</summary>
    public bool IsGameFile(Item item)
    {
        if (_gameFolders.Count == 0 || !(item.Extension is ".exe" or ".dll" || item.LowerName == "steam_appid.txt")) return false;
        for (var depth = item.Lower.Length - 1; depth >= 0; depth--)
            if (_gameFolders.Contains(LowerFolder(item, depth))) return true;
        return false;
    }

    /// <summary>The best UE4SS in the archive, after every file has its kind.</summary>
    public BundledLoader? Loader(List<Item> items)
    {
        var best = _loaders.OrderByDescending(l => l.Complete).ThenByDescending(l => l.Version is not null).ThenByDescending(l => l.DllFile is not null).ThenBy(l => l.Layout)
            .ThenBy(l => l.Folder.Length).ThenBy(l => l.Folder, StringComparer.Ordinal).FirstOrDefault();
        if (best is null) return null;

        var files = new List<PlannedFile>();
        var taken = new HashSet<string>(StringComparer.Ordinal);
        foreach (var item in items.Where(i => i.Kind == FileKind.Ue4ssCore).OrderBy(i => i.Path, StringComparer.Ordinal))
        {
            string path;
            if (item == best.ProxyFile) path = Ue4ssPaths.Proxy;
            else if (Below(item, best.Folder) is { } rest && IsNeeded(rest) && !(best.Layout == Ue4ssLayout.Old && rest.StartsWith("ue4ss/", StringComparison.OrdinalIgnoreCase)))
                path = Ue4ssPaths.Root(best.Layout) + "/" + (rest.StartsWith("mods/", StringComparison.OrdinalIgnoreCase) ? "Mods" + rest[4..] : rest);
            else continue;
            if (!SafePath.TryNormalize(path, out var normalized, out _)) continue;
            var target = InstallTarget.Create(TargetRoot.Game, normalized);
            if (Ue4ssPaths.Fits(FileKind.Ue4ssCore, target) && taken.Add(target.Key)) files.Add(new PlannedFile(item.Path, item.Entry.Size, FileKind.Ue4ssCore, target));
        }
        return new BundledLoader(best.Layout, best.Version, best.Complete, files);
    }

    /// <summary>What an incomplete UE4SS lacks, for the message.</summary>
    public static string WhatIsMissing(BundledLoader loader)
    {
        bool Has(string path) => loader.Files.Any(f => f.Target!.RelativePath.Equals(path, StringComparison.OrdinalIgnoreCase));
        var root = Ue4ssPaths.Root(loader.Layout);
        var missing = new List<string>();
        if (!Has(Ue4ssPaths.Proxy)) missing.Add("dwmapi.dll");
        if (!Has(root + "/UE4SS.dll")) missing.Add("UE4SS.dll");
        if (!Has(root + "/UE4SS-settings.ini")) missing.Add("UE4SS-settings.ini");
        return missing.Count > 0 ? Tr("缺少 ") + string.Join(Tr("、"), missing) : Tr("dwmapi.dll 和其余文件不是同一个版本的");
    }

    /// <summary>mods.txt of the archive. One in a Mods folder is preferred to a loose one that an installer would copy.</summary>
    public string? ModsTxt(List<Item> items) => items
        .Where(i => i.LowerName == "mods.txt" && i.Kind != FileKind.Ue4ssMod && (i.Notes & (Note.Junk | Note.Fomod)) == 0)
        .OrderByDescending(i => _sureModsFolders.Contains(LowerFolder(i, i.Lower.Length - 1)) || _likelyModsFolders.Contains(LowerFolder(i, i.Lower.Length - 1)))
        .ThenBy(i => i.Lower.Length).ThenBy(i => i.Path, StringComparer.Ordinal).FirstOrDefault()?.Path;

    /// <summary>One of the official downloads that are not for players. Only asked when nothing in the archive can be installed.</summary>
    public static string? WrongPackage(List<Item> items, string? sourceName)
    {
        bool Named(string start) => sourceName?.TrimStart().StartsWith(start, StringComparison.OrdinalIgnoreCase) == true;
        if (Named("zDEV-UE4SS") || items.Any(i => i.LowerName == "ue4ss.pdb")) return Tr("这是 UE4SS 的开发版，是给制作 mod 的人用的");
        if (Named("zMapGenBP") || items.Any(i => i.LowerName == "mapspawnstruct.uasset" && i.Lower.Length > 1 && i.Lower[^2] == "mapgen")) return Tr("这是 UE4SS 附带的地图制作素材，里面没有 UE4SS");
        var hasLoader = items.Any(i => i.LowerName is Dll or ProxyDll);
        var settingsFolders = items.Where(i => i.Dir.Length > 0 && (i.LowerName == Settings || LayoutFiles.Contains(i.LowerName))).Select(i => i.Dir.ToLowerInvariant()).Distinct().Count();
        return Named("zCustomGameConfigs") || (!hasLoader && settingsFolders >= 2) ? Tr("这是 UE4SS 给其他游戏准备的设置，里面没有 UE4SS") : null;
    }

    /// <summary><paramref name="modsDepth"/> segments lead to the Mods folder (or to where a bare script folder lies).</summary>
    private static bool InMods(Item item, int modsDepth, int dirCount)
    {
        if (modsDepth >= dirCount)
        {
            // Beside the script folders: mods.txt, mods.json and their backups are UE4SS's, the rest is judged like any file.
            if (!item.LowerName.StartsWith("mods.", StringComparison.Ordinal)) return false;
            item.Kind = FileKind.Ue4ssCore;
            return true;
        }
        var path = Ue4ssPaths.ModsRoot(Ue4ssLayout.New) + "/" + string.Join('/', item.Segments, modsDepth, item.Segments.Length - modsDepth);
        var target = SafePath.TryNormalize(path, out var normalized, out _) ? InstallTarget.Create(TargetRoot.Game, normalized) : null;
        if (target is not null && Ue4ssPaths.Fits(FileKind.Ue4ssMod, target))
        {
            item.Kind = FileKind.Ue4ssMod;
            item.Target = target;
            if (Ue4ssPaths.ModFolder(target) is null) return true;
            item.ScriptFolder = LowerFolder(item, modsDepth + 1);
            item.ScriptFolderDepth = modsDepth + 1;
            item.StartsScript = item.Lower.Length == modsDepth + 3 && IsStart(item.Lower, modsDepth + 1);
        }
        else
        {
            item.Kind = target is null ? FileKind.Unknown : FileKind.Ue4ssCore;
            if (target is not null) item.BundledScript = BundledScripts.PlaceOf(target);
        }
        return true;
    }

    private bool IsNameless(Item item, int dirCount)
    {
        for (var depth = 0; depth <= dirCount; depth++)
        {
            if (!_namelessFolders.Contains(LowerFolder(item, depth))) continue;
            if (depth == dirCount ? item.LowerName == Ue4ssPaths.EnabledFile : item.Lower[depth] is "scripts" or "dlls") return true;
        }
        return false;
    }

    private static bool IsNeeded(string rest)
    {
        var name = rest[(rest.LastIndexOf('/') + 1)..];
        var slash = rest.IndexOf('/');
        return !NotNeededByLoader().IsMatch(name)
            && !(slash > 0 && NotForPlayers.Contains(rest[..slash].ToLowerInvariant()))
            && !rest.Equals("Mods/mods.txt", StringComparison.OrdinalIgnoreCase);
    }

    public static bool IsAnyStart(string[] lower) => IsStart(lower, lower.Length - 2);

    /// <summary>A Scripts/main.lua or dlls/main.dll that is not in a folder of its own.</summary>
    public static bool IsNamelessStart(string[] lower) =>
        IsStart(lower, lower.Length - 2) && (lower.Length == 2 || NoScriptFolderNames.Contains(lower[^3]));

    /// <summary>A folder of the game or of UE4SS, or the libraries that script mods share.</summary>
    public static bool IsKnownPlace(string lowerName) => NoScriptFolderNames.Contains(lowerName) || lowerName is "shared" or "content" or "paks";

    /// <summary>Scripts/main.lua or dlls/main.dll, with the folder at <paramref name="at"/>.</summary>
    private static bool IsStart(string[] lower, int at) =>
        at >= 0 && at == lower.Length - 2 && ((lower[at] == "scripts" && lower[^1] == "main.lua") || (lower[at] == "dlls" && lower[^1] == "main.dll"));

    private static string? Below(Item item, string lowerFolder)
    {
        if (lowerFolder.Length == 0) return item.Path;
        var depth = lowerFolder.Count(c => c == '/') + 1;
        return depth < item.Lower.Length && LowerFolder(item, depth) == lowerFolder ? string.Join('/', item.Segments, depth, item.Segments.Length - depth) : null;
    }

    private static string LowerFolder(Item item, int depth) => depth <= 0 ? "" : string.Join('/', item.Lower, 0, depth);

    private static string Parent(string folder) => folder.LastIndexOf('/') is var slash && slash < 0 ? "" : folder[..slash];

    private static string LastSegment(string folder) => folder[(folder.LastIndexOf('/') + 1)..];

    private static string Combine(string folder, string name) => folder.Length == 0 ? name : folder + "/" + name;
}
