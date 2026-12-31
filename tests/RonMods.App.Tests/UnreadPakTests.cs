using RonMods.App.Demo;
using RonMods.App.ViewModels;
using RonMods.Contracts;

namespace RonMods.App.Tests;

public sealed class UnreadPakTests
{
    [Fact(DisplayName = "坏了的话：有 pak 没查冲突，却不说是哪个 Mod 的、为什么")]
    public Task Paks_nobody_could_look_into_are_named_with_the_reason() => Headless.Run(async () =>
    {
        ModPackage? mod = null;
        var manager = new HookedManager
        {
            Adjust = s =>
            {
                mod = s.Mods[0].Mod;
                return s with { Conflicts = s.Conflicts with { Unreadable =
                [
                    new(Path.Combine(s.LibraryRoot, "mods", mod.FolderName, "sub", "locked_P.pak"), PakReadStatus.EncryptedIndex, 11, "", [], "文件清单是加密的。"),
                    new("/game/ReadyOrNot/Content/Paks/byhand_P.pak", PakReadStatus.Damaged, 0, "", [], "文件清单已损坏。"),
                ] } };
            },
        };
        var model = new MainViewModel(manager, new FakeShell());
        await model.StartAsync();
        var notice = Assert.Single(model.Notices, n => n.Text.Contains("读不出内容"));
        Assert.Equal([$"locked_P.pak（{mod!.Name}）：文件清单是加密的。", "byhand_P.pak（不是本工具安装的）：文件清单已损坏。"], notice.Files);

        model.Selection.Select(model.Rows.IndexOf(model.Rows.Single(r => r.Id == mod.Id)));
        Assert.True(model.Detail!.HasUnchecked);
        Assert.Contains("locked_P.pak：文件清单是加密的。", model.Detail.UncheckedText);
        Assert.DoesNotContain("byhand", model.Detail.UncheckedText);
        model.Selection.Clear();
        model.Selection.Select(model.Rows.IndexOf(model.Rows.First(r => r.Id != mod.Id)));
        Assert.False(model.Detail!.HasUnchecked);
    });

    [Fact]
    public Task Two_that_do_not_name_their_files_say_what_was_not_compared() => Headless.Run(async () =>
    {
        ModPackage[] mods = [];
        var manager = new HookedManager
        {
            Adjust = s =>
            {
                mods = [.. s.Mods.Take(3).Select(m => m.Mod)];
                return s with { Conflicts = s.Conflicts with { PartlyKnown = [.. mods.Take(2).Select(m => new PakInfo(Path.Combine(s.LibraryRoot, "mods", m.FolderName, "x_P.pak"), PakReadStatus.Ok, 11, "", [], null))] } };
            },
        };
        var model = new MainViewModel(manager, new FakeShell());
        await model.StartAsync();
        // Everything else was compared, so there is nothing to warn about.
        Assert.DoesNotContain(model.Notices, n => n.Text.Contains("读不出内容"));
        void Select(ModPackage mod) { model.Selection.Clear(); model.Selection.Select(model.Rows.IndexOf(model.Rows.Single(r => r.Id == mod.Id))); }
        Select(mods[0]);
        Assert.Contains("x_P.pak", model.Detail!.UncheckedText);
        Assert.Contains(mods[1].Name, model.Detail.UncheckedText);
        Assert.DoesNotContain(mods[0].Name, model.Detail.UncheckedText);
        Select(mods[2]);
        Assert.False(model.Detail!.HasUnchecked);
    });
}
