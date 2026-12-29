using RonMods.App.ViewModels;
using RonMods.Contracts;

namespace RonMods.App.Tests;

/// <summary>A virus scanner took a file while the changes were applied: the window must not say that all is well, nor start the game or close without a word.</summary>
public class LeftOutTests
{
    private const string Reason = "a.pak（“X”）没能留在游戏里，多半是被杀毒软件拦下或隔离了。";

    private readonly FakeShell _shell = new();

    /// <summary>After applying, one mod is still waiting, as the real manager shows it; or it is blocked because its file is gone from the library.</summary>
    private async Task<(MainViewModel Model, HookedManager Manager)> StartAsync(bool blocked = false)
    {
        var manager = new HookedManager();
        var model = new MainViewModel(manager, _shell);
        await model.StartAsync();
        var left = manager.State!.Mods.First(m => m is { Enabled: true, Blocked: null });
        var ran = false;
        manager.Before = (call, _) => { ran |= call is "Apply" or "ApplyAndLaunch"; return Task.CompletedTask; };
        manager.Adjust = s => !ran ? s : s with
        {
            Mods = s.Mods.Select(m => m.Mod.Id != left.Mod.Id ? m : m with { Applied = false, Blocked = blocked ? new(BlockReason.ReimportNeeded, Reason) { FileGone = true } : null }).ToArray(),
            Preview = s.Preview with { Steps = blocked ? [] : left.Mod.InstallFiles.Select(f => new DeployStep(DeployAction.Add, f.Target!, left.Mod.Name, f.Size, false) { ModId = left.Mod.Id }).ToArray() },
        };
        return (model, manager);
    }

    [Fact]
    public Task What_was_left_out_is_not_called_applied() => Headless.Run(async () =>
    {
        var (model, _) = await StartAsync();
        await model.ApplyCommand.ExecuteAsync(null);
        Assert.Contains("有 1 个 Mod 没有装上", model.ResultText);
        Assert.Contains("上面的提示", model.ResultText);
        Assert.True(model.ApplyCommand.CanExecute(null));
    });

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public Task The_game_starts_without_a_mod_or_a_tool_only_after_a_question(bool goOn, bool tool) => Headless.Run(async () =>
    {
        var (model, manager) = await StartAsync();
        var before = manager.Before!;
        manager.Before = async (call, ct) =>
        {
            await before(call, ct);
            if (call != "ApplyAndLaunch") return;
            throw tool ? new ModsLeftOutException([], [Reason]) : new ModsLeftOutException([Reason], []);
        };
        _shell.ConfirmIf = message => goOn || !message.Contains(Reason);
        // Every time: whoever comes back only wants to play.
        for (var i = 1; i <= 2; i++)
        {
            await model.LaunchCommand.ExecuteAsync(null);
            Assert.Equal(i, _shell.Confirms.Count(m => m.Contains(Reason)));
            Assert.True(_shell.EnterCancels);
            Assert.Contains(tool ? "就没有这些声音或画面效果" : "没有装上的 Mod 不会生效", _shell.Confirms[^1]);
            Assert.Equal(goOn ? i : 0, manager.Calls.Count(c => c == "Launch"));
            Assert.StartsWith(goOn ? "游戏正在启动。" : "没有启动游戏。", model.ResultText);
        }
        Assert.Empty(_shell.Errors);
    });

    /// <summary>A mod could not be switched off: it is ticked again and nothing waits, but the player has to know that it is still in the game.</summary>
    [Theory]
    [InlineData("apply")]
    [InlineData("launch")]
    [InlineData("launch anyway")]
    [InlineData("close")]
    [InlineData("take all out")]
    public Task A_mod_that_could_not_be_switched_off_is_not_passed_over(string way) => Headless.Run(async () =>
    {
        const string kept = "没能停用“X”";
        var manager = new HookedManager();
        var model = new MainViewModel(manager, _shell);
        await model.StartAsync();
        var mod = manager.State!.Mods.First(m => m is { Enabled: true, Blocked: null }).Mod.Id;
        var ran = false;
        manager.Before = (call, _) =>
        {
            ran |= call is "Apply" or "ApplyAndLaunch" or "RestoreAll";
            if (call == "ApplyAndLaunch") throw new ModsLeftOutException([], []) { Kept = [kept] };
            return Task.CompletedTask;
        };
        manager.Adjust = s => !ran ? s : s with { KeptInGame = [mod], Preview = new([], []), Mods = [.. s.Mods.Select(m => m with { Applied = true })] };
        _shell.ConfirmIf = message => way != "launch" || !message.Contains(kept);
        switch (way)
        {
            case "apply":
                await model.ApplyCommand.ExecuteAsync(null);
                Assert.Equal("有 1 个 Mod 没能停用或更新，还在游戏里，原因见上面的提示。其他改动已应用。", model.ResultText);
                break;
            case "launch" or "launch anyway":
                await model.LaunchCommand.ExecuteAsync(null);
                Assert.Contains(_shell.Confirms, m => m.Contains(kept) && m.Contains("仍然会生效") && !m.Contains("没有装上"));
                Assert.Equal(way == "launch" ? 0 : 1, manager.Calls.Count(c => c == "Launch"));
                Assert.StartsWith(way == "launch" ? "没有启动游戏。有 Mod 没能停用或更新" : "游戏正在启动。有 1 个 Mod 没能停用或更新", model.ResultText);
                break;
            case "close":
                _shell.Choice = true;
                Assert.False(await model.PrepareCloseAsync());
                Assert.EndsWith("改动没有全部应用，所以没有关闭程序。", model.ResultText);
                // Now they know. Nothing is waiting, so the next time it closes.
                Assert.True(await model.PrepareCloseAsync());
                break;
            default:
                await model.RestoreAllCommand.ExecuteAsync(null);
                Assert.Contains("有的移不走", model.ResultText);
                break;
        }
    });

    [Fact]
    public Task A_mod_that_lost_a_file_is_asked_about_before_every_start() => Headless.Run(async () =>
    {
        var (model, manager) = await StartAsync(blocked: true);
        await model.ApplyCommand.ExecuteAsync(null);
        _shell.ConfirmIf = _ => false;
        for (var i = 1; i <= 2; i++)
        {
            await model.LaunchCommand.ExecuteAsync(null);
            Assert.Equal(i, _shell.Confirms.Count(m => m.Contains(Reason)));
            Assert.True(_shell.EnterCancels);
        }
        Assert.DoesNotContain("ApplyAndLaunch", manager.Calls);
        _shell.ConfirmIf = _ => true;
        await model.LaunchCommand.ExecuteAsync(null);
        Assert.Contains("ApplyAndLaunch", manager.Calls);
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task Apply_and_close_stays_open_when_a_mod_is_out(bool blocked) => Headless.Run(async () =>
    {
        var (model, manager) = await StartAsync(blocked);
        _shell.Choice = true;
        Assert.False(await model.PrepareCloseAsync());
        Assert.Contains("Apply", manager.Calls);
        Assert.Contains("没有关闭程序", model.ResultText);
        if (!blocked) Assert.Contains("有 1 个 Mod 没有装上", model.ResultText);
    });
}
