namespace RonMods.EndToEnd.Tests;

/// <summary>What must be installed of UE4SS and of script mods, worked out from docs/UE4SS设计.md without asking the modules.</summary>
/// <param name="Layout">Null when script mods cannot run at all.</param>
/// <param name="Folders">Script folder name to its files (path inside it, content). Of two mods with other content under one name only the later one is installed.</param>
/// <param name="Loader">Our copy of UE4SS, paths relative to the folder of UE4SS.dll; dwmapi.dll under its bare name. Null when it must not be in the game.</param>
internal sealed record ScriptPlan(
    Ue4ssLayout? Layout,
    IReadOnlyDictionary<Guid, BlockReason> Blocked,
    IReadOnlyDictionary<string, IReadOnlyDictionary<string, byte[]>> Folders,
    IReadOnlyDictionary<string, byte[]>? Loader,
    bool SwitchesBpModLoaderOn)
{
    public const string LoaderFolder = "UE4SS";

    /// <summary>The mod each script folder comes from. Content does not tell: two mods can bring the same bytes.</summary>
    public IReadOnlyDictionary<string, Guid> Owners { get; init; } = new Dictionary<string, Guid>();

    public static readonly ScriptPlan Nothing = new(null, new Dictionary<Guid, BlockReason>(), new Dictionary<string, IReadOnlyDictionary<string, byte[]>>(), null, false);

    public static ScriptPlan Of(ManagerState state, TreeSnapshot baseline)
    {
        static string Win64(string path) => $"{Oracle.GameRoot}/{GameFolders.Binaries}/{path}";
        var enabled = Oracle.EnabledInOrder(state).Where(m => m.InstallFiles.Any(NeedsUe4ss)).ToList();
        if (enabled.Count == 0) return Nothing;

        bool inNew = baseline.Find(Win64("ue4ss/UE4SS.dll")) is not null, inOld = baseline.Find(Win64("UE4SS.dll")) is not null;
        var proxy = baseline.Find(Win64("dwmapi.dll")) is not null;
        BlockReason? all = null;
        Ue4ssLayout? layout = null;
        IReadOnlyDictionary<string, byte[]>? loader = null;
        bool hasBp = false, switchOn = false;
        if (inNew || inOld || proxy)
        {
            layout = inNew ? Ue4ssLayout.New : Ue4ssLayout.Old;
            var root = inNew ? "ue4ss/" : "";
            if (inNew == inOld || !proxy || baseline.Find(Win64(root + "UE4SS-settings.ini")) is null) all = BlockReason.Ue4ssBroken;
            hasBp = baseline.Find(Win64(root + "Mods/BPModLoaderMod/Scripts/main.lua")) is not null;
            var list = baseline.Find(Win64(root + "Mods/mods.txt"));
            switchOn = baseline.Find(Win64(root + "Mods/BPModLoaderMod/enabled.txt")) is null
                && (list is null || !System.Text.Encoding.UTF8.GetString(list.Bytes).Contains("BPModLoaderMod : 1", StringComparison.Ordinal));
        }
        else if (state.Ue4ss.Loader is { } ours)
        {
            var files = ours.InstallFiles.ToDictionary(f => f.Target!.RelativePath, f => File.ReadAllBytes(Path.Combine(state.LibraryRoot, "ue4ss", f.LibraryPath.Replace('/', Path.DirectorySeparatorChar))));
            layout = files.ContainsKey(GameFolders.Binaries + "/ue4ss/UE4SS.dll") ? Ue4ssLayout.New : Ue4ssLayout.Old;
            var root = Ue4ssPaths.Root(layout.Value) + "/";
            loader = files.ToDictionary(f => f.Key.StartsWith(root, StringComparison.Ordinal) ? f.Key[root.Length..] : "dwmapi.dll", f => f.Value);
            hasBp = loader.ContainsKey("Mods/BPModLoaderMod/Scripts/main.lua");
        }
        else all = BlockReason.Ue4ssMissing;

        var blocked = new Dictionary<Guid, BlockReason>();
        var folders = new Dictionary<string, IReadOnlyDictionary<string, byte[]>>(StringComparer.OrdinalIgnoreCase);
        var owners = new Dictionary<string, Guid>(StringComparer.OrdinalIgnoreCase);
        var free = false;
        var needsBp = false;
        var logicPaks = new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase);
        var shared = new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase);
        // From the last one down: a mod that has to make room for a later one takes no place itself.
        foreach (var mod in enabled.AsEnumerable().Reverse())
        {
            var own = mod.InstallFiles.Where(f => f.Kind == FileKind.Ue4ssMod && Ue4ssPaths.ModFolder(f.Target!) is not null)
                .GroupBy(f => Ue4ssPaths.ModFolder(f.Target!)!, f => (Path: Ue4ssPaths.PathInModFolder(f.Target!)!, Bytes: File.ReadAllBytes(Oracle.LibraryFile(state, mod, f))))
                .ToDictionary(g => g.Key, g => g.ToDictionary(f => f.Path, f => f.Bytes, StringComparer.OrdinalIgnoreCase));
            var logic = mod.InstallFiles.Any(f => f.Kind == FileKind.LogicModPak);
            if (all is { } reason) blocked[mod.Id] = reason;
            else if (logic && !hasBp) blocked[mod.Id] = BlockReason.BpModLoaderMissing;
            else if (own.Any(f => folders.TryGetValue(f.Key, out var other) && !SameFolder(f.Value, other)) || Files(FileKind.LogicModPak).Any(f => IsOther(logicPaks, f)) || Files(FileKind.Ue4ssMod).Any(f => IsOther(shared, f))) blocked[mod.Id] = BlockReason.Conflict;
            else
            {
                foreach (var (path, bytes) in Files(FileKind.LogicModPak)) logicPaks[path] = bytes;
                foreach (var (path, bytes) in Files(FileKind.Ue4ssMod)) shared[path] = bytes;
                free = true;
                needsBp |= logic;
                foreach (var (name, files) in own)
                    if (folders.TryAdd(name, files)) owners[name] = mod.Id;
            }

            IEnumerable<(string, byte[])> Files(FileKind kind) => mod.InstallFiles.Where(f => f.Kind == kind && (kind == FileKind.LogicModPak || Ue4ssPaths.ModFolder(f.Target!) is null))
                .Select(f => (f.Target!.RelativePath, File.ReadAllBytes(Oracle.LibraryFile(state, mod, f))));
            static bool IsOther(Dictionary<string, byte[]> taken, (string Path, byte[] Bytes) file) => taken.TryGetValue(file.Path, out var there) && !there.AsSpan().SequenceEqual(file.Bytes);
        }
        // UE4SS runs with the settings of the last mod that brought some beside a UE4SS of its own.
        if (loader is not null)
            foreach (var mod in Oracle.EnabledInOrder(state).Where(m => !blocked.ContainsKey(m.Id)))
                if (SettingsIn(state, mod, layout!.Value) is { } settings) loader = new Dictionary<string, byte[]>(loader) { ["UE4SS-settings.ini"] = settings };
        return new ScriptPlan(all is null ? layout : null, blocked, folders, free ? loader : null, free && loader is null && needsBp && switchOn) { Owners = owners };
    }

    /// <summary>Whatever stands in enabled.txt; nobody reads it.</summary>
    private static bool SameFolder(IReadOnlyDictionary<string, byte[]> a, IReadOnlyDictionary<string, byte[]> b) =>
        a.Count == b.Count && a.All(f => b.TryGetValue(f.Key, out var other) && (f.Key == "enabled.txt" || f.Value.AsSpan().SequenceEqual(other)));

    /// <summary>Looks at the folder of the mod, not at what the manager has noted about it.</summary>
    private static byte[]? SettingsIn(ManagerState state, ModPackage mod, Ue4ssLayout layout)
    {
        var folder = Path.Combine(state.LibraryRoot, "mods", mod.FolderName);
        if (!Directory.Exists(folder)) return null;
        return Directory.GetFiles(folder, "UE4SS-settings.ini", SearchOption.AllDirectories).Where(f => File.Exists(Path.Combine(Path.GetDirectoryName(f)!, "UE4SS.dll")) || !mod.Files.Any(l => l.LibraryPath.EndsWith("UE4SS.dll", StringComparison.Ordinal)))
            .OrderByDescending(f => (Path.GetFileName(Path.GetDirectoryName(f)) == "ue4ss") == (layout == Ue4ssLayout.New)).Select(File.ReadAllBytes).FirstOrDefault();
    }

    public static bool NeedsUe4ss(ModFile file) => file.Kind is FileKind.Ue4ssMod or FileKind.LogicModPak;

    public static string Key(Ue4ssLayout layout, string folder, string path) => Oracle.GameRoot + "/" + (folder == LoaderFolder
        ? path == "dwmapi.dll" ? $"{GameFolders.Binaries}/dwmapi.dll" : $"{Ue4ssPaths.Root(layout)}/{path}"
        : $"{Ue4ssPaths.ModsRoot(layout)}/{folder}/{path}");

    public IReadOnlyDictionary<string, byte[]>? FilesOf(string folder) => folder == LoaderFolder ? Loader : Folders.GetValueOrDefault(folder);

    /// <summary>Everything of UE4SS and the script folders that must be in the game, before the player's own versions are considered.</summary>
    public IEnumerable<(string Key, byte[] Bytes, string Why)> Expected()
    {
        if (Layout is not { } layout) yield break;
        foreach (var (folder, files) in Folders.Append(new(LoaderFolder, Loader ?? new Dictionary<string, byte[]>())))
            foreach (var (path, bytes) in files)
                yield return (Key(layout, folder, path), bytes, $"{folder}/{path} from the library");
        if (SwitchesBpModLoaderOn) yield return (Key(layout, "BPModLoaderMod", "enabled.txt"), [], "the file that switches BPModLoaderMod on");
    }
}

internal enum Whereabouts { InGame, Stored, Outdated }

/// <summary>One file the player changed (Original is what the mod brought) or a mod wrote at run time (Original is null).</summary>
internal sealed class PlayerFile(string folder, string path, byte[] bytes, byte[]? original, byte[]? loaderDll)
{
    public string Folder { get; } = folder;
    public string Path { get; } = path;
    public byte[] Bytes { get; } = bytes;
    public byte[]? Original { get; set; } = original;
    /// <summary>For UE4SS-settings.ini: the UE4SS.dll it was used with.</summary>
    public byte[]? LoaderDll { get; } = loaderDll;
    public Whereabouts Where { get; set; }
    public override string ToString() => $"{Folder}/{Path} \"{Content.Describe(Bytes)}\"";
}

/// <summary>
/// Remembers every file the player changed in a script folder or of UE4SS, and says after each operation where it has to
/// be by the table in docs/UE4SS设计.md 3.5: in the game, kept, or kept as outdated. Always exactly once.
/// </summary>
internal sealed class PlayerFiles(GameSandbox sandbox)
{
    private readonly List<PlayerFile> _files = [];
    private int _counter;

    /// <summary>The player's own ronbank.ini, once it was changed.</summary>
    public byte[]? RonbankSettings { get; set; }

    /// <summary>The player's own ReShade.ini, once it was changed.</summary>
    public byte[]? ReShadeSettings { get; set; }

    /// <summary>Presets the player changed in the game, by file name; only while the mod brings the version they were made from.</summary>
    public Dictionary<string, byte[]> Presets { get; } = [];

    public ScriptPlan Installed { get; private set; } = ScriptPlan.Nothing;
    public IReadOnlyList<PlayerFile> All => _files;

    public static string StoreOf(string folder) => $"data/deploy/player-files/{folder}/";

    /// <summary>The player saves a file in the game folder: one of the mod's, or a new one as the mod itself would write it.</summary>
    public PlayerFile Write(string folder, string path)
    {
        var mods = Installed.FilesOf(folder) ?? throw new InvalidOperationException($"{folder} is not installed.");
        var key = ScriptPlan.Key(Installed.Layout!.Value, folder, path);
        var bytes = Content.Bytes(path, $"player {++_counter} {folder}/{path}", 11, 150 + _counter % 50);
        var before = _files.FirstOrDefault(f => f.Where == Whereabouts.InGame && f.Folder == folder && f.Path == path);
        var file = new PlayerFile(folder, path, bytes, before?.Original ?? mods.GetValueOrDefault(path), folder == ScriptPlan.LoaderFolder ? Installed.Loader!["UE4SS.dll"] : null);
        if (before is not null) _files.Remove(before);
        _files.Add(file);
        FileTools.Write(sandbox.GameFile(key[(Oracle.GameRoot.Length + 1)..]), bytes);
        return file;
    }

    /// <summary>The player deletes a file; with it goes their version.</summary>
    public void Delete(string folder, string path)
    {
        File.Delete(sandbox.GameFile(ScriptPlan.Key(Installed.Layout!.Value, folder, path)[(Oracle.GameRoot.Length + 1)..]));
        _files.RemoveAll(f => f.Where == Whereabouts.InGame && f.Folder == folder && f.Path == path);
    }

    private readonly HashSet<string> _updated = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>The mod with these folders was updated in the library. The next apply brings the author's settings.</summary>
    public void Updated(IEnumerable<string> folders) => _updated.UnionWith(folders);

    /// <summary>The mod with these folders was removed, and with it everything that was kept for it.</summary>
    public void Forget(IEnumerable<string> folders)
    {
        var gone = folders.ToHashSet(StringComparer.OrdinalIgnoreCase);
        _files.RemoveAll(f => gone.Contains(f.Folder));
        _updated.ExceptWith(gone);
    }

    /// <summary>As <see cref="Settle"/>, for an apply: settings of updated mods go, and what a mod made makes room for a file the new version brings.</summary>
    public void SettleApplied(ScriptPlan now)
    {
        _files.RemoveAll(f => f.Where != Whereabouts.Outdated && f.Original is not null && _updated.Contains(f.Folder) && MaySurviveAnUpdate(f.Folder, f.Path));
        foreach (var file in _files.Where(f => f.Where != Whereabouts.Outdated && _updated.Contains(f.Folder) && now.FilesOf(f.Folder)?.ContainsKey(f.Path) == true && MaySurviveAnUpdate(f.Folder, f.Path))) file.Where = Whereabouts.Outdated;
        _updated.Clear();
        Settle(now);
    }

    /// <summary>Tells what is in the game after an operation.</summary>
    public void Settle(ScriptPlan now)
    {
        foreach (var file in _files.Where(f => f.Where != Whereabouts.Outdated))
        {
            if (now.FilesOf(file.Folder) is not { } mods) file.Where = Whereabouts.Stored;
            else
            {
                var brought = mods.GetValueOrDefault(file.Path);
                var editable = MaySurviveAnUpdate(file.Folder, file.Path) && (file.LoaderDll is null || file.LoaderDll.AsSpan().SequenceEqual(now.Loader!["UE4SS.dll"]));
                var fits = editable || (brought is null ? file.Original is null : file.Original is not null && file.Original.AsSpan().SequenceEqual(brought));
                file.Where = fits ? Whereabouts.InGame : Whereabouts.Outdated;
                if (fits && brought is not null) file.Original = brought;
            }
        }
        // Code changed in another version comes back with exactly that version.
        foreach (var group in _files.Where(f => f.Where == Whereabouts.Outdated && !MaySurviveAnUpdate(f.Folder, f.Path)).GroupBy(f => (f.Folder, f.Path)).ToList())
        {
            if (now.FilesOf(group.Key.Folder)?.GetValueOrDefault(group.Key.Path) is not { } brought) continue;
            if (Installed.FilesOf(group.Key.Folder)?.GetValueOrDefault(group.Key.Path)?.AsSpan().SequenceEqual(brought) == true) continue;
            if (_files.Any(f => f.Where == Whereabouts.InGame && (f.Folder, f.Path) == group.Key)) continue;
            if (group.LastOrDefault(f => f.Original is not null && f.Original.AsSpan().SequenceEqual(brought)) is { } back) back.Where = Whereabouts.InGame;
        }
        Installed = now;
    }

    /// <summary>One mod was taken out of the game at once; nothing takes its place before the next apply.</summary>
    public void SettleWithout(IEnumerable<string> folders)
    {
        var gone = folders.ToHashSet(StringComparer.OrdinalIgnoreCase);
        Settle(Installed with { Folders = Installed.Folders.Where(f => !gone.Contains(f.Key)).ToDictionary(f => f.Key, f => f.Value, StringComparer.OrdinalIgnoreCase) });
    }

    // 3.4, "editable", written down a second time on purpose.
    private static bool MaySurviveAnUpdate(string folder, string path)
    {
        if (folder == ScriptPlan.LoaderFolder) return path == "UE4SS-settings.ini";
        var name = System.IO.Path.GetFileName(path).ToLowerInvariant();
        if (name == "enabled.txt" || name.StartsWith("readme", StringComparison.Ordinal) || name.StartsWith("license", StringComparison.Ordinal) || name.StartsWith("changelog", StringComparison.Ordinal)) return false;
        return System.IO.Path.GetExtension(name) switch
        {
            ".ini" or ".cfg" or ".json" or ".txt" => true,
            ".lua" => new[] { "config", "settings", "options", "keys", "override", "state" }.Any(name.Contains),
            _ => false,
        };
    }

    public IEnumerable<(string Key, byte[] Bytes, string Why)> InGame() => _files.Where(f => f.Where == Whereabouts.InGame)
        .Select(f => (ScriptPlan.Key(Installed.Layout!.Value, f.Folder, f.Path), f.Bytes, "the player's version"));

    public TreeSnapshot Everywhere() => TreeSnapshot.Capture((Oracle.GameRoot, sandbox.GameRoot), ("library", sandbox.LibraryRoot), ("data", sandbox.DataRoot));

    /// <param name="onlyOnce">Do not ask where: after an interrupted run both the old and the new place are right.</param>
    public IReadOnlyList<string> Problems(bool onlyOnce = false)
    {
        if (_files.Count == 0) return [];
        var problems = new List<string>();
        var tree = Everywhere();
        foreach (var file in _files)
        {
            var places = tree.WithContent(file.Bytes).Select(f => f.Key).ToList();
            var store = StoreOf(file.Folder);
            var right = places.Count == 1 && (onlyOnce || file.Where switch
            {
                Whereabouts.InGame => places[0] == ScriptPlan.Key(Installed.Layout!.Value, file.Folder, file.Path),
                Whereabouts.Stored => places[0] == store + file.Path,
                _ => places[0].StartsWith(store + "_旧版/", StringComparison.Ordinal) && places[0].EndsWith("/" + file.Path, StringComparison.Ordinal),
            });
            if (!right) problems.Add($"{file} should be once, {file.Where}; it is at: {string.Join(", ", places.DefaultIfEmpty("NOWHERE (lost)"))}");
        }
        return problems;
    }
}
