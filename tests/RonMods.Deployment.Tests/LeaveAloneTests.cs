using System.Text.Json.Nodes;
using RonMods.Contracts;

namespace RonMods.Deployment.Tests;

/// <summary>
/// A file of an installed mod cannot be taken away or replaced, because it is not allowed. The run is undone and names it; in the next one
/// the mod is left alone: every file of it, its original, its settings and its records stay as they are, and everything else is done.
/// </summary>
public class LeaveAloneTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static readonly string Win64 = GameFolders.Binaries;

    /// <summary>The mod in question has one of everything: a pak, a bank over one of the game's, a script with settings, a dll.</summary>
    private static DesiredFile[] Foo(ScriptBox box, string version) =>
    [
        Of(box, version, "x.pak", FileKind.Pak, $"{GameFolders.ManagedPaks}/0002-Foo/x.pak"), Of(box, version, "Weapons.bank", FileKind.FmodBank, Sandbox.WeaponsBank),
        Of(box, version, "main.lua", FileKind.Ue4ssMod, Ue4ssPaths.ModsRoot(box.Layout) + "/Foo/Scripts/main.lua"), Of(box, version, "settings.txt", FileKind.Ue4ssMod, Ue4ssPaths.ModsRoot(box.Layout) + "/Foo/settings.txt"),
        Of(box, version, "version.dll", FileKind.GameDll, $"{Win64}/version.dll"),
    ];

    private static DesiredFile Of(ScriptBox box, string version, string name, FileKind kind, string target) =>
        // Written once: with another time it would be another file.
        box.Box.Want("Foo-" + version, name, kind, target, File.Exists(Path.Combine(box.Box.Library, "mods", "Foo-" + version, name)) ? null : $"Foo {name} {version}") with { ModId = Sandbox.IdOf("Foo"), ModName = "Foo" };

    private static async Task<ScriptBox> Prepare(bool split = false)
    {
        var box = new ScriptBox();
        if (split) box.Box.SplitVolumes();
        await box.Apply([.. box.Loader(), box.Box.Pak(1, "P"), .. Foo(box, "1"), box.Box.Pak(3, "Q")]);
        ScriptBox.Write(box.InMods("Foo/settings.txt"), "speed=mine");
        ScriptBox.Write(box.InMods("Foo/made.log"), "made by the mod");
        return box;
    }

    private static Dictionary<string, string> FilesOfFoo(ScriptBox box) => Foo(box, "1").Select(f => box.Box.Install.Resolve(f.Target)).Append(box.InMods("Foo/made.log")).Append(box.Box.Original(Sandbox.WeaponsBank))
        .ToDictionary(p => p, p => File.Exists(p) ? File.ReadAllText(p) : "missing");

    /// <summary>P goes, Q moves up, R is new.</summary>
    private static DesiredFile[] Others(ScriptBox box) => [.. box.Loader(), box.Box.Want("Q", "x.pak", FileKind.Pak, $"{GameFolders.ManagedPaks}/0004-Q/x.pak"), box.Box.Pak(5, "R")];

    private static bool OthersAreDone(ScriptBox box) => File.Exists(box.Box.G($"{GameFolders.ManagedPaks}/0004-Q/x.pak")) && File.Exists(box.Box.G($"{GameFolders.ManagedPaks}/0005-R/x.pak"))
        && !Directory.Exists(box.Box.G($"{GameFolders.ManagedPaks}/0001-P")) && !Directory.Exists(box.Box.G($"{GameFolders.ManagedPaks}/0003-Q"));

    [Theory]
    [InlineData("x.pak", false)]
    [InlineData("Weapons.bank", false)]
    [InlineData("main.lua", false)]
    [InlineData("settings.txt", false)]
    [InlineData("made.log", false)]
    [InlineData("version.dll", false)]
    [InlineData("x.pak", true)]
    [InlineData("Weapons.bank", true)]
    [InlineData("main.lua", true)]
    [InlineData("version.dll", true)]
    public async Task Nothing_of_the_mod_changes_and_all_the_rest_is_done(string stuck, bool update)
    {
        using var box = await Prepare();
        var before = FilesOfFoo(box);
        var place = before.Keys.First(p => p.EndsWith(stuck, StringComparison.Ordinal) && !p.StartsWith(box.Box.Library, StringComparison.Ordinal));
        DesiredFile[] wanted = [.. Others(box), .. update ? Foo(box, "2 newer") : []];
        var all = box.Snapshot();
        var engine = box.Box.Engine();
        // Another name for it, or another file over it.
        box.Box.Fs.Fail = (operation, path) => operation is "rename" or "link" or "replace" or "copy" && (path.StartsWith(place + ".ronmods-", StringComparison.Ordinal) || path == place || (stuck is "made.log" or "settings.txt" && path.EndsWith(stuck, StringComparison.Ordinal)))
            ? new UnauthorizedAccessException() : null;
        var error = await Assert.ThrowsAsync<DeploymentException>(() => engine.ApplyAsync(wanted, null, Ct));
        Assert.Equal((Sandbox.IdOf("Foo"), place, TakenCause.Refused), (error.Taken!.ModId, error.Taken.Stuck, error.Taken.Cause));
        Assert.Equal(all, box.Snapshot());

        await Sandbox.ApplyAround(engine, wanted);
        Assert.Equal(before, FilesOfFoo(box));
        Assert.True(OthersAreDone(box));
        Assert.Equal((Sandbox.IdOf("Foo"), "note"), (Assert.Single(box.Box.Engine().KeptIn!.Mods), box.Box.Engine().KeptIn!.Note));

        // Its records are as before, so it needs nothing as long as it is wanted, and leaves completely once it can.
        DesiredFile[] same = [.. Others(box), .. Foo(box, "1")];
        Assert.False(box.Box.Engine().Preview(same).NeedsApply);
        await box.Apply(wanted);
        // Updated, it has its old number and is nothing special any more.
        Assert.Equal(update ? (0, 1) : (0, 0), (box.Box.Engine().KeptIn?.Mods.Count ?? 0, box.Box.Engine().KeptIn?.Numbered.Count ?? 0));
        Assert.Equal(update ? "Foo Weapons.bank 2 newer" : "stock weapons bank", File.ReadAllText(box.Box.G(Sandbox.WeaponsBank)));
        await box.Restore();
        Assert.Equal("stock weapons bank", File.ReadAllText(box.Box.G(Sandbox.WeaponsBank)));
        Assert.False(File.Exists(box.Box.G($"{Win64}/version.dll")) || Directory.Exists(box.Box.G(GameFolders.ManagedPaks)));
    }

    /// <summary>Another mod has its file for the same place. The one to blame is the mod whose file is there, not the one that comes.</summary>
    [Fact]
    public async Task The_mod_that_is_in_the_way_is_named_and_not_the_one_that_comes()
    {
        using var box = new Sandbox();
        DesiredFile Dll(string mod) => box.Want(mod, "version.dll", FileKind.GameDll, $"{Win64}/version.dll");
        await box.Engine().ApplyAsync([Dll("Old")], null, Ct);
        var engine = box.Engine();
        box.Fs.Fail = (operation, path) => operation is "link" or "rename" or "replace" && path.Contains("version.dll", StringComparison.Ordinal) ? new UnauthorizedAccessException() : null;
        var error = await Assert.ThrowsAsync<DeploymentException>(() => engine.ApplyAsync([Dll("New")], null, Ct));
        Assert.Equal(Sandbox.IdOf("Old"), error.Taken!.ModId);
        engine.LeaveAlone = new(new HashSet<Guid> { Sandbox.IdOf("Old") }, null);
        await Assert.ThrowsAsync<DeploymentException>(() => engine.ApplyAsync([Dll("New")], null, Ct));
        Assert.Equal("MOD Old/version.dll", File.ReadAllText(box.G($"{Win64}/version.dll")));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Removing_all_mods_takes_out_everything_else(bool withOrphan)
    {
        using var box = await Prepare();
        var before = FilesOfFoo(box);
        // A backup nobody has a record of comes back as always.
        if (withOrphan) Sandbox.Outside(box.Box.Original("ReadyOrNot/Content/Movies/lost.mp4"), "lost");
        var engine = box.Box.Engine();
        engine.LeaveAlone = new(new HashSet<Guid> { Sandbox.IdOf("Foo"), Sandbox.IdOf("UE4SS") }, null);
        await engine.RestoreAllAsync(null, Ct);
        Assert.Equal(before, FilesOfFoo(box));
        Assert.True(File.Exists(box.InRoot("UE4SS.dll")));
        Assert.Equal(["0002-Foo"], Directory.GetDirectories(box.Box.G(GameFolders.ManagedPaks)).Select(d => Path.GetFileName(d)!));
        Assert.Equal(withOrphan, File.Exists(box.Box.G("ReadyOrNot/Content/Movies/lost.mp4")));
        await box.Restore();
        Assert.Equal("stock weapons bank", File.ReadAllText(box.Box.G(Sandbox.WeaponsBank)));
        Assert.False(File.Exists(box.InRoot("UE4SS.dll")));
    }

    /// <summary>1.2.0 does not know the note and drops it; and one that somebody damaged is no note.</summary>
    [Fact]
    public async Task The_records_work_without_the_note()
    {
        using var box = await Prepare();
        await Sandbox.ApplyAround(box.Box.Engine(), Others(box), Sandbox.IdOf("Foo"));
        var records = JsonNode.Parse(File.ReadAllText(box.Box.ManifestFile))!.AsObject();
        records["KeptIn"] = new JsonObject { ["Run"] = null };
        File.WriteAllText(box.Box.ManifestFile, records.ToJsonString());
        Assert.Null(box.Box.Engine().KeptIn);
        Assert.True(records.Remove("KeptIn"));
        File.WriteAllText(box.Box.ManifestFile, records.ToJsonString());
        Assert.False(box.Box.Engine().Preview([.. Others(box), .. Foo(box, "1")]).NeedsApply);
        await box.Restore();
        Assert.Equal("stock weapons bank", File.ReadAllText(box.Box.G(Sandbox.WeaponsBank)));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Stopped_anywhere_the_mod_is_whole_and_the_note_comes_with_the_records(bool split)
    {
        var (sawBefore, sawAfter) = (false, false);
        for (var at = 0; ; at++)
        {
            using var box = await Prepare(split);
            var foo = FilesOfFoo(box);
            DesiredFile[] wanted = [.. Others(box), .. Foo(box, "2 newer")];
            var before = box.Snapshot();
            var engine = box.Box.Engine();
            box.Box.Fs.CrashAt = at;
            try { await Sandbox.ApplyAround(engine, wanted, Sandbox.IdOf("Foo")); }
            catch (Exception) when (box.Box.Fs.Dead) { }
            var finished = !box.Box.Fs.Dead;
            await box.Box.Engine().RecoverAsync(Ct);
            Assert.Equal(foo, FilesOfFoo(box));
            var done = OthersAreDone(box);
            if (!done) Assert.Equal(before, box.Snapshot());
            Assert.Equal(done, box.Box.Engine().KeptIn is not null);
            sawBefore |= !done;
            sawAfter |= done;
            await box.Restore();
            Assert.Equal("stock weapons bank", File.ReadAllText(box.Box.G(Sandbox.WeaponsBank)));
            if (finished) break;
        }
        Assert.True(sawBefore && sawAfter);
    }
}
