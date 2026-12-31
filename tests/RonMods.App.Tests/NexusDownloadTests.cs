using Avalonia.Controls;
using RonMods.App.Demo;
using RonMods.App.ViewModels;
using RonMods.Contracts;
using RonMods.Ui;
using RonMods.Nexus;

namespace RonMods.App.Tests;

public sealed class NexusDownloadTests : IDisposable, INexusLogins
{
    private const string Ours = "nxm://readyornot/mods/1/files/2?key=abc&expires=5&user_id=7", Second = "nxm://readyornot/mods/1/files/3", Other = "nxm://skyrim/mods/1/files/2";
    private readonly string _data = Path.Combine(Path.GetTempPath(), "ronmods-inbox-tests", Guid.NewGuid().ToString("N"));
    private readonly FakeShell _shell = new();
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public void Dispose() { if (Directory.Exists(_data)) Directory.Delete(_data, recursive: true); }
    public Task<NexusLogin?> GetAsync(CancellationToken ct) => Task.FromResult<NexusLogin?>(null);

    private async Task<(MainViewModel Model, HookedManager Manager)> StartAsync(bool taken = false, Func<ManagerState, ManagerState>? adjust = null)
    {
        var manager = new HookedManager { Adjust = adjust ?? (s => s) };
        var model = new MainViewModel(manager, _shell, isDirectory: _ => false) { NexusLinksWereTaken = taken };
        await model.StartAsync();
        await model.AutoCheck;
        return (model, manager);
    }

    private static int Count(HookedManager manager, string call) => manager.Calls.Count(c => c.StartsWith(call, StringComparison.Ordinal));

    // ---- from the link to the import ----

    [Fact]
    public Task A_link_is_downloaded_imported_and_tidied_up() => Headless.Run(async () =>
    {
        var (model, manager) = await StartAsync();
        await model.OpenLinkAsync(Ours);
        Assert.Equal(1, _shell.ImportWindows);
        Assert.Equal("Mod 2", Assert.Single(model.SelectedRows).Name);
        Assert.Equal(["/downloads/Mod 2.zip"], manager.Discarded);
        Assert.Empty(_shell.Errors);
        Assert.DoesNotContain("Apply", manager.Calls);
    });

    [Fact]
    public Task A_download_can_be_called_a_patch() => Headless.Run(async () =>
    {
        var (model, manager) = await StartAsync();
        await model.OpenLinkAsync(Ours);
        var first = Assert.Single(model.SelectedRows).Id;
        _shell.Import = s =>
        {
            var window = new RonMods.Dialogs.Import.ImportViewModel(s);
            Assert.True(window.ReplaceExisting);
            window.AddAsPatch = true;
            return window.BuildDecision();
        };
        await model.OpenLinkAsync(Ours);
        Assert.Equal((true, first, null), (manager.Committed[^1].AsPatch, manager.Committed[^1].PatchOf, manager.Replaced));
        Assert.Equal("Mod 2（补丁）", Assert.Single(model.SelectedRows).Name);
    });

    [Fact]
    public Task A_download_that_is_not_imported_is_kept_and_its_place_told() => Headless.Run(async () =>
    {
        var (model, manager) = await StartAsync();
        _shell.Import = _ => null;
        await model.OpenLinkAsync(Ours);
        Assert.Empty(manager.Discarded);
        Assert.Contains("/downloads/Mod 2.zip", model.ResultText);

        manager.Before = (call, _) => call == "CommitImport" ? throw new ManagerException("磁盘满了") : Task.CompletedTask;
        _shell.Import = s => new ImportDecision(ImportChoices.Defaults(s.Analysis), null);
        await model.OpenLinkAsync(Ours);
        Assert.Contains("磁盘满了", Assert.Single(_shell.Errors).Message);
        Assert.Empty(manager.Discarded);
    });

    [Fact]
    public Task A_failed_or_cancelled_download_opens_no_import() => Headless.Run(async () =>
    {
        var (model, manager) = await StartAsync();
        manager.Before = (call, _) => call.StartsWith("DownloadFromNexus", StringComparison.Ordinal) ? throw new ManagerException("链接已经过期") : Task.CompletedTask;
        await model.OpenLinkAsync(Ours);
        Assert.Equal(("没有下载成功", "链接已经过期"), Assert.Single(_shell.Errors));

        manager.Before = (call, ct) => call.StartsWith("DownloadFromNexus", StringComparison.Ordinal) ? Task.Delay(Timeout.Infinite, ct) : Task.CompletedTask;
        var download = model.OpenLinkAsync(Ours);
        await Headless.WaitFor(() => model.CancelCommand.CanExecute(null), "the download");
        model.CancelCommand.Execute(null);
        await download;
        Assert.Single(_shell.Errors);
        Assert.Equal(0, _shell.ImportWindows);
        Assert.True(model.CanEdit);
    });

    [Fact]
    public Task Links_wait_for_each_other_and_for_what_is_going_on() => Headless.Run(async () =>
    {
        var (model, manager) = await StartAsync();
        var gate = new TaskCompletionSource();
        manager.Before = (call, _) => call == "Refresh" ? gate.Task : Task.CompletedTask;
        var refresh = model.RefreshCommand.ExecuteAsync(null);
        var first = model.OpenLinkAsync(Ours);
        _ = model.OpenLinkAsync(Ours); // a double click
        _ = model.OpenLinkAsync(Second);
        await Headless.Settle();
        Assert.Equal(0, Count(manager, "DownloadFromNexus"));
        gate.SetResult();
        await refresh;
        await first;
        Assert.Equal(["DownloadFromNexus Nexus 1/2", "DownloadFromNexus Nexus 1/3"], manager.Calls.Where(c => c.StartsWith("DownloadFromNexus", StringComparison.Ordinal)));
        Assert.Equal(2, manager.Discarded.Count);
        // Later the same link is a new wish.
        await model.OpenLinkAsync(Ours);
        Assert.Equal(3, Count(manager, "DownloadFromNexus"));
    });

    [Fact]
    public Task Without_a_game_or_with_a_strange_link_it_is_said_why_nothing_happens() => Headless.Run(async () =>
    {
        var (model, manager) = await StartAsync();
        await model.OpenLinkAsync(Other);
        Assert.Contains("不是 Ready or Not", Assert.Single(_shell.Errors).Message);
        var (noGame, _) = await StartAsync(adjust: s => s with { Game = null });
        await noGame.OpenLinkAsync(Ours);
        Assert.Contains("先选择游戏文件夹", _shell.Errors[^1].Message);
        Assert.Equal(0, Count(manager, "DownloadFromNexus"));
    });

    [Fact]
    public Task Losing_the_links_is_told_until_it_is_dismissed() => Headless.Run(async () =>
    {
        var (without, _) = await StartAsync();
        Assert.DoesNotContain(without.Notices, n => n.Text.Contains("Handle Nexus Links"));
        var (model, _) = await StartAsync(taken: true);
        var notice = Assert.Single(model.Notices, n => n.Text.Contains("Handle Nexus Links"));
        notice.DismissCommand.Execute(null);
        Assert.DoesNotContain(model.Notices, n => n.Text.Contains("Handle Nexus Links"));
    });

    // ---- which program and which window ----

    private sealed class Keys : IProtocolKeys
    {
        public string? UserCommand { get; set; } = "\"C:\\Vortex\\Vortex.exe\" -d \"%1\"";
        public string? MachineCommand => null;
        public void Write(string command) => UserCommand = command;
        public void Delete() => UserCommand = null;
    }

    [Fact]
    public void Every_link_finds_its_program()
    {
        var passed = new List<string>();
        var sent = new List<string>();
        var links = new NexusLinks(_data, @"C:\Mirrorgun.exe", new Keys(), (_, arguments) => { passed.Add(arguments[^1]); return true; }, _ => true);
        links.TurnOn();
        var windowOpen = true;
        bool HandOver(INexusLogins? logins, params string[] args) => NexusFeature.HandOver(args, links, logins, _data, (_, link) => { if (windowOpen) sent.Add(link); return windowOpen; });

        Assert.False(HandOver(this));
        Assert.False(HandOver(this, "--nxm"));
        Assert.False(HandOver(this, "--demo", "--nxm", Ours));
        Assert.True(HandOver(this, "--nxm", Other));
        Assert.True(HandOver(this, "--nxm", Ours));
        windowOpen = false;
        Assert.False(HandOver(this, "--nxm", Ours));
        // An ordinary build cannot use any of them.
        Assert.True(HandOver(null, "--nxm", Ours));
        Assert.Equal([Other, Ours], passed);
        Assert.Equal([Ours], sent);
        // Nobody else to give it to: the window explains it.
        links.TurnOff();
        var alone = new NexusLinks(_data, @"C:\Mirrorgun.exe", new Keys { UserCommand = null }, (_, _) => true, _ => true);
        Assert.False(NexusFeature.HandOver(["--nxm", Other], alone, this, _data, (_, _) => false));
    }

    [Fact]
    public void Ordinary_builds_do_not_have_it() => Assert.Null(NexusFeature.FindLogins());

    [Fact]
    public async Task An_open_window_gets_the_links_of_new_starts()
    {
        Assert.False(await Task.Run(() => LinkInbox.Send(_data, Ours), Ct));
        using var inbox = new LinkInbox(_data);
        inbox.Listen();
        var got = new System.Collections.Concurrent.ConcurrentQueue<string>();
        await Eventually(() => LinkInbox.Send(_data, Ours));
        inbox.Take(Second);
        Assert.Empty(got);
        inbox.Open(got.Enqueue); // the window took a moment
        await Eventually(() => got.Count == 2);
        await Eventually(() => LinkInbox.Send(_data, Other));
        await Eventually(() => got.Count == 3);
        Assert.Equal([Ours, Second, Other], got);
        Assert.False(await Task.Run(() => LinkInbox.Send(_data + "-other", Ours), Ct));
    }

    [Fact]
    public async Task Rubbish_does_not_stop_the_inbox()
    {
        using var inbox = new LinkInbox(_data);
        var got = new System.Collections.Concurrent.ConcurrentQueue<string>();
        inbox.Open(got.Enqueue);
        inbox.Listen();
        Assert.False(await Task.Run(() => LinkInbox.Send(_data, new string('x', 40_000)), Ct));
        await Eventually(() => LinkInbox.Send(_data, Ours));
        await Eventually(() => !got.IsEmpty);
        Assert.Equal([Ours], got);
    }

    private static async Task Eventually(Func<bool> condition)
    {
        for (var i = 0; i < 50; i++)
        {
            if (await Task.Run(condition, Ct)) return;
            await Task.Delay(50, Ct);
        }
        Assert.Fail("It did not happen.");
    }

    [Fact]
    public Task The_window_opens_the_link_it_was_started_with() => Headless.Run(async () =>
    {
        var links = new NexusLinks(_data, @"C:\Mirrorgun.exe", new Keys(), (_, _) => true, _ => true);
        var feature = new NexusFeature(this, links, new LinkInbox(_data));
        feature.Inbox.Take(Ours);
        var manager = new HookedManager();
        var window = new MainWindow(manager, new DemoDialogs(), new DemoPageOpener(), nexus: feature);
        window.Show();
        try { await Headless.WaitFor(() => Count(manager, "DownloadFromNexus") == 1, "the download"); }
        finally { window.Close(); }
    });

    [Fact(DisplayName = "坏了的话：下载的压缩包里有文件没存进库，还是把它删了")]
    public Task An_archive_of_which_something_is_missing_in_the_library_is_kept() => Headless.Run(async () =>
    {
        var (model, manager) = await StartAsync();
        manager.LosesFiles = true;
        _shell.Import = s => new ImportDecision(ImportChoices.Defaults(s.Analysis), null);
        await model.OpenLinkAsync(Ours);
        Assert.Equal(1, Count(manager, "CommitImport"));
        Assert.Empty(manager.Discarded);
        Assert.Contains("/downloads/Mod 2.zip", model.ResultText);
    });
}
