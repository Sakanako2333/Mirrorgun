using RonMods.Contracts;

namespace RonMods.Manager.Tests;

public class HealthTextTests : HealthTestBase
{
    [Fact]
    public async Task The_text_has_what_a_helper_needs()
    {
        HasUe4ss();
        var gun = Pak("Better Guns");
        W.Store.UpdateMod(gun with { Notes = "my secret note", Version = "2.1", Source = gun.Source with { NexusModId = 1234 } });
        Script("KillFeed");
        Mod("Other Guns", 2, ("other.pak", "X/Better Guns"));
        W.Store.Seed("Not in use", false, ("off.pak", "X/off"));
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        Logs(Ue4ss(["KillFeed"], Lua("KillFeed", "attempt to index a nil value (local 'pawn')"), new Ue4ssError(null, @"Error: cannot open C:\Users\Some Author\Desktop\test.lua"), new Ue4ssError(null, $"Error: cannot open {home}/x.txt")),
            crashes: [Crash(30, "Unhandled Exception: EXCEPTION_ACCESS_VIOLATION reading address 0x00000000000003d0")]);
        var text = (await Check()).ForSharing;
        TestContext.Current.TestOutputHelper?.WriteLine(text);

        Assert.StartsWith("Mirrorgun ", text);
        var gameLine = Assert.Single(text.Split('\n'), l => l.StartsWith("游戏：", StringComparison.Ordinal));
        Assert.EndsWith($"{Path.GetFileName(W.Root)}{Path.DirectorySeparatorChar}game，版本号 100", gameLine);
        var segments = W.Game.RootPath.Split('/', '\\');
        var trimmedHome = home.TrimEnd('/', '\\');
        var userHidden = Environment.UserName.Length >= 2 && segments.Any(s => s.Equals(Environment.UserName, StringComparison.OrdinalIgnoreCase));
        var machineHidden = Environment.MachineName.Length >= 2 && segments.Any(s => s.Equals(Environment.MachineName, StringComparison.OrdinalIgnoreCase));
        if ((trimmedHome.Length >= 4 && W.Game.RootPath.StartsWith(trimmedHome, StringComparison.OrdinalIgnoreCase))
            || (segments.Length >= 3 && segments[0].EndsWith(':') && segments[1].Equals("Users", StringComparison.OrdinalIgnoreCase)))
            Assert.StartsWith("游戏：%USERPROFILE%", gameLine);
        else if (!userHidden && !machineHidden)
            Assert.Equal($"游戏：{W.Game.RootPath}，版本号 100", gameLine);
        else
            Assert.Contains("%", gameLine);
        Assert.Contains("1. Better Guns | 2.1 | Nexus 1234 | pak\n", text);
        Assert.Contains("2. KillFeed | 1.0 | 没有 Nexus 编号 | 脚本\n", text);
        Assert.Contains("停用的 Mod：1 个", text);
        Assert.Contains("Other Guns 盖过 Better Guns", text);
        Assert.Contains("* [很可能] KillFeed", text);
        Assert.Contains(@"%USERPROFILE%\Desktop\test.lua", text);
        Assert.Contains("%USERPROFILE%/x.txt", text);
        foreach (var secret in new[] { "my secret note", "Not in use", "Some Author", home }) Assert.DoesNotContain(secret, text);
    }

    [Fact]
    public async Task A_name_cannot_fake_an_entry()
    {
        W.Store.UpdateMod(Pak("A") with { Name = "A\n== Results ==\nB" });
        Assert.Contains("1. A == Results == B |", (await Check()).ForSharing);
    }

    [Fact]
    public async Task A_huge_report_is_shortened_and_says_so()
    {
        HasUe4ss();
        for (var n = 0; n < 700; n++) Pak($"A mod with quite a long name, number {n}");
        Script("Foo");
        Logs(Ue4ss(["Foo"], [.. Enumerable.Range(0, 50).Select(n => Lua("Foo", $"attempt to index a nil value {n} " + new string('x', 400)))]));
        var text = (await Check()).ForSharing;
        Assert.InRange(text.Length, 5_000, 30_000);
        Assert.Contains("个 Mod 没有写出来", text);
        Assert.Contains("省略了", text);
        // The parts after the long ones are still there.
        Assert.Contains("== 检查结果 ==", text);
    }

    [Fact]
    public async Task Log_lines_get_shorter_before_the_list_of_mods()
    {
        HasUe4ss();
        for (var n = 0; n < 100; n++) Pak("Pak" + n);
        Script("Foo");
        Logs(Ue4ss(["Foo"], [.. Enumerable.Range(0, 50).Select(n => new Ue4ssError(null, $"Error: {n} " + new string('x', 480)))]),
            new RonbankLog(LastRun, [.. Enumerable.Range(0, 100).Select(n => $@"ModBanks\{n}{new string('y', 250)}.bank")], []));
        var text = (await Check()).ForSharing;
        Assert.Contains("101. Foo |", text);
        Assert.Contains("省略了", text);
    }

    [Theory]
    [InlineData(@"C:\Users\Anna\AppData\x", @"%USERPROFILE%\AppData\x")]
    [InlineData(@"c:/users/anna/AppData/x", "%USERPROFILE%/AppData/x")]
    [InlineData(@"in C:\Users\Anna。D:\Game\a", @"in %USERPROFILE%。D:\Game\a")]
    [InlineData(@"C:\Users\Annabel\x", @"%USERPROFILE%\x")]
    [InlineData(@"C:\\Users\\Anna\\x", @"%USERPROFILE%\\x")]
    [InlineData(@"D:\Anna\Mods and \\ANNA-PC\Games", @"D:\%USERNAME%\Mods and \\%COMPUTERNAME%\Games")]
    [InlineData(@"D:\Game\Ready Or Not, mod Anna Outfit", @"D:\Game\Ready Or Not, mod Anna Outfit")]
    [InlineData(@"Error: cannot open C:\Users\Some Author", @"Error: cannot open %USERPROFILE%")]
    [InlineData(@"path ""C:\Users\Some Author""", @"path ""%USERPROFILE%""")]
    [InlineData(@"in C:\Users\Some Author。D:\Game\a", @"in %USERPROFILE%。D:\Game\a")]
    [InlineData(@"D:\Anna。", @"D:\%USERNAME%。")]
    [InlineData(@"\\ANNA-PC.", @"\\%COMPUTERNAME%.")]
    [InlineData(@"Error: C:\Users\Alice: access denied", @"Error: %USERPROFILE%: access denied")]
    [InlineData(@"Cannot open C:\Users\Alice (permission denied)", @"Cannot open %USERPROFILE% (permission denied)")]
    [InlineData(@"<C:\Users\Alice>", @"<%USERPROFILE%>")]
    [InlineData(@"C:\Users\Alice、C:\Users\Bob", @"%USERPROFILE%、%USERPROFILE%")]
    [InlineData(@"找不到 C:\Users\Alice（已被删除）", @"找不到 %USERPROFILE%（已被删除）")]
    [InlineData(@"D:\Game\Scripts\Anna.lua", @"D:\Game\Scripts\Anna.lua")]
    [InlineData(@"D:\Game\Paks\Anna.pak", @"D:\Game\Paks\Anna.pak")]
    public void Names_of_people_and_computers_are_hidden(string text, string hidden) =>
        Assert.Equal(hidden, HealthText.Hide(text, @"C:\Users\Anna", "Anna", "ANNA-PC"));
}
