using System.Text;

namespace RonMods.EndToEnd.Tests;

/// <summary>Optional scripts, dlls and settings of the game: all of them are in the library, and each can be ticked or unticked after the import.</summary>
public sealed class PartScenarios
{
    internal const string Win64 = "ReadyOrNot/Binaries/Win64/";
    internal static readonly string Mods = Ue4ssPaths.ModsRoot(Ue4ssLayout.New) + "/";

    internal static ModArchive Archive(string name, int id, string version, params (string Path, string Content)[] files) =>
        new(name, $"{name}-{id}-{version}-1797480690.zip", "", [.. files.Select(f => new ArchiveEntry(f.Path, Encoding.UTF8.GetBytes(f.Content), FileKind.Unknown, Place.GameFile))]);

    /// <param name="pick">Titles of the options, by the title of the question or for the only one. Null = as the window starts.</param>
    internal static async Task<ModPackage> DropAsync(World world, ModArchive archive, IReadOnlyCollection<string>? pick = null, bool trust = false, Func<ManagerState, Guid?>? replace = null)
    {
        var path = Path.Combine(world.Sandbox.Root, "MoreDownloads", archive.FileName);
        FileTools.Write(path, archive.ToZip());
        await using var session = await World.Within(world.Manager.BeginImportAsync([path], World.Ct), "BeginImportAsync");
        Assert.DoesNotContain(session.Analysis.Issues, i => i.Severity == IssueSeverity.Blocking);
        var choices = ImportChoices.Defaults(session.Analysis) with { TrustGameDll = trust };
        if (pick is not null) choices = choices with { SelectedOptions = session.Analysis.Variants.ToDictionary(v => v.Id, v => (IReadOnlySet<string>)v.Options.Where(o => pick.Contains(o.Title)).Select(o => o.Id).ToHashSet()) };
        return await World.Within(world.Manager.CommitImportAsync(session, choices, replace is null ? session.ExistingMod?.Id : replace(world.State), null, World.Ct), "CommitImportAsync");
    }

    /// <summary>What the window does with a click in the panel of the mod.</summary>
    internal static async Task PickAsync(World world, ModPackage mod, params string[] titles)
    {
        var choice = world.Row(mod).Mod.Choices.Single(c => titles.Length == 0 || titles.All(t => c.Options.Any(o => o.Title == t)));
        await World.Within(world.Manager.ChooseConfigAsync(mod.Id, choice.Id, [.. choice.Options.Where(o => titles.Contains(o.Title)).Select(o => o.Id)]), "ChooseConfigAsync");
    }

    internal static Task ApplyAsync(World world) => World.Within(world.Manager.ApplyAsync(null, World.Ct), "ApplyAsync");
    internal static string? Read(World world, string path) => world.Sandbox.GameFile(path) is var file && File.Exists(file) ? File.ReadAllText(file) : null;
    /// <summary>Where this content is by now, in the game or in anything the program keeps. Empty: it is gone.</summary>
    internal static string[] Everywhere(World world, string content) => [.. Directory.EnumerateFiles(world.Outer, "*", SearchOption.AllDirectories)
        .Where(f => !f.EndsWith(".lock", StringComparison.Ordinal) && new FileInfo(f).Length == Encoding.UTF8.GetByteCount(content) && File.ReadAllText(f) == content)];
    internal static void Write(World world, string path, string text) => FileTools.Write(world.Sandbox.GameFile(path), Encoding.UTF8.GetBytes(text));

    private static ModArchive Scripts(string version = "1-0") => Archive("Tools", 77, version,
        ("Tools/Mods/Main/Scripts/main.lua", "main " + version), ("Tools/Mods/Main/config.lua", "main=1"),
        ("Tools/Optional/Mods/Extra/Scripts/main.lua", "extra " + version), ("Tools/Optional/Mods/Extra/config.lua", "extra=1"));

    [Fact(DisplayName = "坏了的话：可选的脚本导入后勾不上，勾上了不运行，或者去掉后还留在游戏里")]
    public async Task An_optional_script_is_ticked_later_and_unticked_again()
    {
        await using var world = await World.CreateAsync();
        await world.ImportAsync(ScriptArchives.Small(Ue4ssLayout.New));
        var mod = await DropAsync(world, Scripts());
        await world.EnableAsync(mod);
        await ApplyAsync(world);
        Assert.Equal(("main 1-0", null), (Read(world, Mods + "Main/Scripts/main.lua"), Read(world, Mods + "Extra/Scripts/main.lua")));
        Assert.Equal("", Read(world, Mods + "Main/enabled.txt"));

        await PickAsync(world, mod, "Extra");
        Assert.True(world.State.Preview.NeedsApply);
        Assert.Null(Read(world, Mods + "Extra/Scripts/main.lua"));
        await ApplyAsync(world);
        Assert.Equal(("main 1-0", "extra 1-0", ""), (Read(world, Mods + "Main/Scripts/main.lua"), Read(world, Mods + "Extra/Scripts/main.lua"), Read(world, Mods + "Extra/enabled.txt")));
        Assert.True(world.Row(mod).Applied);

        // Settings of the part are kept while it is off, and those of the rest are left alone.
        Write(world, Mods + "Extra/config.lua", "extra=mine");
        Write(world, Mods + "Main/config.lua", "main=mine");
        await PickAsync(world, mod);
        await ApplyAsync(world);
        Assert.False(Directory.Exists(world.Sandbox.GameFile(Mods + "Extra")));
        Assert.Equal("main=mine", Read(world, Mods + "Main/config.lua"));
        await world.RestartAppAsync();
        await PickAsync(world, mod, "Extra");
        await ApplyAsync(world);
        Assert.Equal(("extra=mine", "main=mine"), (Read(world, Mods + "Extra/config.lua"), Read(world, Mods + "Main/config.lua")));

        // The new version goes on with what was picked, and with the settings of the author.
        Assert.Equal(mod.Id, (await DropAsync(world, Scripts("1-1"), ["Extra"])).Id);
        await ApplyAsync(world);
        Assert.Equal(("extra 1-1", "extra=1", "main=1"), (Read(world, Mods + "Extra/Scripts/main.lua"), Read(world, Mods + "Extra/config.lua"), Read(world, Mods + "Main/config.lua")));
        await world.DisableAsync(mod);
        await ApplyAsync(world);
        Assert.False(Directory.Exists(world.Sandbox.GameFile(Mods + "Main")));
    }

    [Theory(DisplayName = "坏了的话：可选脚本自己带 enabled.txt，去掉它以后主脚本不运行")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task The_main_script_runs_with_and_without_the_part(bool picked)
    {
        await using var world = await World.CreateAsync();
        await world.ImportAsync(ScriptArchives.Small(Ue4ssLayout.New));
        var mod = await DropAsync(world, Archive("Tools", 77, "1-0", ("Tools/Mods/Main/Scripts/main.lua", "main"),
            ("Tools/Optional/Mods/Extra/Scripts/main.lua", "extra"), ("Tools/Optional/Mods/Extra/enabled.txt", "own")), picked ? ["Extra"] : []);
        await world.EnableAsync(mod);
        foreach (var on in new[] { picked, !picked, picked })
        {
            await PickAsync(world, mod, on ? ["Extra"] : []);
            await ApplyAsync(world);
            Assert.Equal(("", on ? "own" : null), (Read(world, Mods + "Main/enabled.txt"), Read(world, Mods + "Extra/enabled.txt")));
        }
    }

    [Fact(DisplayName = "坏了的话：一个方案勾上可选脚本，别的方案也跟着变")]
    public async Task Every_profile_has_its_own_parts()
    {
        await using var world = await World.CreateAsync();
        await world.ImportAsync(ScriptArchives.Small(Ue4ssLayout.New));
        var mod = await DropAsync(world, Scripts());
        await world.EnableAsync(mod);
        var first = world.State.ActiveProfile.Id;
        var second = await world.Manager.CreateProfileAsync("B", copyCurrent: true);
        await world.Manager.SwitchProfileAsync(second.Id);
        await PickAsync(world, mod, "Extra");
        await ApplyAsync(world);
        Write(world, Mods + "Extra/config.lua", "extra=mine");
        await world.Manager.SwitchProfileAsync(first);
        await ApplyAsync(world);
        Assert.False(Directory.Exists(world.Sandbox.GameFile(Mods + "Extra")));
        await world.Manager.SwitchProfileAsync(second.Id);
        await ApplyAsync(world);
        Assert.Equal("extra=mine", Read(world, Mods + "Extra/config.lua"));
    }

    private static ModArchive WithDll(string version = "1-0") => Archive("Radio", 78, version,
        ("Radio/Mods/Radio/Scripts/main.lua", "main " + version),
        ("Radio/Optional/" + Win64 + "version.dll", "dll " + version), ("Radio/Optional/" + Win64 + "Radio.ini", "volume=1"));

    [Fact(DisplayName = "坏了的话：没勾的可选部分带 dll，导入时没说，勾上时也不问信不信任就装进游戏")]
    public async Task An_optional_dll_needs_a_yes_when_it_is_ticked()
    {
        await using var world = await World.CreateAsync();
        await world.ImportAsync(ScriptArchives.Small(Ue4ssLayout.New));
        var mod = await DropAsync(world, WithDll());
        await world.EnableAsync(mod);
        await ApplyAsync(world);
        Assert.Null(world.Row(mod).Blocked);
        Assert.Equal(("main 1-0", null), (Read(world, Mods + "Radio/Scripts/main.lua"), Read(world, Win64 + "version.dll")));
        var part = Assert.Single(Assert.Single(world.Row(mod).Mod.Choices).Options).Title;

        var error = await Assert.ThrowsAsync<ManagerException>(() => PickAsync(world, mod, part));
        Assert.Contains("信任", error.Message);
        Assert.False(world.Row(mod).Mod.HasGameDll);
        Assert.False(world.State.Preview.NeedsApply);

        await world.Manager.TrustAsync([mod.Id]);
        await PickAsync(world, mod, part);
        await ApplyAsync(world);
        Assert.Equal(("dll 1-0", "volume=1"), (Read(world, Win64 + "version.dll"), Read(world, Win64 + "Radio.ini")));
        Write(world, Win64 + "Radio.ini", "volume=9");
        await PickAsync(world, mod);
        await ApplyAsync(world);
        Assert.Equal((null, null, "main 1-0"), (Read(world, Win64 + "version.dll"), Read(world, Win64 + "Radio.ini"), Read(world, Mods + "Radio/Scripts/main.lua")));
        // Nobody is asked twice.
        await PickAsync(world, mod, part);
        await ApplyAsync(world);
        Assert.Equal("volume=9", Read(world, Win64 + "Radio.ini"));
    }

    [Fact(DisplayName = "坏了的话：更新换来了没确认过的 dll，别的方案不问就装进游戏")]
    public async Task After_an_update_another_profile_does_not_install_an_unseen_dll()
    {
        await using var world = await World.CreateAsync();
        await world.ImportAsync(ScriptArchives.Small(Ue4ssLayout.New));
        var mod = await DropAsync(world, WithDll());
        await world.EnableAsync(mod);
        var part = world.Row(mod).Mod.Choices.Single().Options.Single().Title;
        var first = world.State.ActiveProfile.Id;
        var second = await world.Manager.CreateProfileAsync("B", copyCurrent: true);
        await world.Manager.SwitchProfileAsync(second.Id);
        await world.Manager.TrustAsync([mod.Id]);
        await PickAsync(world, mod, part);
        await world.Manager.SwitchProfileAsync(first);

        // Here the part is off, so the window does not ask.
        await DropAsync(world, WithDll("1-1"), []);
        await world.Manager.SwitchProfileAsync(second.Id);
        Assert.Equal(BlockReason.NotTrusted, world.Row(mod).Blocked?.Reason);
        await ApplyAsync(world);
        Assert.Null(Read(world, Win64 + "version.dll"));
        await world.DisableAsync(mod);
        await Assert.ThrowsAsync<ManagerException>(() => world.Manager.SetEnabledAsync([mod.Id], true));
        await world.Manager.TrustAsync([mod.Id]);
        await world.EnableAsync(mod);
        await ApplyAsync(world);
        Assert.Equal("dll 1-1", Read(world, Win64 + "version.dll"));
    }

    [Fact(DisplayName = "坏了的话：可选的游戏配置文件导入后勾不上，或者去掉后没有换回游戏原来的")]
    public async Task An_optional_setting_of_the_game()
    {
        await using var world = await World.CreateAsync();
        const string original = "the game's own";
        Write(world, "ReadyOrNot/Config/DefaultGame.ini", original);
        world.Rebaseline();
        await world.Manager.RefreshAsync(World.Ct);
        var mod = await DropAsync(world, Archive("Hard", 79, "1-0",
            ("Hard/ReadyOrNot/Config/Main.ini", "main=1"), ("Hard/Optional/ReadyOrNot/Config/DefaultGame.ini", "hard=1")));
        await world.EnableAsync(mod);
        await ApplyAsync(world);
        Assert.Equal(("main=1", original), (Read(world, "ReadyOrNot/Config/Main.ini"), Read(world, "ReadyOrNot/Config/DefaultGame.ini")));
        var part = Assert.Single(Assert.Single(world.Row(mod).Mod.Choices).Options).Title;
        await PickAsync(world, mod, part);
        await ApplyAsync(world);
        Assert.Equal("hard=1", Read(world, "ReadyOrNot/Config/DefaultGame.ini"));
        Write(world, "ReadyOrNot/Config/DefaultGame.ini", "hard=mine");
        await PickAsync(world, mod);
        await ApplyAsync(world);
        Assert.Equal(original, Read(world, "ReadyOrNot/Config/DefaultGame.ini"));
        await PickAsync(world, mod, part);
        await ApplyAsync(world);
        Assert.Equal("hard=mine", Read(world, "ReadyOrNot/Config/DefaultGame.ini"));
        await PickAsync(world, mod);
        await world.DisableAsync(mod);
        await ApplyAsync(world);
        world.AssertPristine("after the mod was switched off");
    }
}
