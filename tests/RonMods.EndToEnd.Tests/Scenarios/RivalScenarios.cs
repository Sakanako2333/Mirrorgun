using System.Text;

namespace RonMods.EndToEnd.Tests;

/// <summary>Two mods with something of the same name: side by side when both work like that, otherwise only the one with the higher priority.</summary>
public sealed class RivalScenarios
{
    private const string Win64 = GameFolders.Binaries + "/";
    private static readonly string Mods = Ue4ssPaths.ModsRoot(Ue4ssLayout.New) + "/";

    private static ArchiveEntry File_(string path, string content) => new(path, Encoding.UTF8.GetBytes(content), null, Place.GameFile);
    private static ArchiveEntry Pak(string name) => new(name, new ModArchiveCatalog.Builder(name, 11).Pak(name, "../../../ReadyOrNot/Content/", [$"ReadyOrNot/Content/{name}/A.uasset"]).Data, null, Place.GameFile);
    private static ModArchive Archive(string name, int id, params ArchiveEntry[] entries) => new(name, $"{name}-{id}-1-0-1797480690.zip", "", entries);

    private static async Task<ModPackage> DropAsync(World world, ModArchive archive, Func<ImportChoices, PackageAnalysis, ImportChoices>? choose = null)
    {
        var path = Path.Combine(world.Sandbox.Root, "MoreDownloads", archive.FileName);
        FileTools.Write(path, archive.ToZip());
        await using var session = await World.Within(world.Manager.BeginImportAsync([path], World.Ct), "BeginImportAsync");
        var choices = ImportChoices.Defaults(session.Analysis) with { TrustGameDll = true };
        return await World.Within(world.Manager.CommitImportAsync(session, choose?.Invoke(choices, session.Analysis) ?? choices, null, null, World.Ct), "CommitImportAsync");
    }

    private static Task ApplyAsync(World world) => World.Within(world.Manager.ApplyAsync(null, World.Ct), "ApplyAsync");
    private static string? Read(World world, string path) => File.Exists(world.Sandbox.GameFile(path)) ? File.ReadAllText(world.Sandbox.GameFile(path)) : null;
    private static bool HasPak(World world, string name) => Directory.EnumerateFiles(world.Sandbox.GameRoot, name, SearchOption.AllDirectories).Any();

    /// <summary>What both have, by kind; the real names are from mods on Nexus that share a script folder.</summary>
    public static TheoryData<string, string> Shared => new()
    {
        { "ue4ss/Mods/PW_CasioLCD/Scripts/main.lua", "脚本文件夹 PW_CasioLCD" }, // 7436 and 9746
        { "ue4ss/Mods/DoorWedgeDecay/Scripts/main.lua", "脚本文件夹 DoorWedgeDecay" }, // 8581 and 9764
        { "ue4ss/Mods/shared/AsteriaLib/lib.lua", "lib.lua" },
        { "LogicMods/Common.pak", "Common.pak" },
        { GameConfigPaths.Root + "/Difficulties/HardDifficulty.ini", "HardDifficulty.ini" },
        { Win64 + "version.dll", "version.dll" },
        { Win64 + "plugins/config.ini", "config.ini" },
    };

    private static ArchiveEntry[] With(string path, string content, string own) =>
        [path.EndsWith(".pak", StringComparison.Ordinal) ? Pak(path) with { Data = [.. Pak(path).Data, .. Encoding.UTF8.GetBytes(content)] } : File_(path, content), Pak(own + "_P.pak"), File_($"{(path.StartsWith("ue4ss", StringComparison.Ordinal) ? "ue4ss/Mods/" : Win64)}{own}{(path.StartsWith("ue4ss", StringComparison.Ordinal) ? "/Scripts/main.lua" : ".dll")}", own)];

    [Theory(DisplayName = "坏了的话：不能一起用的两个 mod 都装了一半，没说和谁冲突，或者换优先级、停用赢家后低的那个不会自己装上")]
    [MemberData(nameof(Shared))]
    public async Task Only_one_of_two_that_cannot_share_is_installed(string path, string named)
    {
        await using var world = await World.CreateAsync();
        await world.ImportAsync(ScriptArchives.Small(Ue4ssLayout.New));
        var low = await DropAsync(world, Archive("Low", 7436, With(path, "of low", "OnlyLow")));
        var high = await DropAsync(world, Archive("High", 9746, With(path, "of high, longer", "OnlyHigh")));
        var other = await DropAsync(world, Archive("Other", 5, Pak("other_P.pak")));
        await world.EnableAsync(low, high, other);
        async Task Check(ModPackage winner, ModPackage loser)
        {
            await world.OrderLastAsync(loser, winner);
            await ApplyAsync(world);
            Assert.True(world.Row(winner) is { Applied: true, Blocked: null } && world.Row(other).Applied);
            Assert.True(HasPak(world, $"Only{winner.Name}_P.pak") && !HasPak(world, $"Only{loser.Name}_P.pak"));
            var block = world.Row(loser).Blocked!;
            Assert.Equal(BlockReason.Conflict, block.Reason);
            foreach (var part in new[] { $"“{winner.Name}”", named, "优先级" }) Assert.Contains(part, block.Message);
            var conflict = Assert.Single(world.State.Conflicts.Conflicts);
            Assert.Equal((ConflictKind.NotTogether, loser.Id, winner.Id), (conflict.Kind, conflict.Participants[0].ModId, conflict.Participants[^1].ModId));
            Assert.Equal([loser.Name], world.Row(winner).Overrides);
            Assert.False(world.State.Preview.NeedsApply);
        }
        await Check(high, low);
        await Check(low, high);
        await Check(high, low);
        await world.RestartAppAsync();
        Assert.False(world.State.Preview.NeedsApply);
        await world.DisableAsync(high);
        await ApplyAsync(world);
        Assert.True(world.Row(low) is { Applied: true, Blocked: null } && HasPak(world, "OnlyLow_P.pak"));
        await world.DisableAsync(low, other);
        await ApplyAsync(world);
        world.AssertPristine("after all were switched off");
    }

    [Theory(DisplayName = "坏了的话：内容完全一样的同名文件也让其中一个 mod 装不上")]
    [MemberData(nameof(Shared))]
    public async Task With_the_same_content_both_are_installed(string path, string named)
    {
        await using var world = await World.CreateAsync();
        await world.ImportAsync(ScriptArchives.Small(Ue4ssLayout.New));
        var isFolder = named.StartsWith("脚本文件夹", StringComparison.Ordinal);
        // A text about the mod and what stands in enabled.txt make no difference to a script.
        ArchiveEntry[] Beside(string text) => isFolder ? [File_(path.Replace("Scripts/main.lua", "README.txt"), text), File_(path.Replace("Scripts/main.lua", "enabled.txt"), text[..1])] : [];
        var low = await DropAsync(world, Archive("Low", 7436, [.. With(path, "the same", "OnlyLow"), .. Beside("low")]));
        var high = await DropAsync(world, Archive("High", 9746, [.. With(path, "the same", "OnlyHigh"), .. Beside("high")]));
        await world.EnableAsync(low, high);
        await world.OrderLastAsync(low, high);
        await ApplyAsync(world);
        Assert.All(new[] { low, high }, m => Assert.True(world.Row(m) is { Applied: true, Blocked: null }, world.Row(m).Blocked?.Message));
        Assert.True(HasPak(world, "OnlyLow_P.pak") && HasPak(world, "OnlyHigh_P.pak"));
        Assert.DoesNotContain(world.State.Conflicts.Conflicts, c => c.Kind == ConflictKind.NotTogether);
        await world.DisableAsync(high);
        await ApplyAsync(world);
        Assert.True(world.Row(low).Applied);
        Assert.False(world.State.Preview.NeedsApply);
    }

    [Fact(DisplayName = "坏了的话：没有选中的版本、没有勾上的部分也参与冲突，害得 mod 装不上")]
    public async Task Only_what_is_picked_counts()
    {
        await using var world = await World.CreateAsync();
        await world.ImportAsync(ScriptArchives.Small(Ue4ssLayout.New));
        var other = await DropAsync(world, Archive("Other", 1, File_("ue4ss/Mods/Camera/Scripts/main.lua", "other camera")));
        var mod = await DropAsync(world, Archive("Parts", 2, Pak("main_P.pak"), File_("Optional/ue4ss/Mods/Camera/Scripts/main.lua", "camera of parts")));
        await world.EnableAsync(other, mod);
        await world.OrderLastAsync(other, mod);
        await ApplyAsync(world);
        Assert.True(world.Row(other).Applied && world.Row(mod).Applied);
        Assert.Empty(world.State.Conflicts.Conflicts);
        var choice = Assert.Single(world.Row(mod).Mod.Choices);
        await World.Within(world.Manager.ChooseConfigAsync(mod.Id, choice.Id, [choice.Options[0].Id]), "ChooseConfigAsync");
        await ApplyAsync(world);
        Assert.Equal((BlockReason.Conflict, "camera of parts"), (world.Row(other).Blocked?.Reason, Read(world, Mods + "Camera/Scripts/main.lua")));
        await World.Within(world.Manager.ChooseConfigAsync(mod.Id, choice.Id, []), "ChooseConfigAsync");
        await ApplyAsync(world);
        Assert.Equal((null, "other camera"), (world.Row(other).Blocked?.Reason, Read(world, Mods + "Camera/Scripts/main.lua")));
    }

    [Theory(DisplayName = "坏了的话：脚本 mod 的补丁和原来的 mod 不能一起装，或者用谁的文件没有按顺序来")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_patch_and_its_mod_share_a_script_folder(bool patchLast)
    {
        await using var world = await World.CreateAsync(scenario: "script-patch-" + patchLast);
        await world.ImportAsync(ScriptArchives.Small(Ue4ssLayout.New));
        var mod = await DropAsync(world, Archive("Camera", 1, File_("ue4ss/Mods/Camera/Scripts/main.lua", "main"), File_("ue4ss/Mods/Camera/Scripts/data.lua", "old data")));
        var patch = await DropAsync(world, Archive("Data", 2, File_("ue4ss/Mods/Camera/Scripts/data.lua", "new data, longer")), (c, _) => c with { AsPatch = true, PatchOf = mod.Id });
        await world.EnableAsync(mod, patch);
        await world.OrderLastAsync(patchLast ? [mod, patch] : [patch, mod]);
        await ApplyAsync(world);
        Assert.True(world.Row(mod).Applied && world.Row(patch).Applied);
        Assert.Equal(("main", patchLast ? "new data, longer" : "old data"), (Read(world, Mods + "Camera/Scripts/main.lua"), Read(world, Mods + "Camera/Scripts/data.lua")));
        Assert.Equal(patchLast ? ConflictKind.Patch : ConflictKind.SameTarget, Assert.Single(world.State.Conflicts.Conflicts).Kind);
        Assert.Equal(patchLast ? [] : [mod.Name], world.Row(patch).CoveredByPatched);
        Assert.Empty(world.Row(mod).OverriddenBy);
        Assert.False(world.State.Preview.NeedsApply);
        await world.DisableAsync(patch);
        await ApplyAsync(world);
        Assert.Equal("old data", Read(world, Mods + "Camera/Scripts/data.lua"));
    }

    [Fact(DisplayName = "坏了的话：库里少了一个用不上的 dll，就说两个 mod 内容不同，把低的那个整个取出来")]
    public async Task A_missing_dll_that_the_winner_has_too_keeps_nobody_out()
    {
        await using var world = await World.CreateAsync();
        var low = await DropAsync(world, Archive("Low", 1, File_(Win64 + "version.dll", "same"), Pak("low_P.pak")));
        var high = await DropAsync(world, Archive("High", 2, File_(Win64 + "version.dll", "same"), Pak("high_P.pak")));
        await world.EnableAsync(low, high);
        await world.OrderLastAsync(low, high);
        File.Delete(Path.Combine(world.Sandbox.LibraryRoot, "mods", low.FolderName, Win64 + "version.dll"));
        await world.Manager.RefreshAsync(World.Ct);
        await ApplyAsync(world);
        Assert.True(world.Row(low) is { Applied: true, Blocked: null } && HasPak(world, "low_P.pak"));
        Assert.Contains(world.State.Notices, n => n.Contains("“Low”", StringComparison.Ordinal) && n.Contains("现在用不上", StringComparison.Ordinal));
        // Now it is needed.
        await world.DisableAsync(high);
        Assert.True(world.Row(low).Blocked?.FileGone);
    }

    [Fact(DisplayName = "坏了的话：文件被占用一下，解除后还说两个 mod 冲突，应用时把好的 mod 取出来")]
    public async Task What_could_not_be_compared_once_is_compared_again()
    {
        await using var world = await World.CreateAsync();
        var low = await DropAsync(world, Archive("Low", 1, File_(Win64 + "version.dll", "same"), Pak("low_P.pak")));
        var high = await DropAsync(world, Archive("High", 2, File_(Win64 + "version.dll", "same"), Pak("high_P.pak")));
        await world.EnableAsync(low, high);
        await world.OrderLastAsync(low, high);
        await ApplyAsync(world);
        await world.CloseAppAsync();
        using (new FileStream(Path.Combine(world.Sandbox.LibraryRoot, "mods", low.FolderName, Win64 + "version.dll"), FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            await world.OpenAppAsync();
            Assert.Null(world.Row(low).Blocked);
            Assert.Contains("占用", (await Assert.ThrowsAsync<ManagerException>(() => ApplyAsync(world))).Message);
        }
        await world.Manager.RefreshAsync(World.Ct);
        await ApplyAsync(world);
        Assert.True(world.Row(low) is { Applied: true, Blocked: null } && HasPak(world, "low_P.pak"));
        // Really another one: that is still found.
        File.WriteAllText(Path.Combine(world.Sandbox.LibraryRoot, "mods", low.FolderName, Win64 + "version.dll"), "diff");
        await world.Manager.RefreshAsync(World.Ct);
        Assert.Equal(BlockReason.Conflict, world.Row(low).Blocked?.Reason);
    }

    [Theory(DisplayName = "坏了的话：Mods/shared 里只有说明不同，就把一个 mod 整个取出来")]
    [InlineData("README.txt", true)]
    [InlineData("LICENSE", true)]
    [InlineData("settings.lua", false)]
    public async Task A_text_in_the_shared_folder_is_no_conflict(string name, bool bothWork)
    {
        await using var world = await World.CreateAsync(scenario: "shared-" + name);
        await world.ImportAsync(ScriptArchives.Small(Ue4ssLayout.New));
        ModArchive Mod(string mod, int id) => Archive(mod, id, File_($"ue4ss/Mods/{mod}/Scripts/main.lua", mod), File_("ue4ss/Mods/shared/MyLib/lib.lua", "same"), File_("ue4ss/Mods/shared/MyLib/" + name, "text of " + mod));
        var low = await DropAsync(world, Mod("Low", 1));
        var high = await DropAsync(world, Mod("High", 2));
        await world.EnableAsync(low, high);
        await world.OrderLastAsync(low, high);
        await ApplyAsync(world);
        Assert.Equal((bothWork, !bothWork), (world.Row(low).Applied, world.Row(low).Blocked?.Reason == BlockReason.Conflict));
        Assert.Equal("text of High", Read(world, Mods + "shared/MyLib/" + name));
        if (bothWork) Assert.DoesNotContain(world.State.Conflicts.Conflicts, c => c.Items.Any(i => i.EndsWith(name, StringComparison.Ordinal)));
    }
}
