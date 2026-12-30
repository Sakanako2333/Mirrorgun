using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.VisualTree;
using RonMods.App.Demo;
using RonMods.App.ViewModels;
using RonMods.Contracts;

namespace RonMods.App.Tests;

/// <summary>The page over the whole window while mods from Vortex are in the game.</summary>
public class LockPageTests
{
    /// <summary>All there is in the library has come from there.</summary>
    private bool _mayMigrate = true;
    private static readonly string[] Buttons = ["CheckVortexButton", "MigrateButton", "IgnoreVortexButton", "LockSettingsButton"];

    private bool _deployed = true;

    private async Task<(MainWindow Window, HookedManager Manager)> OpenAsync()
    {
        var manager = new HookedManager
        {
            Adjust = s => _deployed ? s with { Settings = _mayMigrate ? s.Settings with { MigratedMods = [.. s.Mods.Select(m => m.Mod.Id)] } : s.Settings, Environment = s.Environment with { Findings = [.. s.Environment.Findings, new(EnvironmentFindingKind.VortexManaged, IssueSeverity.Warning, "", ["vortex.deployment.json"])] } } : s,
        };
        var window = new MainWindow(manager, new DemoDialogs(), new DemoPageOpener()) { Width = 1000, Height = 640 };
        window.Show();
        await Headless.WaitFor(() => window.Model.State is not null, "start");
        await Headless.Settle();
        return (window, manager);
    }

    private static async Task Press(MainWindow window, PhysicalKey key, RawInputModifiers modifiers = RawInputModifiers.None)
    {
        window.KeyPressQwerty(key, modifiers);
        window.KeyReleaseQwerty(key, modifiers);
        await Headless.Settle();
    }

    private static Control? Focused(MainWindow window) => window.FocusManager?.GetFocusedElement() as Control;

    [Fact]
    public Task Only_the_lock_page_can_be_seen_and_pressed() => Headless.Run(async () =>
    {
        var (window, _) = await OpenAsync();
        var page = window.Find<Border>("LockPage")!;
        Assert.True(page.IsEffectivelyVisible);
        Assert.Equal(window.ClientSize, page.Bounds.Size);
        // Whatever is under the mouse belongs to the page, everywhere in the window.
        for (var x = 5; x < window.ClientSize.Width; x += 45)
            for (var y = 5; y < window.ClientSize.Height; y += 45)
                Assert.True(window.GetVisualAt(new Point(x, y)) is { } hit && (hit == page || page.IsVisualAncestorOf(hit)), $"{x}, {y}");
        foreach (var name in Buttons) Assert.True(window.Find<Button>(name) is { IsEffectivelyVisible: true, IsEffectivelyEnabled: true }, name);
        foreach (var name in new[] { "SettingsButton", "ImportButton", "LaunchButton", "MoreButton", "ApplyButton" }) Assert.False(window.Find<Button>(name)!.IsEffectivelyEnabled, name);
        window.Model.Dispose();
        window.Hide();
    });

    /// <summary>Somebody who has mods here already cannot bring over more, so nothing on the page sends them there.</summary>
    [Fact]
    public Task Without_a_migration_there_is_no_button_for_it() => Headless.Run(async () =>
    {
        _mayMigrate = false;
        var (window, _) = await OpenAsync();
        Assert.False(window.Find<Button>("MigrateButton")!.IsEffectivelyVisible);
        Assert.True(window.Find<Button>("CheckVortexButton")!.IsEffectivelyVisible);
        window.Model.Dispose();
        window.Hide();
    });

    [Fact]
    public Task The_keyboard_stays_on_the_page() => Headless.Run(async () =>
    {
        var (window, manager) = await OpenAsync();
        Assert.Equal("CheckVortexButton", Focused(window)?.Name);
        var seen = new HashSet<string?>();
        for (var i = 0; i < 12; i++)
        {
            await Press(window, PhysicalKey.Tab);
            seen.Add(Focused(window)?.Name);
        }
        Assert.Equal(Buttons.Order(), seen.Order());

        var calls = manager.Calls.Count;
        await Press(window, PhysicalKey.F, RawInputModifiers.Control);
        await Press(window, PhysicalKey.V, RawInputModifiers.Control);
        await Press(window, PhysicalKey.I, RawInputModifiers.Control);
        await Press(window, PhysicalKey.Delete);
        Assert.Contains(Focused(window)?.Name, Buttons);
        Assert.False(window.Model.ImportCommand.CanExecute(null));
        Assert.Empty(window.OwnedWindows);
        Assert.Equal(calls, manager.Calls.Count);
        window.Model.Dispose();
        window.Hide();
    });

    [Fact]
    public Task Files_cannot_be_dropped_on_it() => Headless.Run(async () =>
    {
        var (window, manager) = await OpenAsync();
        var data = new DataTransfer();
        data.Add(DataTransferItem.CreateFile(await window.StorageProvider.TryGetFileFromPathAsync(new Uri(typeof(LockPageTests).Assembly.Location)) ?? throw new InvalidOperationException()));
        var at = new Point(500, 300);
        window.DragDrop(at, Avalonia.Input.Raw.RawDragEventType.DragEnter, data, DragDropEffects.Copy);
        window.DragDrop(at, Avalonia.Input.Raw.RawDragEventType.DragOver, data, DragDropEffects.Copy);
        await Headless.Settle();
        Assert.False(window.Find<Border>("DropOverlay")!.IsVisible);
        window.DragDrop(at, Avalonia.Input.Raw.RawDragEventType.Drop, data, DragDropEffects.Copy);
        await Headless.Settle();
        Assert.DoesNotContain("BeginImport", manager.Calls);

        // The same without the lock, so that the drop above would have counted.
        _deployed = false;
        await window.Model.RefreshCommand.ExecuteAsync(null);
        await Headless.Settle();
        window.DragDrop(at, Avalonia.Input.Raw.RawDragEventType.DragOver, data, DragDropEffects.Copy);
        window.DragDrop(at, Avalonia.Input.Raw.RawDragEventType.Drop, data, DragDropEffects.Copy);
        await Headless.WaitFor(() => manager.Calls.Contains("BeginImport"), "the import");
        window.Model.Dispose();
        foreach (var dialog in window.OwnedWindows.ToList()) dialog.Close();
        window.Hide();
    });

    [Fact]
    public Task It_says_that_an_interrupted_run_waits() => Headless.Run(async () =>
    {
        var (window, manager) = await OpenAsync();
        var note = window.Find<TextBlock>("InterruptedNote")!;
        Assert.False(note.IsVisible);
        var plain = manager.Adjust!;
        manager.Adjust = s => plain(s) with { InterruptedRunWaits = true };
        await window.Model.RefreshCommand.ExecuteAsync(null);
        await Headless.Settle();
        Assert.True(note.IsEffectivelyVisible);
        window.Model.Dispose();
        window.Hide();
    });

    [Fact]
    public Task After_the_purge_the_window_opens_and_works_again() => Headless.Run(async () =>
    {
        var (window, _) = await OpenAsync();
        await window.Model.RefreshCommand.ExecuteAsync(null);
        await Headless.Settle();
        Assert.True(window.Model.IsVortexLocked);
        Assert.Contains("还在游戏里", window.Model.ResultText);

        _deployed = false;
        // The records are gone, and the player comes back to this window.
        await window.Model.LookForPurgeAsync();
        await Headless.Settle();
        Assert.False(window.Find<Border>("LockPage")!.IsVisible);
        Assert.True(window.Find<Button>("ImportButton")!.IsEffectivelyEnabled);
        Assert.IsType<ListBoxItem>(Focused(window));
        await Press(window, PhysicalKey.ArrowDown);
        Assert.Single(window.Model.SelectedRows);
        window.Model.Dispose();
        window.Hide();
    });

    [Fact]
    public Task What_takes_a_while_shows_its_progress_and_can_be_cancelled() => Headless.Run(async () =>
    {
        var (window, manager) = await OpenAsync();
        manager.Before = (call, ct) => call == "Apply" ? Task.Delay(Timeout.Infinite, ct) : Task.CompletedTask;
        _deployed = false;
        await window.Model.RefreshCommand.ExecuteAsync(null);
        _ = window.Model.ApplyCommand.ExecuteAsync(null);
        _deployed = true;
        await manager.RefreshAsync(TestContext.Current.CancellationToken);
        await Headless.Settle();
        var cancel = window.Find<Button>("LockCancelButton")!;
        Assert.True(cancel is { IsEffectivelyVisible: true, IsEffectivelyEnabled: true });
        cancel.Command!.Execute(null);
        await Headless.WaitFor(() => !window.Model.IsBusy, "the end");
        window.Model.Dispose();
        window.Hide();
    });

    /// <summary>The second reason for the lock: the mods of Vortex are here, and others lie in the game.</summary>
    [Fact]
    public Task What_was_put_in_by_hand_has_its_own_page() => Headless.Run(async () =>
    {
        var asked = true;
        var manager = new HookedManager { Adjust = s => s with { HandPlaced = 3, Settings = s.Settings with { MigratedMods = [.. s.Mods.Select(m => m.Mod.Id)], RestoreAfterMigration = true, AsksForHandPlaced = asked } } };
        var window = new MainWindow(manager, new DemoDialogs(), new DemoPageOpener()) { Width = 1000, Height = 640 };
        window.Show();
        await Headless.WaitFor(() => window.Model.State is not null, "start");
        await Headless.Settle();
        Assert.True(window.Find<Border>("LockPage")!.IsEffectivelyVisible && window.Find<Control>("HandPlacedPage")!.IsEffectivelyVisible);
        Assert.Contains("3 个", window.Model.HandPlacedText);
        foreach (var name in Buttons.Append("ImportButton").Append("LaunchButton")) Assert.False(window.Find<Button>(name) is { IsEffectivelyVisible: true, IsEffectivelyEnabled: true }, name);
        Assert.Equal("TakeOverHereButton", Focused(window)?.Name);
        await Press(window, PhysicalKey.Tab);
        Assert.Equal("DeclineHandPlacedButton", Focused(window)?.Name);
        await Press(window, PhysicalKey.V, RawInputModifiers.Control);
        Assert.DoesNotContain("BeginImport", manager.Calls);
        asked = false;
        await window.Model.RefreshCommand.ExecuteAsync(null);
        await Headless.Settle();
        Assert.False(window.Find<Border>("LockPage")!.IsVisible);
        window.Model.Dispose();
        window.Hide();
    });
}
