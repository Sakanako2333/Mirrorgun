using RonMods.App.Demo;
using RonMods.App.ViewModels;
using RonMods.Contracts;

namespace RonMods.App.Tests;

/// <summary>A mod with a dll from a group file whose sender was not trusted then: the question before it is enabled for the first time.</summary>
public class GameDllTests
{
    /// <summary>The first <paramref name="count"/> disabled mods of the demo become such mods until the manager is told that they are trusted.</summary>
    private static async Task<(MainViewModel Model, HookedManager Manager, FakeShell Shell, List<Guid> Ids)> StartAsync(int count)
    {
        var target = InstallTarget.Create(TargetRoot.Game, GameFolders.Binaries + "/version.dll");
        var ids = new List<Guid>();
        var manager = new HookedManager();
        manager.Adjust = state =>
        {
            if (ids.Count == 0) ids.AddRange(state.Mods.Where(m => !m.Enabled).Take(count).Select(m => m.Mod.Id));
            var asked = manager.Calls.All(c => !c.StartsWith("Trust ", StringComparison.Ordinal));
            return state with { Mods = [.. state.Mods.Select(r => !ids.Contains(r.Mod.Id) ? r : r with { Mod = r.Mod with
            {
                Files = [.. r.Mod.Files, new ModFile("version.dll", FileKind.GameDll, target, 1, true)], Source = r.Mod.Source with { Untrusted = asked },
            } })] };
        };
        var shell = new FakeShell();
        var model = new MainViewModel(manager, shell);
        await model.StartAsync();
        manager.Calls.Clear();
        Assert.Equal(count, ids.Count);
        return (model, manager, shell, ids);
    }

    private static ModRowViewModel Row(MainViewModel model, Guid id) => model.Rows.First(r => r.Id == id);

    [Fact]
    public Task With_the_tick_it_is_enabled_and_nobody_asks_again() => Headless.Run(async () =>
    {
        var (model, manager, shell, ids) = await StartAsync(1);
        (shell.Confirm, shell.Ticked) = (true, true);
        Row(model, ids[0]).IsEnabled = true;
        await Wait(() => Row(model, ids[0]).IsEnabled && manager.Calls.Contains("SetEnabled"));
        Assert.Equal(["Trust 1", "SetEnabled"], manager.Calls);
        Assert.Contains(Row(model, ids[0]).Name, Assert.Single(shell.Confirms));
        Row(model, ids[0]).IsEnabled = false;
        await Wait(() => !model.State!.Mods.Single(m => m.Mod.Id == ids[0]).Enabled);
        Row(model, ids[0]).IsEnabled = true;
        await Wait(() => model.State!.Mods.Single(m => m.Mod.Id == ids[0]).Enabled);
        Assert.Single(shell.Confirms);
    });

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public Task Without_the_tick_it_stays_off(bool confirmed) => Headless.Run(async () =>
    {
        var (model, manager, shell, ids) = await StartAsync(1);
        (shell.Confirm, shell.Ticked) = (confirmed, false);
        var row = Row(model, ids[0]);
        row.IsEnabled = true;
        await Wait(() => shell.Confirms.Count == 1 && (!confirmed || model.ResultText?.Contains("没有勾选信任", StringComparison.Ordinal) == true));
        Assert.False(row.IsEnabled);
        Assert.Empty(manager.Calls);
    });

    [Fact]
    public Task The_others_of_a_selection_are_enabled_all_the_same() => Headless.Run(async () =>
    {
        var (model, manager, shell, ids) = await StartAsync(2);
        (shell.Confirm, shell.Ticked) = (true, false);
        var plain = model.State!.Mods.First(m => !m.Enabled && !ids.Contains(m.Mod.Id)).Mod.Id;
        foreach (var id in ids.Append(plain)) model.Selection.Select(model.Rows.IndexOf(Row(model, id)));
        await model.EnableSelectedCommand.ExecuteAsync(null);
        Assert.Single(shell.Confirms);
        Assert.Equal(["SetEnabled"], manager.Calls);
        Assert.True(Row(model, plain).IsEnabled);
        Assert.All(ids, id => Assert.False(Row(model, id).IsEnabled));
    });

    private static async Task Wait(Func<bool> until)
    {
        for (var i = 0; i < 500 && !until(); i++) await Task.Delay(10, TestContext.Current.CancellationToken);
        Assert.True(until());
    }
}
