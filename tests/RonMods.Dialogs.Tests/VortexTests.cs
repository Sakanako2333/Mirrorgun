using RonMods.Contracts;
using RonMods.Dialogs.Vortex;

namespace RonMods.Dialogs.Tests;

public sealed class VortexTests
{
    private static readonly string Folder = Path.Combine(Path.GetTempPath(), "Vortex", "downloads", "readyornot");
    private static VortexArchive Archive(string name, bool inUse = false, bool inLibrary = false, long size = 40_000_000) => new(Path.Combine(Folder, name), size, inUse, inLibrary);

    internal static VortexDownloads Some() => new(Folder,
    [
        Archive("Clean HUD-4410-1-2-1796000000.zip", inUse: true, inLibrary: true), Archive("HarborRifle 556-90001-1-3-2-1797000000.zip", inUse: true, size: 310_000_000),
        Archive("Desert M4-90002-2-0-1797000900.7z"), Archive("Old HUD-4410-1-0-1790000000.rar", inLibrary: true),
    ], ["Night Vision-7001-1-0-1795000000", "Better Suppressors"]);
    internal static VortexDownloads Nothing => new(null, [], []);
    internal static VortexDownloads Many(int count) => new(Folder, [.. Enumerable.Range(1, count).Select(i => Archive($"Some very long name of a mod that nobody can read at once, number {i:000}-{9000 + i}-1-0-1797000000.zip", i % 7 == 0))], []) { MarksMayBeMissing = true };

    private static (VortexViewModel Model, List<IReadOnlyList<string>?> Answers) Open(VortexDownloads? found = null, Func<string, Task<VortexDownloads>>? look = null)
    {
        var (model, answers) = (new VortexViewModel(found ?? Some(), look ?? (_ => throw new InvalidOperationException())), new List<IReadOnlyList<string>?>());
        model.CloseRequested += answers.Add;
        return (model, answers);
    }

    [Fact]
    public void Nothing_is_ticked_at_first_and_nothing_goes_on_without_a_tick()
    {
        var (model, answers) = Open();
        Assert.DoesNotContain(model.Rows, r => r.IsChosen);
        Assert.StartsWith("已选 0/4 个", model.CountText);
        model.ImportCommand.Execute(null);
        Assert.NotEmpty(model.Hint);
        Assert.Empty(answers);
        model.Rows[2].IsChosen = true;
        Assert.Empty(model.Hint);
        model.ImportCommand.Execute(null);
        Assert.Equal([Path.Combine(Folder, "Desert M4-90002-2-0-1797000900.7z")], Assert.Single(answers));
        model.CancelCommand.Execute(null);
        Assert.Null(answers[^1]);
    }

    [Fact]
    public void Only_those_in_use_can_be_ticked_at_once_and_a_search_changes_only_what_is_seen()
    {
        var (model, _) = Open();
        model.SelectAllCommand.Execute(null);
        model.SelectInUseCommand.Execute(null);
        Assert.Equal([true, true, false, false], model.Rows.Select(r => r.IsChosen));
        model.Search = "hud";
        Assert.Equal(2, model.Rows.Count);
        model.Rows[1].IsChosen = true;
        model.SelectInUseCommand.Execute(null);
        Assert.Equal([true, false], model.Rows.Select(r => r.IsChosen));
        Assert.StartsWith("已选 2/4 个", model.CountText);
        model.SelectNoneCommand.Execute(null);
        model.Search = "";
        Assert.Equal([false, true, false, false], model.Rows.Select(r => r.IsChosen));
        model.Search = "m4";
        model.SelectAllCommand.Execute(null);
        model.Search = "nothing like this";
        Assert.True(model.IsEmpty);
        model.Search = "";
        Assert.Equal([false, true, true, false], model.Rows.Select(r => r.IsChosen));
        Assert.StartsWith("已选 2/4 个", model.CountText);
    }

    [Fact]
    public void What_it_knows_of_each_is_said()
    {
        var (model, _) = Open();
        Assert.Equal(["正在用；Mod 库里可能已经有了", "正在用", "", "Mod 库里可能已经有了"], model.Rows.Select(r => r.Remark));
        Assert.Contains(model.Remarks, r => r.Message.Contains("没有找到它们的原压缩包", StringComparison.Ordinal));
        Assert.DoesNotContain(model.Remarks, r => r.Message.Contains("标得不全", StringComparison.Ordinal));
        Assert.Contains(Open(Many(3)).Model.Remarks, r => r.Message.Contains("标得不全", StringComparison.Ordinal));
        Assert.False(Open(Many(3)).Model.HasInUse);
    }

    [Fact]
    public async Task Another_folder_can_be_picked_and_starts_over()
    {
        var asked = new List<string>();
        var (model, answers) = Open(Nothing, folder => { asked.Add(folder); return Task.FromResult(Some()); });
        Assert.False(model.HasArchives);
        Assert.Contains("没有找到", model.FolderText);
        Assert.Contains("Settings", model.EmptyText);
        await model.PickFolderCommand.ExecuteAsync(null);
        Assert.Empty(asked);
        model.PickFolder = _ => Task.FromResult<string?>("D:/mine");
        await model.PickFolderCommand.ExecuteAsync(null);
        Assert.Equal(["D:/mine"], asked);
        Assert.Equal(4, model.Rows.Count);
        Assert.Contains(Folder, model.FolderText);
        model.SelectAllCommand.Execute(null);
        await model.PickFolderCommand.ExecuteAsync(null);
        Assert.DoesNotContain(model.Rows, r => r.IsChosen);
        Assert.Empty(answers);
        Assert.Contains("打不开", Open(new VortexDownloads(Folder, [], []) { Problem = "no" }).Model.EmptyText);
    }
}
