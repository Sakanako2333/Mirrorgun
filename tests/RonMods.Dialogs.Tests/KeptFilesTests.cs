using RonMods.Contracts;
using RonMods.Dialogs.Settings;
using RonMods.Dialogs.Shell;

namespace RonMods.Dialogs.Tests;

/// <summary>What the settings offer for things nobody deletes by itself, and for tools that come in their newest version.</summary>
public class KeptFilesTests
{
    private sealed class Host(bool confirm = true) : ISettingsHost
    {
        public List<string> Asked { get; } = [];
        public List<string> Opened { get; } = [];
        public Task<string?> PickFolderAsync(string title, string? startFolder) => Task.FromResult<string?>(null);
        public Task<bool> OpenFolderAsync(string folder) { Opened.Add(folder); return Task.FromResult(true); }
        public Task ShowFullResetAsync() => Task.CompletedTask;
        public bool CanOpenPages => true;
        public Task<bool> OpenPageAsync(Uri page) => Task.FromResult(true);
        public Task<bool> ConfirmAsync(string title, string message, string confirmText) { Asked.Add(message); return Task.FromResult(confirm); }
    }

    private sealed class Logs(int files) : IProgramLogs
    {
        /// <summary>Another program holds this many.</summary>
        public int Held { get; init; }
        private int _files = files;
        public (int Files, long Size) Old => (_files, _files * 1024L * 1024);
        public int Clear() { var gone = _files - Held; _files = Held; return gone; }
    }

    private static FakeManager WithOldFiles(int stay = 0)
    {
        var manager = new FakeManager { StayAside = stay };
        manager.State = manager.State! with { SetAside = Samples.SetAside(), Superseded = Samples.Superseded() };
        return manager;
    }

    [Fact]
    public void Every_batch_is_called_by_its_files_and_has_its_time_size_and_number()
    {
        var model = new SettingsViewModel(WithOldFiles(), new Host());
        Assert.True(model.HasSuperseded);
        var row = model.Superseded[0];
        Assert.Equal("SFX_Weapons.bank、Map_WorldGen_155543.sav", row.Title);
        Assert.Matches(@"^2 个文件 · 310 MB · 2026-12-\d\d \d\d:\d\d$", row.Detail);
        // As the player knows the places, not as the folders are called in there.
        Assert.Equal("ReadyOrNot\\Content\\FMOD\\Desktop\\SFX_Weapons.bank\n%LocalAppData%\\ReadyOrNot\\Saved\\SaveGames\\Map_WorldGen_155543.sav", row.FilesTip);
        Assert.False(new SettingsViewModel(new FakeManager(), new Host()).HasSuperseded);

        string TitleOf(params string[] files) => new SetAsideRow(new("x", DateTimeOffset.Now, files, 1, "x")).Title;
        const string mods = "ReadyOrNot/Binaries/Win64/ue4ss/Mods/";
        Assert.Equal("脚本 WeaponsFree、version.dll", TitleOf(mods + "WeaponsFree/Scripts/main.lua", mods + "WeaponsFree/enabled.txt", "ReadyOrNot/Binaries/Win64/version.dll"));
        Assert.Equal("a.pak、b.pak、c.pak 等", TitleOf("ReadyOrNot/Content/Paks/a.pak", "ReadyOrNot/Content/Paks/b.pak", "ReadyOrNot/Content/Paks/c.pak", "ReadyOrNot/Content/Paks/d.pak"));
    }

    [Fact]
    public async Task Both_kinds_are_opened_put_back_and_deleted_each_in_its_own_way()
    {
        var manager = WithOldFiles();
        var host = new Host();
        var model = new SettingsViewModel(manager, host);
        await model.OpenSetAsideCommand.ExecuteAsync(model.Superseded[0]);
        Assert.Equal([Samples.Superseded()[0].Folder], host.Opened);

        // The same run can have left one of each kind, with one id.
        await model.DeleteSetAsideCommand.ExecuteAsync(model.Superseded.Single(r => r.Id == "a"));
        Assert.Equal(["delete superseded a"], manager.Calls);
        Assert.Equal((2, 1), (model.SetAside.Count, model.Superseded.Count));
        Assert.Contains("不能恢复", Assert.Single(host.Asked));
        Assert.Equal((Tone.Success, false), (model.SupersededMessage.Tone, model.SetAsideMessage.HasText));

        await model.DeleteSetAsideCommand.ExecuteAsync(model.SetAside.Single(r => r.Id == "a"));
        Assert.Equal("delete set aside a", manager.Calls[^1]);
        await model.PutBackCommand.ExecuteAsync(model.Superseded[0]);
        Assert.Equal("putback superseded c", manager.Calls[^1]);
        Assert.False(model.HasSuperseded);
        Assert.Equal(Tone.Success, model.SupersededMessage.Tone);
    }

    [Fact]
    public async Task Nothing_is_deleted_without_a_yes_and_what_stays_after_putting_back_is_said()
    {
        var manager = WithOldFiles(stay: 1);
        var model = new SettingsViewModel(manager, new Host(confirm: false));
        await model.DeleteSetAsideCommand.ExecuteAsync(model.Superseded[0]);
        await model.DeleteSetAsideCommand.ExecuteAsync(model.SetAside[0]);
        Assert.Empty(manager.Calls);

        await model.PutBackCommand.ExecuteAsync(model.Superseded[0]);
        Assert.Equal(Tone.Warning, model.SupersededMessage.Tone);
        Assert.Contains("没有放回", model.SupersededMessage.Text);
    }

    [Fact]
    public async Task What_the_player_put_there_is_listed_in_the_question_and_goes_along()
    {
        var manager = WithOldFiles();
        manager.Added = ["files/my notes.txt", "backup/old.pak"];
        var refused = new Host(confirm: false);
        var model = new SettingsViewModel(manager, refused);
        await model.DeleteSetAsideCommand.ExecuteAsync(model.SetAside.Single(r => r.Id == "b"));
        Assert.Contains("2 个文件不是管理器移出来的", Assert.Single(refused.Asked));
        Assert.Contains("files\\my notes.txt\nbackup\\old.pak", refused.Asked[0]);
        Assert.Empty(manager.Calls);

        var host = new Host();
        model = new SettingsViewModel(manager, host);
        await model.DeleteSetAsideCommand.ExecuteAsync(model.SetAside.Single(r => r.Id == "b"));
        Assert.Equal(["delete set aside b|files/my notes.txt|backup/old.pak"], manager.Calls);
        Assert.Equal("已删除 5 个文件。", model.SetAsideMessage.Text);

        manager.Added = [];
        await model.DeleteSetAsideCommand.ExecuteAsync(model.SetAside[0]);
        Assert.DoesNotContain("不是管理器移出来的", host.Asked[1]);
    }

    /// <summary>For what was replaced there is no list of our own files, so the question names every single one, and one that comes later stops it.</summary>
    [Fact]
    public async Task Every_replaced_file_is_named_before_it_is_deleted()
    {
        var manager = WithOldFiles();
        var many = Enumerable.Range(1, 40).Select(i => $"Game/ReadyOrNot/Content/Paks/file{i}.pak").ToList();
        manager.State = manager.State! with { Superseded = [manager.State.Superseded[0] with { Files = many }] };
        manager.JustAdded = "mine.zip";
        var id = manager.State.Superseded[0].Id;
        var host = new Host();
        var model = new SettingsViewModel(manager, host);
        await model.DeleteSetAsideCommand.ExecuteAsync(model.Superseded[0]);
        foreach (var name in many) Assert.Contains(name["Game/".Length..].Replace('/', '\\'), host.Asked[0]);
        Assert.Empty(manager.Calls);
        Assert.Equal(Tone.Danger, model.SupersededMessage.Tone);

        // Asked again, the new one is there to be seen.
        await model.DeleteSetAsideCommand.ExecuteAsync(model.Superseded[0]);
        Assert.Contains("mine.zip", host.Asked[1]);
        Assert.Equal("delete superseded " + id, Assert.Single(manager.Calls));
    }

    [Fact]
    public async Task Logs_are_cleared_with_one_button_that_says_how_much_there_is()
    {
        Assert.False(new SettingsViewModel(new FakeManager(), new Host()).HasLogs);
        var model = new SettingsViewModel(new FakeManager(), new Host(), logs: new Logs(3));
        Assert.Contains("3 个文件，共 3 MB", model.LogsText);
        await model.ClearLogsCommand.ExecuteAsync(null);
        Assert.Equal((Tone.Success, "已清除 3 个文件。"), (model.LogsMessage.Tone, model.LogsMessage.Text));
        Assert.Contains("没有可以清除", model.LogsText);
        Assert.False(model.ClearLogsCommand.CanExecute(null));

        var held = new SettingsViewModel(new FakeManager(), new Host(), logs: new Logs(3) { Held = 1 });
        await held.ClearLogsCommand.ExecuteAsync(null);
        Assert.Equal(Tone.Warning, held.LogsMessage.Tone);
        Assert.Contains("还有 1 个文件", held.LogsMessage.Text);
    }

    [Fact]
    public async Task The_check_for_new_mods_is_a_setting_of_its_own()
    {
        var manager = new FakeManager();
        var model = new SettingsViewModel(manager, new Host());
        Assert.True(model.AutoCheckMods);
        model.AutoCheckMods = false;
        await Task.Yield();
        Assert.Equal((false, true), (manager.State!.Settings.AutoCheckMods, manager.State.Settings.AutoUpdate));
        Assert.False(new SettingsViewModel(manager, new Host()).AutoCheckMods);
    }

    // ---- UE4SS and ronbank in their newest version ----

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task An_untested_version_is_only_downloaded_after_a_yes(bool yes)
    {
        var manager = SamplesUe4ss.Manager(SamplesUe4ss.Status());
        manager.Latest = new("UE4SS", "4.1.0", "UE4SS_v4.1.0.zip", "https://github.com/x", "", 1, IsKnown: false);
        var host = new Host(yes);
        var model = new SettingsViewModel(manager, host);
        await model.DownloadUe4ssCommand.ExecuteAsync(null);
        Assert.Contains("4.1.0", Assert.Single(host.Asked));
        Assert.Contains("没有试过", host.Asked[0]);
        Assert.Equal(yes ? ["find ue4ss", "download ue4ss"] : ["find ue4ss"], manager.Calls);
        Assert.Equal(yes, model.HasOwnUe4ss);
        Assert.Equal(yes ? "UE4SS 4.1.0 已就绪。有启用的 Mod 需要它时，点“应用”会一起装进游戏。" : "", model.Ue4ssMessage.Text);
        // The newer one is not offered to be replaced.
        Assert.Equal(!yes, model.CanDownloadUe4ss);

        manager = SamplesRonbank.Manager(new(RonbankFound.None, null, 1));
        manager.Latest = new("ronbank", "0.2.0", "ronbank-loader-0.2.0.zip", "https://github.com/x", "", 1, IsKnown: false);
        model = new SettingsViewModel(manager, host);
        await model.Ronbank.DownloadCommand.ExecuteAsync(null);
        Assert.Contains("ronbank 是 0.2.0", host.Asked[1]);
        Assert.Equal(yes, manager.Calls.Contains("download ronbank"));
    }

    [Fact]
    public async Task The_known_version_is_downloaded_without_a_question()
    {
        var manager = SamplesUe4ss.Manager(SamplesUe4ss.Status());
        var host = new Host();
        await new SettingsViewModel(manager, host).DownloadUe4ssCommand.ExecuteAsync(null);
        Assert.Empty(host.Asked);
        Assert.Equal(["find ue4ss", "download ue4ss"], manager.Calls);
    }

    [Theory]
    [InlineData("4.1.0", "4.0.0", "有新版", true)]
    [InlineData("4.1.0", null, "认不出", true)]
    [InlineData("4.0.0", "4.0.0", "已经是最新版（4.0.0）", false)]
    [InlineData("4.0.0", "4.2.0", "还新", false)]
    public async Task Checking_asks_GitHub_only_then_and_offers_what_is_newer(string latest, string? own, string text, bool offered)
    {
        var manager = SamplesUe4ss.Manager(SamplesUe4ss.Status(loader: SamplesUe4ss.Installed(own)));
        manager.Latest = new("UE4SS", latest, "", "", "", 1, IsKnown: latest == "4.0.0");
        var host = new Host();
        var model = new SettingsViewModel(manager, host);
        Assert.Empty(manager.Calls);
        Assert.True(model.CanCheckUe4ss);
        await model.CheckUe4ssCommand.ExecuteAsync(null);
        Assert.Equal(["check ue4ss"], manager.Calls);
        Assert.Contains(text, model.Ue4ssMessage.Text);
        Assert.Equal(offered, model.CanDownloadUe4ss);
        if (!offered) return;

        // What was found is what is fetched: asking again could find the known file beside the program.
        await model.DownloadUe4ssCommand.ExecuteAsync(null);
        Assert.Equal(["check ue4ss", "download ue4ss"], manager.Calls);
        Assert.Contains("没有试过", Assert.Single(host.Asked));
        Assert.Equal((latest, false), (manager.State!.Ue4ss.Loader!.Version, model.CanDownloadUe4ss));
    }

    [Fact]
    public async Task Ronbank_is_checked_in_the_same_way_and_a_failure_changes_nothing()
    {
        var manager = SamplesRonbank.Manager(new(RonbankFound.None, SamplesRonbank.Installed("1.0.0"), 1));
        var model = new SettingsViewModel(manager, new Host());
        await model.Ronbank.CheckCommand.ExecuteAsync(null);
        Assert.Contains("1.0.0 比 GitHub 上最新的 0.1.0 还新", model.Ronbank.Message.Text);
        Assert.False(model.Ronbank.CanDownload);

        manager.DownloadFailure = new ManagerException("现在连不上 GitHub。");
        await model.Ronbank.CheckCommand.ExecuteAsync(null);
        Assert.Equal((Tone.Danger, "现在连不上 GitHub。"), (model.Ronbank.Message.Tone, model.Ronbank.Message.Text));
        Assert.Equal((true, false), (model.Ronbank.HasOwn, model.Ronbank.CanDownload));

        manager.DownloadFailure = null;
        manager.Latest = new("ronbank", "1.1.0", "", "", "", 1, IsKnown: false);
        await model.Ronbank.CheckCommand.ExecuteAsync(null);
        Assert.True(model.Ronbank.CanDownload);
        await model.Ronbank.DownloadCommand.ExecuteAsync(null);
        Assert.Equal("1.1.0", manager.State!.Ronbank.Loader!.Version);
        Assert.DoesNotContain("find ronbank", manager.Calls);
    }

    [Fact]
    public void There_is_nothing_to_check_without_a_copy_of_ours_or_for_ReShade()
    {
        var model = new SettingsViewModel(SamplesUe4ss.Manager(SamplesUe4ss.Status()), new Host());
        Assert.False(model.CanCheckUe4ss || model.Ronbank.CanCheck || model.ReShade.CanCheck);
        // One put in by hand is used as it is.
        Assert.False(new SettingsViewModel(SamplesUe4ss.Manager(SamplesUe4ss.Status(Ue4ssOwner.ByHand, "4.0.0", loader: SamplesUe4ss.Installed("4.0.0"))), new Host()).CanCheckUe4ss);
    }

    [Theory]
    [InlineData("0.0.9", true)]
    [InlineData(null, true)]
    [InlineData("0.1.0", false)]
    [InlineData("1.0.0", false)]
    public void Replacing_is_offered_for_an_older_or_unknown_version_only(string? own, bool offered)
    {
        var manager = SamplesRonbank.Manager(new(RonbankFound.None, SamplesRonbank.Installed(own), 1));
        var model = new SettingsViewModel(manager, new Host());
        Assert.Equal(offered, model.Ronbank.CanDownload);
        if (offered) Assert.Equal("换成 GitHub 最新", model.Ronbank.DownloadText);
        // Opening the settings asks nobody on the net.
        Assert.Empty(manager.Calls);
    }

    [Theory]
    [InlineData("3.0.1", true)]
    [InlineData("4.0.0", false)]
    [InlineData("4.1.0", false)]
    public void The_same_goes_for_ue4ss(string own, bool offered) =>
        Assert.Equal(offered, new SettingsViewModel(SamplesUe4ss.Manager(SamplesUe4ss.Status(loader: SamplesUe4ss.Installed(own))), new Host()).CanDownloadUe4ss);
}
