using RonMods.Contracts;

namespace RonMods.Analysis.Tests;

public class SafePathTests
{
    [Theory]
    [InlineData("../x.pak")]
    [InlineData("a/../../x.pak")]
    [InlineData("/abs/x.pak")]
    [InlineData("C:\\x.pak")]
    [InlineData("a/nul.txt")]
    [InlineData("a/b.")]
    [InlineData("")]
    public void Rejects(string path) => Assert.False(SafePath.TryNormalize(path, out _, out _));

    [Fact]
    public void Targets_ignore_case_and_separator() =>
        Assert.Equal(InstallTarget.Create(TargetRoot.Game, "A\\b/C.pak"), InstallTarget.Create(TargetRoot.Game, "a/B/c.PAK"));
}

public class Ue4ssPathsTests
{
    private const string Win64 = "ReadyOrNot/Binaries/Win64/";

    private static InstallTarget T(string path) => InstallTarget.Create(TargetRoot.Game, path);
    private static InstallTarget W(string path) => T(Win64 + path);

    private static ModPackage Mod(params ModFile[] files) =>
        new(Guid.NewGuid(), "M", "M", null, new ModSource(null, null, null, null, null), DateTimeOffset.UnixEpoch, files, null);

    [Theory]
    [InlineData("ue4ss/Mods/Foo/Scripts/main.lua", "Mods/Foo/Scripts/main.lua")]
    [InlineData("UE4SS/mods/Foo Bar/enabled.txt", "Mods/Foo Bar/enabled.txt")]
    [InlineData("ue4ss/Mods/shared/mylib/a.lua", "Mods/shared/mylib/a.lua")]
    public void Script_targets_move_between_the_layouts(string inNew, string inOld)
    {
        Assert.Equal(W(inOld).RelativePath, Ue4ssPaths.ToLayout(W(inNew), Ue4ssLayout.Old).RelativePath);
        Assert.Equal(W(inNew), Ue4ssPaths.ToLayout(W(inOld), Ue4ssLayout.New));
        Assert.Equal(W(inOld), Ue4ssPaths.ToLayout(W(inOld), Ue4ssLayout.Old));
    }

    [Fact]
    public void Targets_outside_Mods_never_move()
    {
        foreach (var target in new[] { T("ReadyOrNot/Content/Paks/LogicMods/RPG7.pak"), W("dwmapi.dll"), W("ue4ss/UE4SS.dll"), T("ReadyOrNot/Content/Paks/~mods/Mods/a.pak") })
            Assert.Same(target, Ue4ssPaths.ToLayout(target, Ue4ssLayout.Old));
    }

    [Theory]
    [InlineData("ue4ss/Mods/Foo/Scripts/main.lua", "Foo", "Scripts/main.lua")]
    [InlineData("Mods/Foo/enabled.txt", "Foo", "enabled.txt")]
    [InlineData("ue4ss/Mods/BPModLoaderMod/enabled.txt", "BPModLoaderMod", "enabled.txt")]
    [InlineData("ue4ss/Mods/mods.txt", null, null)]
    [InlineData("ue4ss/Mods/Shared/x.lua", null, null)]
    [InlineData("ue4ss/ModsOther/Foo/x.lua", null, null)]
    [InlineData("ue4ss/UE4SS.dll", null, null)]
    public void Finds_the_script_folder(string path, string? folder, string? inside)
    {
        Assert.Equal(folder, Ue4ssPaths.ModFolder(W(path)));
        Assert.Equal(inside, Ue4ssPaths.PathInModFolder(W(path)));
    }

    [Theory]
    [InlineData(FileKind.Ue4ssMod, "ue4ss/Mods/Foo/a.exe", true)]
    [InlineData(FileKind.Ue4ssMod, "Mods/Foo/a.lua", true)]
    [InlineData(FileKind.Ue4ssMod, "ue4ss/Mods/shared/mylib/a.lua", true)]
    [InlineData(FileKind.Ue4ssMod, "ue4ss/Mods/shared/UEHelpers/UEHelpers.lua", false)]
    [InlineData(FileKind.Ue4ssMod, "ue4ss/Mods/keybinds/Scripts/main.lua", false)]
    [InlineData(FileKind.Ue4ssMod, "ue4ss/Mods/mods.txt", false)]
    [InlineData(FileKind.Ue4ssMod, "ue4ss/UE4SS.dll", false)]
    [InlineData(FileKind.Ue4ssMod, "version.dll", false)]
    [InlineData(FileKind.Ue4ssCore, "dwmapi.dll", true)]
    [InlineData(FileKind.Ue4ssCore, "UE4SS.dll", true)]
    [InlineData(FileKind.Ue4ssCore, "ue4ss/UE4SS_SDK_Backends/UE4SS.json", true)]
    [InlineData(FileKind.Ue4ssCore, "ue4ss/Mods/mods.txt", true)]
    [InlineData(FileKind.Ue4ssCore, "Mods/shared/UEHelpers/UEHelpers.lua", true)]
    [InlineData(FileKind.Ue4ssCore, "ue4ss/Mods/Foo/a.lua", false)]
    [InlineData(FileKind.Ue4ssCore, "ReadyOrNotSteam-Win64-Shipping.exe", false)]
    [InlineData(FileKind.Ue4ssCore, "version.dll", false)]
    [InlineData(FileKind.Config, "ue4ss/UE4SS-settings.ini", false)]
    public void Says_where_a_kind_may_go(FileKind kind, string path, bool allowed) => Assert.Equal(allowed, Ue4ssPaths.Fits(kind, W(path)));

    [Theory]
    [InlineData("ue4ss/Mods/BPMODL~1/Scripts/main.lua", false)]
    [InlineData("Mods/SHARED~1/x.lua", false)]
    [InlineData("ue4ss/Mods/shared/UEHELP~1/UEHelpers.lua", false)]
    [InlineData("ue4ss/Mods/Keybinds.x/Scripts/main.lua", false)]
    [InlineData("ue4ss/Mods/BetterMod~2/Scripts/main.lua", true)]
    [InlineData("ue4ss/Mods/Foo 1.2/Scripts/main.lua", true)]
    [InlineData("ue4ss/Mods/Foo/Keybinds.x", true)]
    public void Disguised_names_of_bundled_folders_are_refused(string path, bool allowed) => Assert.Equal(allowed, Ue4ssPaths.Fits(FileKind.Ue4ssMod, W(path)));

    [Fact]
    public void LogicMods_only_take_paks_and_nothing_goes_to_the_save_folder()
    {
        Assert.True(Ue4ssPaths.Fits(FileKind.LogicModPak, T("ReadyOrNot/Content/Paks/LogicMods/RPG7.pak")));
        Assert.False(Ue4ssPaths.Fits(FileKind.LogicModPak, T("ReadyOrNot/Content/Paks/LogicMods/a.dll")));
        Assert.False(Ue4ssPaths.Fits(FileKind.LogicModPak, T("ReadyOrNot/Content/Paks/pakchunk0-Windows.pak")));
        Assert.False(Ue4ssPaths.Fits(FileKind.Ue4ssMod, InstallTarget.Create(TargetRoot.LocalAppData, Win64 + "ue4ss/Mods/Foo/a.lua")));
    }

    [Theory]
    [InlineData("ue4ss/Mods/Foo/Scripts/config.lua", true)]
    [InlineData("Mods/Foo/Scripts/rpg7_config.lua", true)]
    [InlineData("ue4ss/Mods/Foo/settings.txt", true)]
    [InlineData("ue4ss/Mods/Foo/Foo.ini", true)]
    [InlineData("ue4ss/UE4SS-settings.ini", true)]
    [InlineData("UE4SS-settings.ini", true)]
    [InlineData("ue4ss/Mods/Foo/Scripts/main.lua", false)]
    [InlineData("ue4ss/Mods/Foo/enabled.txt", false)]
    [InlineData("ue4ss/Mods/Foo/README_x.txt", false)]
    [InlineData("ue4ss/Mods/Foo/dlls/main.dll", false)]
    [InlineData("ue4ss/Mods/mods.txt", false)]
    [InlineData("ue4ss/Mods/BPModLoaderMod/load_order.txt", false)]
    public void Knows_settings_files(string path, bool editable) => Assert.Equal(editable, Ue4ssPaths.IsPlayerEditable(W(path)));

    [Fact]
    public void Reads_mods_txt_like_UE4SS()
    {
        const string text = "\uFEFFFirst : 1\r\nOff : 0\r\n; Comment : 1\nMy Mod : 1\nTail : 1 ; note\n\nTwice : 1\nTwice : 0\nNoValue\n";
        Assert.Equal(["First", "MyMod", "Twice"], Ue4ssPaths.EnabledInModsTxt(text).Order());
    }

    [Fact]
    public void Our_mods_txt_starts_the_blueprint_loader_and_names_only_folders_that_exist()
    {
        var text = Ue4ssPaths.StandardModsTxt(["bpmodloadermod", "Keybinds", "ActorDumperMod", "shared", "SomebodysMod"]);
        Assert.Equal("ActorDumperMod : 0\r\nBPModLoaderMod : 1\r\nKeybinds : 1\r\n", text);
        Assert.Contains("BPModLoaderMod", Ue4ssPaths.EnabledInModsTxt(text));
    }

    [Fact]
    public void A_mixed_mod_describes_its_parts()
    {
        var mod = Mod(
            new ModFile("ReadyOrNot/Binaries/Win64/Mods/Gun/Scripts/main.lua", FileKind.Ue4ssMod, W("ue4ss/Mods/Gun/Scripts/main.lua"), 1, true),
            new ModFile("ReadyOrNot/Binaries/Win64/Mods/Gun/Scripts/config.lua", FileKind.Ue4ssMod, W("ue4ss/Mods/Gun/Scripts/config.lua"), 1, true),
            new ModFile("ReadyOrNot/Binaries/Win64/Mods/Gun/dlls/main.dll", FileKind.Ue4ssMod, W("ue4ss/Mods/Gun/dlls/main.dll"), 1, true),
            new ModFile("ReadyOrNot/Binaries/Win64/UE4SS.dll", FileKind.Ue4ssCore, null, 16_263_680, false),
            new ModFile("a.pak", FileKind.Pak, T("ReadyOrNot/Content/Paks/~mods/a.pak"), 1, true),
            new ModFile("LogicMods/Gun.pak", FileKind.LogicModPak, T("ReadyOrNot/Content/Paks/LogicMods/Gun.pak"), 1, true));

        var info = mod.Ue4ss!;
        Assert.Equal(["Gun"], info.Folders);
        Assert.Equal((Ue4ssLayout.Old, "3.0.1", true, true, false), (info.MadeForLayout, info.BundledVersion, info.HasNativeDll, info.NeedsBpModLoader, info.NeedsReimport));
        Assert.Equal(["Gun/Scripts/config.lua"], info.PlayerFiles);
        Assert.True(mod.HasCode);
        Assert.Equal(5, mod.InstallFiles.Count());
        Assert.Equal([ModPart.Script, ModPart.Script, ModPart.Script, ModPart.Loader, ModPart.Pak, ModPart.LogicMod], mod.Files.Select(f => f.Part));
    }

    [Fact]
    public void A_mod_without_its_scripts_in_the_library_must_be_imported_again_but_one_the_player_left_out_is_fine()
    {
        var pak = new ModFile("a.pak", FileKind.Pak, T("ReadyOrNot/Content/Paks/~mods/a.pak"), 1, true);
        Assert.Null(Mod(pak).Ue4ss);
        Assert.True(Mod(pak, new ModFile("Gun/Scripts/main.lua", FileKind.Ue4ssMod, null, 1, false)).Ue4ss!.NeedsReimport);
        Assert.Null(Mod(pak, new ModFile("optional/Gun/Scripts/main.lua", FileKind.Ue4ssMod, W("ue4ss/Mods/Gun/Scripts/main.lua"), 1, false)).Ue4ss);
    }

    [Fact]
    public void Scripts_can_go_into_the_game_and_injectors_and_saves_cannot()
    {
        Assert.True(FileKind.Ue4ssMod.CanDeploy());
        Assert.False(FileKind.Injector.CanDeploy());
        Assert.False(FileKind.PlayerSave.CanDeploy());
    }
}
