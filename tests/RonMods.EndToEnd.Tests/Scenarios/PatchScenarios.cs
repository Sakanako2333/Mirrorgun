using Pack = RonMods.EndToEnd.Tests.ModArchiveCatalog.Builder;

namespace RonMods.EndToEnd.Tests;

/// <summary>
/// A big character mod in five downloads of one page, then the author's update pack: some paks of each, both languages.
/// The player drops everything on the window and presses "import" each time without reading anything.
/// </summary>
public sealed class PatchScenarios
{
    private static readonly string[] Char = ["CharAppearancePrimaryA_110", "CharAppearancePrimaryB_111", "CharAppearanceExpansion_112", "CharMotionPhysics_113", "CharRuntime_114", "CharSelectorWardrobe_115", "CharThirdPerson_142", "Gear_150"];
    private static readonly string[] VoiceCn = ["VoiceCommon_120", "VoiceCNSupport_126", "VoiceCNGeneralA_127", "VoiceCNGeneralB_128", "VoiceCNGeneralC_129", "VoiceCNMap_130"];
    private static readonly string[] VoiceJp = ["VoiceCommon_120", "VoiceJPSupport_121", "VoiceJPGeneralA_122", "VoiceJPGeneralB_123", "VoiceJPGeneralC_124", "VoiceJPMap_125"];
    private const string ChatCn = "ChatVoiceCN_132", ChatJp = "ChatVoiceJP_133";

    /// <summary>What the update pack may look like inside; the real one could not be looked into without downloading it.</summary>
    public static TheoryData<string, string, string, bool> Cases()
    {
        var data = new TheoryData<string, string, string, bool>();
        foreach (var layout in new[] { "common", "separate", "single", "chat", "hotfix", "v10names", "chatfolders", "flat", "real" })
            foreach (var owned in new[] { "CN", "JP", "none", "JP, CN off" })
                foreach (var nexus in new[] { true, false })
                    data.Add(layout, owned, nexus ? "nexus" : "plain", false);
        // The unpacked folder instead of the zip.
        data.Add("separate", "JP", "nexus", true);
        data.Add("v10names", "CN", "plain", true);
        return data;
    }

    private static (string[] Char, string[] Cn, string[] Jp) Contents(string layout) => layout switch
    {
        "common" => (["CharRuntime_114", "CharSelectorWardrobe_115", "CharThirdPerson_142", "Gear_150"], ["VoiceCommon_120", "VoiceCNGeneralA_127"], ["VoiceCommon_120", "VoiceJPGeneralA_122"]),
        "single" => (["CharRuntime_114"], ["VoiceCNSupport_126"], ["VoiceJPSupport_121"]),
        // V10.1 as FaceDirector's readme describes it.
        "real" => (["CharRuntime_114", "CharSelectorWardrobe_115"], ["VoiceCNSupport_126"], ["VoiceJPSupport_121"]),
        "chat" => (["CharRuntime_114", "Gear_150"], [ChatCn], [ChatJp]),
        "hotfix" => (["CharRuntime_114", "CharHotfix_160"], ["VoiceCNDialogueHotfix_131", "ChatVoiceCNHotfix_161"], ["VoiceJPDialogueHotfix_126", "ChatVoiceJPHotfix_162"]),
        _ => (["CharRuntime_114", "CharSelectorWardrobe_115", "Gear_150"], ["VoiceCNSupport_126", ChatCn], ["VoiceJPSupport_121", ChatJp]),
    };

    private static string PathOf(string layout, string part, string pak) => (layout switch
    {
        "v10names" or "real" => $"AsteriaRedOne_{part}_V10/KEEP_INSIDE_ASTERIA/",
        "chatfolders" => pak.StartsWith("Chat", StringComparison.Ordinal) ? $"Chat{part}/" : $"{part}/",
        "flat" => "",
        _ => $"{part}/KEEP_INSIDE_ASTERIA/",
    }) + $"pakchunk99-Asteria{pak}_P.pak";

    private static string AssetOf(string pak) => $"ReadyOrNot/Content/Asteria/{pak}.uasset";

    private static ArchiveEntry Pak(Pack pack, string path, string pak, int size) => pack.Pak(path, ModArchiveCatalog.RootMount, [AssetOf(pak)], size);

    private static ModArchive Full(string part, string version, bool nexus, params string[] paks)
    {
        var pack = new Pack($"{part}-{version}", 7);
        return new($"{part}-{version}", nexus ? $"AsteriaRedOne {part} V{version}-9442-{version}-1797982380.zip" : $"AsteriaRedOne_{part}_V{version}.zip", "",
            [.. paks.Select(p => Pak(pack, $"AsteriaRedOne_{part}_V{version}/KEEP_INSIDE_ASTERIA/pakchunk99-Asteria{p}_P.pak", p, 3000))]);
    }

    private static ModArchive Update(string layout, bool nexus, string version = "10.1")
    {
        var (looks, cn, jp) = Contents(layout);
        var pack = new Pack($"{layout}-{version}", 7);
        return new($"update-{layout}", nexus ? $"AsteriaRedOne V{version} Update Pack-9442-1-1797984000.zip" : $"AsteriaRedOne V{version} Update Pack.zip", "",
        [
            .. looks.Select(p => Pak(pack, PathOf(layout, "Char", p), p, 1500)),
            .. cn.Select(p => Pak(pack, PathOf(layout, "VoiceCN", p), p, 1500)),
            .. jp.Select(p => Pak(pack, PathOf(layout, "VoiceJP", p), p, 1500)),
        ]);
    }

    /// <summary>Drops one download on the window and accepts what the import window starts with.</summary>
    private static async Task<ModPackage> DropAsync(World world, ModArchive archive, bool unpacked = false, Action<IImportSession>? look = null)
    {
        var path = Path.Combine(world.Sandbox.Root, "MoreDownloads", archive.FileName);
        if (unpacked)
        {
            path = Path.Combine(world.Sandbox.Root, "MoreDownloads", Path.GetFileNameWithoutExtension(archive.FileName));
            foreach (var entry in archive.Entries) FileTools.Write(Path.Combine(path, entry.Path), entry.Data);
        }
        else FileTools.Write(path, archive.ToZip());
        await using var session = await World.Within(world.Manager.BeginImportAsync([path], World.Ct), "BeginImportAsync");
        look?.Invoke(session);
        var update = session is { ExistingMod: not null, Relation: ExistingRelation.SameMod } ? session.ExistingMod.Id : (Guid?)null;
        return await World.Within(world.Manager.CommitImportAsync(session, ImportChoices.Defaults(session.Analysis), update, null, World.Ct), "CommitImportAsync");
    }

    /// <summary>
    /// What the game would load, worked out from the files on disk alone: the highest number before "_P" wins, then the
    /// path that sorts last.
    /// </summary>
    private static Dictionary<string, byte[]> Loaded(World world)
    {
        var root = Path.Combine(world.Sandbox.GameRoot, "ReadyOrNot", "Content", "Paks", "~mods");
        var paks = Directory.Exists(root) ? Directory.GetFiles(root, "pakchunk99-Asteria*.pak", SearchOption.AllDirectories) : [];
        var result = new Dictionary<string, byte[]>();
        foreach (var file in paks.OrderBy(p => int.Parse(Path.GetFileName(p).Split('_')[^2], System.Globalization.CultureInfo.InvariantCulture)).ThenBy(p => p.Replace('\\', '/').ToLowerInvariant(), StringComparer.Ordinal))
        {
            var bytes = File.ReadAllBytes(file);
            foreach (var asset in PakProbe.Read(bytes).AssetPaths) result[asset] = bytes;
        }
        return result;
    }

    private static void AssertLoads(World world, IEnumerable<ArchiveEntry> expected)
    {
        var loaded = Loaded(world);
        var wanted = new Dictionary<string, byte[]>();
        foreach (var entry in expected)
            foreach (var asset in entry.Assets) wanted[asset] = entry.Data;
        Assert.Equal(wanted.Keys.Order(), loaded.Keys.Order());
        foreach (var (asset, bytes) in wanted) Assert.True(loaded[asset].AsSpan().SequenceEqual(bytes), $"The game loads another file for {asset}.");
    }

    [Theory(DisplayName = "坏了的话：补丁包整包拖进去点确定，装错语言、漏装，或把原来的 mod 换掉了"), MemberData(nameof(Cases))]
    public async Task Update_pack_dropped_as_it_is(string layout, string owned, string naming, bool unpacked)
    {
        var nexus = naming == "nexus";
        await using var world = await World.CreateAsync(scenario: $"patch-{layout}-{owned}-{naming}-{unpacked}");
        // Both languages are in the library, and the one that is not in use came last.
        var bothInLibrary = owned == "JP, CN off";
        if (bothInLibrary) owned = "JP";
        var full = new List<ModArchive> { Full("Char", "10", nexus, Char) };
        if (owned == "CN") full.AddRange([Full("VoiceCN", "10", nexus, VoiceCn), Full("ChatVoiceCN", "10", nexus, ChatCn)]);
        if (owned == "JP") full.AddRange([Full("VoiceJP", "10", nexus, VoiceJp), Full("ChatVoiceJP", "10", nexus, ChatJp)]);
        var mods = new List<ModPackage>();
        foreach (var archive in full) mods.Add(await DropAsync(world, archive));
        // Several files of one page are several mods.
        Assert.Equal(full.Count, mods.Select(m => m.Id).Distinct().Count());
        var others = 0;
        if (bothInLibrary)
        {
            var unused = new[] { await DropAsync(world, Full("VoiceCN", "10", nexus, VoiceCn)), await DropAsync(world, Full("ChatVoiceCN", "10", nexus, ChatCn)) };
            await world.DisableAsync(unused);
            others = unused.Length;
        }
        await world.EnableAsync([.. mods]);
        await world.ApplyAsync();
        AssertLoads(world, full.SelectMany(a => a.Entries));

        var update = Update(layout, nexus);
        // The window names the mods the patch is for: those it has a part of, and no others.
        var inPack = Contents(layout) is var (a, b, c) ? a.Concat(owned switch { "CN" => b, "JP" => c, _ => [] }).ToArray() : [];
        var expected = full.Where(f => f.Entries.Any(e => inPack.Any(p => e.FileName == $"pakchunk99-Asteria{p}_P.pak"))).Select(f => mods[full.IndexOf(f)].Name);
        var patch = await DropAsync(world, update, unpacked, session =>
        {
            var chosen = world.App.Analyzer.Resolve(session.Analysis, ImportChoices.Defaults(session.Analysis)).Where(f => f.Selected).Select(f => f.LibraryPath).ToHashSet();
            var named = session.PatchFor.Where(p => chosen.Contains(p.Key) && (p.Value.Enabled || !p.Key.Contains("Voice", StringComparison.Ordinal))).Select(p => p.Value).DistinctBy(m => m.Mod.Id).ToList();
            Assert.Equal(expected.Order(), named.Select(m => m.Mod.Name).Order());
            Assert.All(named, m => Assert.True(m.Enabled));
        });
        Assert.Equal(full.Count + others + 1, world.State.Mods.Count);
        for (var i = 0; i < full.Count; i++) Assert.Equal(full[i].Entries.Count, world.Row(mods[i]).Mod.InstallFiles.Count());
        Assert.Equal(patch.Id, world.State.ActiveProfile.Order[^1]);
        await world.EnableAsync(patch);
        await world.ApplyAsync();
        AssertFaceDirectorStarts(world);

        var (looks, cn, jp) = Contents(layout);
        string[] mine = [.. looks, .. owned switch { "CN" => cn, "JP" => jp, _ => [] }];
        AssertLoads(world, [.. full.SelectMany(a => a.Entries), .. update.Entries.Where(e => mine.Any(p => e.FileName == $"pakchunk99-Asteria{p}_P.pak") && (owned == "none" || !e.Path.Contains(owned == "CN" ? "VoiceJP/" : "VoiceCN/", StringComparison.Ordinal)))]);

        await world.DisableAsync(patch);
        await world.ApplyAsync();
        AssertLoads(world, full.SelectMany(a => a.Entries));
        AssertFaceDirectorStarts(world);
        await world.RestoreAsync();
        world.AssertNothingElseWasTouched();
    }

    /// <summary>
    /// What FaceDirector 10.0.1 looks for before it starts (requirements.lua): every part once anywhere below Paks,
    /// complete, and one language.
    /// </summary>
    private static void AssertFaceDirectorStarts(World world)
    {
        var root = Path.Combine(world.Sandbox.GameRoot, "ReadyOrNot", "Content", "Paks");
        var parts = Directory.GetFiles(root, "*.pak", SearchOption.AllDirectories).Select(p => System.Text.RegularExpressions.Regex.Match(Path.GetFileName(p).ToLowerInvariant(), @"^pakchunk\d+-asteria([a-z0-9]+)_(\d+)_p\.pak$"))
            .Where(m => m.Success).Select(m => m.Groups[1].Value).ToList();
        Assert.Equal(parts.Distinct().Order(), parts.Order());
        Assert.Superset(Char.Where(c => c is not ("CharThirdPerson_142" or "Gear_150")).Select(Part).ToHashSet(), parts.ToHashSet());
        Assert.False(parts.Any(p => p.StartsWith("voicecn", StringComparison.Ordinal)) && parts.Any(p => p.StartsWith("voicejp", StringComparison.Ordinal)), "Both languages are in the game.");
        Assert.False(parts.Contains("chatvoicecn") && parts.Contains("chatvoicejp"), "Both languages of the chatter are in the game.");
        if (parts.Any(p => p.StartsWith("voicecnsupport", StringComparison.Ordinal))) Assert.Superset(VoiceCn.Select(Part).ToHashSet(), parts.ToHashSet());
        if (parts.Any(p => p.StartsWith("voicejpsupport", StringComparison.Ordinal))) Assert.Superset(VoiceJp.Select(Part).ToHashSet(), parts.ToHashSet());

        static string Part(string pak) => pak[..pak.LastIndexOf('_')].ToLowerInvariant();
    }

    [Theory(DisplayName = "坏了的话：浏览器给重复下载的 pak 加了“(1)”，装进游戏后还带着它，和别的 mod 撞了总是输，拖顺序也没用")]
    [InlineData("X_P.pak", "X_P(1).pak")]
    [InlineData("X_P (1).pak", "X_P.pak")]
    [InlineData("X_P(1).pak", "X_P (2).pak")]
    public async Task Second_download_of_a_pak_keeps_its_patch_level(string first, string second)
    {
        await using var world = await World.CreateAsync(scenario: $"copy-{first}-{second}");
        async Task<ModPackage> Drop(string name, int seed)
        {
            // Two builds, so that it shows which of them is in the game.
            var path = Path.Combine(world.Sandbox.Root, "MoreDownloads", "pakchunk99-Mods_" + name);
            FileTools.Write(path, Pak(new Pack(name, seed), "pakchunk99-Mods_" + name, "NightPatrol", 1500 + seed).Data);
            await using var session = await World.Within(world.Manager.BeginImportAsync([path], World.Ct), "BeginImportAsync");
            return await World.Within(world.Manager.CommitImportAsync(session, ImportChoices.Defaults(session.Analysis), session.ExistingMod?.Id, null, World.Ct), "CommitImportAsync");
        }
        byte[] Downloaded(string name) => File.ReadAllBytes(Path.Combine(world.Sandbox.Root, "MoreDownloads", "pakchunk99-Mods_" + name));

        var mod = await Drop(first, 1);
        await world.EnableAsync(mod);
        await world.ApplyAsync();
        var installed = Assert.Single(PaksInGame(world, "pakchunk99-Mods_X_P*.pak"));
        Assert.Equal("pakchunk99-Mods_X_P.pak", Path.GetFileName(installed));
        Assert.Equal(Downloaded(first), File.ReadAllBytes(installed));

        var updated = await Drop(second, 2);
        Assert.Equal(mod.Id, updated.Id);
        await world.ApplyAsync();
        installed = Assert.Single(PaksInGame(world, "pakchunk99-Mods_X_P*.pak"));
        Assert.Equal("pakchunk99-Mods_X_P.pak", Path.GetFileName(installed));
        Assert.Equal(Downloaded(second), File.ReadAllBytes(installed));
        await world.RestoreAsync();
        world.AssertNothingElseWasTouched();
    }

    private static List<string> PaksInGame(World world, string name) =>
        [.. Directory.GetFiles(Path.Combine(world.Sandbox.GameRoot, "ReadyOrNot", "Content", "Paks"), name, SearchOption.AllDirectories)];

    /// <summary>The names from the first report: the archives were renamed by whoever passed them on.</summary>
    private static async Task<(ModPackage Char, ModPackage Voice, ModPackage Patch, ModArchive[] Full, ModArchive Update)> AsReportedAsync(World world)
    {
        var looks = Full("Char", "10", true, Char) with { FileName = "readyornot-9442-35055-AsteriaRedOne Char V10.zip" };
        var voice = Full("VoiceCN", "10", true, VoiceCn) with { FileName = "readyornot-9442-35054-AsteriaRedOne VoiceCN V10.zip" };
        var update = Update("real", false) with { FileName = "v10.1增量包（必须下v10，解压后覆盖同名文件夹）.zip" };
        var mods = (await DropAsync(world, looks), await DropAsync(world, voice), await DropAsync(world, update));
        await world.EnableAsync(mods.Item1, mods.Item2, mods.Item3);
        return (mods.Item1, mods.Item2, mods.Item3, [looks, voice], update);
    }

    private static IEnumerable<ArchiveEntry> Chinese(ModArchive update) => update.Entries.Where(e => !e.Path.Contains("JP", StringComparison.Ordinal));

    [Theory(DisplayName = "坏了的话：装了 V10.1 补丁，FaceDirector 说分包重复、不启动"), InlineData(false), InlineData(true)]
    public async Task Patch_of_the_first_report(bool importedBefore051)
    {
        await using var world = await World.CreateAsync(scenario: $"patch-report-{importedBefore051}");
        var (looks, voice, patch, full, update) = await AsReportedAsync(world);
        if (importedBefore051)
        {
            await world.CloseAppAsync();
            foreach (var file in Directory.GetFiles(world.Sandbox.Root, "*.json*", SearchOption.AllDirectories).Where(f => File.ReadAllText(f).Contains("\"isPatch\"", StringComparison.Ordinal)))
                File.WriteAllText(file, System.Text.RegularExpressions.Regex.Replace(File.ReadAllText(file), "\"isPatch\": ?(true|false|null)", "\"isPatch\": null"));
            await world.OpenAppAsync();
            Assert.Null(world.Row(patch).Mod.Source.IsPatch);
        }
        else Assert.True(world.Row(patch).Mod.Source.IsPatch);
        await world.ApplyAsync();
        AssertFaceDirectorStarts(world);
        AssertLoads(world, [.. full.SelectMany(a => a.Entries), .. Chinese(update)]);

        // Said, but not as a conflict.
        Assert.Equal([patch.Name], world.Row(looks).PatchedBy);
        Assert.Equal([patch.Name], world.Row(voice).PatchedBy);
        Assert.Equal([world.Row(looks).Mod.Name, world.Row(voice).Mod.Name], world.Row(patch).Patches);
        Assert.All(world.State.Mods, r => Assert.Empty(r.OverriddenBy));
        Assert.All(world.State.Conflicts.Conflicts, c => Assert.Equal(ConflictKind.Patch, c.Kind));
        // The library still has everything.
        Assert.Equal(Char.Length, world.Row(looks).Mod.InstallFiles.Count());

        // Without the patch the old files are back, after deleting it as well.
        await world.DisableAsync(patch);
        await world.ApplyAsync();
        AssertLoads(world, full.SelectMany(a => a.Entries));
        AssertFaceDirectorStarts(world);
        await world.EnableAsync(patch);
        await world.ApplyAsync();
        AssertFaceDirectorStarts(world);
        await world.RemoveAsync(patch);
        await world.ApplyAsync();
        AssertLoads(world, full.SelectMany(a => a.Entries));
        await world.RestoreAsync();
        world.AssertNothingElseWasTouched();
    }

    [Theory(DisplayName = "坏了的话：中文语音换成日文后，补丁还留着中文的，FaceDirector 说中日混装"), InlineData(true), InlineData(false)]
    public async Task Patch_follows_the_voices(bool japaneseWasThere)
    {
        await using var world = await World.CreateAsync(scenario: $"patch-follows-{japaneseWasThere}");
        var japanese = Full("VoiceJP", "10", true, VoiceJp);
        var voiceJp = japaneseWasThere ? await DropAsync(world, japanese) : null;
        if (voiceJp is not null) await world.DisableAsync(voiceJp);
        var (looks, voice, patch, full, update) = await AsReportedAsync(world);
        Assert.Equal(4, world.Row(patch).Mod.InstallFiles.Count());
        await world.ApplyAsync();
        AssertFaceDirectorStarts(world);
        Assert.Equal(["zh"], world.Row(patch).Languages);
        AssertLoads(world, [.. full.SelectMany(a => a.Entries), .. Chinese(update)]);

        voiceJp ??= await DropAsync(world, japanese);
        await world.DisableAsync(voice);
        await world.EnableAsync(voiceJp);
        // Imported after the patch, the voices have the higher priority. That is told, and the player puts the patch above them.
        if (!japaneseWasThere) Assert.Equal([voiceJp.Name], world.Row(patch).CoveredByPatched);
        await world.OrderLastAsync(patch);
        Assert.Empty(world.Row(patch).CoveredByPatched);
        await world.ApplyAsync();
        AssertFaceDirectorStarts(world);
        Assert.Equal(["ja"], world.Row(patch).Languages);
        ArchiveEntry[] japaneseNow = [.. full[0].Entries, .. japanese.Entries, .. update.Entries.Where(e => !e.Path.Contains("VoiceCN", StringComparison.Ordinal))];
        AssertLoads(world, japaneseNow);
        await world.RestartAppAsync();
        Assert.False(world.State.Preview.NeedsApply);
        // The voices as such stay what they are on another PC and after an update of the patch.
        Assert.Equal(2, world.Row(patch).Mod.InstallFiles.Count(f => f.Language is not null));

        // No voices at all: the rest of the patch still works.
        await world.DisableAsync(voiceJp);
        await world.ApplyAsync();
        AssertFaceDirectorStarts(world);
        Assert.Equal([], world.Row(patch).Languages);
        Assert.Empty(PaksInGame(world, "*Voice*"));
        AssertLoads(world, [.. full[0].Entries, .. update.Entries.Where(e => !e.Path.Contains("Voice", StringComparison.Ordinal))]);
        await world.EnableAsync(voice);
        await world.ApplyAsync();
        Assert.Equal(["zh"], world.Row(patch).Languages);
        await world.RestoreAsync();
        world.AssertNothingElseWasTouched();
    }

    [Fact(DisplayName = "坏了的话：主语音用日文、闲聊用中文时，补丁只管了一种")]
    public async Task Main_voices_and_chatter_in_different_languages()
    {
        await using var world = await World.CreateAsync();
        var full = new[] { Full("Char", "10", true, Char), Full("VoiceJP", "10", true, VoiceJp), Full("ChatVoiceCN", "10", true, ChatCn) };
        foreach (var archive in full) await world.EnableAsync(await DropAsync(world, archive));
        var update = Update("separate", true);
        var patch = await DropAsync(world, update);
        await world.EnableAsync(patch);
        await world.ApplyAsync();
        AssertFaceDirectorStarts(world);
        Assert.Equal(["ja", "zh"], world.Row(patch).Languages!.Order());
        AssertLoads(world, [.. full.SelectMany(a => a.Entries), .. update.Entries.Where(e => !e.FileName.Contains("AsteriaVoiceCN", StringComparison.Ordinal) && !e.FileName.Contains("ChatVoiceJP", StringComparison.Ordinal))]);
    }

    [Theory(DisplayName = "坏了的话：用 0.5.0 导入过补丁的人重新拖一次，还是只有中文，或者一直提示待更新"), InlineData(false), InlineData(true)]
    public async Task Importing_the_patch_again_keeps_every_language(bool shared)
    {
        await using var world = await World.CreateAsync(scenario: $"patch-again-{shared}");
        var (_, _, _, _, update) = await AsReportedAsync(world);
        var patch = world.State.Mods.Single(r => r.Mod.Name.Contains("增量", StringComparison.Ordinal)).Mod;
        // As 0.5.0 stored it: Chinese only, and not a word about being a patch.
        await world.CloseAppAsync();
        foreach (var file in new[] { Path.Combine(world.Sandbox.DataRoot, "library.json"), Path.Combine(world.Sandbox.LibraryRoot, "mods", patch.FolderName, "ronmods-mod.json") })
        {
            var json = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(file))!;
            foreach (var mod in json["mods"] is System.Text.Json.Nodes.JsonArray all ? all.ToList() : [json["mod"] ?? json])
            {
                if (mod!["id"]!.GetValue<Guid>() != patch.Id) continue;
                mod["source"]!.AsObject().Remove("isPatch");
                foreach (var f in mod["files"]!.AsArray())
                {
                    if (f!["path"]!.GetValue<string>().Contains("VoiceJP", StringComparison.Ordinal)) f["selected"] = false;
                    f.AsObject().Remove("language");
                    f.AsObject().Remove("languageGroup");
                }
            }
            File.WriteAllText(file, json.ToJsonString());
        }
        await world.OpenAppAsync();
        Assert.Equal((null, 3), (world.Row(patch).Mod.Source.IsPatch, world.Row(patch).Mod.InstallFiles.Count()));
        await world.ApplyAsync();
        AssertFaceDirectorStarts(world);
        if (shared) await world.UpgradeWithSharedPaksAsync();

        var again = await DropAsync(world, update);
        Assert.Equal(patch.Id, again.Id);
        Assert.Equal((true, 4), (world.Row(patch).Mod.Source.IsPatch, world.Row(patch).Mod.InstallFiles.Count()));
        await world.ApplyAsync();
        AssertFaceDirectorStarts(world);
    }

    [Fact(DisplayName = "坏了的话：我给补丁指定了一种语言，更新补丁后又变回自动")]
    public async Task A_language_picked_by_hand_stays()
    {
        await using var world = await World.CreateAsync();
        await world.EnableAsync(await DropAsync(world, Full("Char", "10", true, Char)), await DropAsync(world, Full("VoiceCN", "10", true, VoiceCn)));
        async Task<ModPackage> DropWithAsync(ModArchive archive, string? language)
        {
            var path = Path.Combine(world.Sandbox.Root, "MoreDownloads", archive.FileName);
            FileTools.Write(path, archive.ToZip());
            await using var session = await world.Manager.BeginImportAsync([path], World.Ct);
            var choices = ImportChoices.Defaults(session.Analysis);
            var group = session.Analysis.Variants.Single(v => v.Options.Any(o => o.FollowsLanguage));
            if (language is not null) choices = choices with { SelectedOptions = new Dictionary<string, IReadOnlySet<string>>(choices.SelectedOptions) { [group.Id] = new HashSet<string> { group.Options.Single(o => o.Language == language).Id } } };
            else Assert.Equal("zh", group.Options.Single(o => o.SelectedByDefault).Language);
            return await world.Manager.CommitImportAsync(session, choices, session is { ExistingMod: not null, Relation: ExistingRelation.SameMod } ? session.ExistingMod.Id : (Guid?)null, null, World.Ct);
        }
        var patch = await DropWithAsync(Update("real", true), "zh");
        Assert.All(patch.Files, f => Assert.Null(f.Language));
        Assert.Equal(3, patch.InstallFiles.Count());
        var next = await DropWithAsync(Update("real", true, "10.2"), null);
        Assert.Equal((patch.Id, 3), (next.Id, next.InstallFiles.Count()));
    }

    /// <summary>
    /// 1.2.0 with "save space": a pak in the game and the one in the library are one file with two names. Whatever comes and goes in
    /// the game, the library must keep every byte, or the old files could never come back.
    /// </summary>
    [Theory(DisplayName = "坏了的话：以前开着“省空间”装的，升级后用补丁或换语音，mod 库里的原文件被改掉或删掉"), InlineData("real"), InlineData("common"), InlineData("hotfix")]
    public async Task Patch_with_shared_files(string layout)
    {
        await using var world = await World.CreateAsync(scenario: $"patch-shared-{layout}");
        ModArchive looks = Full("Char", "10", true, Char), cn = Full("VoiceCN", "10", true, VoiceCn), jp = Full("VoiceJP", "10", true, VoiceJp), update = Update(layout, true);
        var (mLooks, mCn) = (await DropAsync(world, looks), await DropAsync(world, cn));
        await world.EnableAsync(mLooks, mCn);
        await world.ApplyAsync();
        await ShareAsync();
        var patch = await DropAsync(world, update);
        await world.EnableAsync(patch);
        await ApplyAndLook("zh");
        await ShareAsync();

        var mJp = await DropAsync(world, jp);
        await world.DisableAsync(mCn);
        await world.EnableAsync(mJp);
        await world.OrderLastAsync(patch);
        await ApplyAndLook("ja");

        // Off and on, with files of the patch in the game.
        await ShareAsync();
        await world.DisableAsync(patch);
        await ApplyAndLook(null);
        await world.EnableAsync(patch);
        await ApplyAndLook("ja");
        await ShareAsync();

        // The next patch takes the place of the files that are in the game right now.
        var next = Update(layout, true, "10.2");
        Assert.Equal(patch.Id, (await DropAsync(world, next)).Id);
        update = next;
        await ApplyAndLook("ja");
        await world.DisableAsync(mJp);
        await world.EnableAsync(mCn);
        await ApplyAndLook("zh");
        await world.RemoveAsync(patch);
        await ApplyAndLook(null, removed: true);
        await world.RestoreAsync();
        AssertLibrary(removed: true);
        world.AssertNothingElseWasTouched();

        async Task ApplyAndLook(string? language, bool removed = false)
        {
            await world.ApplyAsync();
            AssertFaceDirectorStarts(world);
            AssertLibrary(removed);
            Assert.Empty(SharedPaks.In(world));
            if (language is not null) Assert.Equal([language], world.Row(patch).Languages);
        }

        void AssertLibrary(bool removed)
        {
            foreach (var (id, archive) in new[] { (mLooks.Id, looks), (mCn.Id, cn), (patch.Id, update) }.Where(m => !removed || m.Id != patch.Id))
            {
                var mod = world.State.Mods.Single(r => r.Mod.Id == id).Mod;
                Assert.Equal(archive.Entries.Count, mod.InstallFiles.Count());
                foreach (var entry in archive.Entries)
                    Assert.True(File.ReadAllBytes(Path.Combine(world.Sandbox.LibraryRoot, "mods", mod.FolderName, entry.Path)).AsSpan().SequenceEqual(entry.Data), $"{entry.Path} in the library is not what was imported.");
            }
        }

        async Task ShareAsync()
        {
            await world.UpgradeWithSharedPaksAsync();
            Assert.NotEmpty(SharedPaks.In(world));
        }
    }

    [Fact(DisplayName = "坏了的话：补丁的优先级低于原 mod 时，同一个分包又有两份，或者没有按顺序来、也没有提醒")]
    public async Task Patch_below_its_mod()
    {
        await using var world = await World.CreateAsync();
        var (looks, voice, patch, full, update) = await AsReportedAsync(world);
        await world.OrderLastAsync(looks, voice);
        await world.ApplyAsync();
        AssertFaceDirectorStarts(world);
        AssertLoads(world, [.. Chinese(update), .. full.SelectMany(a => a.Entries)]);
        Assert.Equal(new[] { looks.Name, voice.Name }.Order(), world.Row(patch).CoveredByPatched.Order());
        Assert.Empty(world.Row(patch).Patches);
        await world.RestartAppAsync();
        // The order is the player's: it stays, also after a new start.
        Assert.False(world.State.Preview.NeedsApply);
        Assert.Equal(2, world.Row(patch).CoveredByPatched.Count);

        // Sorting by itself knows what to do, and leaves it alone afterwards.
        var proposal = RonMods.Manager.OrderAdvisor.Propose(world.State, []);
        Assert.Equal(patch.Id, proposal.Order[^1]);
        Assert.All(proposal.Pairs.Where(p => p.Winner == patch.Id), p => Assert.Equal(OrderReason.Patch, p.Reason));
        await world.OrderLastAsync(patch);
        await world.ApplyAsync();
        AssertLoads(world, [.. full.SelectMany(a => a.Entries), .. Chinese(update)]);
        Assert.Empty(world.Row(patch).CoveredByPatched);
        Assert.Equal(world.State.ActiveProfile.Order, RonMods.Manager.OrderAdvisor.Propose(world.State, []).Order);
    }

    /// <summary>1.3.5 used the patch wherever it was. Who comes from there keeps what they had, once.</summary>
    [Fact(DisplayName = "坏了的话：从旧版升级后，排在原 mod 下面的补丁突然不生效了；或者以后每次打开都改我排的顺序")]
    public async Task Patches_below_their_mods_are_moved_once_after_an_old_version()
    {
        await using var world = await World.CreateAsync();
        var (looks, voice, patch, _, _) = await AsReportedAsync(world);
        await world.OrderLastAsync(looks, voice);
        var own = await DropAsync(world, new ModArchive("Own Name Patch.zip", "own", "", [new Pack("own", 9).Pak("pakchunk99-Own_P.pak", ModArchiveCatalog.RootMount, ["ReadyOrNot/Content/Own.uasset"], 900)]));
        await world.EnableAsync(own);
        var before = world.State.ActiveProfile.Order;
        var settings = Directory.GetFiles(world.Sandbox.DataRoot, "settings.json*", SearchOption.AllDirectories);
        Assert.NotEmpty(settings);
        await world.CloseAppAsync();
        foreach (var file in settings) File.WriteAllText(file, File.ReadAllText(file).Replace("\"patchesFollowOrder\": true,", "", StringComparison.Ordinal));
        await world.StartAppAsync();
        Assert.Equal([.. before.Where(id => id != patch.Id && id != own.Id), patch.Id, own.Id], world.State.ActiveProfile.Order);
        Assert.Contains(world.State.Notices, n => n.Contains(patch.Name, StringComparison.Ordinal) && n.Contains("只调整这一次", StringComparison.Ordinal) && !n.Contains(own.Name, StringComparison.Ordinal));
        Assert.Empty(world.Row(patch).CoveredByPatched);

        await world.OrderLastAsync(looks, voice);
        var mine = world.State.ActiveProfile.Order;
        await world.RestartAppAsync();
        Assert.Equal(mine, world.State.ActiveProfile.Order);
        Assert.DoesNotContain(world.State.Notices, n => n.Contains("只调整这一次", StringComparison.Ordinal));
    }

    [Fact(DisplayName = "坏了的话：补丁把不相关 mod 的同名文件也拿掉了")]
    public async Task Other_mods_with_the_same_file_name_keep_theirs()
    {
        await using var world = await World.CreateAsync();
        static ModArchive Mod(string file, int seed, int size, params (string Path, string Asset)[] paks)
        {
            var pack = new Pack($"{file}-{seed}", seed);
            return new(file, file, "", [.. paks.Select(p => pack.Pak(p.Path, ModArchiveCatalog.RootMount, [$"ReadyOrNot/Content/{p.Asset}.uasset"], size))]);
        }
        var big = await DropAsync(world, Mod("Big Rifles-5001-1-1797980000.zip", 1, 4000, ("pakchunk99-Mods_P.pak", "Big/A"), ("pakchunk99-BigRifles_P.pak", "Big/B"), ("pakchunk99-BigScopes_P.pak", "Big/C")));
        var stranger = await DropAsync(world, Mod("Cat Posters-5002-1-1797980000.zip", 2, 4000, ("pakchunk99-Mods_P.pak", "Cat/A"), ("pakchunk99-CatPosters_P.pak", "Cat/B")));
        // Two mods that share a name although neither is a patch: both stay, as before.
        var other = await DropAsync(world, Mod("Dog Posters-5003-1-1797980000.zip", 3, 4000, ("pakchunk99-CatPosters_P.pak", "Dog/A"), ("pakchunk99-DogPosters_P.pak", "Dog/B"), ("pakchunk99-DogRugs_P.pak", "Dog/C")));
        var patch = await DropAsync(world, Mod("Big Rifles Patch-5001-2-1797990000.zip", 4, 1000, ("pakchunk99-Mods_P.pak", "Big/A"), ("pakchunk99-BigRifles_P.pak", "Big/B")));
        await world.EnableAsync(big, stranger, other, patch);
        await World.Within(world.Manager.ApplyAsync(null, World.Ct), "ApplyAsync");
        Assert.Equal(2, PaksInGame(world, "pakchunk99-Mods_P.pak").Count);
        Assert.Single(PaksInGame(world, "pakchunk99-BigRifles_P.pak"));
        Assert.Single(PaksInGame(world, "pakchunk99-BigScopes_P.pak"));
        Assert.Equal(2, PaksInGame(world, "pakchunk99-CatPosters_P.pak").Count);
        Assert.Equal([patch.Name], world.Row(big).PatchedBy);
        Assert.Empty(world.Row(stranger).PatchedBy);
    }

    [Fact(DisplayName = "坏了的话：我说了这不是补丁，它还是把别的 mod 的文件拿掉")]
    public async Task The_players_answer_counts()
    {
        await using var world = await World.CreateAsync();
        var looks = await DropAsync(world, Full("Char", "10", true, Char));
        var archive = Update("real", true);
        var path = Path.Combine(world.Sandbox.Root, "MoreDownloads", archive.FileName);
        FileTools.Write(path, archive.ToZip());
        ModPackage mine;
        await using (var session = await world.Manager.BeginImportAsync([path], World.Ct))
            mine = await world.Manager.CommitImportAsync(session, ImportChoices.Defaults(session.Analysis) with { AsPatch = false }, (Guid?)null, null, World.Ct);
        await world.EnableAsync(looks, mine);
        await world.ApplyAsync();
        Assert.Equal(2, PaksInGame(world, "pakchunk99-AsteriaCharRuntime_114_P.pak").Count);
        await world.RestartAppAsync();
        Assert.False(world.Row(mine).Mod.Source.IsPatch);
        Assert.False(world.State.Preview.NeedsApply);
    }

    [Theory(DisplayName = "坏了的话：真正的新版本反而没有更新旧的，变成两份"), InlineData(true), InlineData(false)]
    public async Task A_new_version_still_updates(bool nexus)
    {
        await using var world = await World.CreateAsync(scenario: $"new-version-{nexus}");
        var old = Full("Char", "10", true, Char);
        var looks = await DropAsync(world, old);
        var voice = await DropAsync(world, Full("VoiceJP", "10", true, VoiceJp));
        await world.EnableAsync(looks, voice);
        var patch = await DropAsync(world, Update("separate", true));
        await world.EnableAsync(patch);

        // The next update pack takes the place of the last one, not of the mod.
        var again = await DropAsync(world, Update("separate", true, "10.2"));
        Assert.Equal(patch.Id, again.Id);

        var next = Full("Char", "11", nexus, Char) with { FileName = "AsteriaRedOne Char V11-9442-11-1799000000.zip" };
        var path = Path.Combine(world.Sandbox.Root, "MoreDownloads", next.FileName);
        FileTools.Write(path, next.ToZip());
        await using (var session = await world.Manager.BeginImportAsync([path], World.Ct))
        {
            Assert.Equal((looks.Id, ExistingRelation.SameMod), (session.ExistingMod!.Id, session.Relation));
            // The patch would cover the new version, and the player has to be told.
            Assert.Contains(again.Name, Assert.Single(session.Analysis.Issues, i => i.Code == IssueCode.OldPatchStaysOnTop).Message);
        }
        Assert.Equal(looks.Id, (await DropAsync(world, next)).Id);
        Assert.Equal(3, world.State.Mods.Count);
        var japanese = await DropAsync(world, Full("VoiceJP", "11", true, VoiceJp));
        Assert.Equal(voice.Id, japanese.Id);
        // The other language is a mod of its own.
        var chinese = await DropAsync(world, Full("VoiceCN", "11", true, VoiceCn));
        Assert.DoesNotContain(chinese.Id, new[] { looks.Id, voice.Id, patch.Id });
    }

    [Fact(DisplayName = "坏了的话：没有装完整的 mod 就导入补丁，也没有提醒")]
    public async Task Patch_without_the_mod()
    {
        await using var world = await World.CreateAsync();
        var archive = Update("separate", false);
        var path = Path.Combine(world.Sandbox.Root, "MoreDownloads", archive.FileName);
        FileTools.Write(path, archive.ToZip());
        await using var session = await world.Manager.BeginImportAsync([path], World.Ct);
        Assert.Contains(session.Analysis.Issues, i => i.Code == IssueCode.PatchWithoutMod);
        Assert.Null(session.ExistingMod);
        // The language of the program; never both.
        var picked = ImportChoices.Defaults(session.Analysis).SelectedOptions;
        var group = Assert.Single(session.Analysis.Variants, v => v.Options.Any(o => o.Language is not null));
        Assert.Equal("zh", group.Options.Single(o => picked[group.Id].Contains(o.Id)).Language);
    }
}
