using RonMods.App.Demo;
using RonMods.App.ViewModels;
using RonMods.Contracts;
using RonMods.Ui;

namespace RonMods.App.Tests;

public class NexusTests
{
    private const string Address = "https://www.nexusmods.com/readyornot/mods/8536";
    private readonly FakeShell _shell = new();

    private sealed class Clock : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = DateTimeOffset.UtcNow;
        public override DateTimeOffset GetUtcNow() => Now;
    }

    private async Task<(MainViewModel Model, HookedManager Manager)> StartAsync(DemoOptions? options = null)
    {
        var manager = new HookedManager(options);
        var model = new MainViewModel(manager, _shell, isDirectory: _ => false);
        await model.StartAsync();
        await model.AutoCheck;
        return (model, manager);
    }

    private static ModRowViewModel Row(MainViewModel model, string name) => model.Rows.First(r => r.Name.Contains(name));
    private static void Select(MainViewModel model, string name) => model.SelectOnly(Row(model, name));

    // ---- checking ----

    [Fact]
    public Task Quiet_check_marks_mods_and_the_filter_is_there_only_with_updates() => Headless.Run(async () =>
    {
        var (model, manager) = await StartAsync();
        Assert.Contains("CheckUpdates", manager.Calls);
        Assert.True(Row(model, "MK18").HasUpdate);
        Assert.True(Row(model, "真实枪声").MayHaveUpdate);
        Assert.False(Row(model, "真实枪声").HasUpdate);
        Assert.False(Row(model, "Hotel").HasUpdate || Row(model, "Hotel").MayHaveUpdate);
        Assert.Equal(string.Empty, model.ResultText);

        model.Filter = ModFilter.Updates;
        Assert.Equal(2, model.Rows.Count);

        manager.Adjust = s => s with { Updates = new Dictionary<Guid, UpdateInfo>() };
        await manager.RefreshAsync(TestContext.Current.CancellationToken);
        Assert.Equal(ModFilter.All, model.Filter);
        Assert.DoesNotContain(model.Filters, f => f.Filter == ModFilter.Updates);
        Assert.Equal(28, model.Rows.Count);
    });

    [Fact]
    public Task Quiet_check_runs_once_a_day_or_when_a_result_is_missing() => Headless.Run(async () =>
    {
        var clock = new Clock();
        async Task<bool> Checks(TimeSpan age, bool oneMissing)
        {
            var manager = new HookedManager();
            manager.Adjust = s => s with
            {
                Updates = s.Mods.Skip(oneMissing ? 1 : 0).ToDictionary(m => m.Mod.Id, m => new UpdateInfo(m.Mod.Id, UpdateStatus.UpToDate, null, null, clock.Now - age)),
            };
            var model = new MainViewModel(manager, _shell, isDirectory: _ => false, clock: clock);
            await model.StartAsync();
            await model.AutoCheck;
            return manager.Calls.Contains("CheckUpdates");
        }

        Assert.False(await Checks(TimeSpan.FromHours(23), oneMissing: false));
        Assert.True(await Checks(TimeSpan.FromHours(25), oneMissing: false));
        Assert.True(await Checks(TimeSpan.FromHours(1), oneMissing: true));
    });

    [Fact]
    public Task Switched_off_it_only_checks_when_asked() => Headless.Run(async () =>
    {
        var manager = new HookedManager { Adjust = s => s with { Settings = s.Settings with { AutoCheckMods = false }, Updates = new Dictionary<Guid, UpdateInfo>() } };
        var model = new MainViewModel(manager, _shell, isDirectory: _ => false);
        await model.StartAsync();
        await model.AutoCheck;
        Assert.DoesNotContain("CheckUpdates", manager.Calls);
        await model.CheckUpdatesCommand.ExecuteAsync(null);
        Assert.Contains("CheckUpdates", manager.Calls);
    });

    [Fact]
    public Task Offline_start_stays_silent_and_a_requested_check_answers_without_a_dialog() => Headless.Run(async () =>
    {
        var (model, _) = await StartAsync(DemoOptions.Instant with { Offline = true });
        Assert.Empty(_shell.Errors);
        Assert.Equal(string.Empty, model.ResultText);
        Select(model, "MK18");
        Assert.Equal("还没检查过。", model.Detail!.Nexus!.Headline);

        await model.CheckUpdatesCommand.ExecuteAsync(null);
        Assert.Empty(_shell.Errors);
        Assert.Contains("连不上 Nexus", model.ResultText);
    });

    [Fact]
    public Task Slow_check_blocks_nothing() => Headless.Run(async () =>
    {
        var manager = new HookedManager();
        var gate = new TaskCompletionSource();
        manager.Before = (call, _) => call == "CheckUpdates" ? gate.Task : Task.CompletedTask;
        var model = new MainViewModel(manager, _shell, isDirectory: _ => false);
        await model.StartAsync();

        Assert.True(model.CanEdit);
        Assert.False(model.IsBusy);
        await model.ApplyCommand.ExecuteAsync(null);
        Assert.False(model.HasPending);
        Assert.True(model.CanCloseNow);

        // Asking while the quiet check still runs waits for the same one.
        var asked = model.CheckUpdatesCommand.ExecuteAsync(null);
        gate.SetResult();
        await asked;
        Assert.Single(manager.Calls, "CheckUpdates");
        Assert.Equal("2 个 Mod 有更新，1 个可能有新版。", model.ResultText);
    });

    [Fact]
    public Task A_check_that_gets_no_answer_can_be_stopped_and_never_overwrites_later_messages() => Headless.Run(async () =>
    {
        var manager = new HookedManager();
        manager.Before = (call, ct) => call == "CheckUpdates" ? Task.Delay(Timeout.Infinite, ct) : Task.CompletedTask;
        var model = new MainViewModel(manager, _shell, isDirectory: _ => false);
        await model.StartAsync();
        Assert.True(model.IsCheckingUpdates);
        Assert.True(model.CanEdit);

        var asked = model.CheckUpdatesCommand.ExecuteAsync(null);
        model.StopCheckingUpdatesCommand.Execute(null);
        await asked;
        Assert.False(model.IsCheckingUpdates);
        Assert.Equal("已停止检查更新。", model.ResultText);

        asked = model.CheckUpdatesCommand.ExecuteAsync(null);
        await model.ApplyCommand.ExecuteAsync(null);
        var applied = model.ResultText;
        model.StopCheckingUpdatesCommand.Execute(null);
        await asked;
        Assert.Equal(applied, model.ResultText);
        Assert.Empty(_shell.Errors);
    });

    [Fact]
    public Task Old_results_are_not_passed_off_as_new() => Headless.Run(async () =>
    {
        var (model, manager) = await StartAsync();
        manager.Adjust = s => s with { Updates = s.Updates.ToDictionary(u => u.Key, u => u.Value with { CheckedAt = u.Value.CheckedAt.AddDays(-3) }) };
        await model.CheckUpdatesCommand.ExecuteAsync(null);
        Assert.Contains("以前的结果", model.ResultText);
    });

    // ---- wording ----

    private static ModPackage Mod(string? version = "1.2", int? page = 5) =>
        new(Guid.NewGuid(), "x", "x", version, new ModSource(null, null, page, null, null), DateTimeOffset.Now, [], null);

    private static NexusFile File(string? version, long size = 0) =>
        new(9, 5, "Main file", version, NexusFileCategory.Main, new DateTimeOffset(2026, 12, 18, 12, 0, 0, TimeSpan.Zero), size, null, null);

    private static NexusInfo Info(ModPackage mod, UpdateStatus status, NexusFile? current = null, NexusFile? candidate = null) =>
        NexusInfo.Of(mod, new UpdateInfo(mod.Id, status, current, candidate, new DateTimeOffset(2026, 12, 22, 12, 0, 0, TimeSpan.Zero)));

    [Fact]
    public void Update_names_both_versions_and_unknown_facts_are_left_out()
    {
        Assert.Equal("有新版 1.3，你装的是 1.2。", Info(Mod(), UpdateStatus.UpdateAvailable, File("1.2"), File("1.3")).Headline);
        Assert.Equal("有新版 1.3。", Info(Mod(version: null), UpdateStatus.UpdateAvailable, File(null), File("1.3")).Headline);
        Assert.Equal("有更新的文件：Main file。", Info(Mod(), UpdateStatus.UpdateAvailable, File("1.2"), File(null)).Headline);
        Assert.Equal("有更新的文件：Main file。", Info(Mod(), UpdateStatus.UpdateAvailable, File("1.2"), File("1.2")).Headline);

        Assert.Equal("2026-12-18 上传", Info(Mod(), UpdateStatus.UpdateAvailable, null, File("1.3")).FileLine);
        Assert.Equal("2026-12-18 上传 · 2.0 MB", Info(Mod(), UpdateStatus.UpdateAvailable, null, File("1.3", 2 * 1024 * 1024)).FileLine);
    }

    [Fact]
    public void Uncertain_answers_are_worded_as_such()
    {
        Assert.Equal("已是最新。", Info(Mod(), UpdateStatus.UpToDate, File("1.2")).Headline);
        Assert.Equal("没认出你装的是哪个文件，没有发现更新的文件。", Info(Mod(), UpdateStatus.UpToDate).Headline);
        Assert.StartsWith("可能有新版", Info(Mod(), UpdateStatus.MaybeNewer).Headline);
        var gone = Info(Mod(), UpdateStatus.PageGone);
        Assert.Contains("隐藏或删除", gone.Headline);
        Assert.False(gone.CanOpen);
        Assert.Contains("上次检查 2026-12-22", gone.Footnote);

        var never = NexusInfo.Of(Mod(), null);
        Assert.Equal("还没检查过。", never.Headline);
        Assert.DoesNotContain("上次检查", never.Footnote);
        Assert.False(NexusInfo.Of(Mod(page: null), null).IsLinked);
    }

    // ---- pages ----

    [Fact]
    public Task Only_nexus_pages_are_opened() => Headless.Run(async () =>
    {
        var (model, manager) = await StartAsync();
        Select(model, "MK18");
        await model.OpenSelectedPageCommand.ExecuteAsync(null);
        Assert.Equal("https://www.nexusmods.com/readyornot/mods/3467?tab=files&file_id=34671", Assert.Single(_shell.Opened).AbsoluteUri);
        Assert.Contains("拖进这个窗口", model.ResultText);

        foreach (var bad in new[] { "http://www.nexusmods.com/x", "https://www.nexusmods.com.example.com/x", "https://user@www.nexusmods.com/x", "https://www.nexusmods.com:444/x", "file:///c:/x.exe" })
        {
            manager.Page = new Uri(bad);
            await model.OpenSelectedPageCommand.ExecuteAsync(null);
        }
        Assert.Single(_shell.Opened);
        Assert.Equal(5, _shell.Errors.Count);
    });

    /// <summary>Only while the links really come here; elsewhere the player would wait for a file that went to another program.</summary>
    [Theory]
    [InlineData(null, "?tab=files&file_id=34671", "拖进")]
    [InlineData(false, "?tab=files&file_id=34671", "拖进")]
    [InlineData(true, "?tab=files&file_id=34671&nmm=1", "Mod Manager Download")]
    public Task The_page_offers_the_download_that_comes_here(bool? taken, string address, string told) => Headless.Run(async () =>
    {
        var manager = new HookedManager();
        using var model = new MainViewModel(manager, _shell, isDirectory: _ => false) { TakesNexusLinks = taken is { } on ? () => on : null };
        await model.StartAsync();
        await model.AutoCheck;
        Select(model, "MK18");
        await model.OpenSelectedPageCommand.ExecuteAsync(null);
        Assert.Equal("https://www.nexusmods.com/readyornot/mods/3467" + address, Assert.Single(_shell.Opened).AbsoluteUri);
        Assert.Contains(told, model.ResultText);
    });

    [Fact]
    public Task Browser_that_does_not_open_leaves_the_address_to_copy() => Headless.Run(async () =>
    {
        var (model, _) = await StartAsync();
        _shell.BrowserWorks = false;
        Select(model, "MK18");
        await model.OpenSelectedPageCommand.ExecuteAsync(null);
        Assert.Contains("https://www.nexusmods.com/readyornot/mods/3467", Assert.Single(_shell.Errors).Message);
    });

    // ---- addresses ----

    [Fact]
    public Task Ctrl_v_reacts_only_to_a_nexus_address() => Headless.Run(async () =>
    {
        var (model, manager) = await StartAsync();
        foreach (var text in new[] { null, "", "MK18", "https://example.com/readyornot/mods/1", Address + "\nhttps://example.com" })
        {
            _shell.Clipboard = text;
            await model.PasteFromClipboardAsync();
        }
        Assert.DoesNotContain("LookupNexus", manager.Calls);

        _shell.Clipboard = $" {Address} ";
        _shell.Nexus = _ => new NexusDecision(NexusAction.OpenPage, null);
        await model.PasteFromClipboardAsync();
        Assert.Contains("LookupNexus", manager.Calls);
        Assert.Equal("简洁 HUD", Assert.Single(_shell.Linkable).Name);
        Assert.Single(_shell.Opened);
    });

    [Fact]
    public Task Pasted_address_can_link_a_mod_that_is_there_already() => Headless.Run(async () =>
    {
        var (model, manager) = await StartAsync();
        var hud = Row(model, "简洁 HUD");
        _shell.Clipboard = Address;
        _shell.PromptAnswer = Address;
        _shell.Nexus = _ => new NexusDecision(NexusAction.Link, hud.Id);
        await model.PasteAddressCommand.ExecuteAsync(null);

        Assert.Equal(Address, _shell.PromptInitial);
        Assert.NotNull(_shell.PromptRule!("随便写的"));
        Assert.Equal(8536, hud.Row.Mod.Source.NexusModId);
        Assert.Equal("简洁 HUD", model.Detail!.Name);
        Assert.Equal(2, manager.Calls.Count(c => c == "CheckUpdates"));
        Assert.Contains("已关联", model.ResultText);
    });

    [Fact]
    public Task Address_the_manager_refuses_is_explained() => Headless.Run(async () =>
    {
        var (model, _) = await StartAsync();
        _shell.PromptAnswer = "https://www.nexusmods.com/skyrim/mods/1";
        await model.PasteAddressCommand.ExecuteAsync(null);
        Assert.Contains("不是 Ready or Not", Assert.Single(_shell.Errors).Message);
        Assert.True(model.CanEdit);
    });

    [Fact]
    public Task Link_can_be_changed_and_removed_in_the_detail_panel() => Headless.Run(async () =>
    {
        var (model, _) = await StartAsync();
        Select(model, "MK18");
        _shell.PromptAnswer = Address;
        await model.LinkSelectedCommand.ExecuteAsync(null);
        Assert.Contains("8536", model.Detail!.Nexus!.Footnote);

        _shell.Confirm = false;
        await model.UnlinkSelectedCommand.ExecuteAsync(null);
        Assert.True(model.Detail.Nexus!.IsLinked);
        _shell.Confirm = true;
        await model.UnlinkSelectedCommand.ExecuteAsync(null);
        Assert.False(model.Detail.Nexus!.IsLinked);
        Assert.False(Row(model, "MK18").HasUpdate);
    });
}
