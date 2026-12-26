namespace RonMods.EndToEnd.Tests;

/// <summary>The bench itself: if these fail, the scenarios below prove nothing.</summary>
public sealed class SandboxTests
{
    [Fact]
    public void The_modules_have_the_agreed_classes_and_constructors()
    {
#if E2E_CONTRACTS_ONLY
        Assert.Skip("Contracts only.");
#endif
        var problems = Composition.Table.Select(Composition.Check).OfType<string>().ToList();
        Assert.True(problems.Count == 0, string.Join(Environment.NewLine, problems));
    }

    [Fact]
    public void Every_pak_in_the_sandbox_is_valid_and_the_real_reader_sees_the_same_assets()
    {
        var folder = TestRun.NewFolder("paks");
        var sandbox = GameSandbox.Create(Path.Combine(folder, "sandbox"));
        var paks = sandbox.Archives.SelectMany(a => a.Entries).Where(e => e.Assets.Count > 0).Select(e => (Name: e.Path, e.Data, Assets: (IReadOnlyList<string>?)e.Assets))
            .Concat(GameSandbox.StockPaks.Select(p => (Name: p.Key, Data: File.ReadAllBytes(sandbox.GameFile($"{GameFolders.Paks}/{p.Key}")), Assets: (IReadOnlyList<string>?)ModArchiveCatalog.WithExports(p.Value))))
            .ToList();
        Assert.True(paks.Count > 20);
#if !E2E_CONTRACTS_ONLY
        var reader = Composition.New<IPakReader>("RonMods.Paks", "PakReader");
#endif
        foreach (var (name, data, assets) in paks)
        {
            var probed = PakProbe.Read(data);
            Assert.Equal(PakWriter.Version, probed.Version);
            Assert.Equal(assets, probed.AssetPaths);
#if !E2E_CONTRACTS_ONLY
            var file = Path.Combine(folder, "probe.pak");
            File.WriteAllBytes(file, data);
            var info = reader.Read(file, TestContext.Current.CancellationToken);
            Assert.True(info.Status == PakReadStatus.Ok, $"{name}: {info.Status} {info.Error}");
            Assert.Equal(assets!.Order(StringComparer.Ordinal), info.AssetPaths.Order(StringComparer.Ordinal));
#endif
        }
    }

    [Fact]
    public void Two_sandboxes_are_identical_and_a_foreign_folder_is_refused()
    {
        var folder = TestRun.NewFolder("twice");
        // The hostile archive contains absolute paths, so only the game and save trees can be compared.
        var one = GameSandbox.Create(Path.Combine(folder, "one"));
        var two = GameSandbox.Create(Path.Combine(folder, "two"));
        Assert.Empty(TreeSnapshot.Capture(("g", one.GameRoot), ("s", one.LocalAppData)).DifferencesFrom(TreeSnapshot.Capture(("g", two.GameRoot), ("s", two.LocalAppData)), compareTimes: true));
        Assert.Equal(one.Options, GameSandbox.Open(one.Root).Options);

        var foreign = Path.Combine(folder, "photos");
        FileTools.Write(Path.Combine(foreign, "holiday.jpg"), [1, 2, 3]);
        Assert.Throws<IOException>(() => GameSandbox.Create(foreign));
        Assert.True(File.Exists(Path.Combine(foreign, "holiday.jpg")));
    }
}
