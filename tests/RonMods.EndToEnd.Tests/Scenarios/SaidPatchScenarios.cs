namespace RonMods.EndToEnd.Tests;

/// <summary>The program takes an archive for the same mod, and the player says that it is a patch. From then on it is one like any other.</summary>
public sealed class SaidPatchScenarios
{
    private const string Common = "pakchunk99-Mods_P.pak", Kit = "pakchunk99-NightKit_P.pak";

    private static ModArchive Archive(string file, int seed, params (string Pak, string Asset)[] paks) =>
        new(file, file, "", [.. paks.Select(p => new ModArchiveCatalog.Builder($"{file}-{seed}", seed).Pak(p.Pak, ModArchiveCatalog.RootMount, [$"ReadyOrNot/Content/{p.Asset}.uasset"], 1500))]);

    private static string Download(World world, ModArchive archive, int seed)
    {
        var path = Path.Combine(world.Sandbox.Root, "MoreDownloads", seed.ToString(System.Globalization.CultureInfo.InvariantCulture), archive.FileName);
        FileTools.Write(path, archive.ToZip());
        return path;
    }

    /// <param name="answer">What the player picks when the window asks about a mod: "patch", "update" or "new".</param>
    private static async Task<ModPackage> DropAsync(World world, string file, int seed, string? answer, params (string Pak, string Asset)[] paks)
    {
        await using var session = await World.Within(world.Manager.BeginImportAsync([Download(world, Archive(file, seed, paks), seed)], World.Ct), "BeginImportAsync");
        var choices = ImportChoices.Defaults(session.Analysis);
        if (answer is not null) Assert.Equal(ExistingRelation.SameMod, session.Relation);
        Assert.Equal(answer is not null, session.ExistingMod is not null);
        // Nothing here looks like a patch to the program.
        Assert.Empty(session.PatchFor);
        if (answer == "patch") choices = choices with { Name = choices.Name + "（补丁）", AsPatch = true, PatchOf = session.ExistingMod!.Id };
        return await World.Within(world.Manager.CommitImportAsync(session, choices, answer == "update" ? session.ExistingMod!.Id : null, null, World.Ct), "CommitImportAsync");
    }

    private static async Task ApplyAsync(World world)
    {
        await World.Within(world.Manager.ApplyAsync(null, World.Ct), "ApplyAsync");
        Assert.False(world.State.Preview.NeedsApply, world.DescribeSteps(world.State.Preview));
    }

    /// <summary>Whose copy of the pak is in the game, by the bytes in the library.</summary>
    private static string[] InGame(World world, string pak) =>
        [.. Directory.GetFiles(world.Sandbox.GameFile("ReadyOrNot/Content/Paks"), pak, SearchOption.AllDirectories).Select(File.ReadAllBytes)
            .Select(bytes => world.State.Mods.Single(r => r.Mod.Files.Any(f => f.LibraryPath == pak && File.ReadAllBytes(Path.Combine(world.Sandbox.LibraryRoot, "mods", r.Mod.FolderName, pak)).AsSpan().SequenceEqual(bytes))).Mod.Name).Order(StringComparer.Ordinal)];

    [Theory(DisplayName = "坏了的话：我说了是补丁，原来的 pak 还留在游戏里，或者拿掉了不相关的 mod 的，停用后换不回来")]
    [InlineData(Kit)]
    [InlineData(Common)]
    public async Task It_takes_the_place_of_the_paks_of_its_mod(string pak)
    {
        await using var world = await World.CreateAsync(scenario: $"said-patch-{pak}");
        var mod = await DropAsync(world, "Night Kit.zip", 1, null, (pak, "Kit/A"));
        // The name of this pak says nothing about whose it is. Only the player's answer does.
        var stranger = pak == Common ? await DropAsync(world, "Cat Posters.zip", 2, null, (Common, "Cat/A")) : null;
        var patch = await DropAsync(world, "Night Kit.zip", 3, "patch", (pak, "Kit/A"));
        string[] strangers = stranger is null ? [] : ["Cat Posters"];
        Assert.Equal((true, mod.Id), (world.Row(patch).Mod.Source.IsPatch, world.Row(patch).Mod.Source.PatchOf));
        Assert.Equal(patch.Id, world.State.ActiveProfile.Order[^1]);
        await ApplyAsync(world);
        Assert.Equal([.. strangers, "Night Kit（补丁）"], InGame(world, pak));

        // In the list as with every patch: not a conflict.
        Assert.Equal(["Night Kit"], world.Row(patch).Patches);
        Assert.Equal(["Night Kit（补丁）"], world.Row(mod).PatchedBy);
        Assert.Empty(world.Row(mod).OverriddenBy);
        if (stranger is not null) Assert.Empty(world.Row(stranger).PatchedBy);
        Assert.True(world.Manager.PlanModExport(patch.Id).IsPatch);

        // With the lower priority it is the mod's pak, and the player hears why.
        await world.OrderLastAsync(mod);
        await ApplyAsync(world);
        Assert.Equal([.. strangers, "Night Kit"], InGame(world, pak));
        Assert.Equal(["Night Kit"], world.Row(patch).CoveredByPatched);
        await world.OrderLastAsync(patch);
        await ApplyAsync(world);
        await world.RestartAppAsync();
        Assert.False(world.State.Preview.NeedsApply);
        Assert.Equal([.. strangers, "Night Kit（补丁）"], InGame(world, pak));

        await world.DisableAsync(patch);
        await ApplyAsync(world);
        Assert.Equal([.. strangers, "Night Kit"], InGame(world, pak));
        await world.EnableAsync(patch);
        // Its mod is off, then gone: the patch is installed by itself, as ever.
        await world.DisableAsync(mod);
        await ApplyAsync(world);
        Assert.Equal([.. strangers, "Night Kit（补丁）"], InGame(world, pak));
        await World.Within(world.Manager.RemoveModAsync(mod.Id, World.Ct), "RemoveModAsync");
        await ApplyAsync(world);
        Assert.Equal([.. strangers, "Night Kit（补丁）"], InGame(world, pak));
        Assert.True(world.Row(patch).Mod.Source.IsPatch);
        Assert.Empty(world.Row(patch).Patches);
        await world.Manager.RestoreAllAsync(null, World.Ct);
        world.AssertPristine("after restoring");
    }

    [Fact(DisplayName = "坏了的话：原来的 mod 更新以后，我说过的补丁不再是补丁，或者没有提醒旧补丁会盖住新版本")]
    public async Task It_stays_a_patch_when_its_mod_or_itself_is_updated()
    {
        await using var world = await World.CreateAsync();
        var mod = await DropAsync(world, "Night Kit.zip", 1, null, (Common, "Kit/A"));
        var patch = await DropAsync(world, "Night Kit.zip", 2, "patch", (Common, "Kit/A"));
        await using (var session = await world.Manager.BeginImportAsync([Download(world, Archive("Night Kit.zip", 3, (Common, "Kit/A")), 3)], World.Ct))
        {
            Assert.Equal(mod.Id, session.ExistingMod!.Id);
            Assert.Contains("Night Kit（补丁）", Assert.Single(session.Analysis.Issues, i => i.Code == IssueCode.OldPatchStaysOnTop).Message);
            await world.Manager.CommitImportAsync(session, ImportChoices.Defaults(session.Analysis), mod.Id, null, World.Ct);
        }
        await ApplyAsync(world);
        Assert.Equal(["Night Kit（补丁）"], InGame(world, Common));

        // The same archive as the patch: recognised by its bytes.
        await using (var session = await world.Manager.BeginImportAsync([Download(world, Archive("Night Kit.zip", 2, (Common, "Kit/A")), 2)], World.Ct))
        {
            Assert.Equal(patch.Id, (await session.FindExistingAsync(World.Ct))!.Id);
            await world.Manager.CommitImportAsync(session, ImportChoices.Defaults(session.Analysis), patch.Id, null, World.Ct);
        }
        Assert.Equal((true, mod.Id), (world.Row(patch).Mod.Source.IsPatch, world.Row(patch).Mod.Source.PatchOf));
        await ApplyAsync(world);
        Assert.Equal(["Night Kit（补丁）"], InGame(world, Common));
    }

    [Theory(DisplayName = "坏了的话：我说过的补丁导出分组给朋友后，在朋友那里不是补丁了")]
    [InlineData(false, true)]
    [InlineData(true, true)]
    [InlineData(false, false)]
    public async Task It_is_a_patch_for_the_friend_too(bool patchComesFirst, bool withItsMod)
    {
        await using var mine = await World.CreateAsync(scenario: $"said-patch-mine-{patchComesFirst}-{withItsMod}");
        await using var friends = await World.CreateAsync(scenario: $"said-patch-friend-{patchComesFirst}-{withItsMod}");
        var mod = await DropAsync(mine, "Night Kit.zip", 1, null, (Common, "Kit/A"));
        var patch = await DropAsync(mine, "Night Kit.zip", 2, "patch", (Common, "Kit/A"));
        if (patchComesFirst) await mine.OrderLastAsync(mod);
        if (!withItsMod) await mine.DisableAsync(mod);
        var pack = Path.Combine(friends.Sandbox.Root, "all.ronpack");
        await mine.Manager.ExportProfileAsync(mine.State.ActiveProfile.Id, pack, null, World.Ct);
        await friends.Manager.ImportPackAsync(await friends.Manager.ReadPackAsync(pack, World.Ct), "All", enable: true, trustCode: false, null, World.Ct);
        await ApplyAsync(friends);
        var there = friends.State.Mods.Single(r => r.Mod.Name == patch.Name).Mod;
        Assert.True(there.Source.IsPatch);
        // In the order it was sent in.
        Assert.Equal([patchComesFirst ? "Night Kit" : "Night Kit（补丁）"], InGame(friends, Common));
        Assert.Equal(withItsMod ? friends.State.Mods.Single(r => r.Mod.Name == mod.Name).Mod.Id : null, there.Source.PatchOf);
        Assert.NotEqual(mod.Id, there.Source.PatchOf);
        await friends.RestartAppAsync();
        Assert.False(friends.State.Preview.NeedsApply);
        // Once more: both are there already and stay what they are.
        await friends.Manager.ImportPackAsync(await friends.Manager.ReadPackAsync(pack, World.Ct), "Again", enable: true, trustCode: false, null, World.Ct);
        Assert.Equal(there.Source, friends.Row(there).Mod.Source);
    }

    [Fact(DisplayName = "坏了的话：补丁和原来的 mod 没有同名的 pak 时，原来的文件也被拿掉了")]
    public async Task Without_a_pak_of_the_same_name_both_are_installed()
    {
        await using var world = await World.CreateAsync();
        var mod = await DropAsync(world, "Night Kit.zip", 1, null, (Kit, "Kit/A"));
        var patch = await DropAsync(world, "Night Kit.zip", 2, "patch", ("pakchunk99-Fix_P.pak", "Kit/A"));
        await ApplyAsync(world);
        Assert.Equal(["Night Kit"], InGame(world, Kit));
        Assert.Equal(["Night Kit（补丁）"], InGame(world, "pakchunk99-Fix_P.pak"));
        Assert.True(world.Row(patch).Mod.Source.IsPatch);
        Assert.Empty(world.Row(patch).Patches);
        // The same content: whoever comes later in the list wins, and sorting puts a patch there.
        Assert.Equal(["Night Kit"], world.Row(patch).Overrides);
        await world.OrderLastAsync(mod);
        Assert.Equal(["Night Kit（补丁）"], world.Row(mod).Overrides);
        await world.Manager.SortAsync(world.Manager.PlanOrder([]), []);
        Assert.Equal(["Night Kit"], world.Row(patch).Overrides);
    }

    private const string Look = "pakchunk99-RedKitLook_1_P.pak", Cn = "pakchunk99-RedKitVoiceCN_2_P.pak", Jp = "pakchunk99-RedKitVoiceJP_2_P.pak";

    /// <summary>One look and the voices in two languages, each in a folder of its own.</summary>
    private static ModArchive AllVoices(string file, int seed) => new(file, file, "",
        [.. new[] { ("Char", Look), ("VoiceCN", Cn), ("VoiceJP", Jp) }.Select(p => new ModArchiveCatalog.Builder($"{file}-{seed}", seed).Pak($"{p.Item1}/{p.Item2}", ModArchiveCatalog.RootMount, [$"ReadyOrNot/Content/{p.Item1}.uasset"], 1500))]);

    /// <summary>In the game: per pak the name of the mod it is from.</summary>
    private static string[] VoicesInGame(World world) =>
        [.. Directory.GetFiles(world.Sandbox.GameFile("ReadyOrNot/Content/Paks"), "pakchunk99-RedKit*.pak", SearchOption.AllDirectories).Select(f => (Pak: Path.GetFileName(f), Bytes: File.ReadAllBytes(f)))
            .Select(f => $"{f.Pak[17..^6]} of {world.State.Mods.Single(r => r.Mod.Files.Any(l => l.LibraryPath.EndsWith(f.Pak, StringComparison.Ordinal) && File.ReadAllBytes(Path.Combine(world.Sandbox.LibraryRoot, "mods", r.Mod.FolderName, l.LibraryPath)).AsSpan().SequenceEqual(f.Bytes))).Mod.Name}").Order(StringComparer.Ordinal)];

    /// <summary>What the window hands over for the answer "a patch"; without a language it is left at what it starts with.</summary>
    private static async Task<ModPackage> DropVoicesAsync(World world, ModArchive archive, int seed, string? language, bool update = false)
    {
        await using var session = await World.Within(world.Manager.BeginImportAsync([Download(world, archive, seed)], World.Ct), "BeginImportAsync");
        Assert.Empty(session.PatchFor);
        Assert.NotNull(session.ExistingMod);
        if (update) Assert.Equal(ExistingRelation.SameMod, session.Relation);
        else Assert.DoesNotContain(session.Analysis.Variants.SelectMany(v => v.Options), o => o.FollowsLanguage);
        var analysis = update ? session.Analysis : session.Analysis with { Variants = session.PatchVariants };
        var group = Assert.Single(analysis.Variants, v => v.Options.Any(o => o.FollowsLanguage));
        var choices = ImportChoices.Defaults(analysis);
        if (language is not null) choices = choices with { SelectedOptions = new Dictionary<string, IReadOnlySet<string>>(choices.SelectedOptions) { [group.Id] = new HashSet<string> { group.Options.Single(o => o.Language == language).Id } } };
        if (!update) choices = choices with { Name = "All Voices", AsPatch = true, PatchOf = session.ExistingMod.Id };
        return await World.Within(world.Manager.CommitImportAsync(session, choices, update ? session.ExistingMod.Id : null, null, World.Ct), "CommitImportAsync");
    }

    private static async Task<(ModPackage Look, ModPackage Cn, ModPackage Jp)> WithVoicesAsync(World world)
    {
        async Task<ModPackage> Drop(string file, int seed, string pak)
        {
            await using var session = await world.Manager.BeginImportAsync([Download(world, Archive(file, seed, (pak, file)), seed)], World.Ct);
            return await world.Manager.CommitImportAsync(session, ImportChoices.Defaults(session.Analysis), (Guid?)null, null, World.Ct);
        }
        var mods = (await Drop("RedKit-5001-1-0-1797480690.zip", 1, Look), await Drop("RedKit VoiceCN-5001-1-0-1797480691.zip", 2, Cn), await Drop("RedKit VoiceJP-5001-1-0-1797480692.zip", 3, Jp));
        await world.DisableAsync(mods.Item3);
        return mods;
    }

    [Theory(DisplayName = "坏了的话：我说是补丁的包里有几种语言，换了语音包后它不跟着换，或者两种语言都装进了游戏")]
    [InlineData("RedKit-5001-1-1-1797990000.zip")]
    [InlineData("RedKit All Voices-5001-1-1-1797990000.zip")]
    public async Task It_follows_the_voices_that_are_on(string file)
    {
        await using var world = await World.CreateAsync(scenario: $"said-patch-voices-{file.Length}");
        var (_, cn, jp) = await WithVoicesAsync(world);
        var patch = await DropVoicesAsync(world, AllVoices(file, 4), 4, null);
        // Both languages are in the library and marked as such.
        Assert.Equal(["ja", "zh"], patch.InstallFiles.Select(f => f.Language?.Language).OfType<string>().Order());
        await ApplyAsync(world);
        Assert.Equal(["zh"], world.Row(patch).Languages);
        Assert.Equal(["Look_1 of All Voices", "VoiceCN_2 of All Voices"], VoicesInGame(world));

        async Task Japanese()
        {
            await world.DisableAsync(cn);
            await world.EnableAsync(jp);
            await ApplyAsync(world);
            Assert.Equal(["ja"], world.Row(patch).Languages);
            Assert.Equal(["Look_1 of All Voices", "VoiceJP_2 of All Voices"], VoicesInGame(world));
        }
        await Japanese();
        await world.RestartAppAsync();
        Assert.False(world.State.Preview.NeedsApply);

        // Off: the voices of the pack itself are back.
        await world.DisableAsync(patch);
        await ApplyAsync(world);
        Assert.Equal(["Look_1 of RedKit", "VoiceJP_2 of RedKit VoiceJP"], VoicesInGame(world));
        await world.EnableAsync(patch);

        // Its next version is asked about by its name; under the name of the mod itself, the same archive once more. It goes on following the voices.
        var next = file.Contains("All", StringComparison.Ordinal) ? AllVoices(file.Replace("5001-1-1-1797990000", "5001-1-2-1797999000", StringComparison.Ordinal), 5) : AllVoices(file, 4);
        Assert.Equal(patch.Id, (await DropVoicesAsync(world, next, 5, null, update: true)).Id);
        Assert.Equal((true, 2), (world.Row(patch).Mod.Source.IsPatch, world.Row(patch).Mod.InstallFiles.Count(f => f.Language is not null)));
        await world.EnableAsync(cn);
        await world.DisableAsync(jp);
        await ApplyAsync(world);
        Assert.Equal(["Look_1 of All Voices", "VoiceCN_2 of All Voices"], VoicesInGame(world));
        await Japanese();
        await world.Manager.RestoreAllAsync(null, World.Ct);
        world.AssertPristine("after restoring");
    }

    [Theory(DisplayName = "坏了的话：我给自己说的补丁指定了一种语言，换语音包或更新后变成了自动"), InlineData(false), InlineData(true)]
    public async Task A_language_picked_by_hand_stays(bool sameArchive)
    {
        await using var world = await World.CreateAsync(scenario: $"said-patch-picked-{sameArchive}");
        var (_, cn, jp) = await WithVoicesAsync(world);
        var patch = await DropVoicesAsync(world, AllVoices(sameArchive ? "RedKit-5001-1-1-1797990000.zip" : "RedKit All Voices-5001-1-1-1797990000.zip", 4), 4, "zh");
        async Task Check()
        {
            Assert.All(world.Row(patch).Mod.Files, f => Assert.Null(f.Language));
            await world.DisableAsync(cn);
            await world.EnableAsync(jp);
            await ApplyAsync(world);
            Assert.Equal(["Look_1 of All Voices", "VoiceCN_2 of All Voices", "VoiceJP_2 of RedKit VoiceJP"], VoicesInGame(world));
        }
        await Check();
        var again = sameArchive ? AllVoices("RedKit-5001-1-1-1797990000.zip", 4) : AllVoices("RedKit All Voices-5001-1-2-1797999000.zip", 5);
        Assert.Equal(patch.Id, (await DropVoicesAsync(world, again, 5, null, update: true)).Id);
        await Check();
    }

    [Fact(DisplayName = "坏了的话：以前只改了名字的那种，升级后被自动当成了补丁")]
    public async Task One_that_only_got_the_name_before_stays_what_it_was()
    {
        await using var world = await World.CreateAsync();
        await DropAsync(world, "Night Kit.zip", 1, null, (Common, "Kit/A"));
        await using (var session = await world.Manager.BeginImportAsync([Download(world, Archive("Night Kit.zip", 2, (Common, "Kit/A")), 2)], World.Ct))
            await world.Manager.CommitImportAsync(session, ImportChoices.Defaults(session.Analysis) with { Name = "Night Kit（补丁）" }, (Guid?)null, null, World.Ct);
        await world.RestartAppAsync();
        await ApplyAsync(world);
        Assert.Equal(["Night Kit", "Night Kit（补丁）"], InGame(world, Common));
        Assert.All(world.State.Mods, r => Assert.Equal((null, null), (r.Mod.Source.IsPatch, r.Mod.Source.PatchOf)));
    }

    [Theory(DisplayName = "坏了的话：窗口里勾了几个 mod，补丁却只对其中一个有效；或者没勾的也被换掉了")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task It_is_for_the_mods_that_were_picked(bool samePage)
    {
        const string pak = "pakchunk99-Camera_P.pak";
        string File_(string name, int id) => samePage ? $"{name} 9001 1.0 2026-12-20T08-00Z AHhotn6{id}r.zip" : $"{name}.zip";
        await using var world = await World.CreateAsync(scenario: $"picked-{samePage}");
        var mods = new List<ModPackage>();
        foreach (var (name, i) in new[] { "Alpha", "Bravo", "Delta" }.Select((n, i) => (n, i)))
        {
            await using var session = await world.Manager.BeginImportAsync([Download(world, Archive(File_(name, i), i, (pak, $"{name}/A")), i)], World.Ct);
            mods.Add(await world.Manager.CommitImportAsync(session, ImportChoices.Defaults(session.Analysis), (Guid?)null, null, World.Ct));
        }
        ModPackage patch;
        await using (var session = await world.Manager.BeginImportAsync([Download(world, Archive(File_("Fix", 9), 9, (pak, "Fix/A")), 9)], World.Ct))
        {
            Assert.Equal(mods.Select(m => m.Id).Order(), session.UpdateCandidates.Select(m => m.Id).Order());
            patch = await world.Manager.CommitImportAsync(session, ImportChoices.Defaults(session.Analysis) with { AsPatch = true, PatchOf = mods[0].Id, AlsoPatchOf = [mods[1].Id], PatchOfOnly = true }, (Guid?)null, null, World.Ct);
        }
        await world.EnableAsync([.. mods, patch]);
        await ApplyAsync(world);
        Assert.Equal(["Delta", "Fix"], InGame(world, pak));
        Assert.Equal(["Alpha", "Bravo"], world.Row(patch).Patches.Order());
        await world.RestartAppAsync();
        Assert.False(world.State.Preview.NeedsApply);
        await world.DisableAsync(patch);
        await ApplyAsync(world);
        Assert.Equal(["Alpha", "Bravo", "Delta"], InGame(world, pak));
    }

    [Fact(DisplayName = "坏了的话：我说了是 A 的补丁，却把不相关的 B 里同名的 pak 也拿掉")]
    public async Task It_leaves_a_mod_alone_that_it_is_not_for()
    {
        const string pak = "Camera_P.pak";
        await using var world = await World.CreateAsync();
        var mod = await DropAsync(world, "Alpha.zip", 1, null, (pak, "Alpha/A"));
        // The name of the pak says something, so the player is asked, and says that it is another mod.
        var stranger = await DropAsync(world, "Bravo.zip", 2, "new", (pak, "Bravo/A"));
        async Task<ModPackage> Patch(string name, int seed)
        {
            await using var session = await world.Manager.BeginImportAsync([Download(world, Archive(name, seed, (pak, "Alpha/A")), seed)], World.Ct);
            return await world.Manager.CommitImportAsync(session, ImportChoices.Defaults(session.Analysis) with { AsPatch = true, PatchOf = mod.Id }, (Guid?)null, null, World.Ct);
        }
        var patch = await Patch("Fix.zip", 3);
        await world.EnableAsync(mod, stranger, patch);
        await ApplyAsync(world);
        Assert.Equal(["Bravo", "Fix"], InGame(world, pak));
        Assert.Equal(["Alpha"], world.Row(patch).Patches);
        Assert.Empty(world.Row(stranger).PatchedBy);
        // Of two for the same mod the later one counts, as ever.
        var newer = await Patch("Fix two.zip", 4);
        await world.EnableAsync(newer);
        await ApplyAsync(world);
        Assert.Equal(["Bravo", "Fix two"], InGame(world, pak));
        // Its own mod is off: that is no reason to take another one's.
        await world.DisableAsync(mod, newer);
        await ApplyAsync(world);
        Assert.Equal(["Bravo", "Fix"], InGame(world, pak));
    }
}
