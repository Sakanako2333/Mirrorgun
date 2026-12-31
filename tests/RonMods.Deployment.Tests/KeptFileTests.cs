using RonMods.Contracts;

namespace RonMods.Deployment.Tests;

/// <summary>Old files that runs left in the library: listed, put back or deleted when the player says so, and never by themselves.</summary>
public class KeptFileTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;
    private const string PlayersPak = GameFolders.ManagedPaks + "/0001-MapMod/x.pak";

    /// <summary>The player copied a pak over one of ours, and the next apply moved it out of the way.</summary>
    private static async Task<SetAsideEntry> OverwrittenPak(Sandbox box)
    {
        var pak = box.Pak(1, "MapMod");
        await box.Engine().ApplyAsync([pak], null, Ct);
        Sandbox.Outside(box.G(PlayersPak), "the player's own pak");
        await box.Engine().ApplyAsync([pak], null, Ct);
        return Assert.Single(box.Engine().Superseded);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task What_was_replaced_is_listed_and_goes_back_to_its_place_once_that_is_free(bool otherVolume)
    {
        using var box = new Sandbox();
        if (otherVolume) box.SplitVolumes();
        var entry = await OverwrittenPak(box);
        Assert.Equal(["Game/" + PlayersPak], entry.Files);
        Assert.Equal("the player's own pak".Length, entry.TotalSize);
        Assert.Equal("the player's own pak", File.ReadAllText(Path.Combine(entry.Folder, entry.Files[0])));
        Assert.InRange(entry.CreatedAt, DateTimeOffset.Now.AddMinutes(-2), DateTimeOffset.Now.AddSeconds(2));
        Assert.Empty(box.Engine().SetAside);

        await box.Engine().RestoreAllAsync(null, Ct);
        Assert.Single(box.Engine().Superseded);
        var result = await box.Engine().PutBackSupersededAsync(entry.Id, null, Ct);

        Assert.Equal(1, result.Restored);
        Assert.Empty(result.Warnings);
        Assert.Equal("the player's own pak", File.ReadAllText(box.G(PlayersPak)));
        Assert.Empty(box.Engine().Superseded);
        Assert.False(Directory.Exists(box.Superseded));
        await Assert.ThrowsAsync<DeploymentException>(() => box.Engine().PutBackSupersededAsync(entry.Id, null, Ct));
    }

    [Fact]
    public async Task A_file_whose_place_is_taken_stays_and_nothing_is_overwritten()
    {
        using var box = new Sandbox();
        var bank = box.Bank("GunSounds");
        await box.Engine().ApplyAsync([bank], null, Ct);
        Sandbox.Outside(box.G(Sandbox.WeaponsBank), "weapons bank of game version 2");
        await box.Engine().ApplyAsync([bank], null, Ct);
        var entry = Assert.Single(box.Engine().Superseded);
        var before = box.Snapshot();

        var result = await box.Engine().PutBackSupersededAsync(entry.Id, null, Ct);
        Assert.Equal(0, result.Restored);
        Assert.Contains("已经有别的文件", Assert.Single(result.Warnings));
        Assert.Equal(before, box.Snapshot());

        // Deleting it must not touch the backup that still counts.
        await box.Engine().DeleteSupersededAsync(entry.Id, entry.Files, Ct);
        Assert.Empty(box.Engine().Superseded);
        Assert.False(Directory.Exists(box.Superseded));
        Assert.Equal("weapons bank of game version 2", File.ReadAllText(box.Original(Sandbox.WeaponsBank)));
        await box.Engine().RestoreAllAsync(null, Ct);
        Assert.Equal("weapons bank of game version 2", File.ReadAllText(box.G(Sandbox.WeaponsBank)));
    }

    [Fact]
    public async Task The_place_follows_from_the_path_and_what_has_none_stays()
    {
        using var box = new Sandbox();
        var run = Path.Combine(box.Superseded, "20261201-080910-abcdefgh");
        Sandbox.Outside(Path.Combine(run, "LocalAppData", "Saved/SaveGames/Map_WorldGen_1.sav"), "a cache");
        Sandbox.Outside(Path.Combine(run, "Game", "ReadyOrNot/Content/Paks/one.pak.changed"), "written to while it was on its way out");
        Sandbox.Outside(Path.Combine(run, "Game", "ReadyOrNot/Content/Paks/two.pak"), "first");
        Sandbox.Outside(Path.Combine(run, "Game", "ReadyOrNot/Content/Paks/two.pak.interrupted"), "second");
        Sandbox.Outside(Path.Combine(run, "Game", "ReadyOrNot/Content/Paks/three.pak.earlier-old"), "a leftover");
        Sandbox.Outside(Path.Combine(run, "readme.txt"), "from somebody");

        var entry = Assert.Single(box.Engine().Superseded);
        Assert.Equal((6, new DateTimeOffset(2026, 12, 1, 8, 9, 10, TimeSpan.Zero)), (entry.Files.Count, entry.CreatedAt));
        var result = await box.Engine().PutBackSupersededAsync(entry.Id, null, Ct);

        Assert.Equal(3, result.Restored);
        Assert.Equal("a cache", File.ReadAllText(box.A("Saved/SaveGames/Map_WorldGen_1.sav")));
        Assert.Equal("written to while it was on its way out", File.ReadAllText(box.G("ReadyOrNot/Content/Paks/one.pak")));
        Assert.Equal("first", File.ReadAllText(box.G("ReadyOrNot/Content/Paks/two.pak")));
        Assert.Equal(3, result.Warnings.Count);
        Assert.Equal(["Game/ReadyOrNot/Content/Paks/three.pak.earlier-old", "Game/ReadyOrNot/Content/Paks/two.pak.interrupted", "readme.txt"], Assert.Single(box.Engine().Superseded).Files);
        await box.Engine().DeleteSupersededAsync(entry.Id, entry.Files, Ct);
        Assert.False(Directory.Exists(box.Superseded));
    }

    [Fact]
    public async Task Interrupted_anywhere_putting_back_loses_nothing()
    {
        for (var step = 0; ; step++)
        {
            using var box = new Sandbox();
            var entry = await OverwrittenPak(box);
            await box.Engine().RestoreAllAsync(null, Ct);
            var engine = box.Engine();
            box.Fs.CrashAt = box.Fs.Calls + step;
            var crashed = false;
            try { await engine.PutBackSupersededAsync(entry.Id, null, Ct); }
            catch (Exception) when (box.Fs.Dead) { crashed = true; }
            await box.Engine().RecoverAsync(Ct);

            var isBack = File.Exists(box.G(PlayersPak));
            Assert.Equal("the player's own pak", File.ReadAllText(isBack ? box.G(PlayersPak) : Assert.Single(box.SupersededFiles)));
            Assert.Equal(isBack ? 0 : 1, box.SupersededFiles.Length);
            Assert.False(box.HasJournal);
            if (!crashed) { Assert.True(step > 3); return; }
        }
    }

    [Fact]
    public async Task What_the_player_added_goes_only_when_they_saw_it()
    {
        using var box = new Sandbox();
        Sandbox.Outside(box.G("ReadyOrNot/Content/Paks/a.pak"), "a");
        Sandbox.Outside(box.G($"{GameFolders.LogicMods}/sub/b.pak"), "b");
        var first = await box.Engine().SetAsideAsync([Of("ReadyOrNot/Content/Paks/a.pak")], null, Ct);
        var second = await box.Engine().SetAsideAsync([Of(GameFolders.LogicMods)], null, Ct);
        Sandbox.Outside(Path.Combine(second.Folder, "files", "my notes.txt"), "put here by the player");
        Sandbox.Outside(Path.Combine(second.Folder, "backup", "b.pak"), "put here by the player too");
        var game = Directory.GetFiles(box.Game, "*", SearchOption.AllDirectories).Length;

        Assert.Empty(box.Engine().AddedToSetAside(first.Id));
        await box.Engine().DeleteSetAsideAsync(first.Id, [], Ct);
        Assert.False(Directory.Exists(first.Folder));
        Assert.Equal(second.Id, Assert.Single(box.Engine().SetAside).Id);

        var added = box.Engine().AddedToSetAside(second.Id);
        Assert.Equal(["backup/b.pak", "files/my notes.txt"], added.Order(StringComparer.Ordinal));
        // One that came after the question was asked, or was never shown, keeps everything.
        var before = box.Snapshot();
        Assert.Contains("my notes.txt", (await Assert.ThrowsAsync<DeploymentException>(() => box.Engine().DeleteSetAsideAsync(second.Id, ["backup/b.pak"], Ct))).Message);
        Assert.Equal(before, box.Snapshot());

        await box.Engine().DeleteSetAsideAsync(second.Id, added, Ct);
        Assert.Empty(box.Engine().SetAside);
        Assert.False(Directory.Exists(Path.Combine(box.Library, "set-aside")));
        Assert.Equal(game, Directory.GetFiles(box.Game, "*", SearchOption.AllDirectories).Length);
        await Assert.ThrowsAsync<DeploymentException>(() => box.Engine().DeleteSetAsideAsync(first.Id, [], Ct));
    }

    [Theory]
    [InlineData("")]
    [InlineData(".")]
    [InlineData("..")]
    [InlineData("../originals")]
    [InlineData("a/b")]
    [InlineData(@"a\b")]
    [InlineData("no such run")]
    public async Task Only_a_batch_that_is_there_can_be_named(string id)
    {
        using var box = new Sandbox();
        await OverwrittenPak(box);
        var before = box.Snapshot();
        await Assert.ThrowsAsync<DeploymentException>(() => box.Engine().DeleteSupersededAsync(id, [], Ct));
        await Assert.ThrowsAsync<DeploymentException>(() => box.Engine().PutBackSupersededAsync(id, null, Ct));
        await Assert.ThrowsAsync<DeploymentException>(() => box.Engine().DeleteSetAsideAsync(id, [], Ct));
        Assert.Equal(before, box.Snapshot());
    }

    [Fact]
    public async Task What_could_not_be_deleted_is_still_listed()
    {
        using var box = new Sandbox();
        foreach (var name in new[] { "a.pak", "b.pak" }) Sandbox.Outside(box.G($"ReadyOrNot/Content/Paks/{name}"), name);
        var entry = await box.Engine().SetAsideAsync([Of("ReadyOrNot/Content/Paks/a.pak"), Of("ReadyOrNot/Content/Paks/b.pak")], null, Ct);
        var engine = box.Engine();
        box.Fs.Fail = (operation, path) => operation == "delete" && path.EndsWith("b.pak", StringComparison.Ordinal) ? Errors.SharingViolation() : null;
        var error = await Assert.ThrowsAsync<DeploymentException>(() => engine.DeleteSetAsideAsync(entry.Id, [], Ct));
        Assert.Contains(entry.Folder, error.Message);
        Assert.Equal(["ReadyOrNot/Content/Paks/b.pak"], Assert.Single(box.Engine().SetAside).Files);
        await box.Engine().DeleteSetAsideAsync(entry.Id, [], Ct);
        Assert.False(Directory.Exists(Path.Combine(box.Library, "set-aside")));
    }

    [Fact]
    public async Task Nothing_is_deleted_through_a_link()
    {
        if (OperatingSystem.IsWindows()) return; // needs a right that players do not have either
        using var box = new Sandbox();
        var entry = await OverwrittenPak(box);
        Directory.CreateSymbolicLink(Path.Combine(entry.Folder, "elsewhere"), box.Game);
        var before = Directory.GetFiles(box.Game, "*", SearchOption.AllDirectories).Length;
        await Assert.ThrowsAsync<DeploymentException>(() => box.Engine().DeleteSupersededAsync(entry.Id, entry.Files, Ct));
        Assert.Equal(before, Directory.GetFiles(box.Game, "*", SearchOption.AllDirectories).Length);
        Assert.Single(box.Engine().Superseded);
    }

    private static InstallTarget Of(string relative) => InstallTarget.Create(TargetRoot.Game, relative);

    /// <summary>Whatever the list says, neither our files nor what lies behind a link are deleted, and one that cannot go does not stop the others.</summary>
    [Fact]
    public async Task Files_of_others_are_deleted_and_nothing_else()
    {
        using var box = new Sandbox();
        var pak = box.Pak(1, "MapMod");
        await box.Engine().ApplyAsync([pak], null, Ct);
        const string hand = GameFolders.Paks + "/Pack/sub/a.pak", other = GameFolders.VoiceMod + "/SWATJudge/line.ogg";
        foreach (var file in new[] { hand, other, GameFolders.Paks + "/stays.pak" }) Sandbox.Outside(box.G(file), "HAND " + file);
        var elsewhere = Path.Combine(box.Root, "elsewhere");
        Sandbox.Outside(Path.Combine(elsewhere, "precious.pak"), "precious");
        List<AgreedFile> files = [.. new[] { hand, other, PlayersPak, GameFolders.Paks + "/gone.pak", "../outside.txt", GameFolders.Paks + "/Pack/" }.Select(f => new AgreedFile(f))];
        var links = !OperatingSystem.IsWindows(); // needs a right that players do not have either
        if (links)
        {
            Directory.CreateSymbolicLink(box.G(GameFolders.Paks + "/linked"), elsewhere);
            files.InsertRange(0, [new(GameFolders.Paks + "/linked/precious.pak"), new(GameFolders.Paks + "/linked/")]);
        }
        var result = await box.Engine().DeleteOthersAsync(files, null, Ct);
        Assert.Equal(links ? 3 : 2, result.Count);
        Assert.Equal(links ? 4 : 3, result.Left.Count);
        Assert.False(File.Exists(box.G(hand)) || Directory.Exists(box.G(GameFolders.Paks + "/Pack")) || Directory.Exists(box.G(GameFolders.VoiceMod)));
        Assert.True(File.Exists(box.G(PlayersPak)) && File.Exists(box.G(GameFolders.Paks + "/stays.pak")) && File.Exists(box.G("ReadyOrNot/Content/Paks/pakchunk0.pak")));
        Assert.Equal("precious", File.ReadAllText(Path.Combine(elsewhere, "precious.pak")));
        Assert.False(Directory.Exists(box.G(GameFolders.Paks + "/linked")) && links);
        Assert.Empty(box.Engine().SetAside);
    }

    [Fact]
    public async Task A_file_that_is_held_stays_and_the_others_go()
    {
        using var box = new Sandbox();
        string[] files = [GameFolders.Paks + "/a.pak", GameFolders.Paks + "/b.pak"];
        foreach (var file in files) Sandbox.Outside(box.G(file), "HAND");
        var engine = box.Engine();
        box.Fs.Fail = (what, path) => what == "delete" && path.EndsWith("a.pak", StringComparison.Ordinal) ? Errors.SharingViolation() : null;
        var result = await engine.DeleteOthersAsync([.. files.Select(f => new AgreedFile(f))], null, Ct);
        Assert.Equal(1, result.Count);
        var why = Assert.Single(result.Left);
        Assert.Contains(files[0], why, StringComparison.Ordinal);
        Assert.Contains("正被别的程序占用", why, StringComparison.Ordinal);
        Assert.True(File.Exists(box.G(files[0])));
        using var cancel = new CancellationTokenSource();
        await cancel.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => box.Engine().DeleteOthersAsync([.. files.Select(f => new AgreedFile(f))], null, cancel.Token));
        Assert.True(File.Exists(box.G(files[0])));
    }

    /// <summary>The folder of a whole entry was moved elsewhere and a link left in its place. Its files are not deleted and not moved through that.</summary>
    [Fact]
    public async Task An_entry_that_is_a_link_is_neither_listed_nor_followed()
    {
        if (OperatingSystem.IsWindows()) return; // needs a right that players do not have either
        using var box = new Sandbox();
        var foreign = $"{GameFolders.Paks}/~mods/other.pak";
        Sandbox.Outside(box.G(foreign), "FOREIGN");
        var entry = await box.Engine().SetAsideAsync([InstallTarget.Create(TargetRoot.Game, foreign)], null, Ct);
        var elsewhere = Path.Combine(box.Root, "elsewhere");
        Directory.Move(entry.Folder, elsewhere);
        Directory.CreateSymbolicLink(entry.Folder, elsewhere);
        Assert.Empty(box.Engine().SetAside);
        await Assert.ThrowsAsync<DeploymentException>(() => box.Engine().DeleteSetAsideAsync(entry.Id, [], Ct));
        await Assert.ThrowsAsync<DeploymentException>(() => box.Engine().PutBackAsync(entry.Id, null, Ct));
        Assert.Equal("FOREIGN", File.ReadAllText(Directory.GetFiles(elsewhere, "other.pak", SearchOption.AllDirectories).Single()));

        // The same for a link inside of it.
        Directory.Delete(entry.Folder);
        Directory.Move(elsewhere, entry.Folder);
        Directory.Move(Path.Combine(entry.Folder, "files"), elsewhere);
        Directory.CreateSymbolicLink(Path.Combine(entry.Folder, "files"), elsewhere);
        await Assert.ThrowsAsync<DeploymentException>(() => box.Engine().DeleteSetAsideAsync(entry.Id, [], Ct));
        await Assert.ThrowsAsync<DeploymentException>(() => box.Engine().PutBackAsync(entry.Id, null, Ct));
        Assert.Equal("FOREIGN", File.ReadAllText(Directory.GetFiles(elsewhere, "other.pak", SearchOption.AllDirectories).Single()));
    }

    /// <summary>There is no list of what a run left here, so a file the player put beside it looks the same. They get to see it before it goes.</summary>
    [Fact]
    public async Task Of_what_was_replaced_nothing_is_deleted_once_there_is_a_file_the_player_has_not_seen()
    {
        using var box = new Sandbox();
        var pak = box.Pak(1, "P");
        await box.Engine().ApplyAsync([pak], null, Ct);
        Sandbox.Outside(box.Install.Resolve(pak.Target), "put over it by hand");
        await box.Engine().ApplyAsync([pak], null, Ct);
        var shown = Assert.Single(box.Engine().Superseded);
        Sandbox.Outside(Path.Combine(shown.Folder, "mine.zip"), "MY BACKUP");
        var error = await Assert.ThrowsAsync<DeploymentException>(() => box.Engine().DeleteSupersededAsync(shown.Id, shown.Files, Ct));
        Assert.Contains("mine.zip", error.Message);
        Assert.Equal((1, 1), (box.Everywhere("MY BACKUP").Length, box.Everywhere("put over it by hand").Length));

        var now = Assert.Single(box.Engine().Superseded);
        Assert.Contains("mine.zip", now.Files);
        await box.Engine().DeleteSupersededAsync(now.Id, now.Files, Ct);
        Assert.Empty(box.Engine().Superseded);
        Assert.Empty(box.Everywhere("MY BACKUP"));
    }

    [Theory(DisplayName = "坏了的话：确认以后被换掉的文件照样删")]
    [InlineData("bigger", 1, true)]
    [InlineData("HAN2", 1, true)]
    [InlineData("HAN2", 0, true)] // the time was put back
    [InlineData(null, 0, false)]
    public async Task One_that_is_not_as_agreed_stays(string? now, int minutes, bool changes)
    {
        using var box = new Sandbox();
        string[] files = [GameFolders.Paks + "/a.pak", GameFolders.Paks + "/b.pak"];
        foreach (var file in files) Sandbox.Outside(box.G(file), "HAND");
        AgreedFile[] agreed = [.. files.Select(f => new AgreedFile(f, new FileInfo(box.G(f)).Length, File.GetLastWriteTimeUtc(box.G(f)).Ticks, ChangeTime.Of(box.G(f))))];
        var engine = box.Engine();
        // Right before its turn, when the first one is about to go.
        box.Fs.Fail = (what, path) =>
        {
            if (what != "delete" || !path.EndsWith("a.pak", StringComparison.Ordinal)) return null;
            // Looking at it, as a virus scanner does, is no change.
            File.ReadAllText(box.G(files[1]));
            if (now is null) return null;
            File.WriteAllText(box.G(files[1]), now);
            File.SetLastWriteTimeUtc(box.G(files[1]), new DateTime(agreed[1].MtimeTicks!.Value, DateTimeKind.Utc).AddMinutes(minutes));
            return null;
        };
        var result = await engine.DeleteOthersAsync(agreed, null, Ct);
        Assert.Equal(changes ? 1 : 2, result.Count);
        Assert.Equal(changes, File.Exists(box.G(files[1])));
        if (changes) Assert.Contains(files[1], Assert.Single(result.Left), StringComparison.Ordinal);
    }

    [Fact]
    public async Task What_setting_aside_had_to_say_is_not_lost()
    {
        using var box = new Sandbox();
        Sandbox.Outside(box.G(GameFolders.Paks + "/a.pak"), "HAND");
        await box.Engine().SetAsideAsync([Of(GameFolders.Paks + "/a.pak")], null, Ct);
        Sandbox.Outside(box.G(GameFolders.Paks + "/b.pak"), "HAND");
        File.WriteAllText(Directory.GetFiles(box.State, "manifest.json", SearchOption.AllDirectories).Single(), "{ damaged");
        var entry = await box.Engine().SetAsideAsync([Of(GameFolders.Paks + "/b.pak")], null, Ct);
        Assert.Contains(entry.Warnings, w => w.Contains("部署记录损坏"));
    }
}
