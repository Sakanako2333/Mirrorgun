using RonMods.Contracts;

namespace RonMods.Manager.Tests;

public class ExportModTests : TestBase
{
    private const string Zip = "/somewhere/x.zip";

    /// <summary>Per file its group and language, or null.</summary>
    private ModPackage Patch(string name, bool enabled, params (string Path, string Content, string? Group, string? Language)[] files)
    {
        var mod = W.Store.Seed(name, enabled, [.. files.Select(f => (f.Path, f.Content))]);
        mod = mod with { Files = [.. mod.Files.Select((f, i) => files[i].Group is { } group ? f with { Language = new FileLanguage(group, files[i].Language!) } : f)] };
        W.Store.UpdateMod(mod);
        return mod;
    }

    private ModPackage TwoLanguages(bool enabled) => Patch("Patch", enabled, ("base.pak", "12345", null, null), ("cn/Voice_CN.pak", "123", "g", "zh"), ("jp/Voice_JP.pak", "1234567", "g", "ja"));

    [Fact]
    public async Task A_plain_mod_has_nothing_to_choose()
    {
        var mod = W.Store.Seed("A", false, ("a.pak", "12345"), ("ModBanks/a.bank", "123"));
        await Start();
        var plan = M.PlanModExport(mod.Id);
        Assert.Empty(plan.Languages);
        Assert.Equal(("A.zip", 8L, null), (plan.FileName, plan.Size, plan.CurrentLanguage));
        Assert.Equal((false, false, true, false), (plan.IsPatch, plan.NeedsUe4ss, plan.NeedsRonbank, plan.LeftOutOnImport));
        await M.ExportModAsync(mod.Id, null, Zip, null, Ct);
        Assert.Equal(("A", null, Zip), (W.Packs.ExportedZip.Mod, W.Packs.ExportedZip.Language, W.Packs.ExportedZip.Destination));
        Assert.Equal(["12345", "123"], W.Packs.ExportedZip.Contents);
    }

    [Fact]
    public async Task The_plan_says_what_the_other_side_needs_and_what_is_missing()
    {
        var mod = W.Store.Seed("A", true, ("Mods/Foo/Scripts/main.lua", "x"), ("b.pak", "X/b"), ("readme.txt", "r"));
        W.Store.UpdateMod(mod with { Source = mod.Source with { IsPatch = true } });
        await Start();
        var plan = M.PlanModExport(mod.Id);
        Assert.Equal((true, true, false, false), (plan.IsPatch, plan.NeedsUe4ss, plan.NeedsRonbank, plan.LeftOutOnImport));

        // Only what could have been installed counts as left out, not a readme.
        W.Store.UpdateMod(mod with { Files = [.. mod.Files.Select(f => f.LibraryPath == "readme.txt" ? f with { Selected = false } : f)] });
        await M.RefreshAsync(Ct);
        Assert.False(M.PlanModExport(mod.Id).LeftOutOnImport);
        W.Store.UpdateMod(mod with { Files = [.. mod.Files.Select(f => f.LibraryPath == "b.pak" ? f with { Selected = false } : f)] });
        await M.RefreshAsync(Ct);
        Assert.True(M.PlanModExport(mod.Id).LeftOutOnImport);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task The_language_in_use_is_suggested_also_for_a_mod_that_is_off(bool enabled)
    {
        var mod = TwoLanguages(enabled);
        var voice = W.Store.Seed("Voices", true, ("Voice_JP.pak", "X/v"));
        await Start();
        var plan = M.PlanModExport(mod.Id);
        Assert.Equal(["zh", "ja"], plan.Languages);
        Assert.Equal(("ja", 12L), (plan.CurrentLanguage, plan.Size));

        await M.SetEnabledAsync([voice.Id], false);
        Assert.Null(M.PlanModExport(mod.Id).CurrentLanguage);
    }

    [Fact]
    public async Task With_several_languages_one_has_to_be_chosen()
    {
        var mod = TwoLanguages(true);
        await Start();
        foreach (var wrong in new[] { null, "ko" })
            Assert.Contains("选择语言", (await Assert.ThrowsAsync<ManagerException>(() => M.ExportModAsync(mod.Id, wrong, Zip, null, Ct))).Message);
        Assert.Equal(0, W.Probe.Count("packs.ExportZip"));
        await M.ExportModAsync(mod.Id, "zh", Zip, null, Ct);
        Assert.Equal(["12345", "123"], W.Packs.ExportedZip.Contents);
    }

    [Fact]
    public async Task With_only_one_language_none_is_passed_on()
    {
        var mod = Patch("One", true, ("a.pak", "1", null, null), ("Voice_CN.pak", "12", "g", "zh"));
        await Start();
        var plan = M.PlanModExport(mod.Id);
        Assert.Empty(plan.Languages);
        Assert.Equal((null, 3L), (plan.CurrentLanguage, plan.Size));
        await M.ExportModAsync(mod.Id, null, Zip, null, Ct);
        Assert.Null(W.Packs.ExportedZip.Language);
        Assert.Equal(2, W.Packs.ExportedZip.Contents.Length);
    }

    [Fact]
    public async Task Languages_that_would_lose_a_part_of_the_mod_are_not_offered()
    {
        // In Japanese or English one of the two parts would be missing without a word.
        var mod = Patch("Two", true, ("a/V_CN.pak", "1", "a", "zh"), ("a/V_JP.pak", "123456789", "a", "ja"), ("b/W_CN.pak", "12", "b", "zh"), ("b/W_EN.pak", "123456789", "b", "en"));
        await Start();
        var plan = M.PlanModExport(mod.Id);
        Assert.Equal(["zh"], plan.Languages);
        Assert.Equal(("zh", 3L), (plan.CurrentLanguage, plan.Size));
        await Assert.ThrowsAsync<ManagerException>(() => M.ExportModAsync(mod.Id, "ja", Zip, null, Ct));
        await M.ExportModAsync(mod.Id, "zh", Zip, null, Ct);
        Assert.Equal(["1", "12"], W.Packs.ExportedZip.Contents);
    }

    [Fact]
    public async Task What_cannot_be_exported_is_refused_before_anything_is_written()
    {
        var doc = W.Store.Seed("Doc", false, ("readme.txt", "hi"));
        var hollow = W.Store.Seed("Hollow", false, ("a.pak", "X/h"), ("Lost/Foo/main.lua", "x"));
        var good = W.Store.Seed("Good", false, ("g.pak", "X/g"));
        Assert.Throws<ManagerException>(() => M.PlanModExport(good.Id)); // not started yet
        await Start();
        foreach (var id in new[] { doc.Id, hollow.Id, Guid.NewGuid() })
        {
            Assert.Throws<ManagerException>(() => M.PlanModExport(id));
            await Assert.ThrowsAsync<ManagerException>(() => M.ExportModAsync(id, null, Zip, null, Ct));
        }
        await Assert.ThrowsAsync<ManagerException>(() => M.ExportModAsync(good.Id, null, " ", null, Ct));
        W.Store.Problem = "找不到 mod 库文件夹。";
        await Assert.ThrowsAsync<ManagerException>(() => M.ExportModAsync(good.Id, null, Zip, null, Ct));
        Assert.Equal(0, W.Probe.Count("packs.ExportZip"));
    }

    [Fact]
    public async Task During_an_export_the_mod_can_be_switched_but_not_removed_or_updated()
    {
        var a = W.Store.Seed("A", true, ("a.pak", "X/a"));
        await Start();
        W.Packs.HoldExport = new TaskCompletionSource();
        using var cancel = new CancellationTokenSource();
        var export = M.ExportModAsync(a.Id, null, Zip, null, cancel.Token);
        await W.Packs.ExportStarted.Task.WaitAsync(Ct);
        Assert.Contains("正在导出", (await Assert.ThrowsAsync<ManagerException>(() => M.RemoveModAsync(a.Id, Ct))).Message);
        await using (var update = await M.BeginImportAsync([W.Archive("A.zip", ("a.pak", "X/a2"))], Ct))
            await Assert.ThrowsAsync<ManagerException>(() => M.CommitImportAsync(update, ImportChoices.Defaults(update.Analysis), true, null, Ct));
        await M.SetEnabledAsync([a.Id], false);
        Assert.False(export.IsCompleted);
        cancel.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => export);

        // A failure releases the mod too.
        W.Packs.HoldExport = null;
        W.Probe.FailAt = "packs.ExportZip";
        W.Probe.MakeFailure = () => new ArchiveException("磁盘空间不够。");
        Assert.Equal("磁盘空间不够。", (await Assert.ThrowsAsync<ManagerException>(() => M.ExportModAsync(a.Id, null, Zip, null, Ct))).Message);
        await M.RemoveModAsync(a.Id, Ct);
        Assert.Empty(W.State.Mods);
    }

    [Theory]
    [InlineData("Forest House-1235-1-0-1797480690.zip", "x", "Forest House-1235-1-0-1797480690.zip")]
    [InlineData("语音包 v1.2.7z", "x", "语音包 v1.2.zip")]
    [InlineData("Big.part1.rar", "x", "Big.zip")]
    [InlineData("map.pak", "x", "map.zip")]
    [InlineData("Folder 1.2", "x", "Folder 1.2.zip")]
    [InlineData(null, "枪声：AK/M4?", "枪声：AK_M4_.zip")]
    [InlineData("..\\..\\evil.zip", "x", ".._.._evil.zip")]
    [InlineData(".zip", "Name. ", "Name.zip")]
    [InlineData("con.rar", "x", "_con.zip")]
    [InlineData(null, "LPT1.old", "_LPT1.old.zip")]
    [InlineData(null, "a\u202Egpj\n", "agpj.zip")]
    [InlineData(null, "...", "mod.zip")]
    public void The_file_name_is_one_Windows_accepts(string? original, string name, string expected)
    {
        var mod = new ModPackage(Guid.NewGuid(), name, "f", null, new ModSource(original, null, null, null, null), default, [], null);
        Assert.Equal(expected, ModManager.ZipName(mod));
        Assert.True(SafePath.TryNormalize(expected, out _, out _));
    }

    [Fact]
    public void A_long_name_is_cut_without_breaking_a_character()
    {
        var name = ModManager.ZipName(new ModPackage(Guid.NewGuid(), "a" + string.Concat(Enumerable.Repeat("😀", 200)), "f", null, new ModSource(null, null, null, null, null), default, [], null));
        Assert.InRange(name.Length, 190, 204);
        Assert.True(char.IsLowSurrogate(name[^5]));
    }
}
