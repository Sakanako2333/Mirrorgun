using System.Text.Json;
using RonMods.Contracts;

namespace RonMods.Deployment.Tests;

/// <summary>Dlls of mods beside the game's exe. What the manager decides beforehand is tested end to end; this is the last line.</summary>
public class GameDllTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static DesiredFile File(Sandbox box, string mod, string name) => box.Want(mod, name, FileKind.GameDll, $"{GameFolders.Binaries}/{name}");

    private static DesiredFile Pak(Sandbox box) => box.Want("P", "x.pak", FileKind.Pak, $"{GameFolders.ManagedPaks}/0001-P/x.pak");

    [Fact]
    public async Task A_text_of_the_player_stays_and_only_that_file_is_left_out()
    {
        using var box = new Sandbox();
        DesiredFile[] files = [File(box, "A", "version.dll"), File(box, "A", "README.md")];
        Sandbox.Outside(InGame(box, "README.md"), "PLAYER");
        await box.Engine().ApplyAsync(files, null, Ct);
        var preview = box.Engine().Preview(files);
        Assert.False(preview.NeedsApply);
        Assert.Equal(files[1].Target, Assert.Single(preview.Skipped).Target);
        Assert.Equal([files[0].Target], box.Engine().ManagedTargets);
        await box.Engine().ApplyAsync([], null, Ct);
        Assert.Equal("PLAYER", System.IO.File.ReadAllText(InGame(box, "README.md")));
        Assert.False(System.IO.File.Exists(InGame(box, "version.dll")));
    }

    private static string InGame(Sandbox box, string name) => box.G($"{GameFolders.Binaries}/{name}");
    private static string Stored(Sandbox box, string mod, string name) => Path.Combine(box.State, "player-files", GameDllPaths.StoreFolder(mod), name);

    /// <summary>What lay there before the mod may be anybody's, also when a new version brings a file of that name.</summary>
    [Fact]
    public async Task A_file_that_a_new_version_brings_replaces_the_players_with_a_backup()
    {
        using var box = new Sandbox();
        var dll = File(box, "A", "version.dll");
        Sandbox.Outside(InGame(box, "a.ini"), "PLAYER");
        await box.Engine().ApplyAsync([dll], null, Ct);
        DesiredFile[] newer = [dll, File(box, "A", "a.ini")];
        Assert.True(Assert.Single(box.Engine().Preview(newer).Steps).BacksUpOriginal);
        await box.Engine().ApplyAsync(newer, null, Ct);
        Assert.StartsWith("MOD A", System.IO.File.ReadAllText(InGame(box, "a.ini")));
        await box.Engine().ApplyAsync([], null, Ct);
        Assert.Equal("PLAYER", System.IO.File.ReadAllText(InGame(box, "a.ini")));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Settings_of_one_name_are_kept_apart_for_each_mod(bool atOnce)
    {
        using var box = new Sandbox();
        DesiredFile[] a = [File(box, "A", "version.dll"), File(box, "A", "settings.ini")], b = [File(box, "B", "version.dll"), File(box, "B", "settings.ini")];
        async Task Use(DesiredFile[] files)
        {
            if (!atOnce) await box.Engine().ApplyAsync([], null, Ct);
            await box.Engine().ApplyAsync(files, null, Ct);
        }
        string Now() => System.IO.File.ReadAllText(InGame(box, "settings.ini"));
        await Use(a);
        var original = Now();
        System.IO.File.WriteAllText(InGame(box, "settings.ini"), "PLAYER a");
        await Use(b);
        Assert.Equal(System.IO.File.ReadAllText(b[1].SourcePath), Now());
        Assert.Equal("PLAYER a", System.IO.File.ReadAllText(Stored(box, "A", "settings.ini")));
        System.IO.File.WriteAllText(InGame(box, "settings.ini"), "PLAYER b");
        await Use(a);
        Assert.Equal("PLAYER a", Now());
        Assert.False(System.IO.File.Exists(Stored(box, "A", "settings.ini")));
        await Use(b);
        Assert.Equal("PLAYER b", Now());
        await box.Engine().DeletePlayerFilesOfModAsync(GameDllPaths.StoreFolder("A"), Ct);
        Assert.False(System.IO.File.Exists(Stored(box, "A", "settings.ini")));
        await Use([]);
        Assert.Equal("PLAYER b", System.IO.File.ReadAllText(Stored(box, "B", "settings.ini")));
        Assert.False(System.IO.File.Exists(InGame(box, "settings.ini")));
        Assert.NotEqual("PLAYER a", original);
    }

    [Fact]
    public async Task A_dll_with_other_content_but_the_same_size_and_time_is_not_deleted()
    {
        using var box = new Sandbox();
        await box.Engine().ApplyAsync([File(box, "A", "version.dll")], null, Ct);
        var path = InGame(box, "version.dll");
        var (time, text) = (System.IO.File.GetLastWriteTimeUtc(path), System.IO.File.ReadAllText(path));
        var other = new string('x', text.Length);
        System.IO.File.WriteAllText(path, other);
        System.IO.File.SetLastWriteTimeUtc(path, time);
        await box.Engine().ApplyAsync([], null, Ct);
        Assert.False(System.IO.File.Exists(path));
        Assert.Contains(Directory.GetFiles(box.Root, "*", SearchOption.AllDirectories), f => System.IO.File.ReadAllText(f) == other);
    }

    [Fact]
    public async Task ReShade_ronbank_and_UE4SS_stay_beside_it()
    {
        using var box = new ReShadeBox();
        DesiredFile[] tools = [.. box.Core(), .. box.Bank.Loader(), .. box.Scripts.Loader()];
        var dll = File(box.Box, "A", "version.dll");
        await box.Box.Engine().ApplyAsync([.. tools, dll], null, Ct);
        Assert.All(tools, f => Assert.True(System.IO.File.Exists(box.Box.G(f.Target.RelativePath)), f.Target.RelativePath));
        await box.Box.Engine().ApplyAsync(tools, null, Ct);
        Assert.False(System.IO.File.Exists(InGame(box.Box, "version.dll")));
        Assert.All(tools, f => Assert.True(System.IO.File.Exists(box.Box.G(f.Target.RelativePath)), f.Target.RelativePath));
        await box.Box.Engine().ApplyAsync([dll], null, Ct);
        Assert.Equal([dll.Target], box.Box.Engine().ManagedTargets);
    }

    /// <summary>1.2.0 reads the whole file before it looks at the version; an entry with a kind it does not know would make the records "damaged".</summary>
    [Fact]
    public async Task Records_have_version_4_only_with_such_a_dll()
    {
        using var box = new Sandbox();
        int VersionOf() { using var json = JsonDocument.Parse(System.IO.File.ReadAllText(box.ManifestFile)); return json.RootElement.GetProperty("Version").GetInt32(); }
        await box.Engine().ApplyAsync([Pak(box)], null, Ct);
        Assert.Equal(1, VersionOf());
        await box.Engine().ApplyAsync([Pak(box), File(box, "A", "version.dll")], null, Ct);
        Assert.Equal(4, VersionOf());
        using (var json = JsonDocument.Parse(System.IO.File.ReadAllText(box.ManifestFile)))
            Assert.Equal("Pak", Assert.Single(json.RootElement.GetProperty("Entries").EnumerateArray()).GetProperty("Kind").GetString());
        Assert.Equal(2, box.Engine().ManagedTargets.Count);
        await box.Engine().ApplyAsync([Pak(box)], null, Ct);
        Assert.Equal(1, VersionOf());
    }

    [Theory]
    [InlineData("dxgi.dll")]
    [InlineData("ue4ss/UE4SS.dll")]
    [InlineData("steam_api64.dll")]
    public async Task Names_of_others_are_refused(string name)
    {
        using var box = new Sandbox();
        await Assert.ThrowsAsync<DeploymentException>(() => box.Engine().ApplyAsync([File(box, "A", name)], null, Ct));
        Assert.False(System.IO.File.Exists(box.G($"{GameFolders.Binaries}/{name}")));
    }
}
