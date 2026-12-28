using System.Diagnostics;
using System.Text.Json;

namespace RonMods.App.Tests;

/// <param name="Type">Vortex keeps one record per mod type and folder.</param>
/// <param name="Mods">Lowest priority first, each with the folder below <paramref name="Folder"/> it goes to.</param>
internal sealed record VortexTarget(string Type, string Folder, params (string Mod, string Target)[] Mods);

/// <summary>
/// Leaves the game folder the way Vortex 2.12 does: links or moved files, tags in the folders it made, backups of replaced
/// game files, and its records. RONMODS_VORTEX can name a script with the real deployment code of Vortex (called with
/// "deploy" or "purge" and the file with the settings below), to check that this stand-in is still like it.
/// </summary>
internal sealed class VortexDeployer(string method, string staging, IReadOnlyList<VortexTarget> targets)
{
    public static readonly string[] Methods = ["hardlink_activator", "symlink_activator", "symlink_activator_elevated", "move_activator"];
    private const string Instance = "test-instance";
    private static readonly string Tag = OperatingSystem.IsWindows() ? "__folder_managed_by_vortex" : ".__folder_managed_by_vortex";
    private const string Backup = ".vortex_backup";
    private const string Moved = ".vortex_lnk";
    private static readonly JsonSerializerOptions Json = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase, WriteIndented = true };

    private sealed record Entry(string RelPath, string Source, string Target, long Time);
    private sealed record Record(string Instance, int Version, string DeploymentMethod, string GameId, long DeploymentTime, string StagingPath, string TargetPath, IReadOnlyList<Entry> Files);

    private static string RecordFile(VortexTarget target) => Path.Combine(target.Folder, target.Type.Length > 0 ? $"vortex.deployment.{target.Type}.json" : "vortex.deployment.json");

    public void Deploy()
    {
        File.WriteAllText(Path.Combine(staging, "__vortex_staging_folder"), JsonSerializer.Serialize(new { instance = Instance, game = "readyornot" }));
        if (RunReal("deploy")) return;
        foreach (var target in targets)
        {
            Directory.CreateDirectory(target.Folder);
            // What a later mod brings as well is deployed from there only, and no record says so.
            var files = new Dictionary<string, Entry>(StringComparer.OrdinalIgnoreCase);
            foreach (var (mod, below) in target.Mods)
            {
                var root = Path.Combine(staging, mod);
                foreach (var file in Directory.GetFiles(root, "*", SearchOption.AllDirectories))
                {
                    var relative = Path.GetRelativePath(root, file);
                    files[Path.Combine(below, relative)] = new(relative, mod, below, new DateTimeOffset(File.GetLastWriteTimeUtc(file)).ToUnixTimeSeconds() * 1000);
                }
            }
            foreach (var (place, entry) in files)
            {
                var source = Path.Combine(staging, entry.Source, entry.RelPath);
                var link = Path.Combine(target.Folder, place);
                MakeFolder(Path.GetDirectoryName(link)!);
                if (File.Exists(link)) File.Move(link, link + Backup);
                switch (method)
                {
                    case "hardlink_activator": HardLink(source, link); break;
                    case "move_activator":
                        File.WriteAllText(source + Moved, JsonSerializer.Serialize(new { target = link }));
                        File.Move(source, link);
                        break;
                    default: File.CreateSymbolicLink(link, source); break;
                }
            }
            File.WriteAllText(RecordFile(target), JsonSerializer.Serialize(
                new Record(Instance, 1, method, "readyornot", DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(), staging, target.Folder, [.. files.Values]), Json));
        }
    }

    /// <summary>Only what is still its own, as Vortex does: the same file object, a link into its folder, or what it moved.</summary>
    public void Purge()
    {
        if (RunReal("purge")) return;
        foreach (var target in targets)
        {
            var record = JsonSerializer.Deserialize<Record>(File.ReadAllText(RecordFile(target)), Json)!;
            foreach (var entry in record.Files)
            {
                var source = Path.Combine(staging, entry.Source, entry.RelPath);
                var link = Path.Combine(target.Folder, entry.Target, entry.RelPath);
                if (method == "move_activator")
                {
                    if (File.Exists(link)) File.Move(link, source);
                    File.Delete(source + Moved);
                }
                else if (method == "hardlink_activator" ? IsSame(source, link) : new FileInfo(link).LinkTarget == source) File.Delete(link);
            }
            File.Delete(RecordFile(target));
            foreach (var backup in Directory.GetFiles(target.Folder, "*" + Backup, SearchOption.AllDirectories))
                if (!File.Exists(backup[..^Backup.Length])) File.Move(backup, backup[..^Backup.Length]);
            CleanUp(target.Folder, false);
        }
    }

    private static void MakeFolder(string folder)
    {
        if (Directory.Exists(folder)) return;
        MakeFolder(Path.GetDirectoryName(folder)!);
        Directory.CreateDirectory(folder);
        File.WriteAllText(Path.Combine(folder, Tag), "This directory was created by Vortex deployment and will be removed during purging if it's empty");
    }

    private static void CleanUp(string folder, bool made)
    {
        made |= File.Exists(Path.Combine(folder, Tag));
        foreach (var sub in Directory.GetDirectories(folder)) CleanUp(sub, made);
        if (!made || Directory.EnumerateFileSystemEntries(folder).Any(e => Path.GetFileName(e) != Tag)) return;
        File.Delete(Path.Combine(folder, Tag));
        Directory.Delete(folder);
    }

    /// <summary>Good enough here: every file has content of its own, so the same bytes are the same file.</summary>
    private static bool IsSame(string source, string link) => File.Exists(link) && File.ReadAllBytes(source).AsSpan().SequenceEqual(File.ReadAllBytes(link));

    private static void HardLink(string source, string link)
    {
        if (OperatingSystem.IsWindows()) Start("cmd", "/c", "mklink", "/H", link, source);
        else Start("ln", source, link);
    }

    private bool RunReal(string what)
    {
        if (Environment.GetEnvironmentVariable("RONMODS_VORTEX") is not { Length: > 0 } script) return false;
        var spec = staging + ".json";
        File.WriteAllText(spec, JsonSerializer.Serialize(new
        {
            method, instance = Instance, staging,
            types = targets.Select(t => new { type = t.Type, path = t.Folder, mods = t.Mods.Select(m => new { name = m.Mod, target = m.Target }) })
        }));
        Start("node", script, what, spec);
        return true;
    }

    private static void Start(string program, params string[] arguments)
    {
        using var process = Process.Start(new ProcessStartInfo(program, arguments) { RedirectStandardError = true, RedirectStandardOutput = true, CreateNoWindow = true })!;
        var error = process.StandardError.ReadToEndAsync();
        var output = process.StandardOutput.ReadToEnd();
        process.WaitForExit();
        Assert.True(process.ExitCode == 0, $"{program} {string.Join(' ', arguments)}: {output}{error.Result}");
    }
}
