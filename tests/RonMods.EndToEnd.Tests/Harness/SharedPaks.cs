using System.Reflection;
using System.Text.Json.Nodes;

namespace RonMods.EndToEnd.Tests;

/// <summary>
/// 1.2.0 and earlier could install paks as the library file itself under a second name (hard link, "save space"). This puts an installation
/// into that state, as the older program left it, and looks whether any pak is still like that.
/// </summary>
internal static class SharedPaks
{
    private static readonly Type Files = Type.GetType("RonMods.Deployment.RealFileSystem, RonMods.Deployment", throwOnError: true)!;

    private static object? Call(string method, params object[] arguments) =>
        Files.GetMethod(method, BindingFlags.Public | BindingFlags.Instance)!.Invoke(Activator.CreateInstance(Files, nonPublic: true), arguments);

    /// <summary>While the app is closed. A pak whose mod was updated since it was installed has no other name in the library any more.</summary>
    /// <returns>How many are shared now.</returns>
    public static int Make(GameSandbox sandbox)
    {
        var made = 0;
        foreach (var path in Directory.GetFiles(Path.Combine(sandbox.DataRoot, "deploy"), "manifest.json", SearchOption.AllDirectories))
        {
            var records = JsonNode.Parse(File.ReadAllText(path))!;
            foreach (var entry in records["Entries"]!.AsArray().Select(e => e!.AsObject()).Where(e => (string?)e["Kind"] is "Pak" or "LogicModPak" && !(bool)e["Found"]!))
            {
                var (source, installed) = ((string)entry["SourcePath"]!, sandbox.GameFile((string)entry["RelativePath"]!));
                if (!File.Exists(source) || !File.Exists(installed) || !File.ReadAllBytes(source).AsSpan().SequenceEqual(File.ReadAllBytes(installed))) continue;
                File.Delete(installed);
                Call("HardLink", source, installed);
                (entry["Linked"], entry["RequestedLink"], entry["MtimeTicks"]) = (true, true, File.GetLastWriteTimeUtc(source).Ticks);
                made++;
            }
            File.WriteAllText(path, records.ToJsonString());
        }
        var settings = Path.Combine(sandbox.DataRoot, "settings.json");
        var saved = JsonNode.Parse(File.ReadAllText(settings))!;
        saved["keepSeparateCopies"] = false;
        File.WriteAllText(settings, saved.ToJsonString());
        return made;
    }

    /// <summary>Paks in the game that are the same file as one in the library.</summary>
    public static IReadOnlyList<string> In(World world)
    {
        var library = Directory.GetFiles(Path.Combine(world.State.LibraryRoot, "mods"), "*.pak", SearchOption.AllDirectories).ToLookup(p => Path.GetFileName(p));
        return [.. Directory.GetFiles(world.Sandbox.GameFile(GameFolders.Paks), "*.pak", SearchOption.AllDirectories).Where(pak => library[Path.GetFileName(pak)].Any(p => (bool)Call("SameFile", p, pak)!))];
    }
}
