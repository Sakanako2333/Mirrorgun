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
    public void A_folder_that_cannot_be_written_stops_nothing()
    {
        Directory.CreateDirectory(_folder);
        var file = Path.Combine(_folder, "file");
        File.WriteAllText(file, "x");
        new ActivityLog(Path.Combine(file, "logs")).Write("x");
    }
}
