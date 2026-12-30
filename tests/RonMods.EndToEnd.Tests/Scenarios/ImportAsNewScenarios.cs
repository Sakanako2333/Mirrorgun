namespace RonMods.EndToEnd.Tests;

/// <summary>What is imported from the downloads of another manager.</summary>
public sealed class ImportAsNewScenarios
{
    [Fact(DisplayName = "坏了的话：从 Vortex 再迁移一次，已经在库里的又多出一份，或者不同的被当成相同的")]
    public async Task Every_archive_is_known_the_second_time_and_no_other_is_taken_for_it()
    {
        await using var world = await World.CreateAsync();
        var known = new Dictionary<string, Guid>();
        // What is damaged in an archive is not in the library, so that one is never quite the same.
        foreach (var archive in world.Sandbox.Archives.Where(a => a.Damage == Damage.None && File.Exists(world.Sandbox.ArchivePath(a.Key))))
        {
            IImportSession session;
            try { session = await world.Manager.BeginImportAsNewAsync(world.Sandbox.ArchivePath(archive.Key), World.Ct); }
            catch (ManagerException) { continue; }
            await using (session)
            {
                var analysis = session.Analysis;
                if (analysis.IsLoaderOnly || analysis.IsBankLoaderOnly || analysis.IsReShadeOnly) continue;
                Assert.True(session.SameContent is null, $"{archive.FileName} is not {session.SameContent?.Name}");
                try { known[archive.Key] = (await world.Manager.CommitImportAsync(session, ImportChoices.Defaults(analysis) with { ImportDisabled = true }, (Guid?)null, null, World.Ct)).Id; }
                catch (ManagerException) { }
            }
        }
        Assert.True(known.Count > 10, $"only {known.Count}");
        foreach (var (key, id) in known)
        {
            await using var session = await world.Manager.BeginImportAsNewAsync(world.Sandbox.ArchivePath(key), World.Ct);
            Assert.True(session.SameContent?.Id == id, $"{key}: {session.SameContent?.Name ?? "not recognised"}");
        }
    }
}
