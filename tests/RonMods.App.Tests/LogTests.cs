using System.Text;
using RonMods.App.ViewModels;
using RonMods.Contracts;

namespace RonMods.App.Tests;

public sealed class LogTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "ronmods-log-tests", Guid.NewGuid().ToString("N"));
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public void Dispose() { if (Directory.Exists(_folder)) Directory.Delete(_folder, recursive: true); }

    private string Text() => string.Concat(Directory.GetFiles(_folder).Order(StringComparer.Ordinal).Select(File.ReadAllText));

    [Fact]
    public async Task Every_operation_its_result_and_the_new_state_are_written()
    {
        var inner = new HookedManager();
        var manager = LogProxy<IModManager>.Wrap(inner, new ActivityLog(_folder));
        var state = await manager.StartAsync(Ct);
        var mod = state.Mods[0].Mod;
        await manager.SetEnabledAsync([mod.Id], !state.Mods[0].Enabled);
        // An overload with a default implementation must reach the real one, not the default.
        await manager.ApplyAsync(manager.State!, null, Ct);
        Assert.Single(inner.Seen);

        for (var i = 0; i < 200 && !Text().Contains("ApplyAsync 完成"); i++) await Task.Delay(10, Ct);
        var text = Text();
        Assert.Contains("StartAsync()", text);
        Assert.Contains($"SetEnabledAsync(modIds: “{mod.Name}”", text);
        Assert.Matches(@"ApplyAsync 完成（\d+ ms）", text);
        Assert.Contains("待应用：", text);
        Assert.Contains(state.LibraryRoot, text);
        Assert.StartsWith("\uFEFF", Encoding.UTF8.GetString(File.ReadAllBytes(Directory.GetFiles(_folder).Single())));
    }

    [Fact]
    public async Task Errors_keep_their_type_and_are_written_with_the_cause()
    {
        var inner = new HookedManager();
        var manager = LogProxy<IModManager>.Wrap(inner, new ActivityLog(_folder));
        await manager.StartAsync(Ct);
        inner.Before = (call, ct) => call == "Apply" ? throw new ManagerException("没有应用。", new IOException("磁盘满了")) : Task.Delay(Timeout.Infinite, ct);
        await Assert.ThrowsAsync<ManagerException>(() => manager.ApplyAsync(null, Ct));
        using var cancel = new CancellationTokenSource();
        var refresh = manager.RefreshAsync(cancel.Token);
        await cancel.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => refresh);

        for (var i = 0; i < 200 && !Text().Contains("RefreshAsync 取消"); i++) await Task.Delay(10, Ct);
        var text = Text();
        Assert.Contains("没有应用。", text);
        Assert.Contains("磁盘满了", text);
        Assert.Contains(nameof(LogTests), text); // the stack
        Assert.Contains("RefreshAsync 取消", text);
    }

    [Fact]
    public async Task What_the_player_wrote_about_a_mod_is_in_no_line()
    {
        const string secret = "只给自己看";
        var log = new ActivityLog(_folder);
        var inner = new HookedManager();
        var manager = LogProxy<IModManager>.Wrap(inner, log);
        var shell = LogProxy<IShell>.Wrap(new FakeShell(), log);
        var state = await manager.StartAsync(Ct);
        foreach (var row in state.Mods) await manager.SetNotesAsync(row.Mod.Id, secret + " 1");
        await manager.SetNotesAsync(state.Mods[0].Mod.Id, null);
        await manager.SetNotesAsync(state.Mods[0].Mod.Id, secret + " 2");

        var linked = manager.State!.Mods.First(m => m.Mod.Source.NexusModId is not null).Mod;
        var lookup = await manager.LookupNexusAsync($"https://www.nexusmods.com/readyornot/mods/{linked.Source.NexusModId}", Ct);
        // The text a record makes of itself has the notes in it.
        Assert.Contains(secret, lookup.ToString());
        await shell.ShowNexusModAsync(lookup, [linked]);
        var pack = await manager.ReadPackAsync("/x.ronpack", Ct);
        Assert.Contains(pack.Contents.Mods, m => m.Notes?.Contains(secret) == true);
        await shell.ShowPackImportAsync(pack, "P", true, _ => null);
        await manager.ImportPackAsync(pack, "P", true, false, null, Ct);
        await shell.ShowModExportAsync(linked, manager.PlanModExport(linked.Id));
        await manager.AddTagAsync([linked.Id], "标签照记");

        for (var i = 0; i < 200 && !Text().Contains("AddTagAsync", StringComparison.Ordinal); i++) await Task.Delay(10, Ct);
        var text = Text();
        Assert.DoesNotContain(secret, text);
        Assert.Contains($"SetNotesAsync(modId: “{state.Mods[0].Mod.Name}”，改了备注)", text);
        Assert.Contains($"库里已有：“{linked.Name}”", text);
        Assert.Contains("标签照记", text);
    }

    [Fact]
    public void Clearing_spares_the_file_in_use_and_everything_that_is_no_log_of_the_program()
    {
        Directory.CreateDirectory(Path.Combine(_folder, "game"));
        string[] others = [Path.Combine(_folder, "game", "2026-01-01-UE4SS.log"), Path.Combine(_folder, "game", "2026-01-01.txt"), Path.Combine(_folder, "notes.txt")];
        foreach (var other in others) File.WriteAllText(other, "not ours");
        foreach (var name in new[] { "2020-01-01.txt", "2020-01-01-2.txt" }) File.WriteAllText(Path.Combine(_folder, name), "12345");
        var log = new ActivityLog(_folder);
        log.Write("before");
        Assert.Equal((2, 10L), log.Old);

        Assert.Equal(2, log.Clear());
        log.Write("after");
        Assert.Equal((0, 0L), log.Old);
        Assert.All(others, o => Assert.True(File.Exists(o)));
        Assert.Contains("before", File.ReadAllText(Assert.Single(Directory.GetFiles(_folder, "20*.txt"))));
        Assert.Contains("after", Text());

        var crash = Path.Combine(_folder, "above", CrashLog.FileName);
        var withCrash = new ActivityLog(Path.Combine(_folder, "above", "logs")) { CrashFile = crash };
        withCrash.Write("in use");
        Assert.Equal((0, 0L), withCrash.Old);
        CrashLog.Write(Path.GetDirectoryName(crash)!, "boom");
        Assert.Equal((1, new FileInfo(crash).Length), withCrash.Old);
        Assert.Equal(1, withCrash.Clear());
        Assert.False(File.Exists(crash));
        Assert.Single(Directory.GetFiles(withCrash.Folder));

        Assert.Equal((0, 0L), new ActivityLog(Path.Combine(_folder, "nowhere")).Old);
        Assert.Equal(0, new ActivityLog(Path.Combine(_folder, "nowhere")).Clear());
    }

    [Fact]
    public async Task Dialogs_are_written_but_not_the_clipboard()
    {
        var inner = new FakeShell { Clipboard = "secret text" };
        var shell = LogProxy<IShell>.Wrap(inner, new ActivityLog(_folder));
        await shell.ShowErrorAsync("没有读取成功", "原因在这里");
        Assert.Equal("secret text", await shell.GetClipboardTextAsync());
        Assert.Contains("原因在这里", Text());
        Assert.DoesNotContain("secret", Text());
    }

    [Fact]
    public void The_user_name_is_hidden_the_files_stay_small_and_old_ones_go()
    {
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        Assert.DoesNotContain(home, ActivityLog.Hide($"{home}/Downloads/a.zip and {home.Replace('/', '\\')}"[..(home.Length + 16)]));

        Directory.CreateDirectory(_folder);
        for (var i = 1; i <= 6; i++) File.WriteAllText(Path.Combine(_folder, $"2020-01-0{i}.txt"), "old");
        File.WriteAllText(Path.Combine(_folder, "notes.txt"), "not ours");
        var log = new ActivityLog(_folder, maxBytes: 2000, maxFiles: 4);
        for (var i = 0; i < 100; i++) log.Write(new string('x', 100));
        Assert.All(Directory.GetFiles(_folder), f => Assert.InRange(new FileInfo(f).Length, 0, 2100));
        Assert.Equal(4, Directory.GetFiles(_folder, "20*.txt").Length);
        Assert.True(File.Exists(Path.Combine(_folder, "notes.txt")));
    }

    [Fact]
    public void What_opens_a_Nexus_account_is_hidden()
    {
        const string secret = "s3cr3t-Value_1";
        string[] texts =
        [
            $"nxm://readyornot/mods/1/files/2?key={secret}&expires={secret}&user_id={secret}",
            $"（“nxm://readyornot/mods/1/files/2?expires=1&KEY={secret}”）",
            $"GET https://cdn.example/a.zip?md5={secret}&expires=1&user_id={secret} failed",
            $"http://127.0.0.1:1234/callback?code={secret}&state=x",
            $"{{\"access_token\": \"{secret}\", \"refresh_token\":\"{secret}\"}}",
            $"Authorization: Bearer {secret}",
            $"apikey: {secret}",
        ];
        Assert.All(texts, text => Assert.DoesNotContain(secret, ActivityLog.Hide(text)));

        var log = new ActivityLog(_folder);
        foreach (var text in texts) log.Write(text);
        log.Write(new NxmLink(1, 2, secret, 3, 4455667788).ToString() + new NexusLogin(secret, false, 4455667788));
        CrashLog.Write(_folder, new InvalidOperationException(texts[0]));
        Assert.Contains("readyornot/mods/1/files/2", Text());
        Assert.DoesNotContain(secret, Text());
        Assert.DoesNotContain("4455667788", Text());
        // The address of a page is no secret and tells which mod it was.
        const string page = "https://www.nexusmods.com/readyornot/mods/1?tab=files&file_id=2";
        Assert.Equal(page, ActivityLog.Hide(page));
    }

    [Fact]
    public void A_folder_that_cannot_be_written_stops_nothing()
    {
        Directory.CreateDirectory(_folder);
        var file = Path.Combine(_folder, "file");
        File.WriteAllText(file, "x");
        new ActivityLog(Path.Combine(file, "logs")).Write("x");
    }
}
