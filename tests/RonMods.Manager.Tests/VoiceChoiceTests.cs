using RonMods.Contracts;

namespace RonMods.Manager.Tests;

/// <summary>Voices whose archive does not say whose they are: imported without an answer, answered in the details, by every profile for itself.</summary>
public class VoiceChoiceTests : TestBase
{
    private async Task<ModPackage> Import(string archive, Func<ImportChoices, PackageAnalysis, ImportChoices>? answer = null, bool update = false, params (string, string)[] files)
    {
        await using var session = await M.BeginImportAsync([W.Archive(archive, files)], Ct);
        var choices = ImportChoices.Defaults(session.Analysis);
        if (update) Assert.NotNull(session.ExistingMod);
        return await M.CommitImportAsync(session, answer?.Invoke(choices, session.Analysis) ?? choices, update, null, Ct);
    }

    private ModPackage Now(ModPackage mod) => W.State.Mods.Single(r => r.Mod.Id == mod.Id).Mod;
    private string?[] Characters(ModPackage mod) => [.. Now(mod).Voices.Select(v => v.Folder)];
    private string[] Places(ModPackage mod) => [.. Now(mod).InstallFiles.Select(f => f.Target!.RelativePath[(GameFolders.VoiceMod.Length + 1)..]).Order(StringComparer.Ordinal)];

    [Fact]
    public async Task Everything_is_imported_and_the_character_is_chosen_later()
    {
        await Start();
        var mod = await Import("Voices.zip", files: [("Male/a.ogg", "a"), ("Female/a.ogg", "b"), ("readme.txt", "r")]);
        Assert.Equal([null, null], Characters(mod));
        Assert.All(mod.Files, f => Assert.True(File.Exists(W.Store.GetSourcePath(mod, f))));
        var male = mod.Voices.Single(v => v.SourceFolder == "Male").Id;
        var female = mod.Voices.Single(v => v.SourceFolder == "Female").Id;

        await M.ChooseConfigAsync(mod.Id, male, ["swatjudge"]);
        Assert.Equal(["SWATJudge/a.ogg"], Places(mod));
        // Two files for one place: as with every other choice nothing changes.
        await Assert.ThrowsAsync<ManagerException>(() => M.ChooseConfigAsync(mod.Id, female, ["SWATJudge"]));
        await Assert.ThrowsAsync<ManagerException>(() => M.ChooseConfigAsync(mod.Id, female, ["a/b"]));
        await M.ChooseConfigAsync(mod.Id, female, ["Somebody New"]);
        Assert.Equal(["SWATJudge/a.ogg", "Somebody New/a.ogg"], Places(mod));
        await M.ChooseConfigAsync(mod.Id, male, ["TOC"]);
        Assert.Equal(["Somebody New/a.ogg", "TOC/a.ogg"], Places(mod));

        await M.ChooseConfigAsync(mod.Id, male, []);
        await M.ChooseConfigAsync(mod.Id, female, []);
        Assert.Empty(Places(mod));

        File.Delete(W.Store.GetSourcePath(mod, mod.Files.Single(f => f.LibraryPath == "Male/a.ogg")));
        await Assert.ThrowsAsync<ManagerException>(() => M.ChooseConfigAsync(mod.Id, male, ["TOC"]));
        Assert.Empty(Places(mod));
    }

    [Fact]
    public async Task An_enabled_mod_with_nothing_but_such_voices_says_why_it_does_nothing()
    {
        await Start();
        var mod = await Import("Voices.zip", files: [("a.ogg", "a")]);
        await M.SetEnabledAsync([mod.Id], true);
        Assert.Contains("还没选属于哪个角色", W.State.Mods.Single().Blocked?.Message);
        await M.ChooseConfigAsync(mod.Id, mod.Voices[0].Id, ["TOC"]);
        Assert.Null(W.State.Mods.Single().Blocked);
    }

    [Fact]
    public async Task Every_profile_keeps_its_character_through_an_update()
    {
        await Start();
        var mod = await Import("Voices.zip", files: [("Voices v1/Male/a.ogg", "a"), ("Voices v1/Female/b.ogg", "b")]);
        string Id(string folder) => Now(mod).Voices.Single(v => v.SourceFolder.EndsWith(folder, StringComparison.Ordinal)).Id;
        var first = W.State.ActiveProfile.Id;
        await M.ChooseConfigAsync(mod.Id, Id("/Male"), ["TOC"]);
        await M.CreateProfileAsync("Second", copyCurrent: true);
        var second = W.State.Profiles.Single(p => p.Name == "Second").Id;
        await M.SwitchProfileAsync(second);
        Assert.Equal(["TOC/a.ogg"], Places(mod));
        await M.ChooseConfigAsync(mod.Id, Id("/Male"), ["SWATEli"]);
        await M.ChooseConfigAsync(mod.Id, Id("/Female"), ["SWATKing"]);

        // The window starts with what the active profile has.
        await Import("Voices.zip", (choices, analysis) =>
        {
            Assert.Equal(["SWATEli", "SWATKing"], analysis.VoiceQuestions.Select(q => q.Before).Order());
            return choices;
        }, update: true, ("Voices v2/Male/a.ogg", "a2"), ("Voices v2/Female/b.ogg", "b2"));
        Assert.Equal(["SWATEli/a.ogg", "SWATKing/b.ogg"], Places(mod));
        await M.SwitchProfileAsync(first);
        Assert.Equal(["TOC/a.ogg"], Places(mod));
    }

    [Fact]
    public async Task Voices_from_before_this_version_can_be_chosen_when_their_files_are_there()
    {
        ModFile Voice(string path, InstallTarget? target = null) => new(path, FileKind.VoiceOver, target, 1, target is not null);
        var there = W.Store.Seed("There", false, ("a.ogg", "x"));
        var gone = W.Store.Seed("Gone", false, ("a.ogg", "x"));
        var had = W.Store.Seed("Had", false, ("a.ogg", "x"));
        W.Store.UpdateMod(there with { Files = [Voice("a.ogg")] });
        W.Store.UpdateMod(gone with { Files = [Voice("a.ogg")] });
        W.Store.UpdateMod(had with { Files = [Voice("a.ogg", VoiceGroups.PlaceOf("TOC", "a.ogg"))] });
        File.Delete(W.Store.GetSourcePath(gone, Voice("a.ogg")));
        await Start();
        await M.CatchUpAsync(Ct);

        Assert.Equal([null], Characters(there));
        Assert.Empty(Now(gone).Voices);
        Assert.Equal(["TOC"], Characters(had));
        Assert.Equal(["TOC/a.ogg"], Places(had));
        var notice = Assert.Single(W.State.Notices, n => n.Contains("还没选角色的语音"));
        Assert.True(notice.Contains("“There”") && !notice.Contains("“Gone”") && !notice.Contains("“Had”"));
        await M.ChooseConfigAsync(there.Id, Now(there).Voices[0].Id, ["SWATEli"]);
        Assert.Equal(["SWATEli/a.ogg"], Places(there));
    }
}
