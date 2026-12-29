namespace RonMods.EndToEnd.Tests;

public sealed class InstallScenarios
{
    public static TheoryData<string> PlainArchives =>
        ["flashlight", "nightvision", "weapons", "voice-judge", "gunsounds-a", "gunsounds-b", "intro", "menu", "map", "map-evil", "chinese", "chinese-gbk", "hud-c"];

    [Theory(DisplayName = "坏了的话：mod 装上了，游戏里却没效果，或者还原后游戏和原来不一样")]
    [MemberData(nameof(PlainArchives))]
    public async Task Import_enable_apply_disable_restore(string key)
    {
        await using var world = await World.CreateAsync(scenario: "install-" + key);
        var mod = await world.ImportAsync(key, AllOptions);
        world.AssertPristine("importing alone must not touch the game");
        await world.EnableAsync(mod);
        world.AssertPristine("enabling must not touch the game before apply");
        Assert.True(world.State.PendingChanges > 0, "The manager shows no pending changes for an enabled mod that is not installed.");
        await world.ApplyAsync();
        world.AssertInstalledWhereTheGameLooks(mod, key);

        await world.DisableAsync(mod);
        await world.ApplyAsync();
        world.AssertPristine("after switching the only mod off and applying");

        await world.EnableAsync(mod);
        await world.ApplyAsync();
        await world.RestartAppAsync();
        Assert.Equal(0, world.State.PendingChanges);
        Assert.Empty(world.State.Preview.Drifted);
        await world.RestoreAsync();
        await world.RestartAppAsync();
        world.AssertPristine("after a restart");
        await world.BackToModsAsync();
        Assert.True(world.Row(mod).Enabled);
        await world.ApplyAsync();
        world.AssertInstalledWhereTheGameLooks(mod, key);
        await world.RestoreAsync();
        world.AssertNothingElseWasTouched();
    }

    [Fact(DisplayName = "坏了的话：二选一的 mod 装成了另一个版本，或者两个都装了")]
    public async Task Exclusive_variants_install_the_chosen_one()
    {
        await using var world = await World.CreateAsync();
        var mod = await world.ImportAsync("vest", analysis =>
        {
            var group = Assert.Single(analysis.Variants);
            Assert.Equal(SelectionMode.ExactlyOne, group.Mode);
            var option = Assert.Single(group.Options, o => o.SourcePaths.Any(p => p.StartsWith("Without Bomb/", StringComparison.Ordinal)));
            return ImportChoices.Defaults(analysis) with { SelectedOptions = new Dictionary<string, IReadOnlySet<string>> { [group.Id] = new HashSet<string> { option.Id } } };
        });
        await world.EnableAsync(mod);
        await world.ApplyAsync();
        world.AssertInstalledWhereTheGameLooks(mod, "vest", e => e.Path.StartsWith("Without", StringComparison.Ordinal));
        await world.RestoreAsync();
        world.AssertNothingElseWasTouched();
    }

    [Fact(DisplayName = "坏了的话：武器合集里没勾的枪也装进了游戏，或勾了的没装")]
    public async Task Collection_installs_only_what_was_ticked()
    {
        await using var world = await World.CreateAsync();
        var mod = await world.ImportAsync("weapons", analysis =>
        {
            var group = Assert.Single(analysis.Variants, g => g.Mode == SelectionMode.AnyNumber);
            var ids = group.Options.Where(o => o.SourcePaths.Any(p => p.Contains("_MP5_") || p.Contains("_MK18_"))).Select(o => o.Id).ToHashSet();
            Assert.Equal(2, ids.Count);
            var chosen = ImportChoices.Defaults(analysis);
            return chosen with { SelectedOptions = new Dictionary<string, IReadOnlySet<string>>(chosen.SelectedOptions) { [group.Id] = ids } };
        });
        await world.EnableAsync(mod);
        await world.ApplyAsync();
        world.AssertInstalledWhereTheGameLooks(mod, "weapons", e => e.Path.Contains("_MP5_") || e.Path.Contains("_MK18_"));
        await world.RestoreAsync();
    }

    [Fact(DisplayName = "坏了的话：没有角色文件夹的语音装错地方，游戏里听不到")]
    public async Task Loose_voice_goes_to_the_chosen_character()
    {
        await using var world = await World.CreateAsync();
        var mod = await world.ImportAsync("voice-loose", analysis =>
        {
            Assert.NotEmpty(analysis.VoiceQuestions);
            return ImportChoices.Defaults(analysis) with { VoiceFolders = analysis.VoiceQuestions.ToDictionary(q => q.Id, _ => "SWATEli") };
        });
        await world.EnableAsync(mod);
        await world.ApplyAsync();
        world.AssertInstalledWhereTheGameLooks(mod, "voice-loose", character: "SWATEli");
        await world.RestoreAsync();
    }

    [Theory(DisplayName = "坏了的话：没有 UE4SS 时脚本 mod 被装了一半，或者有了 UE4SS 还是装不上")]
    [InlineData("ue4ss", Ue4ssLayout.New)]
    [InlineData("ue4ss", Ue4ssLayout.Old)]
    [InlineData("logicmods", Ue4ssLayout.New)]
    [InlineData("scripts", Ue4ssLayout.New)]
    [InlineData("scripts-rival", Ue4ssLayout.Old)]
    [InlineData("mixed", Ue4ssLayout.New)]
    [InlineData("mixed", Ue4ssLayout.Old)]
    public async Task Script_mods_go_in_completely_or_not_at_all(string key, Ue4ssLayout layout)
    {
        await using var world = await World.CreateAsync(scenario: $"scripts-{key}-{layout}");
        await using (var session = await world.Manager.BeginImportAsync([world.Sandbox.ArchivePath(key)], World.Ct))
        {
            Assert.Contains(session.Analysis.Issues, i => i.Code == IssueCode.NeedsUe4ss);
            Assert.Equal(key != "logicmods", session.Analysis.Issues.Any(i => i.Code == IssueCode.ContainsCode));
            Assert.Equal(key == "ue4ss", session.Analysis.Issues.Any(i => i.Code == IssueCode.BundledUe4ss));
            Assert.Equal(key == "ue4ss", session.Analysis.Issues.Any(i => i.Code == IssueCode.BundledUe4ssSettings));
            Assert.Equal(key == "ue4ss", session.CanUseBundledLoader);
            Assert.DoesNotContain(session.Analysis.Issues, i => i.Code == IssueCode.NothingInstallable);
        }
        var mod = await world.ImportAsync(key, analysis => ImportChoices.Defaults(analysis) with { UseBundledLoader = false });
        var other = await world.ImportAsync("flashlight");
        await world.EnableAsync(mod, other);
        Assert.Null(world.State.Ue4ss.Loader);
        await world.ApplyAsync();
        Assert.Equal(BlockReason.Ue4ssMissing, world.Row(mod).Blocked?.Reason);
        Assert.Contains($"下载 {Ue4ssPaths.DownloadName}，不用解压，直接拖进来", world.Row(mod).Blocked!.Message);
        // The other mod is not held up, and neither is the game.
        Assert.True(world.Row(other).Applied);
        await world.Manager.ApplyAndLaunchAsync(null, World.Ct);
        Assert.Equal(1, world.App.Locator.Launches);
        var without = world.Snapshot();

        await world.ImportAsync(ScriptArchives.Small(layout));
        world.AssertUnchangedSince(without, "importing UE4SS before apply");
        Assert.True(world.State.PendingChanges > 0);
        await world.ApplyAsync();
        world.AssertInstalledWhereTheGameLooks(mod, key, layout: layout);

        await world.DisableAsync(mod);
        await world.ApplyAsync();
        world.AssertUnchangedSince(without, "switching the script mod off, which takes UE4SS out too");
        await world.EnableAsync(mod);
        await world.ApplyAsync();
        await world.RestartAppAsync();
        Assert.False(world.State.Preview.NeedsApply);

        await world.Manager.RemoveUe4ssAsync();
        await world.ApplyAsync();
        world.AssertUnchangedSince(without, "removing UE4SS from the library");
        await world.RestoreAsync();
        world.AssertNothingElseWasTouched();
    }

    [Fact(DisplayName = "坏了的话：需要额外加载器的声音 mod 装了没声音，玩家不知道为什么")]
    public async Task Extra_banks_come_with_a_warning()
    {
        await using var world = await World.CreateAsync();
        await using (var session = await world.Manager.BeginImportAsync([world.Sandbox.ArchivePath("modbanks")], World.Ct))
            Assert.Contains(session.Analysis.Issues, i => i.Code == IssueCode.NeedsBankLoader);
        var mod = await world.ImportAsync("modbanks");
        await world.EnableAsync(mod);
        await world.ApplyAsync();
        await world.RestoreAsync();
    }

    [Fact(DisplayName = "坏了的话：恶意压缩包把文件写到了游戏目录以外")]
    public async Task Zip_slip_writes_nothing_outside()
    {
        await using var world = await World.CreateAsync();
        try
        {
            var mod = await world.ImportAsync("zipslip");
            await world.EnableAsync(mod);
            await world.ApplyAsync();
            world.AssertInstalledWhereTheGameLooks(mod, "zipslip");
        }
        catch (ManagerException)
        {
            world.AssertPristine("a refused archive");
        }
        Assert.False(Directory.Exists(Path.Combine(world.Sandbox.Root, "trap")), "An absolute path from the archive was written.");
        var evil = Directory.EnumerateFiles(world.Outer, "*evil*", SearchOption.AllDirectories).ToList();
        Assert.True(evil.Count == 0, "Escaping entries were written: " + string.Join(", ", evil));
        await world.RestoreAsync();
        world.AssertNothingElseWasTouched();
    }

    [Theory(DisplayName = "坏了的话：坏压缩包让程序报看不懂的错，或在库里留下半个 mod")]
    [InlineData("damaged-truncated")]
    public async Task Damaged_archives_are_refused_cleanly(string key)
    {
        await using var world = await World.CreateAsync(scenario: key);
        var library = TreeSnapshot.Capture(("library", world.Sandbox.LibraryRoot));
        var error = await Assert.ThrowsAsync<ManagerException>(() => world.ImportAsync(key));
        Assert.Matches("[\\u4e00-\\u9fff]", error.Message);
        Assert.Empty(world.State.Mods);
        var left = TreeSnapshot.Capture(("library", world.Sandbox.LibraryRoot)).DifferencesFrom(library, compareFolders: false);
        Assert.True(left.Count == 0, "Files left in the library: " + TreeSnapshot.Format(left));
        await world.ImportAsync("flashlight");
        world.AssertPristine("a damaged archive");
        world.AssertNothingElseWasTouched();
    }

    [Fact(DisplayName = "坏了的话：玩家自己已有的同名地图缓存或语音，还原后找不回来")]
    public async Task Files_the_player_had_before_come_back()
    {
        await using var world = await World.CreateAsync(start: false);
        FileTools.Write(world.Sandbox.SaveFile($"{GameFolders.SaveGames}/Forest_House_WorldGen_155543.sav"), Content.Bytes("x.sav", "the player's own cache", 1));
        FileTools.Write(world.Sandbox.GameFile($"{GameFolders.VoiceMod}/SWATJudge/arrest_001.ogg"), Content.Bytes("x.ogg", "the player's own voice", 1));
        FileTools.Write(world.Sandbox.GameFile($"{GameFolders.ManagedPaks}/mine/own.pak"), ModArchiveCatalog.PakBytes("own", ModArchiveCatalog.RootMount, [ModArchiveCatalog.HudAsset], 1, null));
        world.Rebaseline();
        await world.StartAppAsync();
        Assert.Contains(world.State.Environment.ForeignPaks, p => p.EndsWith("own.pak", StringComparison.Ordinal));
        await world.EnableAsync(await world.ImportAsync("voice-judge"));
        await world.ApplyAsync();

        // In the save folder nothing is ever replaced, not even a cache; the player has to be told that it was left out.
        await world.EnableAsync(await world.ImportAsync("map"));
        await World.Within(world.Manager.ApplyAsync(null, World.Ct), "ApplyAsync");
        var cache = world.Snapshot().Find($"{Oracle.SaveRoot}/{GameFolders.SaveGames}/Forest_House_WorldGen_155543.sav");
        Assert.Equal("the player's own cache", cache?.Label);
        Assert.Contains(world.State.Notices, n => n.Contains("Forest_House_WorldGen_155543.sav"));
        await world.RestoreAsync();
    }

    /// <summary>Ticks everything that can be ticked together; keeps the default where only one is allowed.</summary>
    internal static ImportChoices AllOptions(PackageAnalysis analysis) => ImportChoices.Defaults(analysis) with
    {
        SelectedOptions = analysis.Variants.ToDictionary(v => v.Id, v => (IReadOnlySet<string>)v.Options
            .Where(o => v.Mode == SelectionMode.AnyNumber ? o.SourcePaths.Count > 0 : o.SelectedByDefault).Select(o => o.Id).ToHashSet()),
    };
}
