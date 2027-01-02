using Avalonia.Controls;
using RonMods.App.ViewModels;
using RonMods.Contracts;
using RonMods.Library;

namespace RonMods.App.Tests;

public sealed class DiscardPendingUiTests
{
    private sealed class RealPaths(string root) : IAppPaths
    {
        public string DataRoot => Path.Combine(root, "data");
        public string DefaultLibraryRoot(string? gameRoot) => Path.Combine(root, "lib");
        public string GameLocalAppData => Path.Combine(root, "local");
        public string? OnlyInside => root;
    }

    [Fact]
    public Task Discard_button_appears_on_pending_toggle_and_reverts_in_real_window() => Headless.Run(async () =>
    {
        var root = Path.Combine(Path.GetTempPath(), "ronmods-app-discard", Guid.NewGuid().ToString("N"));
        try
        {
            var game = Path.Combine(root, "Ready Or Not");
            Directory.CreateDirectory(Path.Combine(game, "ReadyOrNot", "Content", "Paks"));
            Directory.CreateDirectory(Path.Combine(game, "ReadyOrNot", "Binaries", "Win64"));
            File.WriteAllBytes(Path.Combine(game, "ReadyOrNot", "Binaries", "Win64", "ReadyOrNot-Win64-Shipping.exe"), "MZ"u8.ToArray());

            var paths = new RealPaths(root);
            var store = new ModStore(paths);
            store.Load();
            store.SaveSettings(store.Settings with { GameRoot = game });
            var stage = store.CreateStagingFolder();
            File.WriteAllBytes(Path.Combine(stage, "mod_P.pak"), "pak-data"u8.ToArray());
            var mod = store.AddMod(stage, "TestMod", "1.0", new ModSource("mod.zip", null, null, null, null),
                [new ModFile("mod_P.pak", FileKind.Pak, InstallTarget.Create(TargetRoot.Game, $"{GameFolders.ManagedPaks}/mod_P.pak"), 8, true)], enable: false);

            var manager = Composition.CreateManager(paths, store: store);
            var window = new MainWindow(manager, new Demo.DemoDialogs(), new Demo.DemoPageOpener()) { Width = 1000, Height = 640 };
            window.Show();
            await Headless.WaitFor(() => window.Model.State is not null, "start");

            var discard = window.Find<Button>("DiscardButton")!;
            var review = window.Find<Button>("ReviewButton")!;
            var apply = window.Find<Button>("ApplyButton")!;

            Assert.False(window.Model.ShowPendingBar);
            Assert.False(discard.IsEffectivelyVisible);

            // Toggle mod on -> pending bar and DiscardButton appear.
            window.Model.Rows.Single(r => r.Id == mod.Id).IsEnabled = true;
            await Headless.WaitFor(() => window.Model.ShowPendingBar && window.Model.CanDiscardPending, "pending");
            Assert.True(discard.IsEffectivelyVisible);
            Assert.True(discard.IsEffectivelyEnabled);
            Assert.True(review.IsEffectivelyVisible);
            Assert.True(apply.IsEffectivelyVisible);
            Assert.Equal("取消", discard.Content);

            // Execute DiscardPendingCommand -> mod reverts to off and pending bar disappears.
            await window.Model.DiscardPendingCommand.ExecuteAsync(null);
            await Headless.Settle();

            Assert.False(window.Model.ShowPendingBar);
            Assert.False(window.Model.CanDiscardPending);
            Assert.False(discard.IsEffectivelyVisible);
            Assert.False(window.Model.Rows.Single(r => r.Id == mod.Id).IsEnabled);
            Assert.Equal("已取消未应用的改动。", window.Model.ResultText);

            window.Close();
        }
        finally
        {
            try { Directory.Delete(root, recursive: true); } catch (IOException) { }
        }
    });
}
