namespace RonMods.EndToEnd.Tests;

/// <summary>A virus scanner takes files out of the mod library, or out of the game the moment they appear. Only the mods that need them stay out.</summary>
public sealed class LeftOutScenarios
{
    private const string Win64 = GameFolders.Binaries + "/";

    private static string InLibrary(World world, ModPackage mod, ModFile file) => Oracle.LibraryFile(world.State, mod, file);
    private static bool InGame(World world, ModFile file) => File.Exists(world.Sandbox.GameFile(file.Target!.RelativePath));
    private static ModFile FileOf(ModPackage mod, FileKind kind) => mod.InstallFiles.First(f => f.Kind == kind);
    private static bool HasPak(World world, ModPackage mod) => Directory.EnumerateDirectories(world.Sandbox.GameFile(GameFolders.ManagedPaks)).Any(d => Path.GetFileName(d)[5..] == mod.FolderName);

    [Theory(DisplayName = "坏了的话：mod 库里少了一个文件，别的 mod 也全都应用不了")]
    [InlineData("menu", FileKind.Pak, false)]
    [InlineData("menu", FileKind.Pak, true)]
    [InlineData("gunsounds-b", FileKind.FmodBank, true)]
    [InlineData("intro", FileKind.Movie, false)]
    [InlineData("voice-judge", FileKind.VoiceOver, true)]
    public async Task A_file_missing_from_the_library_keeps_only_its_mod_out(string key, FileKind kind, bool installed)
    {
        await using var world = await World.CreateAsync(scenario: $"missing-{key}-{installed}");
        var robbed = await world.ImportAsync(key);
        var other = await world.ImportAsync("flashlight");
        await world.EnableAsync(robbed, other);
        var file = FileOf(robbed, kind);
        var path = InLibrary(world, robbed, file);
        var content = File.ReadAllBytes(path);
        if (installed) await world.ApplyAsync();
        var before = world.Snapshot();
        File.Delete(path);

        // The window still shows the mod as one that will be installed, so it asks again first.
        await Assert.ThrowsAsync<PlanChangedException>(() => World.Within(world.Manager.ApplyAsync(world.State, null, World.Ct), "ApplyAsync"));
        world.AssertUnchangedSince(before, "a plan that is no longer the one that was shown");
        var block = world.Row(robbed).Blocked;
        Assert.Equal(BlockReason.ReimportNeeded, block?.Reason);
        Assert.Contains(Path.GetFileName(path), block!.Message);
        Assert.Contains("重新导入", block.Message);
        await World.Within(world.Manager.ApplyAsync(world.State, null, World.Ct), "ApplyAsync");
        Assert.True(world.Row(other).Applied && HasPak(world, other));
        Assert.False(world.Row(robbed).Applied || HasPak(world, robbed));
        Assert.Equal(0, world.State.PendingChanges);
        await world.DisableAsync(other);
        await World.Within(world.Manager.ApplyAsync(world.State, null, World.Ct), "ApplyAsync");
        world.AssertPristine("only the mod with the missing file is enabled");

        // The scanner gives the file back.
        File.WriteAllBytes(path, content);
        await world.Manager.RefreshAsync(World.Ct);
        await world.EnableAsync(other);
        await world.ApplyAsync();
        await world.RestoreAsync();
    }

    [Theory(DisplayName = "坏了的话：玩家改过或换过 mod 库里的文件，应用后还是旧的，或者每次都说要重新应用")]
    [InlineData(false)]
    [InlineData(true)]
    public async Task What_the_library_has_now_is_installed(bool shared)
    {
        await using var world = await World.CreateAsync(scenario: $"library-changed-{shared}");
        await world.ImportAsync(ScriptArchives.Small(Ue4ssLayout.New));
        var menu = await world.ImportAsync("menu");
        var scripts = await world.ImportAsync("scripts");
        var voice = await world.ImportAsync("voice-judge");
        await world.EnableAsync(menu, scripts, voice);
        await world.ApplyAsync();
        if (shared) await world.UpgradeWithSharedPaksAsync();
        ModPackage[] mods = [menu, scripts, voice];
        foreach (var text in new[] { "longer than it was when it was imported, whatever it was", "x" })
        {
            foreach (var mod in mods)
                foreach (var file in mod.InstallFiles.Where(f => f.Kind != FileKind.Ue4ssMod || f.LibraryPath.EndsWith(".lua", StringComparison.Ordinal)))
                {
                    var path = InLibrary(world, mod, file);
                    FileTools.OverwriteInPlace(path, text == "x" ? "x"u8.ToArray() : [.. File.ReadAllBytes(path), .. System.Text.Encoding.UTF8.GetBytes(text)], DateTime.UtcNow);
                }
            await world.Manager.RefreshAsync(World.Ct);
            Assert.All(mods, m => Assert.Null(world.Row(m).Blocked));
            Assert.True(world.State.Preview.NeedsApply);
            // Compares the game with the library, byte for byte, and that nothing is left to apply.
            await world.ApplyAsync();
            await world.RestartAppAsync();
            Assert.False(world.State.Preview.NeedsApply, world.WhatThePlayerSees());
            Assert.All(mods, m => Assert.True(world.Row(m).Applied));
        }
        await world.RestoreAsync();
    }

    /// <summary>Takes files the moment they are in the game. The report comes after each file, before the next one.</summary>
    private sealed class Scanner(World world, params string[] names) : IProgress<OperationProgress>
    {
        public int Taken { get; private set; }

        public void Report(OperationProgress value)
        {
            foreach (var path in names.Select(n => world.Sandbox.GameFile(Win64 + n)).Where(File.Exists))
            {
                File.Delete(path);
                Taken++;
            }
        }
    }

    [Fact(DisplayName = "坏了的话：杀毒软件拿走 UE4SS.dll，连普通 pak 也装不了，或者脚本 mod 假装装好了")]
    public async Task Without_UE4SS_everything_else_is_installed()
    {
        await using var world = await World.CreateAsync();
        await world.ImportAsync(ScriptArchives.Small(Ue4ssLayout.New));
        var scripts = await world.ImportAsync("scripts");
        var mixed = await world.ImportAsync("mixed");
        var plain = await world.ImportAsync("flashlight");
        var bank = await world.ImportAsync("gunsounds-a");
        await world.EnableAsync(scripts, mixed, plain, bank);
        await world.OrderLastAsync(scripts, mixed, plain, bank);
        var scanner = new Scanner(world, "ue4ss/UE4SS.dll");
        // The game does not start before the player has heard about it.
        var error = await Assert.ThrowsAsync<ModsLeftOutException>(() => World.Within(world.Manager.ApplyAndLaunchAsync(world.State, scanner, World.Ct), "ApplyAndLaunchAsync"));
        Assert.Equal((1, 0), (scanner.Taken, world.App.Locator.Launches));
        Assert.Contains("UE4SS.dll", Assert.Single(error.Mods));
        await world.Manager.LaunchAsync(World.Ct);
        Assert.Equal(1, world.App.Locator.Launches);
        Assert.True(HasPak(world, plain) && InGame(world, FileOf(bank, FileKind.FmodBank)));
        Assert.True(world.Row(plain).Applied && world.Row(bank).Applied);
        Assert.False(world.Row(scripts).Applied || world.Row(mixed).Applied);
        Assert.False(HasPak(world, mixed));
        Assert.False(Directory.Exists(world.Sandbox.GameFile(Win64 + "ue4ss")) || File.Exists(world.Sandbox.GameFile(Win64 + "dwmapi.dll")));
        var said = Assert.Single(world.State.Notices, n => n.Contains("UE4SS.dll"));
        Assert.Contains(scripts.Name, said);
        Assert.Contains(mixed.Name, said);
        Assert.Contains("在杀毒软件里允许它", said);

        // After a restart it is not said any more, but the list still tells the truth.
        await world.RestartAppAsync();
        Assert.False(world.Row(scripts).Applied || world.Row(mixed).Applied);
        Assert.True(world.Row(plain).Applied && world.State.Preview.NeedsApply);
        // Now it is allowed.
        await world.ApplyAsync();
        await world.RestoreAsync();
    }

    [Fact(DisplayName = "坏了的话：杀毒软件拿走一个 mod 的 dll，别的 dll mod 也装不了，或者它只装了一半")]
    public async Task A_mod_whose_dll_is_taken_stays_out_as_a_whole()
    {
        await using var world = await World.CreateAsync();
        async Task<ModPackage> Drop(string name, int id, params string[] files)
        {
            var archive = new ModArchive(name, $"{name}-{id}-1-0-1797480690.zip", "", [.. files.Select(f => new ArchiveEntry(Win64 + f, System.Text.Encoding.UTF8.GetBytes(name + f), FileKind.GameDll, Place.GameFile))]);
            var path = Path.Combine(world.Sandbox.Root, "MoreDownloads", archive.FileName);
            FileTools.Write(path, archive.ToZip());
            await using var session = await World.Within(world.Manager.BeginImportAsync([path], World.Ct), "BeginImportAsync");
            return await World.Within(world.Manager.CommitImportAsync(session, ImportChoices.Defaults(session.Analysis) with { TrustGameDll = true }, null, null, World.Ct), "CommitImportAsync");
        }
        var one = await Drop("One", 1, "version.dll", "One.ini");
        var two = await Drop("Two", 2, "winmm.dll", "Two.ini");
        var three = await Drop("Three", 3, "hid.dll", "Three.ini");
        var plain = await world.ImportAsync("flashlight");
        await world.EnableAsync(one, two, three, plain);
        await World.Within(world.Manager.ApplyAsync(world.State, new Scanner(world, "version.dll", "winmm.dll"), World.Ct), "ApplyAsync");
        Assert.True(world.Row(three).Applied && world.Row(plain).Applied);
        Assert.False(world.Row(one).Applied || world.Row(two).Applied);
        string[] left = ["version.dll", "One.ini", "winmm.dll", "Two.ini"];
        Assert.DoesNotContain(left, f => File.Exists(world.Sandbox.GameFile(Win64 + f)));
        Assert.Contains(world.State.Notices, n => n.Contains("version.dll（“One”）"));
        Assert.Contains(world.State.Notices, n => n.Contains("winmm.dll（“Two”）"));
        await world.DisableAsync(one, two, three, plain);
        await World.Within(world.Manager.ApplyAsync(null, World.Ct), "ApplyAsync");
        world.AssertPristine("after all mods were switched off");
    }

    [Fact(DisplayName = "坏了的话：杀毒软件拿走一个普通 pak，别的 mod 也全都装不了")]
    public async Task A_plain_pak_that_is_taken_keeps_only_its_mod_out()
    {
        await using var world = await World.CreateAsync();
        var menu = await world.ImportAsync("menu");
        var plain = await world.ImportAsync("flashlight");
        await world.EnableAsync(menu, plain);
        await world.OrderLastAsync(menu, plain);
        var pak = Path.GetFileName(FileOf(menu, FileKind.Pak).LibraryPath);
        var scanner = new Reports(() => { foreach (var path in Directory.GetFiles(world.Sandbox.GameFile(GameFolders.Paks), pak, SearchOption.AllDirectories)) File.Delete(path); });
        await World.Within(world.Manager.ApplyAsync(world.State, scanner, World.Ct), "ApplyAsync");
        Assert.True(world.Row(plain).Applied && HasPak(world, plain));
        Assert.False(world.Row(menu).Applied || HasPak(world, menu));
        // Its sound and movie are out as well, and the game has its own again.
        foreach (var file in menu.InstallFiles.Where(f => f.Kind != FileKind.Pak))
            Assert.Equal(world.Baseline.Find(Oracle.KeyOf(file.Target!))?.Bytes, InGame(world, file) ? File.ReadAllBytes(world.Sandbox.GameFile(file.Target!.RelativePath)) : null);
        Assert.Contains(world.State.Notices, n => n.StartsWith($"{pak}（“{menu.Name}”）"));
        await world.ApplyAsync();
        await world.RestoreAsync();
    }

    private sealed class Reports(Action then) : IProgress<OperationProgress>
    {
        public void Report(OperationProgress value) => then();
    }

    [Fact(DisplayName = "坏了的话：库里少了一个用不上的文件，整个 mod 就不装了，或者谁也没告诉玩家")]
    public async Task A_missing_file_that_is_not_needed_is_only_mentioned()
    {
        await using var world = await World.CreateAsync();
        var one = await world.ImportAsync("gunsounds-b");
        var two = await world.ImportAsync("gunsounds-a");
        await world.EnableAsync(one, two);
        await world.OrderLastAsync(one, two);
        // Both bring this one, and the later mod wins.
        var covered = one.InstallFiles.Single(f => two.InstallFiles.Any(o => o.Target!.Equals(f.Target)));
        var content = File.ReadAllBytes(InLibrary(world, one, covered));
        File.Delete(InLibrary(world, one, covered));
        await world.Manager.RefreshAsync(World.Ct);
        Assert.Null(world.Row(one).Blocked);
        Assert.Contains(world.State.Notices, n => n.Contains("用不上") && n.Contains(one.Name) && n.Contains(Path.GetFileName(covered.LibraryPath)));
        await World.Within(world.Manager.ApplyAsync(world.State, null, World.Ct), "ApplyAsync");
        Assert.True(world.Row(one).Applied && world.Row(two).Applied);
        await world.DisableAsync(two);
        Assert.Equal(BlockReason.ReimportNeeded, world.Row(one).Blocked?.Reason);
        File.WriteAllBytes(InLibrary(world, one, covered), content);
        await world.Manager.RefreshAsync(World.Ct);
        await world.ApplyAsync();
        await world.RestoreAsync();
    }

    [Fact(DisplayName = "坏了的话：管理器读不出内容的 pak（例如很火的 Asteria）被拦下，或者只装了一部分")]
    public async Task A_pak_that_cannot_be_read_is_installed_like_any_other()
    {
        await using var world = await World.CreateAsync();
        var good = ModArchiveCatalog.PakBytes("cut off", ModArchiveCatalog.RootMount, [ModArchiveCatalog.FlashlightAsset], 3, null);
        (string Name, byte[] Data)[] paks = [("pakchunk99-Mods_Locked_P.pak", [.. Enumerable.Range(0, 5000).Select(i => (byte)(i * 7))]), ("pakchunk99-Mods_CutOff_P.pak", good[..^20]), ("pakchunk99-Mods_Good_P.pak", good)];
        var mod = await world.ImportAsync(new ModArchive("unreadable", "Unreadable-9442-1-0-1790000000.zip", "", [.. paks.Select(p => new ArchiveEntry(p.Name, p.Data, FileKind.Pak, Place.ManagedPak))]));
        await world.EnableAsync(mod);
        Assert.Null(world.Row(mod).Blocked);
        Assert.Equal(2, world.State.Conflicts.Unreadable.Count);
        await world.ApplyAsync();
        Assert.True(world.Row(mod).Applied);
        Assert.All(paks, p => Assert.Single(world.Snapshot().WithContent(p.Data)));
        // The check of the game does not call them broken either.
        Assert.DoesNotContain((await world.Manager.CheckHealthAsync(World.Ct)).Items, i => paks.Any(p => i.Message.Contains(p.Name) || i.Details.Any(d => d.Contains(p.Name))));
        await world.Manager.ApplyAndLaunchAsync(world.State, null, World.Ct);
        Assert.Equal(1, world.App.Locator.Launches);
        await world.RestoreAsync();
    }

    private static async Task<ModPackage> DropAsync(World world, string name, int id, params (string Path, string Content)[] files)
    {
        var path = Path.Combine(world.Sandbox.Root, "MoreDownloads", $"{name}-{id}-1-0-1797480690.zip");
        FileTools.Write(path, new ModArchive(name, Path.GetFileName(path), "", [.. files.Select(f => new ArchiveEntry(f.Path, System.Text.Encoding.UTF8.GetBytes(f.Content), null, Place.GameFile))]).ToZip());
        await using var session = await world.Manager.BeginImportAsync([path], World.Ct);
        return await world.Manager.CommitImportAsync(session, ImportChoices.Defaults(session.Analysis) with { TrustGameDll = true }, (Guid?)null, null, World.Ct);
    }

    [Fact(DisplayName = "坏了的话：杀毒软件拦了一个 mod，顶上来的另一个没给我看过就换掉我手动放的 dll")]
    public async Task Another_mod_does_not_replace_a_file_the_player_was_not_shown()
    {
        await using var world = await World.CreateAsync();
        var mine = System.Text.Encoding.UTF8.GetBytes("put in by hand");
        FileTools.Write(world.Sandbox.GameFile(Win64 + "other.dll"), mine);
        world.Rebaseline();
        var low = await DropAsync(world, "Low", 1, (Win64 + "version.dll", "low"), (Win64 + "other.dll", "other of low"));
        var high = await DropAsync(world, "High", 2, (Win64 + "version.dll", "high"), (Win64 + "bad.dll", "bad"));
        var plain = await world.ImportAsync("flashlight");
        await world.EnableAsync(low, high, plain);
        await world.OrderLastAsync(low, high);
        Assert.Equal(BlockReason.Conflict, world.Row(low).Blocked?.Reason);
        var error = await Assert.ThrowsAsync<ModsLeftOutException>(() => World.Within(world.Manager.ApplyAndLaunchAsync(world.State, new Scanner(world, "bad.dll"), World.Ct), "ApplyAndLaunchAsync"));
        Assert.Contains(error.Mods, m => m.Contains("“Low”", StringComparison.Ordinal) && m.Contains("other.dll", StringComparison.Ordinal));
        Assert.Equal(mine, File.ReadAllBytes(world.Sandbox.GameFile(Win64 + "other.dll")));
        Assert.False(File.Exists(world.Sandbox.GameFile(Win64 + "version.dll")));
        Assert.True(world.Row(plain).Applied);

        // The way the message says: now it is shown, and then done.
        await world.DisableAsync(high);
        Assert.Contains(world.State.Preview.Steps, s => s.BacksUpOriginal && s.Target.RelativePath == Win64 + "other.dll");
        await World.Within(world.Manager.ApplyAsync(world.State, null, World.Ct), "ApplyAsync");
        Assert.True(world.Row(low).Applied);
        await world.DisableAsync(low, plain);
        await World.Within(world.Manager.ApplyAsync(world.State, null, World.Ct), "ApplyAsync");
        world.AssertPristine("everything is off again");
    }

    [Fact(DisplayName = "坏了的话：我自己的说明本来就会留着，库里少了 mod 的同名说明，整个 mod 却装不上")]
    public async Task A_text_that_stays_as_the_player_put_it_is_not_needed_from_the_library()
    {
        await using var world = await World.CreateAsync();
        FileTools.Write(world.Sandbox.GameFile(Win64 + "README.txt"), "mine"u8.ToArray());
        var mod = await DropAsync(world, "Dll", 1, (Win64 + "version.dll", "d"), (Win64 + "README.txt", "of the mod"));
        await world.EnableAsync(mod);
        File.Delete(Path.Combine(world.Sandbox.LibraryRoot, "mods", mod.FolderName, Win64 + "README.txt"));
        await world.Manager.RefreshAsync(World.Ct);
        await World.Within(world.Manager.ApplyAsync(world.State, null, World.Ct), "ApplyAsync");
        Assert.True(world.Row(mod) is { Applied: true, Blocked: null });
        Assert.Equal(("mine", "d"), (File.ReadAllText(world.Sandbox.GameFile(Win64 + "README.txt")), File.ReadAllText(world.Sandbox.GameFile(Win64 + "version.dll"))));
        // Without the player's own the mod's would be installed, and that is gone.
        File.Delete(world.Sandbox.GameFile(Win64 + "README.txt"));
        await world.Manager.RefreshAsync(World.Ct);
        Assert.True(world.Row(mod).Blocked?.FileGone);
    }

    [Fact(DisplayName = "坏了的话：更新后的 mod 还没装上，它改过的设置就先删了")]
    public async Task Settings_of_an_updated_mod_wait_until_it_is_installed()
    {
        const string mine = "speed=9, mine";
        await using var world = await World.CreateAsync();
        ModArchive Radio(string version) => PartScenarios.Archive("Radio", 3, version, (Win64 + "version.dll", "dll " + version), (Win64 + "Radio.ini", "speed=" + version));
        var mod = await PartScenarios.DropAsync(world, Radio("1-0"), trust: true);
        await world.EnableAsync(mod);
        await PartScenarios.ApplyAsync(world);
        PartScenarios.Write(world, Win64 + "Radio.ini", mine);
        await world.DisableAsync(mod);
        await PartScenarios.ApplyAsync(world);
        await PartScenarios.DropAsync(world, Radio("2-0"), trust: true);
        var dll = Directory.GetFiles(Path.Combine(world.Sandbox.LibraryRoot, "mods", mod.FolderName), "version.dll", SearchOption.AllDirectories).Single();
        File.Delete(dll);
        await world.EnableAsync(mod, await world.ImportAsync("flashlight"));
        await PartScenarios.ApplyAsync(world);
        Assert.NotNull(world.Row(mod).Blocked);
        Assert.Single(PartScenarios.Everywhere(world, mine));
        // Again, from a new start: it is still waiting.
        await world.RestartAppAsync();
        await PartScenarios.ApplyAsync(world);
        Assert.Single(PartScenarios.Everywhere(world, mine));

        // Now it can be installed, and as after every update the author's settings are the ones in use.
        FileTools.Write(dll, "dll 2-0"u8.ToArray());
        await world.Manager.RefreshAsync(World.Ct);
        Assert.Null(world.Row(mod).Blocked);
        await PartScenarios.ApplyAsync(world);
        Assert.Equal("speed=2-0", PartScenarios.Read(world, Win64 + "Radio.ini"));
        Assert.Empty(PartScenarios.Everywhere(world, mine));
    }

    [Fact(DisplayName = "坏了的话：游戏里一个 mod 的文件读不了，别的 mod 也全都装不了")]
    public async Task A_file_that_cannot_be_read_keeps_only_its_mod_out()
    {
        if (OperatingSystem.IsWindows()) return; // needs a mode that only the Mac has; the engine's own tests do without
        await using var world = await World.CreateAsync();
        var radio = await PartScenarios.DropAsync(world, PartScenarios.Archive("Radio", 3, "1-0", (Win64 + "version.dll", "dll 1")), trust: true);
        var plain = await world.ImportAsync("flashlight");
        await world.EnableAsync(radio);
        await PartScenarios.ApplyAsync(world);
        await world.EnableAsync(plain);
        var path = world.Sandbox.GameFile(Win64 + "version.dll");
        var mode = File.GetUnixFileMode(path);
        File.SetUnixFileMode(path, UnixFileMode.None);
        try
        {
            await world.Manager.RefreshAsync(World.Ct);
            // It is installed, so nothing has to be done about it; the player hears that something is wrong.
            Assert.True(world.Row(radio) is { Applied: true, Blocked: null });
            var said = Assert.Single(world.State.Notices, n => n.Contains("“Radio”"));
            Assert.Contains("读不了", said);
            Assert.DoesNotContain("写入", said);
            await PartScenarios.ApplyAsync(world);
            Assert.True(world.Row(plain).Applied);
            // Nobody knows whether it was changed, so it cannot be taken out either.
            await world.DisableAsync(radio, plain);
            await PartScenarios.ApplyAsync(world);
            Assert.True(world.Row(radio) is { Enabled: true, Applied: true } && world.Row(plain) is { Enabled: false, Applied: true });
            Assert.Contains(world.State.Notices, n => n.Contains("没能停用“Radio”"));
        }
        finally { File.SetUnixFileMode(path, mode); }
        Assert.Equal("dll 1", File.ReadAllText(path));
        await world.Manager.RefreshAsync(World.Ct);
        await PartScenarios.ApplyAsync(world);
        Assert.True(world.Row(radio) is { Applied: true, Blocked: null });
        await world.DisableAsync(radio, plain);
        await PartScenarios.ApplyAsync(world);
        world.AssertPristine("after all mods were switched off");
    }

    [Fact(DisplayName = "坏了的话：一个文件夹没有写入权限，别的 mod 也全都装不了，或者没说是哪个 mod")]
    public async Task A_folder_that_cannot_be_written_keeps_only_its_mod_out()
    {
        if (OperatingSystem.IsWindows()) return; // needs a mode that only the Mac has; the engine's own tests do without
        await using var world = await World.CreateAsync();
        var voice = await world.ImportAsync("voice-judge");
        var intro = await world.ImportAsync("intro");
        await world.EnableAsync(voice, intro);
        var movie = world.Sandbox.GameFile($"{GameFolders.Movies}/ReadyOrNot_StartupMovie.mp4");
        var original = File.ReadAllBytes(movie);
        var folder = Path.GetDirectoryName(movie)!;
        // Who starts the game is asked first.
        var error = await FailureScenarios.WithoutWriteAccess(folder, movie, () => Assert.ThrowsAsync<ModsLeftOutException>(() => world.Manager.ApplyAndLaunchAsync(world.State, null, World.Ct)));
        Assert.Contains($"“{intro.Name}”", Assert.Single(error.Mods));
        Assert.Equal((true, false), (world.Row(voice).Applied, world.Row(intro).Applied));
        Assert.Equal(original, File.ReadAllBytes(movie));

        await world.ApplyAsync();
        var installed = File.ReadAllBytes(movie);
        await FailureScenarios.WithoutWriteAccess(folder, movie, async () => { await world.Manager.RestoreAllAsync(null, World.Ct); return true; });
        Assert.Equal((false, true), (world.Row(voice).Enabled, world.Row(intro).Enabled));
        Assert.Equal(installed, File.ReadAllBytes(movie));
        Assert.All(voice.InstallFiles, f => Assert.False(InGame(world, f)));
        await world.Manager.RestoreAllAsync(null, World.Ct);
        world.AssertPristine("once it can be written");
    }
}
