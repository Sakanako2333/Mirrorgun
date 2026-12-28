using Microsoft.Win32;
using RonMods.Contracts;

namespace RonMods.Nexus.Tests;

public sealed class NexusLinksTests : IDisposable
{
    private const string Mine = @"C:\Games\Mirrorgun\Mirrorgun.exe", MyCommand = $"\"{Mine}\" --nxm \"%1\"";
    private const string VortexExe = @"C:\Program Files\Vortex\Vortex.exe", Vortex = $"\"{VortexExe}\" \"-d\" \"%1\"";
    private const string Other = "nxm://skyrimspecialedition/mods/1/files/2?key=a&expires=5";
    private readonly string _data = Path.Combine(Path.GetTempPath(), "ronmods-links-tests", Guid.NewGuid().ToString("N"));
    private readonly Keys _keys = new();
    private readonly List<string> _started = [];
    private readonly HashSet<string> _missing = [];

    private sealed class Keys : IProtocolKeys
    {
        public string? UserCommand { get; set; }
        public string? MachineCommand { get; set; }
        public Exception? Failure { get; set; }
        public void Write(string command) { if (Failure is { } e) throw e; UserCommand = command; }
        public void Delete() { if (Failure is { } e) throw e; UserCommand = null; }
    }

    public void Dispose() { if (Directory.Exists(_data)) Directory.Delete(_data, recursive: true); }

    private NexusLinks New(string program = Mine) => new(_data, program, _keys,
        (exe, arguments) => { _started.Add(string.Join(" | ", [exe, .. arguments])); return true; }, file => !_missing.Contains(file));

    [Fact]
    public void Turning_it_on_and_off_gives_everything_back()
    {
        _keys.UserCommand = Vortex;
        var links = New();
        Assert.False(links.IsOn);
        links.TurnOn();
        Assert.True(links.IsOn);
        Assert.Equal(MyCommand, _keys.UserCommand);
        // A second time, as after a start, must not take ourselves for the program before.
        New().TurnOn();
        New().TurnOff();
        Assert.Equal(Vortex, _keys.UserCommand);
        Assert.False(New().IsOn);
        Assert.Empty(Directory.GetFiles(_data));
    }

    [Fact]
    public void With_nobody_before_or_a_program_that_is_gone_nothing_is_left()
    {
        New().TurnOn();
        New().TurnOff();
        Assert.Null(_keys.UserCommand);

        _keys.UserCommand = Vortex;
        New().TurnOn();
        _missing.Add(VortexExe);
        New().TurnOff();
        Assert.Null(_keys.UserCommand);
    }

    [Fact]
    public void An_ordinary_build_leaves_the_links_with_a_testing_build_elsewhere()
    {
        const string testing = @"E:\tmp\Mirrorgun-test\Mirrorgun-test.exe";
        _keys.UserCommand = Vortex;
        New(testing).TurnOn();
        New().GiveUpOwn();
        Assert.True(New(testing).IsOn);
        // The testing build was deleted.
        _missing.Add(testing);
        New().GiveUpOwn();
        Assert.Equal(Vortex, _keys.UserCommand);

        // The testing build was here, and this one took its place.
        New().TurnOn();
        New().GiveUpOwn();
        Assert.Equal(Vortex, _keys.UserCommand);
        New().GiveUpOwn();
        Assert.Equal(Vortex, _keys.UserCommand);
    }

    [Fact]
    public void Who_took_the_links_keeps_them_and_it_is_told_once()
    {
        New().TurnOn();
        Assert.False(New().CheckAtStart());
        _keys.UserCommand = Vortex;
        Assert.False(New().IsOn);
        Assert.True(New().CheckAtStart());
        Assert.False(New().CheckAtStart());
        Assert.Equal(Vortex, _keys.UserCommand);

        // Turned on again, then taken while the program is open: turning it off is no business of ours any more.
        New().TurnOn();
        _keys.UserCommand = "\"C:\\MO2\\nxmhandler.exe\" \"%1\"";
        New().TurnOff();
        Assert.Contains("nxmhandler", _keys.UserCommand);
    }

    [Fact]
    public void A_program_that_was_moved_registers_its_new_place_but_a_second_copy_does_not()
    {
        const string moved = @"D:\Tools\Mirrorgun.exe";
        _keys.UserCommand = Vortex;
        New().TurnOn();
        Assert.False(New(moved).CheckAtStart());
        Assert.Equal(MyCommand, _keys.UserCommand);

        _missing.Add(Mine);
        Assert.False(New(moved).CheckAtStart());
        Assert.Equal($"\"{moved}\" --nxm \"%1\"", _keys.UserCommand);
        New(moved).TurnOff();
        Assert.Equal(Vortex, _keys.UserCommand);
    }

    [Fact]
    public void Links_of_other_games_go_to_the_program_before()
    {
        Assert.False(New().PassOn(Other));
        _keys.MachineCommand = "C:\\Program Files\\MO 2\\nxmhandler.exe %1";
        _keys.UserCommand = Vortex;
        New().TurnOn();
        Assert.True(New().PassOn(Other));
        _missing.Add(VortexExe);
        Assert.True(New().PassOn(Other));
        Assert.Equal([$"{VortexExe} | -d | {Other}", $"C:\\Program Files\\MO 2\\nxmhandler.exe | {Other}"], _started);
    }

    [Theory]
    [InlineData("https://example.com")]
    [InlineData("nxm://a/\" --evil \"")]
    [InlineData("nxm://a/b c")]
    [InlineData("nxm://a/\"b")]
    [InlineData("nxm://a/\nb")]
    public void Nothing_but_a_link_is_passed_on(string text)
    {
        _keys.UserCommand = Vortex;
        New().TurnOn();
        Assert.False(New().PassOn(text));
        Assert.Empty(_started);
    }

    [Fact]
    public void A_link_never_comes_back_to_ourselves()
    {
        foreach (var command in new[] { MyCommand, "\"D:\\copy\\mirrorgun-test.exe\" --nxm \"%1\"" })
        {
            (_keys.UserCommand, _keys.MachineCommand) = (command, command);
            New().TurnOn();
            Assert.False(New().PassOn(Other));
            New().TurnOff();
            Assert.Null(_keys.UserCommand);
        }
    }

    [Fact]
    public void A_refusal_of_Windows_is_said_and_a_damaged_memory_stops_nothing()
    {
        _keys.Failure = new UnauthorizedAccessException("denied");
        Assert.Contains("denied", Assert.Throws<ManagerException>(() => New().TurnOn()).Message);
        Assert.False(New().IsOn);
        _keys.Failure = null;
        File.WriteAllText(Path.Combine(_data, "nexus-links.json"), "{ not json");
        Assert.False(New().IsOn);
        Assert.False(New().CheckAtStart());
        New().TurnOn();
        Assert.True(New().IsOn);
    }

    [Theory]
    [InlineData("\"C:\\a b\\x.exe\" \"-d\" \"%1\"", "C:\\a b\\x.exe", "-d,LINK")]
    [InlineData("C:\\a b\\x.EXE -url=%1 last", "C:\\a b\\x.EXE", "-url=LINK,last")]
    [InlineData("\"C:\\x.exe\" %l", "C:\\x.exe", "LINK")]
    public void Command_lines_are_read_as_Windows_does(string text, string program, string arguments)
    {
        var command = OpenCommand.Parse(text)!;
        Assert.Equal(program, command.Program);
        Assert.Equal(arguments.Split(','), command.For("LINK"));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("  ")]
    [InlineData("\"C:\\x.exe\"")]
    [InlineData("\"C:\\x.exe")]
    [InlineData("notepad %1")]
    public void Command_lines_without_a_program_or_a_place_are_no_use(string? text) => Assert.Null(OpenCommand.Parse(text));

    [Fact]
    public void The_registry_of_Windows_takes_and_returns_it()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Only Windows has a registry.");
        if (!OperatingSystem.IsWindows()) return;
        // A kind of link of its own: the real one belongs to whoever has it on this computer.
        var scheme = "mirrorgun-test-" + Guid.NewGuid().ToString("N");
        var keys = new RegistryProtocolKeys(scheme);
        try
        {
            Assert.Null(keys.UserCommand);
            var links = new NexusLinks(_data, Mine, keys, (_, _) => true, _ => true);
            keys.Write(Vortex);
            links.TurnOn();
            Assert.Equal(MyCommand, keys.UserCommand);
            using (var key = Registry.CurrentUser.OpenSubKey(@"Software\Classes\" + scheme)) Assert.Equal("", key!.GetValue("URL Protocol"));
            links.TurnOff();
            Assert.Equal(Vortex, keys.UserCommand);
            keys.Delete();
            Assert.Null(Registry.CurrentUser.OpenSubKey(@"Software\Classes\" + scheme));
            keys.Delete();
        }
        finally { keys.Delete(); }
    }
}
