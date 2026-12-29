using RonMods.Contracts;

namespace RonMods.Deployment.Tests;

/// <summary>Library files that are gone or damaged, and files that are taken away while they are installed.</summary>
public class MissingFileTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Every_wanted_file_the_library_lost_is_missing_also_when_it_is_in_the_game()
    {
        using var box = new Sandbox();
        DesiredFile[] all = [box.Pak(1, "A"), box.Bank("B"), box.Pak(3, "C"), box.WorldGen("D"), box.WorldGen("E", "Other_WorldGen_1.sav")];
        await box.Engine().ApplyAsync(all[..^1], null, Ct);
        Assert.Empty(box.Engine().FindMissing(all));
        // The game has its own of the last one, which is never replaced: ours is not needed.
        Sandbox.Outside(box.A(all[4].Target.RelativePath), "the game's own");
        foreach (var file in all.Where(f => f != all[2])) File.Delete(file.SourcePath);
        Assert.Equal([all[0], all[1], all[3]], box.Engine().FindMissing(all));
        // Without them the rest is installed, and they come out.
        await box.Engine().ApplyAsync([all[2], all[4]], null, Ct);
        Assert.Equal([all[2].Target], box.Engine().ManagedTargets);
        Assert.False(File.Exists(box.G(all[0].Target.RelativePath)));
    }

    /// <summary>The player may have changed or replaced it, so nobody asks whether it is damaged.</summary>
    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task What_the_library_has_now_is_installed_whatever_its_size(bool shared, bool inPlace)
    {
        using var box = new Sandbox();
        var untouched = box.Snapshot();
        DesiredFile[] all = [box.Pak(1, "A"), box.Bank("B"), box.Voice("C", "SWATJudge", "a.ogg")];
        await box.Engine().ApplyAsync(all, null, Ct);
        if (shared) box.ShareAsBefore();
        void Change(string text)
        {
            foreach (var file in all)
            {
                // Written in place it changes a shared file in the game as well.
                if (inPlace) File.WriteAllText(file.SourcePath, text + file.ModName);
                else Sandbox.Outside(file.SourcePath, text + file.ModName);
            }
        }
        foreach (var text in new[] { "longer than what was imported ", "s" })
        {
            Change(text);
            // The records of the mod still have the size of the import.
            Assert.Empty(box.Engine().FindMissing(all));
            Assert.True(box.Engine().Preview(all).NeedsApply);
            var result = await box.Engine().ApplyAsync(all, null, Ct);
            Assert.DoesNotContain(result.Warnings, w => w.Contains("重新导入"));
            Assert.All(all, f => Assert.Equal(text + f.ModName, File.ReadAllText(box.G(f.Target.RelativePath))));
            var after = box.Engine().Preview(all);
            Assert.False(after.NeedsApply);
            Assert.Empty(after.Skipped);
            Assert.Empty(after.Drifted);
            // Off and on again, also with another number.
            await box.Engine().ApplyAsync([], null, Ct);
            await box.Engine().ApplyAsync([all[0] with { Target = InstallTarget.Create(TargetRoot.Game, $"{GameFolders.ManagedPaks}/0007-A/x.pak") }], null, Ct);
            await box.Engine().ApplyAsync(all, null, Ct);
            Assert.False(box.Engine().Preview(all).NeedsApply);
            Assert.All(all, f => Assert.Equal(text + f.ModName, File.ReadAllText(box.G(f.Target.RelativePath))));
        }
        await box.Engine().RestoreAllAsync(null, Ct);
        foreach (var file in all) Directory.Delete(Path.Combine(box.Library, "mods", file.ModName), true);
        Assert.Equal(untouched, box.Snapshot());
    }

    /// <summary>A mod file of another size is like a new version: settings the player changed stay, changed code is kept aside.</summary>
    [Fact]
    public async Task What_the_player_changed_is_kept_when_the_library_file_was_changed_too()
    {
        using var box = new ScriptBox();
        DesiredFile[] all = [.. box.Loader(), .. box.Foo()];
        await box.Apply(all);
        ScriptBox.Write(box.InMods("Foo/Scripts/config.lua"), "PLAYER config");
        ScriptBox.Write(box.InMods("Foo/Scripts/main.lua"), "PLAYER main");
        foreach (var file in all.Where(f => f.ModName == "Foo" && f.SourcePath.EndsWith(".lua", StringComparison.Ordinal))) ScriptBox.Write(file.SourcePath, "CHANGED IN THE LIBRARY " + Path.GetFileName(file.SourcePath));
        await box.Apply(all);
        Assert.Equal("PLAYER config", File.ReadAllText(box.InMods("Foo/Scripts/config.lua")));
        Assert.Equal("CHANGED IN THE LIBRARY main.lua", File.ReadAllText(box.InMods("Foo/Scripts/main.lua")));
        Assert.Equal("CHANGED IN THE LIBRARY util.lua", File.ReadAllText(box.InMods("Foo/Scripts/util.lua")));
        box.AssertOnce("after the change", "PLAYER config", "PLAYER main");
        Assert.False(box.Box.Engine().Preview(all).NeedsApply);
    }

    [Theory]
    [InlineData("gone")]
    [InlineData("denied")]
    [InlineData("infected")]
    [InlineData("library")]
    public async Task A_taken_file_is_named_after_everything_was_undone(string how)
    {
        using var box = new ScriptBox();
        DesiredFile dll = box.Box.Want("D", "version.dll", FileKind.GameDll, $"{GameFolders.Binaries}/version.dll"), pak = box.Box.Pak(1, "P");
        DesiredFile[] all = [pak, .. box.Loader(), .. box.Foo(), dll];
        foreach (var victim in new[] { all.Single(f => f.SourcePath.EndsWith("UE4SS.dll", StringComparison.Ordinal)), all.Single(f => f.SourcePath.EndsWith("main.lua", StringComparison.Ordinal) && f.Kind == FileKind.Ue4ssMod), dll, pak })
        {
            var before = box.Snapshot();
            var (path, content, time) = (box.Box.G(victim.Target.RelativePath), File.ReadAllText(victim.SourcePath), File.GetLastWriteTimeUtc(victim.SourcePath));
            var engine = box.Box.Engine();
            box.Box.Fs.OnStat = looked => { if (how == "gone" && looked == path && File.Exists(path)) File.Delete(path); };
            box.Box.Fs.Fail = (operation, target) =>
            {
                if (how == "library" && operation == "mkdir") File.Delete(victim.SourcePath);
                return !target.StartsWith(path, StringComparison.Ordinal) || operation is not ("copy" or "link") ? null
                    : how == "denied" ? new UnauthorizedAccessException() : how == "infected" ? new IOException("virus", unchecked((int)0x800700E1)) : null;
            };
            var error = await Assert.ThrowsAsync<DeploymentException>(() => engine.ApplyAsync(all, null, Ct));
            Assert.Equal((victim.ModId, Path.GetFileName(path), how == "library"), (error.Taken!.ModId, error.Taken.FileName, error.Taken.FromLibrary));
            Assert.Equal(how == "denied" ? TakenCause.Refused : TakenCause.Scanner, error.Taken.Cause);
            if (how == "library")
            {
                File.WriteAllText(victim.SourcePath, content);
                File.SetLastWriteTimeUtc(victim.SourcePath, time);
            }
            Assert.Equal(before, box.Snapshot());
            Assert.False(box.Box.HasJournal);
        }
    }

    /// <summary>Closing the other program, or making room, puts it right; so nothing is installed without the file.</summary>
    [Theory]
    [InlineData("UE4SS.dll", true)]
    [InlineData("main.lua", true)]
    [InlineData("version.dll", true)]
    [InlineData("x.pak", true)]
    [InlineData("Weapons.bank", true)]
    [InlineData("version.dll", false)]
    public async Task A_file_in_use_or_a_full_disk_is_no_reason_to_leave_a_mod_out(string name, bool held)
    {
        using var box = new ScriptBox();
        DesiredFile[] all = [box.Box.Pak(1, "P"), box.Box.Bank("B"), .. box.Loader(), .. box.Foo(), box.Box.Want("D", "version.dll", FileKind.GameDll, $"{GameFolders.Binaries}/version.dll")];
        var before = box.Snapshot();
        var engine = box.Box.Engine();
        var path = box.Box.G(all.Last(f => f.SourcePath.EndsWith(name, StringComparison.Ordinal)).Target.RelativePath);
        box.Box.Fs.Fail = (operation, target) => operation == "copy" && target.StartsWith(path, StringComparison.Ordinal) ? held ? Errors.SharingViolation() : Errors.DiskFull() : null;
        var error = await Assert.ThrowsAsync<DeploymentException>(() => engine.ApplyAsync(all, null, Ct));
        Assert.Null(error.Taken);
        Assert.Contains(path, error.Message);
        Assert.Equal(before, box.Snapshot());
        Assert.False(box.Box.HasJournal);
    }

    /// <summary>The same for one that is already in the game and has to go or be replaced.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task One_of_ours_that_is_held_stops_the_whole_run(bool update)
    {
        using var box = new Sandbox();
        DesiredFile Dll(string version) => box.Want("D", version + "/version.dll", FileKind.GameDll, $"{GameFolders.Binaries}/version.dll");
        var (old, next) = (Dll("1"), Dll("2 newer"));
        await box.Engine().ApplyAsync([old], null, Ct);
        var before = box.Snapshot();
        var engine = box.Engine();
        box.Fs.Fail = (_, path) => path.StartsWith(box.G(old.Target.RelativePath), StringComparison.Ordinal) ? Errors.SharingViolation() : null;
        var error = await Assert.ThrowsAsync<DeploymentException>(() => engine.ApplyAsync(update ? [next, box.Pak(1, "P")] : [box.Pak(1, "P")], null, Ct));
        Assert.Null(error.Taken);
        Assert.Contains("占用", error.Message);
        File.Delete(Path.Combine(box.Library, "mods", "P", "x.pak"));
        Directory.Delete(Path.Combine(box.Library, "mods", "P"));
        Assert.Equal(before, box.Snapshot());
    }

    /// <summary>
    /// Not the file itself, but what its place needs first: the original cannot be backed up, or the folder not be made. The manager can leave
    /// this one mod out only when it hears whose step it was.
    /// </summary>
    [Theory]
    [InlineData("original", true)]
    [InlineData("folder", true)]
    [InlineData("original", false)]
    [InlineData("folder", false)]
    public async Task Without_permission_to_make_room_for_a_file_its_mod_is_named(string what, bool refused)
    {
        using var box = new Sandbox();
        DesiredFile file = what == "original" ? box.Bank("Guns") : box.Voice("V", "Judge", "a.ogg"), other = box.Pak(1, "P");
        var before = box.Snapshot();
        var engine = box.Engine();
        // Only held by another program is another matter: closing that puts it right, so nobody is left out.
        Exception Error() => refused ? new UnauthorizedAccessException() : Errors.SharingViolation();
        box.Fs.Fail = (operation, path) => what == "original" ? operation == "rename" && path == box.Original(Sandbox.WeaponsBank) ? Error() : null
            : operation == "mkdir" && path.EndsWith("Judge", StringComparison.Ordinal) ? Error() : null;
        var error = await Assert.ThrowsAsync<DeploymentException>(() => engine.ApplyAsync([file, other], null, Ct));
        if (refused) Assert.Equal((file.ModId, TakenCause.Refused, false), (error.Taken!.ModId, error.Taken.Cause, error.Taken.FromLibrary));
        else Assert.Null(error.Taken);
        Assert.Equal(before, box.Snapshot());
        Assert.False(box.HasJournal);
        await box.Engine().ApplyAsync([other], null, Ct);
        Assert.True(File.Exists(box.Install.Resolve(other.Target)));
    }

    /// <summary>What the game has cannot be read, so it cannot be backed up. Only the mod that wants the place is named, for the manager to leave out.</summary>
    [Fact]
    public async Task An_original_that_cannot_be_read_keeps_only_the_mod_out_that_replaces_it()
    {
        using var box = new Sandbox();
        DesiredFile bank = box.Bank("Foo"), more = box.Pak(3, "Q");
        var path = box.G(bank.Target.RelativePath);
        var engine = box.Engine();
        box.Fs.FailRead = read => read == path ? new UnauthorizedAccessException() : null;
        var refused = Assert.Single(engine.FindUnreadable([bank, more]));
        Assert.Equal((bank.ModId, false), (refused.ModId, refused.IsInstalled));
        Assert.Contains("读不了 " + path, refused.Message);
        Assert.DoesNotContain("写入", refused.Message);
        await engine.ApplyAsync([more], null, Ct);
        Assert.Equal("stock weapons bank", File.ReadAllText(path));
        await box.Engine().ApplyAsync([bank, more], null, Ct);
        Assert.Empty(box.Engine().FindUnreadable([bank, more]));
    }

    /// <summary>
    /// Whether an installed file was changed cannot be known then. As long as the mod stays, nothing has to be done. When it has to leave, all
    /// of it stays: with half of its files it could do anything.
    /// </summary>
    [Theory]
    [InlineData("script")]
    [InlineData("dll")]
    public async Task An_installed_file_that_cannot_be_read_stays_with_all_of_its_mod(string what)
    {
        using var box = new ScriptBox();
        var file = what == "script" ? box.Script("Foo", "v1", "Foo/Scripts/main.lua", "one") : box.Box.Want("Foo", "version.dll", FileKind.GameDll, $"{GameFolders.Binaries}/version.dll");
        var second = box.Box.Want("Foo", "x.pak", FileKind.Pak, $"{GameFolders.ManagedPaks}/0002-Foo/x.pak");
        DesiredFile pak = box.Box.Pak(1, "P"), more = box.Box.Pak(3, "Q");
        var path = box.Box.G(file.Target.RelativePath);
        await box.Apply([.. box.Loader(), pak, second, file]);

        IDeploymentEngine Engine()
        {
            var engine = box.Box.Engine();
            box.Box.Fs.FailRead = read => read == path ? new UnauthorizedAccessException() : null;
            return engine;
        }
        DesiredFile[] all = [.. box.Loader(), second, file, more];
        var known = Assert.Single(Engine().FindUnreadable(all));
        Assert.Equal((file.ModId, true), (known.ModId, known.IsInstalled));
        Assert.False(Engine().Preview([.. box.Loader(), pak, second, file]).NeedsApply);

        // Foo is switched off.
        DesiredFile[] rest = [.. box.Loader(), more];
        Assert.Contains(Engine().Preview(rest).Steps, s => s.Action == DeployAction.Remove && s.Target.Equals(file.Target));
        var before = box.Snapshot();
        var error = await Assert.ThrowsAsync<DeploymentException>(() => Engine().ApplyAsync(rest, null, Ct));
        Assert.Equal((file.ModId, path), (error.Taken!.ModId, error.Taken.Stuck));
        Assert.Equal(before, box.Snapshot());
        await Sandbox.ApplyAround(Engine(), rest);
        bool There(DesiredFile f) => File.Exists(box.Box.Install.Resolve(f.Target));
        Assert.Equal((true, true, true, false), (There(file), There(second), There(more), There(pak)));
        // It can be read again, and leaves.
        await box.Apply(rest);
        Assert.Equal((false, false, true), (There(file), There(second), There(more)));
        Assert.Null(box.Box.Engine().KeptIn);
    }

    /// <summary>Another program holds it: closing that puts it right, so nothing is done without the file.</summary>
    [Fact]
    public async Task A_file_that_cannot_be_read_because_it_is_held_stops_the_whole_run()
    {
        using var box = new Sandbox();
        var dll = box.Want("D", "version.dll", FileKind.GameDll, $"{GameFolders.Binaries}/version.dll");
        await box.Engine().ApplyAsync([dll], null, Ct);
        var before = box.Snapshot();
        var engine = box.Engine();
        box.Fs.FailRead = path => path == box.G(dll.Target.RelativePath) ? Errors.SharingViolation() : null;
        Assert.Empty(engine.FindUnreadable([dll]));
        var error = await Assert.ThrowsAsync<DeploymentException>(() => engine.ApplyAsync([], null, Ct));
        Assert.Contains("占用", error.Message);
        Assert.Equal(before, box.Snapshot());
    }
}
