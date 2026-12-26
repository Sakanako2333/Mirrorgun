using System.Text;

namespace RonMods.EndToEnd.Tests;

/// <summary>
/// UE4SS itself as the player downloads it, or as it lies in the game when it was put in by hand. The dlls are empty
/// except for a label: only their names and sizes matter to the manager.
/// </summary>
internal static class ScriptArchives
{
    public const string Win64 = GameFolders.Binaries + "/";
    public const string BpEnabled = "Mods/BPModLoaderMod/enabled.txt";

    /// <summary>The two official releases, with their real sizes. 20 MB each, so only for scenarios about versions.</summary>
    public static ModArchive Official(string version)
    {
        var release = Ue4ssPaths.KnownReleases.Single(r => r.Version == version);
        return Loader(version, release.Layout, (int)release.DllSize, (int)release.ProxySize);
    }

    /// <summary>A build nobody knows, small enough to be copied hundreds of times.</summary>
    public static ModArchive Small(Ue4ssLayout layout, string version = "test") => Loader($"{version}-{layout}", layout, 4000, 1500);

    private static ModArchive Loader(string version, Ue4ssLayout layout, int dll, int proxy) =>
        new("ue4ss-" + version, $"UE4SS_v{version}.zip", "", [.. LoaderFiles(version, layout, dll, proxy).Select(f => new ArchiveEntry(f.Key, f.Value, null, Place.NotInstalled))]);

    /// <summary>Paths relative to Win64.</summary>
    public static IReadOnlyDictionary<string, byte[]> LoaderFiles(string version, Ue4ssLayout layout, int dll = 4000, int proxy = 1500, bool bpModLoaderOn = true)
    {
        var root = layout == Ue4ssLayout.New ? "ue4ss/" : "";
        byte[] Label(string path) => Content.Bytes(path, $"ue4ss {version}:{path}", 3, 200);
        var files = new Dictionary<string, byte[]>(StringComparer.Ordinal)
        {
            ["dwmapi.dll"] = Blank($"ue4ss {version}:dwmapi.dll", proxy),
            [root + "UE4SS.dll"] = Blank($"ue4ss {version}:UE4SS.dll", dll),
            [root + "Mods/mods.txt"] = Encoding.UTF8.GetBytes($"; of {version}, written by its owner\r\nBPModLoaderMod : {(bpModLoaderOn ? 1 : 0)}\r\nKeybinds : 1\r\n"),
        };
        foreach (var path in new[] { "UE4SS-settings.ini", "Mods/BPModLoaderMod/Scripts/main.lua", "Mods/Keybinds/Scripts/main.lua", "Mods/shared/Types.lua", "Mods/shared/UEHelpers/UEHelpers.lua" })
            files[root + path] = Label(root + path);
        return files;
    }

    private static byte[] Blank(string label, int size)
    {
        var bytes = new byte[size];
        Encoding.UTF8.GetBytes("MZ" + Content.Tag + label + "|").CopyTo(bytes, 0);
        return bytes;
    }

    /// <summary>One script mod with many files, so that a run on it takes long enough to be killed in the middle.</summary>
    public static ModArchive Big(string version, int files)
    {
        var builder = new ModArchiveCatalog.Builder("bigscript" + version, 7);
        return new("bigscript" + version, $"Big Script-9900-{version}-0-179000000{version}.zip", "", [
            .. Enumerable.Range(0, files).Select(i => builder.Script($"Big/Scripts/part_{i:000}.lua")),
            .. Enumerable.Range(0, files / 4).Select(i => builder.Script($"Big/Config/config_{i:000}.ini")),
            builder.Script("Big/Scripts/main.lua"), builder.Script("Big/enabled.txt"),
            builder.LogicMod("LogicMods/Big.pak", ["ReadyOrNot/Content/Mods/Big/ModActor.uasset"]),
            builder.Pak("Paks/pakchunk99-Mods_Big_P.pak", ModArchiveCatalog.RootMount, ["ReadyOrNot/Content/Mods/Big/Menu.uasset"]),
        ]);
    }
}
