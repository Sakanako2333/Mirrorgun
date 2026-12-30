using RonMods.Contracts;

namespace RonMods.Manager.Tests;

public class ImportTests : TestBase
{
    private string[] StagingLeftovers() =>
        Directory.Exists(W.Store.StagingRoot) ? Directory.GetFileSystemEntries(W.Store.StagingRoot) : [];

    private async Task<ModPackage> Import(string archive, bool replace = false)
    {
        await using var session = await M.BeginImportAsync([archive], Ct);
        return await M.CommitImportAsync(session, ImportChoices.Defaults(session.Analysis), replace, null, Ct);
    }

    [Fact]
    public async Task Begin_only_lists_and_commit_extracts_everything()
    {
        await Start();
        var archive = W.Archive("Cool Map.zip", ("Cool/map.pak", "X/map"), ("Cool/readme.txt", "hi"), ("Cool/version.dll", "MZ"), ("ronmods-mod.json", "{}"));
        var events = 0;
        M.StateChanged += (_, _) => events++;

        await using var session = await M.BeginImportAsync([archive], Ct);
        Assert.Equal(4, session.Analysis.Files.Count);
        Assert.Null(session.ExistingMod);
        Assert.Empty(W.Archives.Extracted);
        Assert.Empty(StagingLeftovers());
        Assert.Equal(0, events);

        var mod = await M.CommitImportAsync(session, ImportChoices.Defaults(session.Analysis) with { Name = "  Cool Map  " }, false, null, Ct);

        Assert.Equal(["Cool/map.pak", "Cool/readme.txt", "Cool/version.dll", "ronmods-mod.json"], W.Archives.Extracted);
        Assert.Equal("Cool Map", mod.Name);
        Assert.NotNull(mod.Source.Sha256);
        Assert.Equal(["Cool/map.pak"], mod.InstallFiles.Select(f => f.LibraryPath));
        Assert.Equal(["Cool/map.pak", "Cool/readme.txt"], mod.Files.Where(f => f.Selected).Select(f => f.LibraryPath));
        // The files that were left out stay listed; the one with the name of the store's own file has another.
        Assert.Equal(["Cool/map.pak", "Cool/readme.txt", "Cool/version.dll", "ronmods-mod (author).json"], mod.Files.Select(f => f.LibraryPath));
        Assert.Equal("{}", File.ReadAllText(W.Store.GetSourcePath(mod, mod.Files[3])));
        Assert.True(session.KeptEverything);
        Assert.True(File.Exists(W.Store.GetSourcePath(mod, mod.Files[0])));
        Assert.Empty(StagingLeftovers());
        Assert.Equal(1, events);
        Assert.True(W.Row(mod).Enabled);
        Assert.Equal(1, W.State.PendingChanges);

        await Assert.ThrowsAsync<ManagerException>(() => M.CommitImportAsync(session, ImportChoices.Defaults(session.Analysis), false, null, Ct));
        Assert.Single(W.Store.Mods);
    }

    [Fact]
    public async Task Import_respects_the_enable_after_import_setting()
    {
        await Start();
        await M.UpdateSettingsAsync(s => s with { EnableAfterImport = false });
        var mod = await Import(W.Archive("a.zip", ("a.pak", "X/a")));
        Assert.False(W.Row(mod).Enabled);
    }

    /// <summary>Some archives have no checksums. Then only the mod from this very archive is the same, and only while all of it is there.</summary>
    [Theory]
    [InlineData("", true)]
    [InlineData("gone", false)]
    [InlineData("empty gone", false)]
    [InlineData("shorter", false)]
    [InlineData("other archive", false)]
    public async Task Without_checksums_an_archive_is_the_same_only_when_the_library_still_has_it(string change, bool isSame)
    {
        await Start();
        var archive = W.Archive("Pack.rar", ("a.pak", "X/a"), ("b.pak", "X/b"), ("empty.txt", ""));
        var mod = await Import(archive);
        string InLibrary(string name) => W.Store.GetSourcePath(mod, mod.Files.Single(f => f.LibraryPath == name));
        switch (change)
        {
            case "gone": File.Delete(InLibrary("b.pak")); break;
            case "empty gone": File.Delete(InLibrary("empty.txt")); break;
            case "shorter": File.WriteAllText(InLibrary("b.pak"), "X"); break;
            case "other archive": File.AppendAllText(archive, "packed again"); break;
        }
        await using var session = await M.BeginImportAsNewAsync(archive, Ct);
        Assert.All(session.Analysis.Files, f => Assert.Null(f.Crc));
        Assert.Equal(isSame ? mod.Id : null, session.SameContent?.Id);
        Assert.Null(session.ExistingMod);
    }

    [Fact]
    public async Task An_archive_that_was_imported_before_is_recognised()
    {
        await Start();
        var archive = W.Archive("First.zip", ("a.pak", "X/a"));
        var first = await Import(archive);
        await M.RenameModAsync(first.Id, "Renamed by the user");

        // Same bytes under another file name: only the hash can tell.
        var copy = W.Archive("Download (1).zip", ("a.pak", "X/a"));
        File.Copy(archive, copy, overwrite: true);
        await using (var same = await M.BeginImportAsync([copy], Ct))
            Assert.Equal(first.Id, same.ExistingMod?.Id);

        W.Analyzer.NexusId = 77;
        var nexus = await Import(W.Archive("Other.zip", ("o.pak", "X/o")));
        await using (var update = await M.BeginImportAsync([W.Archive("Other v2.zip", ("o.pak", "X/o2"))], Ct))
            Assert.Equal(nexus.Id, update.ExistingMod?.Id);

        W.Analyzer.NexusId = null;
        await using (var byName = await M.BeginImportAsync([W.Archive("sub/other.zip", ("o.pak", "X/o3"))], Ct))
            Assert.Equal(nexus.Id, byName.ExistingMod?.Id);
        await using (var unknown = await M.BeginImportAsync([W.Archive("New.zip", ("n.pak", "X/n"))], Ct))
            Assert.Null(unknown.ExistingMod);
    }

    [Fact]
    public async Task Replacing_an_installed_mod_keeps_the_game_as_it_is_until_apply()
    {
        await Start();
        var first = await Import(W.Archive("Map.zip", ("a.pak", "X/old")));
        var other = W.Store.Seed("Other", true, ("o.pak", "X/o"));
        await M.SetOrderAsync([other.Id, first.Id]);
        await Apply();
        var target = Target(PakTarget(2, first, "a.pak"));
        Assert.Equal("X/old", W.Engine.Installed[target].Content);

        var replaced = await Import(W.Archive("v2/Map.zip", ("a.pak", "X/new"), ("b.pak", "X/b")), replace: true);

        Assert.Equal(first.Id, replaced.Id);
        Assert.Equal(2, W.Store.Mods.Count);
        Assert.Equal([other.Id, first.Id], W.State.Mods.Select(r => r.Mod.Id));
        Assert.True(W.Row(replaced).Enabled);
        Assert.Equal("X/old", W.Engine.Installed[target].Content);
        Assert.False(W.Row(replaced).Applied);
        Assert.True(W.Row(other).Applied);
        Assert.Equal(2, W.State.PendingChanges);

        await Apply();
        Assert.Equal("X/new", W.Engine.Installed[target].Content);
        Assert.True(W.Row(replaced).Applied);
    }

    [Fact]
    public async Task Replace_without_an_existing_mod_is_refused()
    {
        await Start();
        await using var session = await M.BeginImportAsync([W.Archive("a.zip", ("a.pak", "X/a"))], Ct);
        await Assert.ThrowsAsync<ManagerException>(() => M.CommitImportAsync(session, ImportChoices.Defaults(session.Analysis), true, null, Ct));
        Assert.Empty(W.Store.Mods);
        Assert.Empty(StagingLeftovers());
    }

    [Theory]
    [InlineData("archives.Extract")]
    [InlineData("store.AddMod")]
    [InlineData("store.CreateStagingFolder")]
    [InlineData("analyzer.Resolve")]
    public async Task A_failed_commit_leaves_nothing_behind(string failAt)
    {
        await Start();
        await using var session = await M.BeginImportAsync([W.Archive("a.zip", ("a.pak", "X/a"))], Ct);
        W.Probe.FailAt = failAt;

        await Assert.ThrowsAsync<ManagerException>(() => M.CommitImportAsync(session, ImportChoices.Defaults(session.Analysis), false, null, Ct));
        Assert.Empty(W.Store.Mods);
        Assert.Empty(StagingLeftovers());
        Assert.Empty(W.State.Mods);

        // The session is still good for another try.
        W.Probe.FailAt = null;
        await M.CommitImportAsync(session, ImportChoices.Defaults(session.Analysis), false, null, Ct);
        Assert.Single(W.State.Mods);
    }

    [Fact]
    public async Task Incomplete_extraction_cancellation_and_bad_input_are_refused_cleanly()
    {
        await Start();
        var archive = W.Archive("a.zip", ("a.pak", "X/a"));

        W.Archives.Truncate = true;
        await using (var session = await M.BeginImportAsync([archive], Ct))
        {
            var error = await Assert.ThrowsAsync<ManagerException>(() => M.CommitImportAsync(session, ImportChoices.Defaults(session.Analysis), false, null, Ct));
            Assert.Contains("不完整", error.Message);
        }
        W.Archives.Truncate = false;

        await using (var session = await M.BeginImportAsync([archive], Ct))
        {
            var choice = await Assert.ThrowsAsync<ManagerException>(() => M.CommitImportAsync(session, ImportChoices.Defaults(session.Analysis) with { Name = "?" }, false, null, Ct));
            Assert.Equal("还有一个选项没有选。", choice.Message);

            W.Probe.FailAt = "archives.Extract";
            W.Probe.MakeFailure = () => new OperationCanceledException();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => M.CommitImportAsync(session, ImportChoices.Defaults(session.Analysis), false, null, Ct));
            W.Probe.FailAt = null;
        }

        var disposed = await M.BeginImportAsync([archive], Ct);
        await disposed.DisposeAsync();
        await Assert.ThrowsAsync<ManagerException>(() => M.CommitImportAsync(disposed, ImportChoices.Defaults(disposed.Analysis), false, null, Ct));

        var damaged = await Assert.ThrowsAsync<ManagerException>(() => M.BeginImportAsync([Path.Combine(W.Root, "missing.zip")], Ct));
        Assert.Equal("压缩包已损坏，无法读取。", damaged.Message);

        W.Analyzer.Issues.Add(new AnalysisIssue(IssueSeverity.Blocking, IssueCode.NothingInstallable, "这个压缩包里没有可以安装的文件。", []));
        await using (var blocked = await M.BeginImportAsync([archive], Ct))
        {
            var error = await Assert.ThrowsAsync<ManagerException>(() => M.CommitImportAsync(blocked, ImportChoices.Defaults(blocked.Analysis), false, null, Ct));
            Assert.Equal("这个压缩包里没有可以安装的文件。", error.Message);
        }
        W.Analyzer.Issues.Clear();

        await using (var nothing = await M.BeginImportAsync([W.Archive("docs.zip", ("readme.txt", "hi"))], Ct))
            await Assert.ThrowsAsync<ManagerException>(() => M.CommitImportAsync(nothing, ImportChoices.Defaults(nothing.Analysis), false, null, Ct));

        Assert.Empty(W.Store.Mods);
        Assert.Empty(StagingLeftovers());
    }

    [Fact]
    public async Task Only_the_mod_the_user_confirmed_is_replaced()
    {
        IModManager ui = M;
        await Start();
        var archive = W.Archive("Map.zip", ("a.pak", "X/b"));
        var b = await Import(archive);
        await M.RenameModAsync(b.Id, "B");
        var a = W.Store.Seed("Map", true, ("a.pak", "X/a"));
        // The name says A, which is what the dialog showed. The hash arrives later and says B.
        await using var session = await M.BeginImportAsync([archive], Ct);
        for (var i = 0; i < 200 && session.ExistingMod?.Id != b.Id; i++) await Task.Delay(10, Ct);
        Assert.Equal(b.Id, session.ExistingMod?.Id);
        var before = W.Store.Mods.Single(m => m.Id == b.Id);

        var replaced = await ui.CommitImportAsync(session, ImportChoices.Defaults(session.Analysis), a.Id, null, Ct);
        Assert.Equal(a.Id, replaced.Id);
        Assert.Equal(before, W.Store.Mods.Single(m => m.Id == b.Id));
        Assert.Equal("X/b", File.ReadAllText(W.Store.GetSourcePath(replaced, replaced.Files[0])));

        await using var late = await M.BeginImportAsync([archive], Ct);
        await M.RemoveModAsync(a.Id, Ct);
        await Assert.ThrowsAsync<ManagerException>(() => ui.CommitImportAsync(late, ImportChoices.Defaults(late.Analysis), a.Id, null, Ct));
        Assert.Equal(before, Assert.Single(W.Store.Mods));
        await ui.CommitImportAsync(late, ImportChoices.Defaults(late.Analysis), (Guid?)null, null, Ct);
        Assert.Equal(2, W.Store.Mods.Count);
    }
}
