using RonMods.Contracts;

namespace RonMods.Manager.Tests;

public class RonbankTests : TestBase
{
    private const string Unknown = "MZ ronbank loader 9.9.9";
    internal static readonly (string, string)[] Loader = [("Core/dsound.dll", World.KnownRonbank), ("Core/ronbank.ini", "log=1"), ("fomod/info.xml", "x")];

    private ModPackage Sound(string name = "Sound", bool enabled = true) => W.Store.Seed(name, enabled, ("a.pak", "X/" + name), ($"ModBanks/{name}.bank", "bank " + name));

    private Task<IImportSession> Open(params (string, string)[] files) => M.BeginImportAsync([W.Archive("Loader.zip", files)], Ct);

    private async Task<ModPackage> Import(params (string, string)[] files)
    {
        await using var session = await Open(files);
        return await M.CommitImportAsync(session, ImportChoices.Defaults(session.Analysis), false, null, Ct);
    }

    private string[] Installed(Guid id) => W.Engine.Installed.Where(i => i.Value.Id == id).Select(i => i.Key.RelativePath).Order(StringComparer.Ordinal).ToArray();
    private string[] Ours() => Installed(IModStore.BankLoaderId);
    private void NothingLeft() => Assert.Empty(Directory.Exists(W.Store.StagingRoot) ? Directory.GetFileSystemEntries(W.Store.StagingRoot) : []);

    private void InGame(string relative, string content = "x")
    {
        var path = Path.Combine(W.Game.RootPath, relative);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, content);
    }

    // ---- import ----

    [Fact]
    public async Task Ronbank_itself_becomes_the_one_copy_and_no_mod()
    {
        await Start();
        await using (var session = await Open(Loader))
        {
            Assert.Equal("0.1.0", session.Ronbank?.Version);
            Assert.Null(session.CurrentBankLoader);
            Assert.Null(session.ExistingMod);
            NothingLeft();
            Assert.Equal(IModStore.BankLoaderId, (await M.CommitImportAsync(session, ImportChoices.Defaults(session.Analysis), false, null, Ct)).Id);
        }
        Assert.Empty(W.State.Mods);
        var kept = W.State.Ronbank.Loader!;
        Assert.Equal("0.1.0", kept.Version);
        Assert.NotNull(kept.Source.Sha256);
        Assert.Equal([RonbankPaths.Dll, RonbankPaths.Settings], kept.InstallFiles.Select(f => f.Target!.RelativePath));
        Assert.Equal(World.KnownRonbank, File.ReadAllText(W.Store.GetSourcePath(kept, kept.Files[0])));
        NothingLeft();

        await using var again = await Open(Loader);
        Assert.Equal(kept, again.CurrentBankLoader);
    }

    [Fact]
    public async Task A_build_nobody_looked_at_needs_an_explicit_yes()
    {
        await Start();
        await using var session = await Open(("dsound.dll", Unknown));
        Assert.False(session.Ronbank!.IsKnown);
        var choices = ImportChoices.Defaults(session.Analysis);
        var error = await Assert.ThrowsAsync<ManagerException>(() => M.CommitImportAsync(session, choices, false, null, Ct));
        Assert.Contains("Mod 库没有改动", error.Message);
        Assert.Null(W.Store.BankLoader);

        await M.CommitImportAsync(session, choices with { TrustBankLoader = true }, false, null, Ct);
        Assert.Null(W.State.Ronbank.Loader!.Version);
    }

    [Fact]
    public async Task A_dll_that_changed_since_it_was_looked_at_is_refused()
    {
        await Start();
        await using var session = await Open(Loader);
        W.Archives.Sources[session.SourcePaths[0]]["Core/dsound.dll"] = Unknown;
        await Assert.ThrowsAsync<ManagerException>(() => M.CommitImportAsync(session, ImportChoices.Defaults(session.Analysis) with { TrustBankLoader = true }, false, null, Ct));
        Assert.Null(W.Store.BankLoader);
        NothingLeft();
    }

    [Fact]
    public async Task Only_the_content_tells_and_the_file_nearest_the_top_counts()
    {
        await Start();
        await using (var other = await Open(("dsound.dll", "MZ another tool"), ("a.pak", "X/a")))
        {
            Assert.Null(other.Analysis.BankLoader);
            Assert.Null(other.Ronbank);
        }
        await using (var several = await Open(("x/y/dsound.dll", World.KnownRonbank), ("x/DSOUND.DLL", Unknown), ("dsound.dll", "MZ another tool")))
            Assert.Equal("x/DSOUND.DLL", several.Analysis.BankLoader!.Files[0].SourcePath);
        NothingLeft();

        // An archive without such a file is not touched at all.
        W.Archives.Extracted.Clear();
        await using (await Open(("a.pak", "X/a"), ("version.dll", "MZ"))) Assert.Empty(W.Archives.Extracted);
    }

    [Fact]
    public async Task One_inside_a_script_mod_belongs_to_that_mod()
    {
        await Start();
        await using var session = await Open(("Mods/Foo/dsound.dll", World.KnownRonbank), ("Mods/Foo/Scripts/main.lua", "x"));
        Assert.Null(session.Ronbank);
        var mod = await M.CommitImportAsync(session, ImportChoices.Defaults(session.Analysis), false, null, Ct);
        Assert.Contains(mod.InstallFiles, f => f.LibraryPath == "Mods/Foo/dsound.dll");
        Assert.Null(W.Store.BankLoader);
    }

    [Fact]
    public async Task A_file_that_is_too_big_is_not_looked_at()
    {
        await Start();
        await using var session = await Open(("dsound.dll", "ronbank loader" + new string('x', (int)RonbankPaths.MaxDllSize)), ("a.pak", "X/a"));
        Assert.Null(session.Analysis.BankLoader);
        Assert.Empty(W.Archives.Extracted);
    }

    [Theory]
    [InlineData("archives.Extract")]
    [InlineData("store.CreateStagingFolder")]
    public async Task Not_being_able_to_look_does_not_stop_the_import(string failure)
    {
        await Start();
        W.Probe.FailAt = failure;
        await using var session = await Open([.. Loader, ("a.pak", "X/a")]);
        Assert.Null(session.Analysis.BankLoader);
        W.Probe.FailAt = null;
        await M.CommitImportAsync(session, ImportChoices.Defaults(session.Analysis), false, null, Ct);
        Assert.Single(W.State.Mods);
        NothingLeft();
    }

    [Fact]
    public async Task Cancelling_while_looking_cancels_the_import()
    {
        await Start();
        using var cancel = new CancellationTokenSource();
        W.Probe.FailAt = "archives.Extract";
        W.Probe.MakeFailure = () => { cancel.Cancel(); return new OperationCanceledException(cancel.Token); };
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => M.BeginImportAsync([W.Archive("Loader.zip", Loader)], cancel.Token));
        NothingLeft();
    }

    [Fact]
    public async Task The_one_in_a_mods_archive_is_not_kept()
    {
        await Start();
        var mod = await Import([.. Loader, ("ModBanks/a.bank", "b")]);
        Assert.Equal(["ModBanks/a.bank"], mod.InstallFiles.Select(f => f.LibraryPath));
        Assert.Null(W.Store.BankLoader);
        Assert.True(W.State.Ronbank.IsMissing);
        Assert.Null(W.Row(mod).Blocked);
    }

    [Fact]
    public async Task The_name_of_the_folder_around_does_not_lose_the_hint()
    {
        await Start();
        await using var session = await Open(Loader);
        // Once with the file's own name, once with that of its folder.
        Assert.Equal(["Core/dsound.dll", "Core/dsound.dll"], W.Analyzer.Hints.Where(h => h is not null));
        Assert.True(session.Analysis.IsBankLoaderOnly);
    }

    // ---- download and removal ----

    [Fact]
    public async Task It_is_downloaded_on_request_and_leaves_no_temporary_file()
    {
        Sound();
        await Start();
        Assert.Null(W.DownloadFolder);
        Assert.True(W.State.Ronbank.IsMissing);
        Assert.Empty(W.State.Notices);

        W.DownloadFailure = new ManagerException("现在连不上 GitHub。");
        await Assert.ThrowsAsync<ManagerException>(async () => await M.DownloadRonbankAsync(await M.FindRonbankAsync(Ct), null, Ct));
        Assert.False(Directory.Exists(W.DownloadFolder));

        W.DownloadFailure = null;
        W.Archives.Quarantined = "dsound.dll";
        Assert.Contains("杀毒软件", (await Assert.ThrowsAsync<ManagerException>(async () => await M.DownloadRonbankAsync(await M.FindRonbankAsync(Ct), null, Ct))).Message);
        Assert.Null(W.Store.BankLoader);

        W.Archives.Quarantined = null;
        Assert.Equal(IModStore.BankLoaderId, (await M.DownloadRonbankAsync(await M.FindRonbankAsync(Ct), null, Ct)).Id);
        Assert.False(Directory.Exists(W.DownloadFolder));
        Assert.False(W.State.Ronbank.IsMissing);
        await Apply();
        Assert.Equal([RonbankPaths.Dll, RonbankPaths.Settings], Ours());
    }

    [Fact]
    public async Task A_new_release_the_player_agreed_to_needs_no_second_yes_and_has_the_version_of_its_tag()
    {
        await Start();
        W.Latest = known => known with { Version = "0.2.0", FileName = "ronbank-loader-0.2.0.zip", IsKnown = false };
        W.DownloadedRonbank = "MZ ronbank loader 0.2.0";
        var kept = await M.DownloadRonbankAsync(await M.FindRonbankAsync(Ct), null, Ct);
        Assert.Equal(("0.2.0", "0.2.0"), (kept.Version, W.State.Ronbank.Loader!.Version));
        // The same dll dropped in by hand is still asked about.
        await using var session = await Open(("Core/dsound.dll", "MZ ronbank loader 0.2.0"));
        await Assert.ThrowsAsync<ManagerException>(() => M.CommitImportAsync(session, ImportChoices.Defaults(session.Analysis), false, null, Ct));
    }

    [Fact]
    public async Task Removing_it_takes_it_out_with_the_next_apply_and_the_sounds_stay()
    {
        var mod = Sound();
        await Start();
        await Import(Loader);
        await Apply();
        await M.RemoveRonbankAsync();
        Assert.Equal(2, W.State.PendingChanges);
        await Apply();
        Assert.Empty(Ours());
        Assert.Equal(2, Installed(mod.Id).Length);
        Assert.True(W.State.Ronbank.IsMissing);
        await M.RemoveRonbankAsync();
        Assert.Equal(1, W.Probe.Count("store.RemoveBankLoader"));
    }

    // ---- what goes into the game ----

    [Fact]
    public async Task It_comes_and_goes_with_the_mods_that_need_it()
    {
        var one = Sound("One");
        var two = Sound("Two");
        W.Store.Seed("Plain", true, ("Modding.bank", "loaded by the game itself"));
        await Start();
        await Import(Loader);
        Assert.Equal(2, W.State.Ronbank.NeededBy);
        Assert.Contains(W.State.Preview.Steps, s => s.ModId == IModStore.BankLoaderId && s.ModName == "ronbank");
        await Apply();
        Assert.Equal([RonbankPaths.Dll, RonbankPaths.Settings], Ours());
        Assert.Equal((0, RonbankFound.Managed), (W.State.PendingChanges, W.State.Ronbank.Game));

        await M.SetEnabledAsync([one.Id], false);
        await Apply();
        Assert.Equal(2, Ours().Length);
        await M.SetEnabledAsync([two.Id], false);
        await Apply();
        Assert.Empty(Ours());
        Assert.Equal(0, W.State.Ronbank.NeededBy);
    }

    [Theory]
    [InlineData(RonbankFound.ByHand, false)]
    [InlineData(RonbankFound.OtherTool, true)]
    public async Task A_dll_that_is_not_ours_stays_and_the_sounds_are_installed(RonbankFound found, bool blocked)
    {
        W.Inspector.RonbankByOthers = found;
        var mod = Sound();
        await Start();
        await Import(Loader);
        await Apply();
        Assert.Empty(Ours());
        Assert.Equal(2, Installed(mod.Id).Length);
        Assert.True(W.Row(mod).Applied);
        Assert.Equal((blocked, false), (W.State.Ronbank.IsBlocked, W.State.Ronbank.IsMissing));
        Assert.Equal(blocked, W.State.Notices.Any(n => n.Contains("别的工具")));
        await M.SetEnabledAsync([mod.Id], false);
        Assert.Empty(W.State.Notices);
    }

    [Fact]
    public async Task A_copy_that_lost_its_dll_is_not_installed_and_a_new_one_is_offered()
    {
        var mod = Sound();
        await Start();
        await Import(Loader);
        File.Delete(W.Store.GetSourcePath(W.Store.BankLoader!, W.Store.BankLoader!.Files[0]));
        await M.RefreshAsync(Ct);
        Assert.True(W.State.Ronbank.IsMissing);
        Assert.Contains(W.State.Notices, n => n.Contains("杀毒软件") && n.Contains(RonbankPaths.DownloadName));
        await Apply();
        Assert.Empty(Ours());
        Assert.True(W.Row(mod).Applied);

        await M.DownloadRonbankAsync(await M.FindRonbankAsync(Ct), null, Ct);
        Assert.Empty(W.State.Notices);
        Assert.NotNull(W.State.Ronbank.Loader);
    }

    [Fact]
    public async Task A_dll_that_disappeared_from_the_game_is_explained()
    {
        Sound();
        await Start();
        await Import(Loader);
        await Apply();
        W.Engine.Drift.Add(new DriftedFile(Target(RonbankPaths.Dll), DriftKind.Missing, "ronbank"));
        W.Inspector.RonbankIsGone = true;
        await M.RefreshAsync(Ct);
        Assert.Contains("dsound.dll 不见了", Assert.Single(W.State.Notices));
        // Not "installed", and not "download it" either: applying puts the library's copy back.
        Assert.Equal((RonbankFound.None, false), (W.State.Ronbank.Game, W.State.Ronbank.IsMissing));
        Assert.True(W.State.Preview.NeedsApply);
        var applies = W.Engine.Applies;
        await Apply();
        Assert.Equal(applies + 1, W.Engine.Applies);
        Assert.Equal([RonbankPaths.Dll, RonbankPaths.Settings], Ours());
    }

    [Fact]
    public async Task A_path_that_is_too_long_leaves_out_only_ronbank()
    {
        var mod = Sound();
        W.Engine.TooLong = "dsound.dll";
        await Start();
        await Import(Loader);
        Assert.Null(W.Row(mod).Blocked);
        Assert.Contains("路径太长", Assert.Single(W.State.Notices));
        await Apply();
        Assert.Empty(Ours());
        Assert.True(W.Row(mod).Applied);
    }

    [Fact]
    public async Task Not_being_able_to_look_at_the_game_takes_nothing_out()
    {
        Sound();
        await Start();
        await Import(Loader);
        await Apply();
        W.Probe.FailAt = "inspector.Inspect";
        await M.RefreshAsync(Ct);
        Assert.Equal(0, W.State.PendingChanges);
        await Assert.ThrowsAsync<ManagerException>(Apply);
        Assert.Equal(2, Ours().Length);
    }

    [Fact]
    public async Task Without_the_library_it_is_not_reported_as_damaged()
    {
        Sound();
        await Start();
        await Import(Loader);
        await Apply();
        Directory.Move(W.Store.LibraryRoot, W.Store.LibraryRoot + ".away");
        await M.RefreshAsync(Ct);
        Assert.Contains("找不到 Mod 库文件夹", Assert.Single(W.State.Notices));
        Assert.NotNull(W.State.Ronbank.Loader);
    }

    [Fact]
    public async Task Sounds_from_a_pack_need_it_as_well()
    {
        await Start();
        var preview = await M.ReadPackAsync(W.Packs.Add(W.Root, "P", ("Gun", null, [("ModBanks/gun.bank", "b")])), Ct);
        await M.ImportPackAsync(preview, "P", false, false, null, Ct);
        Assert.False(W.State.Ronbank.IsMissing);
        await M.SetEnabledAsync([W.State.Mods.Single().Mod.Id], true);
        Assert.True(W.State.Ronbank.IsMissing);
    }

    // ---- back to the original game ----

    [Fact]
    public async Task One_put_in_by_hand_is_set_aside_with_its_settings_and_log()
    {
        foreach (var path in new[] { RonbankPaths.Dll, RonbankPaths.Settings, RonbankPaths.Log }) InGame(path);
        W.Inspector.RonbankByOthers = RonbankFound.OtherTool;
        await Start();
        var plan = await M.PlanFullResetAsync(Ct);
        Assert.Empty(plan.ForeignFiles);
        Assert.Contains("dsound.dll", Assert.Single(plan.LeftAlone));

        W.Inspector.RonbankByOthers = RonbankFound.ByHand;
        plan = await M.PlanFullResetAsync(Ct);
        Assert.Equal(new[] { RonbankPaths.Dll, RonbankPaths.Settings, RonbankPaths.Log }.Order(StringComparer.Ordinal), plan.ForeignFiles.Order(StringComparer.Ordinal));
        Assert.Empty(plan.LeftAlone);
        await M.FullResetAsync(plan.ForeignFiles, null, Ct);
        Assert.Equal(3, W.Engine.Aside.Single().Files.Count);
    }

    [Fact]
    public async Task Ours_leaves_with_a_reset_and_is_not_offered_as_foreign()
    {
        Sound();
        await Start();
        await Import(Loader);
        await Apply();
        foreach (var path in new[] { RonbankPaths.Dll, RonbankPaths.Settings, RonbankPaths.Log }) InGame(path);
        Assert.Empty((await M.PlanFullResetAsync(Ct)).ForeignFiles);

        // Settings that were there before ours would stay behind.
        W.Engine.StayingFiles = new HashSet<InstallTarget> { Target(RonbankPaths.Settings) };
        var plan = await M.PlanFullResetAsync(Ct);
        Assert.Equal([RonbankPaths.Settings], plan.ForeignFiles);
        await M.FullResetAsync(plan.ForeignFiles, null, Ct);
        Assert.Empty(W.Engine.Installed);
        Assert.Equal(0, W.State.PendingChanges);
    }

    [Theory]
    [InlineData(World.KnownRonbank, true)]
    [InlineData(Unknown, false)]
    public async Task One_without_records_is_mentioned_after_restoring(string dll, bool mentioned)
    {
        await Start();
        await Import(Loader);
        InGame(RonbankPaths.Dll, dll);
        W.Inspector.RonbankByOthers = RonbankFound.ByHand;
        await M.RestoreAllAsync(null, Ct);
        Assert.Equal(mentioned, W.State.Notices.Any(n => n.Contains("ronbank 还在游戏里")));
    }
}
