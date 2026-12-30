using RonMods.Contracts;
using RonMods.Library;

namespace RonMods.Library.Tests;

internal sealed class SimulatedCrash : Exception;

internal sealed class FakePaths(string root) : IAppPaths
{
    public string DataRoot { get; } = Path.Combine(root, "data");
    public string GameLocalAppData { get; } = Path.Combine(root, "localappdata");

    /// <summary>Set to make the default follow the game folder, as it does for a game on another drive.</summary>
    public bool FollowGame { get; set; }

    public string? ProgramFolder { get; set; }
    public string? Unfit { get; set; }
    public string? OnlyInside { get; set; }
    public string? ProgramFolderProblem(string? gameRoot) => Unfit;
    public string LegacyLibraryRoot(string? gameRoot) => ProgramFolder is null ? DefaultLibraryRoot(gameRoot) : Path.Combine(root, "library");

    public string DefaultLibraryRoot(string? gameRoot) =>
        ProgramFolder is not null ? Path.Combine(ProgramFolder, "Library") :
        FollowGame && gameRoot is not null ? Path.Combine(Path.GetDirectoryName(gameRoot)!, "Mirrorgun", "Library") : Path.Combine(root, "library");
}

/// <summary>One temp folder per test, removed afterwards. Nothing outside it is touched.</summary>
public abstract class Sandbox : IDisposable
{
    private readonly List<ModStore> _stores = [];

    protected string Root { get; } = Path.Combine(Path.GetTempPath(), "ronmods-library-tests", Guid.NewGuid().ToString("N"));
    internal FakePaths Paths { get; }
    protected string Data(string name) => Path.Combine(Paths.DataRoot, name);
    protected string LibraryDir => Path.Combine(Root, "library");
    protected string ModsDir => Path.Combine(LibraryDir, "mods");
    /// <summary>A made-up game folder inside the sandbox; never a path outside it.</summary>
    protected string Game(string name) => Path.Combine(Root, "games", name);

    protected Sandbox()
    {
        Directory.CreateDirectory(Root);
        Paths = new FakePaths(Root);
    }

    public void Dispose()
    {
        foreach (var store in _stores) store.Dispose();
        try { Directory.Delete(Root, recursive: true); } catch (IOException) { }
    }

    /// <summary>A new store on the same folders: what the next start of the app sees.</summary>
    internal ModStore Open(bool load = true)
    {
        var store = new ModStore(Paths);
        _stores.Add(store);
        if (load) store.Load();
        return store;
    }

    internal static InstallTarget PakTarget(string fileName) => InstallTarget.Create(TargetRoot.Game, GameFolders.ManagedPaks + "/" + fileName);

    internal static (string Folder, List<ModFile> Files) Stage(ModStore store, params (string Path, string Content)[] entries)
    {
        var folder = store.CreateStagingFolder();
        var files = new List<ModFile>();
        foreach (var (path, content) in entries)
        {
            var full = Path.Combine(folder, path.Replace('/', Path.DirectorySeparatorChar));
            Directory.CreateDirectory(Path.GetDirectoryName(full)!);
            File.WriteAllText(full, content);
            var isPak = path.EndsWith(".pak", StringComparison.Ordinal);
            files.Add(new ModFile(path, isPak ? FileKind.Pak : FileKind.Document, isPak ? PakTarget(Path.GetFileName(path)) : null, content.Length, true));
        }
        return (folder, files);
    }

    internal static readonly ModSource NoSource = new(null, null, null, null, null);

    internal static ModPackage Add(ModStore store, string name, bool enable = true, string content = "pak-data")
    {
        var (folder, files) = Stage(store, ("a.pak", content), ("docs/readme.txt", "hi"));
        return store.AddMod(folder, name, "1.0", NoSource, files, enable);
    }

    /// <summary>True when every recorded file exists with the recorded size: the mod is complete on disk.</summary>
    internal static bool IsComplete(ModStore store, ModPackage mod) =>
        mod.Files.All(f => new FileInfo(store.GetSourcePath(mod, f)) is { Exists: true } info && info.Length == f.Size);

    internal static void CrashAt(ModStore store, string step) =>
        store.Fault = s => { if (s == step) throw new SimulatedCrash(); };
}
