using RonMods.Contracts;

namespace RonMods.Library.Tests;

/// <summary>Beside our copies of UE4SS, ronbank and ReShade the old one is put aside while a new one goes in. A folder that merely has that name belongs to the player.</summary>
public sealed class ToolFolderTests : Sandbox
{
    private static (string Folder, List<ModFile> Files) StageTool(ModStore store, string role, string content)
    {
        var (kind, target) = role switch
        {
            "ue4ss" => (FileKind.Ue4ssCore, InstallTarget.Create(TargetRoot.Game, GameFolders.Binaries + "/ue4ss/UE4SS.dll")),
            "ronbank" => (FileKind.BankLoader, InstallTarget.Create(TargetRoot.Game, RonbankPaths.Dll)),
            _ => (FileKind.ReShadeCore, InstallTarget.Create(TargetRoot.Game, ReShadePaths.Dll)),
        };
        var (folder, files) = Stage(store, ("tool.dll", content));
        files[0] = files[0] with { Kind = kind, Target = target };
        return (folder, files);
    }

    private static ModPackage Set(ModStore store, string role, string version, (string Folder, List<ModFile> Files) staged) => role switch
    {
        "ue4ss" => store.SetLoader(staged.Folder, version, NoSource, staged.Files),
        "ronbank" => store.SetBankLoader(staged.Folder, version, NoSource, staged.Files),
        _ => store.SetReShade(staged.Folder, version, NoSource, staged.Files),
    };

    private static ModPackage? Get(ModStore store, string role) => role switch { "ue4ss" => store.Loader, "ronbank" => store.BankLoader, _ => store.ReShade };

    private static void Remove(ModStore store, string role) => (role switch { "ue4ss" => (Action)store.RemoveLoader, "ronbank" => store.RemoveBankLoader, _ => store.RemoveReShade })();

    private static string Step(string role) => role switch { "ue4ss" => "loader", "ronbank" => "bank-loader", _ => "reshade" };

    private string PutMine(string role)
    {
        var mine = Path.Combine(LibraryDir, role + "-replaced", "mine.txt");
        Directory.CreateDirectory(Path.GetDirectoryName(mine)!);
        File.WriteAllText(mine, "mine");
        return mine;
    }

    public static TheoryData<string, string?, bool> Runs()
    {
        var data = new TheoryData<string, string?, bool>();
        foreach (var role in new[] { "ue4ss", "ronbank", "reshade" })
        {
            data.Add(role, null, true);
            data.Add(role, ":old-parked", false);
            data.Add(role, ":new-in-place", true);
            data.Add(role, ":library-saved", true);
        }
        return data;
    }

    [Theory(DisplayName = "坏了的话：自己放在 mod 库里的 ue4ss-replaced、ronbank-replaced、reshade-replaced，更换工具或重开程序后就没了")]
    [MemberData(nameof(Runs))]
    public void A_folder_of_the_player_is_never_taken_for_the_old_copy(string role, string? crash, bool expectNew)
    {
        var store = Open();
        Set(store, role, "1.0", StageTool(store, role, "old"));
        var mine = PutMine(role);
        // A start alone does nothing to it either.
        store.Dispose();
        store = Open();
        Assert.Empty(store.LoadWarnings);
        Assert.Equal("mine", File.ReadAllText(mine));

        var staged = StageTool(store, role, "newer");
        if (crash is null) Set(store, role, "2.0", staged);
        else
        {
            CrashAt(store, Step(role) + crash);
            Assert.Throws<SimulatedCrash>(() => Set(store, role, "2.0", staged));
        }
        store.Dispose();
        var again = Open();
        var tool = Get(again, role)!;
        Assert.Equal((expectNew ? "2.0" : "1.0", expectNew ? "newer" : "old"), (tool.Version, File.ReadAllText(again.GetSourcePath(tool, tool.Files[0]))));
        Assert.Equal("mine", File.ReadAllText(mine));
        // Nothing is left of the other version.
        Assert.Equal([role, role + "-replaced"], Directory.GetDirectories(LibraryDir, role + "*").Select(d => Path.GetFileName(d)!).Order(StringComparer.Ordinal));

        Remove(again, role);
        Assert.Null(Get(again, role));
        Assert.Equal("mine", File.ReadAllText(mine));
        again.Dispose();
        Assert.Null(Get(Open(), role));
        Assert.Equal("mine", File.ReadAllText(mine));
    }

    [Theory(DisplayName = "坏了的话：工具自己的文件夹不见了，管理器把你放在旁边的文件夹当成旧版搬走")]
    [InlineData("ue4ss")]
    [InlineData("ronbank")]
    [InlineData("reshade")]
    public void It_does_not_stand_in_for_a_copy_that_is_gone(string role)
    {
        var store = Open();
        Set(store, role, "1.0", StageTool(store, role, "old"));
        var mine = PutMine(role);
        store.Dispose();
        Directory.Delete(Path.Combine(LibraryDir, role), recursive: true);
        var again = Open();
        Assert.Contains(again.LoadWarnings, w => w.Contains("找不到了"));
        Assert.Equal("mine", File.ReadAllText(mine));
        Set(again, role, "2.0", StageTool(again, role, "newer"));
        Assert.Equal("2.0", Get(again, role)!.Version);
        Assert.Equal("mine", File.ReadAllText(mine));
    }

    [Theory(DisplayName = "坏了的话：自己复制的一份 UE4SS、ronbank、ReShade 文件夹，更换工具或重开程序后就没了")]
    [InlineData("ue4ss", true)]
    [InlineData("ronbank", true)]
    [InlineData("reshade", true)]
    [InlineData("ue4ss", false)]
    public void A_copy_that_the_player_made_stays(string role, bool withRecord)
    {
        var store = Open();
        Set(store, role, "1.0", StageTool(store, role, "old"));
        var copy = Path.Combine(LibraryDir, role + (withRecord ? "-replaced - Copy" : "-replaced"));
        Directory.CreateDirectory(copy);
        foreach (var file in Directory.GetFiles(Path.Combine(LibraryDir, role)))
            if (withRecord || Path.GetFileName(file) != "ronmods-mod.json") File.Copy(file, Path.Combine(copy, Path.GetFileName(file)));
        store.Dispose();
        var again = Open();
        Set(again, role, "2.0", StageTool(again, role, "newer"));
        Assert.Equal("old", File.ReadAllText(Path.Combine(copy, "tool.dll")));
        again.Dispose();
        Assert.Equal("2.0", Get(Open(), role)!.Version);
        Assert.Equal("old", File.ReadAllText(Path.Combine(copy, "tool.dll")));
    }

    [Theory(DisplayName = "坏了的话：更换工具时断电，旧版的记录又坏了，剩下的唯一一份没有找回来")]
    [InlineData("ue4ss")]
    [InlineData("ronbank")]
    [InlineData("reshade")]
    public void The_old_copy_comes_back_also_with_a_damaged_record(string role)
    {
        var store = Open();
        Set(store, role, "1.0", StageTool(store, role, "old"));
        store.Dispose();
        Directory.Move(Path.Combine(LibraryDir, role), Path.Combine(LibraryDir, role + "-replaced"));
        File.WriteAllText(Path.Combine(LibraryDir, role + "-replaced", "ronmods-mod.json"), "{");
        var again = Open();
        Assert.Equal("old", File.ReadAllText(again.GetSourcePath(Get(again, role)!, Get(again, role)!.Files[0])));
        Assert.False(Directory.Exists(Path.Combine(LibraryDir, role + "-replaced")));
    }

    [Theory(DisplayName = "坏了的话：ue4ss-replaced 这类文件夹是指向别处的链接时，那里的文件被删，或者好好的工具不能用了")]
    [InlineData("ue4ss")]
    [InlineData("ronbank")]
    [InlineData("reshade")]
    public void Nothing_is_deleted_through_a_link_and_the_copy_stays_in_use(string role)
    {
        var store = Open();
        Set(store, role, "1.0", StageTool(store, role, "old"));
        var outside = Path.Combine(Root, "outside");
        Directory.CreateDirectory(outside);
        File.WriteAllText(Path.Combine(outside, "mine.txt"), "mine");
        var link = Path.Combine(LibraryDir, role + "-replaced");
        Directory.CreateSymbolicLink(link, outside);
        Assert.Contains("链接", Assert.Throws<InvalidOperationException>(() => Set(store, role, "2.0", StageTool(store, role, "newer"))).Message);
        store.Dispose();
        var again = Open();
        Assert.True(IsComplete(again, Get(again, role)!));
        Assert.Equal("mine", File.ReadAllText(Path.Combine(outside, "mine.txt")));
        Directory.Delete(link);
        Assert.Equal("2.0", Set(again, role, "2.0", StageTool(again, role, "newer")).Version);
    }
}
