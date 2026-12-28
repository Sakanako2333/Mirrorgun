using Avalonia.Controls;
using RonMods.App.Demo;
using System.Diagnostics;
using System.IO.Compression;

namespace RonMods.App.Tests;

public class VortexTests
{
    [Fact]
    public async Task MissingBridgeIsOffline()
    {
        var client = new VortexClient(Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString()));
        await Assert.ThrowsAsync<IOException>(() => client.ListAsync());
    }

    [Fact]
    public void OldBridgeCanReadNexusArchiveNames()
    {
        var source = new VortexMod("Example 8812 1.1 2026-12-04T18-47Z 8Xjir3Hba", "Example", true).Source();
        Assert.Equal(8812, source.NexusModId);
        Assert.Equal("1.1", source.NexusVersion);
        Assert.Null(new VortexMod("Mod 456", "Mod 456", true).Source().NexusModId);
    }

    [Fact]
    public async Task LiveProfileReadOnly()
    {
        Assert.SkipUnless(Environment.GetEnvironmentVariable("MIRRORGUN_LIVE_READ") == "1", "Opt in with an active Ready or Not profile.");
        var client = VortexClient.Local();
        var expected = await client.ListAsync();
        await Headless.Run(async () =>
        {
            var window = new MainWindow(new HookedManager(DemoOptions.Instant with { EmptyLibrary = true }) { Adjust = s => s with { Settings = s.Settings with { VortexCompatibility = true } } }, new DemoDialogs(), new DemoPageOpener(), vortex: client);
            window.Show();
            try
            {
                await Headless.WaitFor(() => window.Model.UsingVortex && !window.Model.VortexDisconnected, "Vortex main list");
                Assert.Equal(expected.Mods.Length, window.Model.Rows.Count);
                Assert.Equal(expected.Mods.Count(m => m.Enabled), window.Model.Rows.Count(r => r.IsEnabled));
                Assert.True(window.Find<ListBox>("ModList")!.IsVisible);
                Assert.False(window.Model.ImportCommand.CanExecute(null));
                Assert.All(window.Model.Rows, row => Assert.False(row.CanEdit));
            }
            finally { window.Close(); }
        });
    }

    [Fact]
    public async Task WindowsBridge()
    {
        var fixture = Environment.GetEnvironmentVariable("MIRRORGUN_VORTEX_FIXTURE");
        Assert.SkipUnless(OperatingSystem.IsWindows() && fixture != null, "Run with Node and the isolated Windows fixture.");
        var dir = Directory.CreateTempSubdirectory();
        using var node = Process.Start(new ProcessStartInfo("node")
        {
            UseShellExecute = false, ArgumentList = { fixture!, dir.FullName }
        })!;
        try
        {
            var ct = TestContext.Current.CancellationToken;
            for (var i = 0; i < 100 && !File.Exists(Path.Combine(dir.FullName, "vortex.pipe")); ++i)
                await Task.Delay(50, ct);
            var client = new VortexClient(dir.FullName);
            var state = await client.ListAsync();
            var mod = Assert.Single(state.Mods);
            Assert.Equal("原有 mod", mod.Name);
            Assert.False(mod.Enabled);
            await Assert.ThrowsAsync<IOException>(() => client.ToggleAsync("other", mod));
            Assert.False(Assert.Single((await client.ListAsync()).Mods).Enabled);
            Assert.True(Assert.Single((await client.ToggleAsync(state.Profile, mod)).Mods).Enabled);
            await Assert.ThrowsAsync<IOException>(() => client.InstallAsync(state.Profile, "invalid.exe"));
            var file = Path.Combine(dir.FullName, "测试 mod.zip");
            using (var zip = ZipFile.Open(file, ZipArchiveMode.Create)) zip.CreateEntry("dummy.pak");
            await Headless.Run(async () =>
            {
                var manager = new HookedManager { Adjust = state => state with { CanDelegateDeployment = true } };
                var launches = 0;
                var window = new MainWindow(manager, new DemoDialogs(), new DemoPageOpener(), vortex: client, launchViaSteam: () => launches++);
                var model = window.Model;
                window.Show();
                try
                {
                    await Headless.WaitFor(() => model.State != null, "local list");
                    Assert.False(model.UsingVortex);
                    var localCount = model.Rows.Count;
                    Assert.True(localCount > 0);
                    await model.PollVortexAsync();
                    Assert.Equal(localCount, model.Rows.Count);
                    await manager.UpdateSettingsAsync(manager.State!.Settings with { VortexCompatibility = true });
                    await Headless.WaitFor(() => model.UsingVortex, "enable compatibility");
                    await model.PollVortexAsync();
                    await Headless.WaitFor(() => !model.VortexDisconnected, "connected");
                    Assert.Equal(localCount + 1, model.Rows.Count);
                    var existing = model.Rows.Single(r => r.Name == mod.Name);
                    Assert.True(existing.IsEnabled);
                    model.SelectOnly(existing);
                    Assert.True(model.Detail!.Nexus!.IsLinked);
                    Assert.Contains("8812", model.Detail.Nexus.Footnote);
                    Assert.Equal(54321, existing.Row.Mod.Source.NexusFileId);
                    Assert.Contains(model.Detail.Facts, f => f.Value == "Example");
                    Assert.True(model.ImportCommand.CanExecute(null));
                    await model.ImportPathsAsync([file]);
                    Assert.Equal(localCount + 2, model.Rows.Count);
                    model.Filter = ViewModels.ModFilter.Disabled;
                    Assert.Contains(model.Rows, r => r.Name == "测试 mod.zip");
                    model.Filter = ViewModels.ModFilter.All;
                    await model.LaunchCommand.ExecuteAsync(null);
                    Assert.Equal(1, launches);
                    Assert.Empty(manager.Seen);
                    model.SearchText = "测试";
                    Assert.Contains(model.Rows, r => r.Name == "测试 mod.zip");
                    model.SearchText = "";
                    model.Rows.Single(r => r.Name == mod.Name).IsEnabled = false;
                    await Headless.WaitFor(() => model.ImportCommand.CanExecute(null), "toggle");
                    Assert.False((await client.ListAsync()).Mods[0].Enabled);
                    await client.ToggleAsync(state.Profile, mod);
                    await model.RefreshCommand.ExecuteAsync(null);
                    Assert.True(model.Rows.Single(r => r.Name == mod.Name).IsEnabled);
                    Assert.DoesNotContain("BeginImport", manager.Calls);
                    Assert.DoesNotContain("SetEnabled", manager.Calls);
                    await manager.UpdateSettingsAsync(manager.State!.Settings with { VortexCompatibility = false });
                    await Headless.WaitFor(() => !model.UsingVortex, "disable compatibility");
                    Assert.Equal(localCount, model.Rows.Count);
                    Assert.False(model.UsingVortex);
                    Assert.True(model.CanEdit);
                    await manager.UpdateSettingsAsync(manager.State!.Settings with { VortexCompatibility = true });
                    await Headless.WaitFor(() => model.UsingVortex, "enable again");
                    await model.PollVortexAsync();
                    Assert.Equal(localCount + 2, model.Rows.Count);
                    await CheckEditingAsync(client);
                    node.Kill();
                    await node.WaitForExitAsync(ct);
                    await model.RefreshCommand.ExecuteAsync(null);
                    Assert.True(model.VortexDisconnected);
                    Assert.False(model.ImportCommand.CanExecute(null));
                    Assert.False(model.LaunchCommand.CanExecute(null));
                }
                finally { window.Close(); }
            });
        }
        finally
        {
            if (!node.HasExited) node.Kill();
            dir.Delete(true);
        }
    }

    private static async Task CheckEditingAsync(VortexClient client)
    {
        var manager = new HookedManager(DemoOptions.Instant with { EmptyLibrary = true })
        {
            Adjust = s => s with { CanDelegateDeployment = true, Settings = s.Settings with { VortexCompatibility = true } }
        };
        var shell = new FakeShell();
        using var vm = new ViewModels.MainViewModel(manager, shell) { Vortex = client };
        await vm.StartAsync();
        await vm.PollVortexAsync();
        var first = vm.Rows.Single(r => r.Name == "原有 mod");
        vm.SelectOnly(first);
        Assert.True(vm.CanManage);
        Assert.True(vm.RenameSelectedCommand.CanExecute(null));
        Assert.True(vm.LinkSelectedCommand.CanExecute(null));
        Assert.True(vm.RemoveSelectedCommand.CanExecute(null));
        Assert.Equal(4, first.Row.Mod.TotalSize);
        shell.PromptAnswer = "重命名";
        await vm.RenameSelectedCommand.ExecuteAsync(null);
        Assert.Equal("重命名", first.Name);
        vm.Detail!.Notes = "记录";
        Assert.True(await vm.Detail.SaveNotesAsync());
        Assert.Equal("记录", (await client.ListAsync()).Mods[0].Notes);
        shell.PromptAnswer = "组";
        await vm.NewGroupCommand.ExecuteAsync(null);
        shell.PromptAnswer = "标记";
        await vm.NewTagCommand.ExecuteAsync(null);
        var saved = new VortexCatalog(client.CatalogPath, manager.State!);
        Assert.Contains(first.Id, Assert.Single(saved.Groups).ModIds);
        Assert.Contains("标记", saved.Tags(first.Row.Mod));
        await vm.UnlinkSelectedCommand.ExecuteAsync(null);
        Assert.Null(first.Row.Mod.Source.NexusModId);
        shell.PromptAnswer = "https://www.nexusmods.com/readyornot/mods/123";
        await vm.LinkSelectedCommand.ExecuteAsync(null);
        Assert.Equal(123, (await client.ListAsync()).Mods[0].NexusModId);
        await client.EditAsync("one", "link", "existing", new RonMods.Contracts.NexusLink(123, 456));
        await vm.PollVortexAsync();
        Assert.Equal(456, first.Row.Mod.Source.NexusFileId);
        Assert.Empty(first.Row.OverriddenBy);
        vm.SelectOnly(vm.Rows.Single(r => r.Id != first.Id));
        await vm.EnableSelectedCommand.ExecuteAsync(null);
        Assert.Single(first.Row.OverriddenBy);
        vm.SelectOnly(first);
        await (vm.MoveDownCommand.CanExecute(null) ? vm.MoveDownCommand : vm.MoveUpCommand).ExecuteAsync(null);
        Assert.Equal("existing", (await client.ListAsync()).Mods[1].Id);
        Assert.Single(first.Row.Overrides);
        await Assert.ThrowsAsync<IOException>(() => client.OrderAsync("one", ["existing", "new"], ["new", "existing"]));
        await vm.RemoveSelectedCommand.ExecuteAsync(null);
        Assert.Equal("new", Assert.Single((await client.ListAsync()).Mods).Id);
        Assert.Single(vm.Rows);
    }
}
