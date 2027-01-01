using System.IO.Compression;
using System.Text;
using RonMods.App.ViewModels;
using RonMods.Contracts;
using RonMods.EndToEnd.Tests;
using RonMods.Library;

namespace RonMods.App.Tests;

/// <summary>Whatever way a mod comes in, what cannot be installed is no reason to refuse it. The window says why it stays out of the game.</summary>
public sealed class KeptOutTests : IDisposable
{
    private sealed class Paths(GameSandbox sandbox) : IAppPaths
    {
        public string DataRoot => sandbox.DataRoot;
        public string GameLocalAppData => sandbox.LocalAppData;
        public string OnlyInside => sandbox.Root;
        public string DefaultLibraryRoot(string? gameRoot) => sandbox.LibraryRoot;
    }

    private const string Win64 = "ReadyOrNot/Binaries/Win64/", Mods = "ReadyOrNot/Content/Paks/~mods/";
    private readonly DirectoryInfo _temp = Directory.CreateTempSubdirectory();
    private readonly GameSandbox _sandbox;
    private ModStore? _store;

    public KeptOutTests() =>
        _sandbox = GameSandbox.Create(Path.Combine(OperatingSystem.IsMacOS() ? "/private" + _temp.FullName : _temp.FullName, "sandbox"), new SandboxOptions { WriteArchives = false });

    public void Dispose()
    {
        _store?.Dispose();
        FileTools.DeleteTree(_temp.FullName);
    }

    private static byte[] Pak(string name) => new ModArchiveCatalog.Builder(name, 11).Pak(name, "../../../ReadyOrNot/Content/", [$"ReadyOrNot/Content/{name}/A.uasset"]).Data;

    private string Zip(string name, params string[] files)
    {
        var path = Path.Combine(_temp.FullName, name + ".zip");
        using var zip = ZipFile.Open(path, ZipArchiveMode.Create);
        foreach (var file in files)
        {
            using var stream = zip.CreateEntry(file).Open();
            stream.Write(file.EndsWith(".pak", StringComparison.Ordinal) ? Pak(file[(file.LastIndexOf('/') + 1)..]) : Encoding.UTF8.GetBytes("content of " + file));
        }
        return path;
    }

    private string Loose(string name)
    {
        var path = Path.Combine(Directory.CreateDirectory(Path.Combine(_temp.FullName, "loose")).FullName, name);
        File.WriteAllBytes(path, Pak(name));
        return path;
    }

    private async Task<(MainViewModel Model, FakeShell Shell)> OpenAsync()
    {
        var paths = new Paths(_sandbox);
        using (var store = new ModStore(paths))
        {
            store.Load();
            store.SaveSettings(store.Settings with { GameRoot = _sandbox.GameRoot });
        }
        var shell = new FakeShell();
        var model = new MainViewModel(Composition.CreateManager(paths, store: _store = new ModStore(paths)), shell) { VortexFolders = [Path.Combine(_temp.FullName, "vortex")] };
        await model.StartAsync();
        return (model, shell);
    }

    private static ModRowViewModel Row(MainViewModel model, string name) => model.Rows.Single(r => r.Name == name);

    [Fact]
    public Task The_list_and_the_details_say_why() => Headless.Run(async () =>
    {
        var (model, shell) = await OpenAsync();
        using var _ = model;
        await model.ImportPathsAsync([Zip("Good", "good_P.pak"), Zip("Needs Dll", "needs_P.pak", "version.dll"), Zip("Papers", "Engine.ini"), Zip("Parts", "Main/main_P.pak", "Optional/" + Win64 + "dxgi.dll", "Optional/extra_P.pak")]);
        Assert.Empty(shell.Errors);
        await model.ApplyCommand.ExecuteAsync(null);
        Assert.Empty(shell.Errors);
        Assert.False(model.HasPending);

        Assert.True(Row(model, "Good").IsApplied);
        // Asked once, after the import. The source was not trusted, so nothing of the mod is in the game, not only the dll.
        var question = Assert.Single(shell.Questions);
        Assert.Contains("“Needs Dll”里的 version.dll", question.Message);
        Assert.Equal((0, 0, "放到 Win64 并启用", "我信任它的来源"), (question.Choices.Count, question.Items.Count, question.ConfirmText, question.Option));
        var bad = Row(model, "Needs Dll");
        Assert.False(bad.IsEnabled || File.Exists(_sandbox.GameFile(Win64 + "version.dll")) || Directory.EnumerateFiles(_sandbox.GameRoot, "needs_P.pak", SearchOption.AllDirectories).Any());
        model.SelectOnly(bad);
        await Headless.Settle();
        Assert.Contains(model.Detail!.Files, f => f.Title == "1 个文件还没有选放哪里");
        Assert.Contains("选了位置，整个 Mod 才会装", model.Detail.DllPlaceNote);
        // The answer can be given here too, in the same window. That does not switch the mod on.
        Assert.Equal((true, "leave"), (model.Detail.HasDllPlace, model.Detail.DllPlace!.Selected!.Id));
        shell.Ticked = true;
        model.Detail.DllPlace.Selected = model.Detail.DllPlace.Options[0];
        await Headless.WaitFor(() => model.State!.Mods.Single(m => m.Mod.Name == "Needs Dll") is { Enabled: false, Mod: { HasPlacedDlls: true, NeedsTrust: false, AsksFirst: false } }, "the place");
        Assert.Equal((2, "放到 Win64"), (shell.Questions.Count, shell.Questions[1].ConfirmText));
        Row(model, "Needs Dll").IsEnabled = true;
        await Headless.WaitFor(() => model.State!.Mods.Single(m => m.Mod.Name == "Needs Dll").Enabled, "enabled");
        Assert.Equal(2, shell.Questions.Count);
        await model.ApplyCommand.ExecuteAsync(null);
        Assert.Empty(shell.Errors);
        Assert.True(File.Exists(_sandbox.GameFile(Win64 + "version.dll")) && Row(model, "Needs Dll").IsApplied);
        // Back again: there is no half of it. The mod goes off, and out of the game as a whole.
        await Headless.Settle();
        model.Detail.DllPlace!.Selected = model.Detail.DllPlace.Options[1];
        await Headless.WaitFor(() => model.State!.Mods.Single(m => m.Mod.Name == "Needs Dll") is { Enabled: false, Mod: { WaitsForPlace: true, AsksFirst: true } }, "switched off");
        await Headless.WaitFor(() => model.ResultText?.Contains("已经停用", StringComparison.Ordinal) == true, "said");
        await model.ApplyCommand.ExecuteAsync(null);
        Assert.False(File.Exists(_sandbox.GameFile(Win64 + "version.dll")) || Directory.EnumerateFiles(_sandbox.GameRoot, "needs_P.pak", SearchOption.AllDirectories).Any());

        var papers = Row(model, "Papers");
        Assert.Equal((RowStatus.Skipped, "未安装"), (papers.Status, papers.StatusText));
        Assert.Contains("配置文件", papers.StatusTip);
        model.SelectOnly(papers);
        await Headless.Settle();
        Assert.True(model.Detail!.HasSkipped);
        Assert.Contains("配置文件", model.Detail.SkippedText);
        Assert.Equal("1 个文件不会安装", Assert.Single(model.Detail.Files).Title);

        var parts = Row(model, "Parts");
        Assert.True(parts.IsApplied);
        Assert.Contains("dxgi.dll", parts.StatusTip);
        model.SelectOnly(parts);
        await Headless.Settle();
        Assert.Contains("1 个文件没有安装", model.Detail!.StateLine);
        Assert.True(model.Detail.SkippedText.Contains("dxgi.dll", StringComparison.Ordinal) && model.Detail.SkippedText.Contains("ReShade", StringComparison.Ordinal));
        // What lies beside it can be switched on here, with the same remark as in the import window.
        var option = Assert.Single(Assert.Single(model.Detail.Configs).Options);
        Assert.False(option.IsPicked);
        Assert.True(option.HasRemark && option.Remark.Contains("dxgi.dll", StringComparison.Ordinal) && option.Remark.Contains("可能没有效果", StringComparison.Ordinal));
    });

    /// <summary>The window after the import, by what the player does with it. With the dll or not at all.</summary>
    [Theory]
    [InlineData("version.dll", true, true, true)]
    [InlineData("MyPlugin.dll", true, true, true)]
    [InlineData("plugins/x.asi", true, false, false)]
    [InlineData("version.dll", true, false, false)]
    [InlineData("version.dll", false, true, false)]
    public Task Nothing_is_enabled_before_the_answer(string dll, bool confirmed, bool trusts, bool isOn) => Headless.Run(async () =>
    {
        var (model, shell) = await OpenAsync();
        using var _ = model;
        (shell.Confirm, shell.Ticked) = (confirmed, trusts);
        await model.ImportPathsAsync([Zip("Needs Dll", "needs_P.pak", dll)]);
        Assert.Empty(shell.Errors);
        Assert.Single(shell.Questions);
        var mod = Assert.Single(model.State!.Mods);
        Assert.Equal((isOn, isOn), (mod.Enabled, mod.Mod.HasPlacedDlls));
        await model.ApplyCommand.ExecuteAsync(null);
        Assert.Equal(isOn, Directory.EnumerateFiles(_sandbox.GameRoot, "needs_P.pak", SearchOption.AllDirectories).Any());
        if (isOn) return;
        Assert.Contains("还没有启用", model.ResultText);
        // Enabling it asks again, and an answer counts for good.
        (shell.Confirm, shell.Ticked) = (true, true);
        Row(model, "Needs Dll").IsEnabled = true;
        await Headless.WaitFor(() => model.State!.Mods[0].Enabled, "enabled");
        Row(model, "Needs Dll").IsEnabled = false;
        await Headless.WaitFor(() => !model.State!.Mods[0].Enabled, "off");
        Row(model, "Needs Dll").IsEnabled = true;
        await Headless.WaitFor(() => model.State!.Mods[0].Enabled, "enabled again");
        Assert.Equal(2, shell.Questions.Count);
    });

    /// <summary>An update of a mod that is on brings such a dll, and the window is closed: the old half does not go on alone.</summary>
    [Fact]
    public Task An_update_that_brings_a_dll_switches_the_mod_off_without_an_answer() => Headless.Run(async () =>
    {
        var (model, shell) = await OpenAsync();
        using var _ = model;
        await model.ImportPathsAsync([Zip("Skin", "skin_P.pak")]);
        await model.ApplyCommand.ExecuteAsync(null);
        var id = Assert.Single(model.State!.Mods).Mod.Id;
        Assert.True(Row(model, "Skin").IsApplied);
        File.Delete(Path.Combine(_temp.FullName, "Skin.zip"));
        shell.Confirm = false;
        shell.Import = s => new(ImportChoices.Defaults(s.Analysis), id);
        await model.ImportPathsAsync([Zip("Skin", "skin_P.pak", "MyPlugin.dll")]);
        Assert.Empty(shell.Errors);
        Assert.Single(shell.Questions);
        Assert.True(Assert.Single(model.State!.Mods) is { Enabled: false, Mod: { WaitsForPlace: true } });
        Assert.Contains("还没有启用", model.ResultText);
    });

    [Fact]
    public Task What_came_with_the_games_program_is_asked_about_in_the_same_window() => Headless.Run(async () =>
    {
        var (model, shell) = await OpenAsync();
        using var _ = model;
        (shell.Way, shell.Ticked) = (0, true);
        await model.ImportPathsAsync([Zip("Whole", "Win64/ReadyOrNotSteam-Win64-Shipping.exe", "Win64/mod.dll", "whole_P.pak")]);
        Assert.Empty(shell.Errors);
        var question = Assert.Single(shell.Questions);
        Assert.True(question.Message.Contains("“Whole”带着游戏自己的程序", StringComparison.Ordinal) && question.Message.Contains("mod.dll", StringComparison.Ordinal));
        Assert.Equal(["装这些文件", "只装其余的"], question.Choices.Select(c => c.Text));
        Assert.Equal("我信任它的来源", question.Option);
        await model.ApplyCommand.ExecuteAsync(null);
        Assert.True(File.Exists(_sandbox.GameFile(Win64 + "mod.dll")));
        model.SelectOnly(Row(model, "Whole"));
        await Headless.Settle();
        Assert.Equal(("和游戏程序一起打包的文件", "装这些文件"), (model.Detail!.DllPlaceLabel, model.Detail.DllPlace!.Selected!.Title));

        // Settings alone run nothing, so nobody asks for trust.
        await model.ImportPathsAsync([Zip("Levels", "Win64/ReadyOrNotSteam-Win64-Shipping.exe", GameConfigPaths.Root + "/AILevelData.ini", "levels_P.pak")]);
        Assert.Equal(string.Empty, shell.Questions[1].Option);
        Assert.True(model.State!.Mods.Single(m => m.Mod.Name == "Levels") is { Enabled: true, Mod: { HasPlacedDlls: true, NeedsTrust: false } });
    });

    [Fact]
    public Task A_copy_of_the_original_is_offered_with_a_remark() => Headless.Run(async () =>
    {
        var (model, shell) = await OpenAsync();
        using var _ = model;
        await model.ImportPathsAsync([Zip("Skins", "skin_P.pak", "Backup/old_P.pak")]);
        Assert.Empty(shell.Errors);
        model.SelectOnly(Row(model, "Skins"));
        await Headless.Settle();
        var option = Assert.Single(Assert.Single(model.Detail!.Configs).Options);
        Assert.Equal((false, "看起来是原版备份，一般不用装。"), (option.IsPicked, option.Remark));
    });

    /// <summary>Whose voices they are is nothing to ask about while they are not wanted.</summary>
    [Fact]
    public Task Copies_of_voices_without_a_character_do_not_hold_up_the_import() => Headless.Run(async () =>
    {
        var (model, shell) = await OpenAsync();
        using var _ = model;
        await model.ImportPathsAsync([Zip("Voices", "skin_P.pak", "Backup/OldLine.ogg")]);
        Assert.Empty(shell.Errors);
        Assert.Equal("Voices", Assert.Single(model.State!.Mods).Mod.Name);
        var analysis = new RonMods.Analysis.PackageAnalyzer().Analyze(new PackageListing("Voices.zip", [new PackageEntry("skin_P.pak", 5), new PackageEntry("Backup/OldLine.ogg", 5)], []));
        var window = new RonMods.Dialogs.Import.ImportViewModel(analysis);
        Assert.True(window is { CanImport: true, InstallCount: 1 });
    });

    [Fact]
    public Task Several_mods_are_asked_about_in_one_window() => Headless.Run(async () =>
    {
        var (model, shell) = await OpenAsync();
        using var _ = model;
        shell.Confirm = false;
        await model.ImportPathsAsync([Zip("One", "one_P.pak", "version.dll"), Zip("Three", "three_P.pak", "MyPlugin.dll"), Zip("Two", "two_P.pak", Win64 + "dxgi.dll"), Zip("Map", "Game.uproject", "ReadyOrNot/Config/DefaultGame.ini"), Zip("Good", "good_P.pak")]);
        var question = Assert.Single(shell.Questions);
        foreach (var part in new[] { "“One”、“Three”里的 version.dll", "MyPlugin.dll", "“Two”", "dxgi.dll", "“Map”是做地图用的工程文件" }) Assert.Contains(part, question.Message);
        Assert.DoesNotContain("“Good”", question.Message);
        // Each can be ticked by itself, none is at first.
        Assert.Equal([("“One”：放到游戏程序旁边（Win64）", "version.dll"), ("“Three”：放到游戏程序旁边（Win64）", "MyPlugin.dll")], question.Items.Select(i => (i.Text, i.Note)));
        Assert.Equal(["Good"], Enabled());
        // The whole selection at once: again one window. Without the tick for trust only the mod that would run code stays off.
        (shell.Confirm, shell.Picks, shell.Ticked) = (true, t => t.Contains("One", StringComparison.Ordinal), false);
        await EnableAll();
        Assert.Equal(2, shell.Questions.Count);
        Assert.Equal(["Good", "Map", "Two"], Enabled());
        Assert.True(model.ResultText!.Contains("没有选放哪里，所以没有启用“Three”", StringComparison.Ordinal) && model.ResultText.Contains("没有勾选信任，所以没有启用“One”", StringComparison.Ordinal), model.ResultText);
        shell.Ticked = true;
        await EnableAll();
        Assert.Equal(["Good", "Map", "One", "Two"], Enabled());
        Assert.True(model.State!.Mods.Single(m => m.Mod.Name == "Three").Mod.WaitsForPlace);

        List<string> Enabled() => [.. model.State!.Mods.Where(m => m.Enabled).Select(m => m.Mod.Name).Order(StringComparer.Ordinal)];
        Task EnableAll()
        {
            foreach (var row in model.Rows) model.Selection.Select(model.Rows.IndexOf(row));
            return model.EnableSelectedCommand.ExecuteAsync(null);
        }
    });

    [Fact]
    public Task Settings_of_the_game_are_named_and_can_go_with_the_mod() => Headless.Run(async () =>
    {
        var (model, shell) = await OpenAsync();
        using var _ = model;
        const string levels = GameConfigPaths.Root + "/AILevelData.ini";
        FileTools.Write(_sandbox.GameFile(levels), Encoding.UTF8.GetBytes("the game's own"));
        await model.ImportPathsAsync([Zip("Levels", levels, GameConfigPaths.Root + "/Difficulties/Mine.ini")]);
        await model.ApplyCommand.ExecuteAsync(null);
        Assert.Empty(shell.Errors);
        var row = Row(model, "Levels");
        Assert.True(row.IsApplied);
        model.SelectOnly(row);
        await Headless.Settle();
        Assert.Contains(model.Detail!.Files, f => f.Destination.Contains(@"ReadyOrNot\Config", StringComparison.Ordinal) && f.Destination.Contains("会先备份", StringComparison.Ordinal));

        FileTools.OverwriteInPlace(_sandbox.GameFile(levels), Encoding.UTF8.GetBytes("mine"), DateTime.UtcNow);
        shell.Confirms.Clear();
        await model.RemoveSelectedCommand.ExecuteAsync(null);
        Assert.Contains(Path.GetFileName(levels), Assert.Single(shell.Confirms));
        Assert.Equal("the game's own", File.ReadAllText(_sandbox.GameFile(levels)));
        Assert.Empty(model.State!.StoredPlayerFiles);
    });

    [Fact]
    public Task One_by_one_a_pak_that_is_never_installed_comes_in_too() => Headless.Run(async () =>
    {
        var (model, shell) = await OpenAsync();
        using var _ = model;
        shell.Choice = true;
        var windows = new List<string>();
        shell.Import = s => { windows.Add(s.Analysis.SuggestedName); return new(ImportChoices.Defaults(s.Analysis), null); };
        await model.ImportPathsAsync([Loose("pakchunk99-Mods_One_P.pak"), Loose("pakchunk0-WindowsNoEditor.pak")]);
        Assert.Empty(shell.Errors);
        Assert.Equal(2, model.Rows.Count);
        // Only the one there is something to say about gets a window.
        Assert.Single(windows);
    });

    [Fact]
    public Task From_Vortex_everything_is_copied_too() => Headless.Run(async () =>
    {
        var staging = Path.Combine(_temp.FullName, "vortex", "readyornot", "mods");
        foreach (var (path, data) in new[] { ("Good/" + Mods + "good_P.pak", Pak("good_P.pak")), ("Needs Dll/" + Mods + "needs_P.pak", Pak("needs_P.pak")), ("Needs Dll/" + Win64 + "dxgi.dll", [1, 2, 3]), ("Papers/" + Win64 + "notes.txt", Encoding.UTF8.GetBytes("Read this before you play, please.")) })
        {
            FileTools.Write(Path.Combine(staging, path), data);
            var archive = Path.Combine(_temp.FullName, "vortex", "downloads", "readyornot", path.Split('/')[0] + ".zip");
            Directory.CreateDirectory(Path.GetDirectoryName(archive)!);
            using var zip = ZipFile.Open(archive, ZipArchiveMode.Update);
            using var stream = zip.CreateEntry(path[(path.IndexOf('/') + 1)..]).Open();
            stream.Write(data);
        }
        var vortex = new VortexDeployer("hardlink_activator", staging, [new VortexTarget("", _sandbox.GameRoot, ("Good", ""), ("Needs Dll", ""), ("Papers", ""))]);
        vortex.Deploy();
        var (model, shell) = await OpenAsync();
        using var _ = model;
        await model.MigrateVortexCommand.ExecuteAsync(null);
        Assert.Empty(shell.Errors);
        Assert.Equal(["Good", "Needs Dll", "Papers"], model.State!.Mods.Select(m => m.Mod.Name).Order(StringComparer.Ordinal));

        vortex.Purge();
        await model.RefreshCommand.ExecuteAsync(null);
        // One after the other: the question about one of them is a window over all the others.
        foreach (var name in new[] { "Good", "Needs Dll", "Papers" })
        {
            Row(model, name).IsEnabled = true;
            await Headless.WaitFor(() => model.State.Mods.Single(m => m.Mod.Name == name).Enabled, name);
        }
        await model.ApplyCommand.ExecuteAsync(null);
        Assert.Empty(shell.Errors);
        Assert.Equal((true, true, RowStatus.Skipped), (Row(model, "Good").IsApplied, Row(model, "Needs Dll").IsApplied, Row(model, "Papers").Status));
        // Only that one had something to say before it was enabled.
        Assert.Contains("dxgi.dll", Assert.Single(shell.Questions).Message);
        Assert.False(File.Exists(_sandbox.GameFile(Win64 + "dxgi.dll")));
    });

    [Fact]
    public Task Cancelling_the_question_after_an_update_keeps_settings_of_a_project_out() => Headless.Run(async () =>
    {
        var (model, shell) = await OpenAsync();
        using var _ = model;
        await model.ImportPathsAsync([Zip("Map", "map_P.pak")]);
        await model.ApplyCommand.ExecuteAsync(null);
        var id = Assert.Single(model.State!.Mods).Mod.Id;
        File.Delete(Path.Combine(_temp.FullName, "Map.zip"));
        shell.Confirm = false;
        shell.Import = s => new(ImportChoices.Defaults(s.Analysis), id);
        await model.ImportPathsAsync([Zip("Map", "map_P.pak", "Map/ReadyOrNot.uproject", "Map/ReadyOrNot/Config/DefaultGame.ini")]);
        Assert.Single(shell.Questions);
        shell.Confirm = true;
        await model.ApplyCommand.ExecuteAsync(null);
        Assert.False(File.Exists(_sandbox.GameFile("ReadyOrNot/Config/DefaultGame.ini")));
        Assert.True(Assert.Single(model.State!.Mods) is { Enabled: false, Mod.AsksFirst: true });
        Row(model, "Map").IsEnabled = true;
        await Headless.WaitFor(() => model.State!.Mods[0].Enabled, "enabled");
        Assert.Equal(2, shell.Questions.Count);
    });

    [Fact]
    public Task What_a_new_mod_covers_is_said_also_when_it_was_enabled_after_the_question() => Headless.Run(async () =>
    {
        var (model, shell) = await OpenAsync();
        using var _ = model;
        await model.ImportPathsAsync([Zip("Old", "FMOD/Desktop/SFX_A.bank")]);
        shell.Ticked = true;
        await model.ImportPathsAsync([Zip("New", "FMOD/Desktop/SFX_A.bank", "Loader/version.dll")]);
        Assert.Single(shell.Questions);
        Assert.Contains("盖过了“Old”", model.ResultText);
        // One that stays off covers nobody.
        shell.Confirm = false;
        await model.ImportPathsAsync([Zip("Off", "FMOD/Desktop/SFX_A.bank", "Loader/MyPlugin.dll")]);
        Assert.DoesNotContain("盖过了", model.ResultText);
    });

    [Fact]
    public Task All_files_that_two_mods_share_are_shown() => Headless.Run(async () =>
    {
        var (model, _) = await OpenAsync();
        using var __ = model;
        await model.ImportPathsAsync([Zip("Low", "FMOD/Desktop/SFX_A.bank", "FMOD/Desktop/SFX_B.bank"), Zip("High", "FMOD/Desktop/SFX_A.bank", "FMOD/Desktop/SFX_B.bank", "FMOD/Desktop/SFX_C.bank"), Zip("Third", "FMOD/Desktop/SFX_C.bank")]);
        model.SelectOnly(Row(model, "Low"));
        await Headless.Settle();
        var one = Assert.Single(model.Detail!.Conflicts);
        Assert.Equal(["SFX_A.bank", "SFX_B.bank"], one.Items.Select(i => i[(i.LastIndexOf('/') + 1)..]));
        foreach (var part in new[] { "SFX_A.bank", "SFX_B.bank", "High" }) Assert.Contains(part, one.Sentence);
        model.SelectOnly(Row(model, "High"));
        await Headless.Settle();
        Assert.Equal(2, model.Detail!.Conflicts.Count);
    });

    /// <summary>Two versions of a dll: the version stands in the details like any other, and the place is asked about when the mod is switched on.</summary>
    [Fact]
    public Task A_version_of_a_dll_is_picked_in_the_details() => Headless.Run(async () =>
    {
        var (model, shell) = await OpenAsync();
        using var _ = model;
        shell.Confirm = false;
        await model.ImportPathsAsync([Zip("Loader", "loader_P.pak", "v1/version.dll", "v2/version.dll")]);
        Assert.Empty(shell.Errors);
        model.SelectOnly(Row(model, "Loader"));
        await Headless.Settle();
        var choice = Assert.Single(model.Detail!.Configs);
        Assert.Equal(["v1", "v2"], choice.Options.Select(o => o.Title));
        Assert.True(model.Detail.HasDllPlace);
        choice.Selected = choice.Options[1];
        await Headless.WaitFor(() => model.State!.Mods[0].Mod.Choices[0].Options[1].Picked, "the other version");
        (shell.Confirm, shell.Ticked) = (true, true);
        Row(model, "Loader").IsEnabled = true;
        await Headless.WaitFor(() => model.State!.Mods[0].Enabled, "enabled");
        await model.ApplyCommand.ExecuteAsync(null);
        Assert.Empty(shell.Errors);
        Assert.Equal("content of v2/version.dll", File.ReadAllText(_sandbox.GameFile(Win64 + "version.dll")));
    });
}
