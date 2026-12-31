using System.Reflection;

namespace RonMods.EndToEnd.Tests;

/// <summary>The restore deletes for good. What goes has to be in the library with the same content, or be exactly what the player has seen.</summary>
public sealed class RestoreSafetyScenarios
{
    private const string Paks = GameFolders.Paks + "/";
    private static byte[] Pak(string name) => ModArchiveCatalog.PakBytes("HAND " + name, ModArchiveCatalog.RootMount, [$"ReadyOrNot/Content/Mods/Hand/{Content.Fnv1a(name):x}.uasset"], 8, null);
    private static void Put(World world, string path, byte[] bytes) => FileTools.Write(world.Sandbox.GameFile(path), bytes, new DateTime(2026, 12, 16, 1, 2, 3, DateTimeKind.Utc));
    private static bool InGame(World world, string path) => File.Exists(world.Sandbox.GameFile(path));
    private static string InLibrary(World world, string name) => Directory.GetFiles(Path.Combine(world.State.LibraryRoot, "mods"), name, SearchOption.AllDirectories).Single();

    private static async Task<World> StartAsync(string scenario, params string[] paks)
    {
        var world = await World.CreateAsync(start: false, scenario: "restore-" + scenario);
        foreach (var pak in paks) Put(world, Paks + pak, Pak(pak));
        world.Rebaseline();
        await world.StartAppAsync();
        return world;
    }

    private static async Task TakeAllAsync(World world)
    {
        var plan = await World.Within(world.Manager.PlanTakeOverAsync(null, World.Ct), "PlanTakeOverAsync");
        Assert.Empty((await TakeOverScenarios.TakeAsync(world, [.. plan.Mods.Where(m => m.SameAs is null).Select(m => new TakeOverMod(m.Name, [m]))])).Failed);
    }

    private static async Task<FullResetResult> ResetAsync(World world, IReadOnlyList<string>? shown = null, IProgress<OperationProgress>? progress = null) =>
        await World.Within(world.Manager.FullResetAsync(shown ?? (await world.Manager.PlanFullResetAsync(World.Ct)).ExtraFiles, progress, World.Ct), "FullResetAsync");

    /// <summary>Runs in the middle of the work, not some time later like <see cref="Progress{T}"/>.</summary>
    private sealed class During(Action<OperationProgress> act) : IProgress<OperationProgress>
    {
        public void Report(OperationProgress value) => act(value);
    }

    /// <summary>What the program notes about the content of what came over. A migration that 1.7.0 began has nothing like it.</summary>
    private static void ForgetWhatWasNoted(World world)
    {
        foreach (var file in Directory.GetFiles(world.Sandbox.Root, "*", SearchOption.AllDirectories).Where(f => Path.GetFileName(Path.GetDirectoryName(f)) == "migrated")) File.Delete(file);
    }

    [Theory(DisplayName = "坏了的话：库里那份内容坏了、大小没变，还是把游戏里唯一好的那份删掉")]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public async Task A_copy_of_the_same_size_with_other_content_is_no_copy(bool restart, bool from170)
    {
        await using var world = await StartAsync("same-size", "One_P.pak", "Two_P.pak");
        await TakeAllAsync(world);
        if (from170) ForgetWhatWasNoted(world);
        var file = InLibrary(world, "Two_P.pak");
        var good = File.ReadAllBytes(file);
        byte[] bad = [.. good];
        bad[^1] ^= 1;
        File.WriteAllBytes(file, bad);
        if (restart) await world.RestartAppAsync();

        Assert.Contains("Two_P.pak", (await Assert.ThrowsAsync<ManagerException>(() => ResetAsync(world))).Message);
        // Not even the other one: half a restore would have to be explained.
        Assert.True(InGame(world, Paks + "One_P.pak") && InGame(world, Paks + "Two_P.pak"));
        Assert.True(world.State.Settings.RestoreAfterMigration);

        // As the message says: remove it, take it over again, go on.
        if (restart)
        {
            await world.Manager.RemoveModAsync(world.State.Mods.Single(m => m.Mod.Name.StartsWith("Two", StringComparison.Ordinal)).Mod.Id, World.Ct);
            await TakeAllAsync(world);
        }
        else File.WriteAllBytes(file, good);
        Assert.Equal(2, (await ResetAsync(world)).Deleted);
        Assert.Equal(good, File.ReadAllBytes(InLibrary(world, "Two_P.pak")));
        Assert.False(world.State.Settings.RestoreAfterMigration);
    }

    [Theory(DisplayName = "坏了的话：开始删以后才被换掉的文件，没给人看过也删了")]
    [InlineData(0)]
    [InlineData(50)]
    public async Task One_that_changes_while_others_are_deleted_stays(int after)
    {
        string[] names = [.. Enumerable.Range(0, 60).Select(i => $"P{i:00}_P.pak")];
        await using var world = await StartAsync("while-deleting", names);
        await TakeAllAsync(world);
        // One more than there are mods, so that the number tells the progress of the deleting from that of other steps.
        Put(world, Paks + "a readme.txt", "not a mod"u8.ToArray());
        var shown = (await world.Manager.PlanFullResetAsync(World.Ct)).ExtraFiles;
        Assert.Equal(61, shown.Count);
        var last = Paks + names[^1];
        var written = 0;
        var result = await ResetAsync(world, shown, new During(p =>
        {
            if (p.Total != shown.Count || p.Done != after || written++ > 0) return;
            Put(world, last, "somebody has updated it"u8.ToArray());
        }));
        Assert.Equal(1, written);
        Assert.Equal((60, "somebody has updated it"), (result.Deleted, File.ReadAllText(world.Sandbox.GameFile(last))));
        Assert.Contains(result.Warnings, w => w.Contains(names[^1]));
        // Not finished, so it can be gone on with, also after a restart, and then it is seen first.
        Assert.True(world.State.Settings.RestoreAfterMigration);
        await world.RestartAppAsync();
        Assert.True(world.State.Settings.RestoreAfterMigration);
        Assert.Equal(1, (await ResetAsync(world)).Deleted);
        Assert.False(world.State.Settings.RestoreAfterMigration);
    }

    [Fact(DisplayName = "坏了的话：列出来过的文件夹后来打不开，里面的没删掉也不说，还算迁移完成")]
    public async Task What_cannot_be_reached_any_more_is_told()
    {
        if (OperatingSystem.IsWindows()) { Assert.Skip("Takes the rights of a folder away the way other systems do."); return; }
        await using var world = await StartAsync("unread", "One_P.pak", "Sub/Two_P.pak");
        await TakeAllAsync(world);
        var shown = (await world.Manager.PlanFullResetAsync(World.Ct)).ExtraFiles;
        var folder = world.Sandbox.GameFile(Paks + "Sub");
        FullResetResult result;
        File.SetUnixFileMode(folder, UnixFileMode.None);
        try { result = await ResetAsync(world, shown); }
        finally { File.SetUnixFileMode(folder, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute); }
        Assert.Equal(1, result.Deleted);
        Assert.Contains(result.Warnings, w => w.Contains("Two_P.pak"));
        Assert.True(world.State.Settings.RestoreAfterMigration);
        Assert.Equal(1, (await ResetAsync(world)).Deleted);
        Assert.False(world.State.Settings.RestoreAfterMigration);
    }

    private sealed class Killed : Exception;

    [Theory(DisplayName = "坏了的话：接管时程序突然被关掉，重开以后不能继续迁移，或者同一个 Mod 进来两次")]
    [InlineData("add:moved")]
    [InlineData("add:library-saved")]
    [InlineData("write:temp-written:profiles.json")]
    [InlineData("note:started")]
    public async Task Killed_in_the_middle_of_taking_over_it_can_go_on(string step)
    {
        await using var world = await StartAsync("killed", "One_P.pak", "Two_P.pak");
        var plan = await World.Within(world.Manager.PlanTakeOverAsync(null, World.Ct), "PlanTakeOverAsync");
        var store = world.App.Store;
        var fault = store.GetType().GetProperty("Fault", BindingFlags.NonPublic | BindingFlags.Instance)!;
        // From then on nothing is written any more, as if the process were gone.
        var dead = false;
        fault.SetValue(store, (Action<string>)(s => { if (dead || (dead = s == step)) throw new Killed(); }));
        var stopped = await Record.ExceptionAsync(() => TakeOverScenarios.TakeAsync(world, new TakeOverMod("One", [plan.Mods.Single(m => m.Place == Paks + "One_P.pak")])));
        Assert.True(dead, $"{step} was never reached: {stopped?.Message}");

        // Twice: what the first start puts right has to stay so.
        await world.RestartAppAsync();
        await world.RestartAppAsync();
        Assert.True(world.State.CanMigrate);
        await TakeAllAsync(world);
        Assert.Equal(2, world.State.Mods.Count);
        Assert.True(world.State.Settings.RestoreAfterMigration);
        Assert.Equal(2, (await ResetAsync(world)).Deleted);
        foreach (var name in new[] { "One_P.pak", "Two_P.pak" }) Assert.Equal(Pak(name), File.ReadAllBytes(InLibrary(world, name)));
    }

    /// <summary>Tools that edit a file in place can put its time back. Size and time are the same then, and it is another file all the same.</summary>
    [Theory(DisplayName = "坏了的话：看过清单以后内容被换掉、大小和时间都没变的文件，照样删")]
    [InlineData("before", false)]
    [InlineData("before", true)]
    [InlineData("during", false)]
    [InlineData("during", true)]
    public async Task One_with_the_same_size_and_time_but_other_content_stays(string when, bool newFile)
    {
        await using var world = await StartAsync("same-stamp", "One_P.pak", "Two_P.pak");
        var path = world.Sandbox.GameFile(Paks + "Two_P.pak");
        var written = File.GetLastWriteTimeUtc(path);
        var bytes = File.ReadAllBytes(path);
        bytes[0] ^= 1;
        void Change()
        {
            if (newFile)
            {
                File.WriteAllBytes(path + ".new", bytes);
                File.Move(path + ".new", path, overwrite: true);
            }
            else File.WriteAllBytes(path, bytes);
            File.SetLastWriteTimeUtc(path, written);
        }
        var shown = (await world.Manager.PlanFullResetAsync(World.Ct)).ExtraFiles;
        if (when == "before")
        {
            Change();
            Assert.Contains("什么都没有改动", (await Assert.ThrowsAsync<ManagerException>(() => ResetAsync(world, shown))).Message);
            Assert.True(InGame(world, Paks + "One_P.pak"));
        }
        else
        {
            var result = await ResetAsync(world, shown, new During(p => { if (p is { Done: 0, Total: 2 }) Change(); }));
            Assert.Equal((1, 1), (result.Deleted, result.Left));
            Assert.Contains(result.Warnings, w => w.Contains("Two_P.pak"));
        }
        Assert.Equal((bytes.Length, written), (new FileInfo(path).Length, File.GetLastWriteTimeUtc(path)));
        Assert.Equal(bytes, File.ReadAllBytes(path));
        // Seen again, it goes like any other. Looking at it and copying it is no change.
        shown = (await world.Manager.PlanFullResetAsync(World.Ct)).ExtraFiles;
        await world.Manager.CopyExtraFilesAsync(shown, null, World.Ct);
        Assert.Equal(shown.Count, (await ResetAsync(world, shown)).Deleted);
        Assert.False(File.Exists(path));
    }

    /// <summary>It comes out of the backup, so the file system calls it changed.</summary>
    [Fact(DisplayName = "坏了的话：被 Mod 盖住的那份放回原处以后，被当成刚刚变过，要还原两次")]
    public async Task What_comes_back_from_under_a_mod_is_deleted_in_the_same_go()
    {
        await using var world = await World.CreateAsync(scenario: "restore-covered");
        var mod = await world.ImportAsync("voice-judge");
        var voice = world.State.Mods.Single(m => m.Mod.Id == mod.Id).Mod.InstallFiles.First(f => f.Kind == FileKind.VoiceOver).Target!.RelativePath;
        Put(world, voice, "the player's own"u8.ToArray());
        await world.EnableAsync(mod);
        await World.Within(world.Manager.ApplyAsync(null, World.Ct), "ApplyAsync");
        var plan = await world.Manager.PlanFullResetAsync(World.Ct);
        Assert.Contains(voice, plan.ExtraFiles);
        var result = await ResetAsync(world, plan.ExtraFiles);
        Assert.Equal((plan.ExtraFiles.Count, 0), (result.Deleted, result.Left));
        Assert.False(InGame(world, voice));
    }
}
