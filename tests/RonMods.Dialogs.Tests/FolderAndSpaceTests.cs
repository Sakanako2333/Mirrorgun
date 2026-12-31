using RonMods.Contracts;
using RonMods.Dialogs.FolderImport;
using RonMods.Dialogs.Space;
using RonMods.Ui;

namespace RonMods.Dialogs.Tests;

public sealed class FolderAndSpaceTests
{
    private static FolderPart Part(FolderPartKind kind, string name, long size, int files = 1, bool isMod = true) => new(kind, name, ["/d/" + name], size, files, isMod);

    internal static FolderParts Downloads() => new(Path.Combine(Path.GetTempPath(), "RoN Mods"),
    [
        Part(FolderPartKind.Archive, "Clean HUD-4410-1-2-1796000000.zip", 41_000_000), Part(FolderPartKind.Archive, "HarborRifle 556-90001-1-3-2-1797000000.7z", 310_000_000),
        Part(FolderPartKind.Archive, Path.Combine("Voices", "SWAT4 TOC Voice-5243-1-0-1793000000.rar"), 88_000_000), Part(FolderPartKind.Folder, "Night Vision", 12_000_000, 7),
        Part(FolderPartKind.Folder, "screenshots", 9_000_000, 24, isMod: false), Part(FolderPartKind.Loose, "pakchunk99-Mods_Laser_P.pak", 3_000_000), Part(FolderPartKind.Loose, "notes.txt", 900, 1, isMod: false),
    ], ["shortcut to D"]);

    internal static SpaceUse Use(int mods) => new(@"D:\Mirrorgun\Library", [.. Enumerable.Range(1, mods).Select(i => new ModSpace(new Guid(i, 0, 0, new byte[8]), $"Mod number {i:00}", i % 3 != 0, i * 37_000_000L, i % 3 != 0 ? i * 36_000_000L : 0))])
    {
        ToolsInLibrary = 38_000_000, ToolsInGame = 38_000_000, Originals = 412_000_000, Kept = 5_300_000, Other = 40_000, IsIncomplete = mods > 0, Drives = [new(@"D:\", 186_000_000_000), new(@"E:\", 12_000_000_000)],
    };

    private static (FolderViewModel Model, List<FolderDecision?> Answers) Open()
    {
        var (model, answers) = (new FolderViewModel(Downloads()), new List<FolderDecision?>());
        model.CloseRequested += answers.Add;
        return (model, answers);
    }

    [Fact]
    public void What_looks_like_a_mod_is_ticked_and_the_rest_is_listed()
    {
        var (model, answers) = Open();
        Assert.Contains("有 3 个压缩包", model.Intro);
        Assert.Equal([true, true, true, true, false, true, false], model.Rows.Select(r => r.IsChosen));
        Assert.Contains("文件夹，24 个文件", model.Rows[4].Remark);
        Assert.Contains("没有勾选", model.Rows[4].Remark);
        Assert.Single(model.Remarks);
        Assert.StartsWith("已选 5/7 个", model.CountText);
        model.ImportCommand.Execute(null);
        Assert.Equal(5, Assert.Single(answers)!.Parts.Count);
        Assert.False(answers[0]!.IsOne);
    }

    [Fact]
    public void Nothing_ticked_goes_nowhere_and_all_of_it_can_be_one()
    {
        var (model, answers) = Open();
        model.Search = "zip";
        Assert.Single(model.Rows);
        model.SelectNoneCommand.Execute(null);
        Assert.StartsWith("已选 4/7 个", model.CountText);
        model.Search = "";
        model.SelectNoneCommand.Execute(null);
        model.ImportCommand.Execute(null);
        Assert.NotEmpty(model.Hint);
        Assert.Empty(answers);
        model.AsOneCommand.Execute(null);
        Assert.True(answers[0]!.IsOne);
        model.CancelCommand.Execute(null);
        Assert.Null(answers[1]);
    }

    [Fact]
    public async Task The_biggest_comes_first_and_the_sum_is_that_of_the_lines()
    {
        var model = new SpaceViewModel(new FakeManager { Space = Use(5) });
        Guid? picked = null;
        model.CloseRequested += mod => picked = mod;
        await model.LoadAsync();
        Assert.True(model is { HasResult: true, HasFailure: false, IsIncomplete: true });
        Assert.Equal("Mod number 05", model.Rows[0].Name);
        Assert.Contains("没有装进游戏", model.Rows.Single(r => r.Name == "Mod number 03").Detail);
        Assert.Equal(5, model.Facts.Count);
        Assert.Contains("还剩", model.DrivesText);
        var use = Use(5);
        Assert.Equal(use.Mods.Sum(m => m.Library + m.Game) + 76_000_000 + 412_000_000 + 5_300_000 + 40_000, use.Total);
        model.Rows[0].SelectCommand.Execute(null);
        Assert.Equal(use.Mods[4].Id, picked);
    }

    [Fact]
    public async Task A_library_that_cannot_be_read_is_said()
    {
        var model = new SpaceViewModel(new FakeManager());
        await model.LoadAsync();
        Assert.True(model is { HasFailure: true, HasResult: false, Failure: "读不到 Mod 库。" });
    }
}
