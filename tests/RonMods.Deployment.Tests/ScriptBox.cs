using RonMods.Contracts;

namespace RonMods.Deployment.Tests;

/// <summary>A sandbox with script mods and UE4SS. Files the player or a mod wrote have content beginning with "PLAYER".</summary>
internal sealed class ScriptBox : IDisposable
{
    public Sandbox Box { get; } = new();
    public Ue4ssLayout Layout { get; set; } = Ue4ssLayout.New;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public string Store => Path.Combine(Box.State, "player-files");
    public string Outdated(string folder) => Path.Combine(Store, folder, "_旧版");

    public string InMods(string path, Ue4ssLayout? layout = null) => Box.G(Ue4ssPaths.ModsRoot(layout ?? Layout) + "/" + path);
    public string InRoot(string path, Ue4ssLayout? layout = null) => Box.G(Ue4ssPaths.Root(layout ?? Layout) + "/" + path);
    public string Stored(string path) => Path.Combine(Store, path);

    /// <summary>One file of a script mod. The mod has one library folder per version.</summary>
    public DesiredFile Script(string mod, string version, string path, string content) =>
        Box.Want($"{mod}-{version}", $"ue4ss/Mods/{path}", FileKind.Ue4ssMod, $"{Ue4ssPaths.ModsRoot(Layout)}/{path}", content) with { ModId = Sandbox.IdOf(mod), ModName = mod };

    /// <summary>Same content on every call, without touching the library file again.</summary>
    private DesiredFile Fixed(string mod, string version, string path, string content)
    {
        var source = Path.Combine(Box.Library, "mods", $"{mod}-{version}", "ue4ss", "Mods", path.Replace('/', Path.DirectorySeparatorChar));
        if (!File.Exists(source)) return Script(mod, version, path, content);
        return new DesiredFile(Sandbox.IdOf(mod), mod, source, InstallTarget.Create(TargetRoot.Game, $"{Ue4ssPaths.ModsRoot(Layout)}/{path}"), FileKind.Ue4ssMod, new FileInfo(source).Length);
    }

    /// <summary>v1 and v2 differ in main.lua and config.lua, share util.lua; v2 has extra.lua and state.txt, v1 has old.lua.</summary>
    public DesiredFile[] Foo(string version = "v1", string folder = "Foo")
    {
        List<DesiredFile> files =
        [
            Fixed("Foo", version, $"{folder}/Scripts/main.lua", $"MOD main {version}"), Fixed("Foo", version, $"{folder}/Scripts/config.lua", $"MOD config {version}"),
            Fixed("Foo", version, $"{folder}/Scripts/util.lua", "MOD util"), Fixed("Foo", version, $"{folder}/enabled.txt", ""),
        ];
        if (version == "v1") files.Add(Fixed("Foo", version, $"{folder}/Scripts/old.lua", "MOD old"));
        if (version == "v2") files.AddRange([Fixed("Foo", version, $"{folder}/Scripts/extra.lua", "MOD extra"), Fixed("Foo", version, $"{folder}/state.txt", "MOD state v2")]);
        return [.. files];
    }

    public DesiredFile Core(string version, string relative, string content, bool belowRoot = true)
    {
        var target = belowRoot ? $"{Ue4ssPaths.Root(Layout)}/{relative}" : relative;
        var source = Path.Combine(Box.Library, "ue4ss", version, relative.Replace('/', Path.DirectorySeparatorChar));
        if (!File.Exists(source)) Sandbox.Outside(source, content);
        return new DesiredFile(Sandbox.IdOf("UE4SS"), "UE4SS", source, InstallTarget.Create(TargetRoot.Game, target), FileKind.Ue4ssCore, new FileInfo(source).Length);
    }

    public DesiredFile[] Loader(string version = "4") =>
    [
        Core(version, Ue4ssPaths.Proxy, $"MOD proxy {version}", belowRoot: false), Core(version, "UE4SS.dll", $"MOD dll {version}"),
        Core(version, "UE4SS-settings.ini", $"MOD settings {version}"), Core(version, "Mods/mods.txt", "MOD mods.txt"),
        Core(version, "Mods/BPModLoaderMod/Scripts/main.lua", "MOD bp"), Core(version, "Mods/shared/UEHelpers/UEHelpers.lua", "MOD helpers"),
    ];

    public Task<DeploymentResult> Apply(params DesiredFile[] files) => Box.Engine().ApplyAsync(files, null, Ct);
    public Task<DeploymentResult> Restore() => Box.Engine().RestoreAllAsync(null, Ct);

    /// <summary>From here on the kept files are on another volume than game and library.</summary>
    public void SplitVolumes() => Box.Fs.SameVolumeRule = (a, b) => a.StartsWith(Box.State, StringComparison.Ordinal) == b.StartsWith(Box.State, StringComparison.Ordinal);

    public static void Write(string path, string content) => Sandbox.Outside(path, content);

    /// <summary>Game, save folder, library and player files.</summary>
    public string Snapshot()
    {
        var kept = Directory.Exists(Store)
            ? Directory.GetFileSystemEntries(Store, "*", SearchOption.AllDirectories).Order(StringComparer.Ordinal)
                .Select(f => $"{Path.GetRelativePath(Store, f)} = {(Directory.Exists(f) ? "folder" : File.ReadAllText(f))}")
            : [];
        // A run just before midnight and one just after must compare equal.
        return System.Text.RegularExpressions.Regex.Replace(Box.Snapshot() + "\n--- kept\n" + string.Join('\n', kept), @"\d{4}-\d\d-\d\d", "DATE");
    }

    /// <summary>Every place in which a content is on disk, the library included.</summary>
    public string[] Places(string content) => [.. Contents()[content]];

    /// <summary>Path by content, of everything but the records (they are long, and no player file is in them).</summary>
    public ILookup<string, string> Contents() =>
        Directory.GetFiles(Box.Root, "*", SearchOption.AllDirectories).Where(f => new FileInfo(f).Length < 200).ToLookup(File.ReadAllText);

    public void AssertOnce(string label, params string[] contents)
    {
        var all = Contents();
        foreach (var content in contents)
        {
            var places = all[content].ToArray();
            Assert.True(places.Length == 1, $"{label}: '{content}' is in {places.Length} places: {string.Join(", ", places)}");
        }
    }

    public void Dispose() => Box.Dispose();
}
