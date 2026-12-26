using System.Text;
using RonMods.Contracts;

namespace RonMods.Game.Tests;

public sealed class Ue4ssTests : IDisposable
{
    private const string Win64 = GameFolders.Binaries;
    private const string Proxy = Ue4ssPaths.Proxy;

    private readonly TempFolder _temp = new();
    private readonly HashSet<InstallTarget> _managed = [];
    private readonly string _root;

    public Ue4ssTests() => _root = SteamTree.CreateGame(_temp.Folder("Games", "Ready Or Not"));

    public static TheoryData<Ue4ssLayout> Layouts => new(Ue4ssLayout.New, Ue4ssLayout.Old);

    public void Dispose() => _temp.Dispose();

    private EnvironmentReport Inspect() => new EnvironmentInspector(new FakeHost())
        .Inspect(new GameInstall(_root, _temp.Folder("Local"), null, null), Path.Combine(_temp.Root, "Library"), new AppSettings(), _managed);

    private Ue4ssState State() => Inspect().Ue4ss;

    private EnvironmentFinding? Finding() => Inspect().Findings.SingleOrDefault(f => f.Kind == EnvironmentFindingKind.Ue4ssInstalled);

    private string Full(string path) => Path.Combine(_root, path);

    private void Put(string path, string text = "test")
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Full(path))!);
        File.WriteAllText(Full(path), text);
    }

    private void PutSized(string path, long size)
    {
        Put(path, string.Empty);
        using var stream = File.OpenWrite(Full(path));
        stream.SetLength(size);
    }

    private void PutOurs(string path)
    {
        Put(path);
        Manage(path);
    }

    private void Manage(string path) => _managed.Add(InstallTarget.Create(TargetRoot.Game, path));

    private static string Dll(Ue4ssLayout layout) => Ue4ssPaths.Root(layout) + "/UE4SS.dll";

    private static string Settings(Ue4ssLayout layout) => Ue4ssPaths.Root(layout) + "/UE4SS-settings.ini";

    private static string Mods(Ue4ssLayout layout) => Ue4ssPaths.ModsRoot(layout);

    private static Ue4ssRelease Release(Ue4ssLayout layout) => Ue4ssPaths.KnownReleases.Single(r => r.Layout == layout);

    /// <summary>The three files a UE4SS cannot do without, with the sizes of the official release.</summary>
    private void Install(Ue4ssLayout layout)
    {
        PutSized(Proxy, Release(layout).ProxySize);
        PutSized(Dll(layout), Release(layout).DllSize);
        Put(Settings(layout));
    }

    private void ManageCore(Ue4ssLayout layout)
    {
        foreach (var path in new[] { Proxy, Dll(layout), Settings(layout) }) Manage(path);
    }

    [Fact]
    public void Nothing_there_is_none()
    {
        Assert.Equal(Ue4ssState.None, State());

        Directory.Delete(Full("ReadyOrNot/Binaries"), recursive: true);
        Assert.Equal(Ue4ssState.None, State());
    }

    [Theory, MemberData(nameof(Layouts))]
    public void A_complete_copy_that_is_not_ours_is_usable_and_the_message_says_it_is_used_as_it_is(Ue4ssLayout layout)
    {
        Install(layout);

        var state = State();
        Assert.Equal((Ue4ssOwner.ByHand, layout, Release(layout).Version, Ue4ssProblem.None), (state.Owner, state.Layout!.Value, state.Version, state.Problem));
        Assert.True(state.Usable);
        var message = Finding()!.Message;
        Assert.Contains(Release(layout).Version, message);
        Assert.Contains("会直接使用它，本管理器不会改动它", message);
        Assert.DoesNotContain("不管理", message);
    }

    [Theory, MemberData(nameof(Layouts))]
    public void An_unknown_size_has_no_version_but_is_usable(Ue4ssLayout layout)
    {
        Install(layout);
        PutSized(Dll(layout), 12345);

        var state = State();
        Assert.Null(state.Version);
        Assert.True(state.Usable);
    }

    [Theory, MemberData(nameof(Layouts))]
    public void Our_own_copy_is_managed_without_a_finding_and_player_mods_beside_it_are_not_listed(Ue4ssLayout layout)
    {
        Install(layout);
        ManageCore(layout);
        Put(Mods(layout) + "/PlayersOwn/Scripts/main.lua");
        Put(Ue4ssPaths.Root(layout) + "/UE4SS.log");

        var state = State();
        Assert.Equal(Ue4ssOwner.Managed, state.Owner);
        Assert.True(state.Usable);
        Assert.Empty(state.Files);
        Assert.Null(Finding());
    }

    [Theory, MemberData(nameof(Layouts))]
    public void Our_copy_stays_ours_when_a_file_of_it_disappeared(Ue4ssLayout layout)
    {
        ManageCore(layout);
        foreach (var gone in new[] { Dll(layout), Proxy, Settings(layout) })
        {
            Install(layout);
            File.Delete(Full(gone));

            var state = State();
            Assert.Equal((Ue4ssOwner.Managed, layout, Ue4ssProblem.Incomplete), (state.Owner, state.Layout!.Value, state.Problem));
            Assert.Empty(state.Files);
        }
    }

    // ---------- Vortex ----------

    [Theory]
    [InlineData(Ue4ssLayout.New, Win64, @"ue4ss\\UE4SS.dll")]
    [InlineData(Ue4ssLayout.Old, Win64, "ue4ss.DLL")]
    [InlineData(Ue4ssLayout.New, "", @"ReadyOrNot\\Binaries\\Win64\\ue4ss\\UE4SS.dll")]
    [InlineData(Ue4ssLayout.Old, "ReadyOrNot/Binaries", "Win64/UE4SS.dll")]
    [InlineData(Ue4ssLayout.New, Win64 + "/ue4ss", "UE4SS.dll")]
    public void A_dll_in_a_vortex_record_belongs_to_vortex(Ue4ssLayout layout, string folder, string relPath)
    {
        Install(layout);
        Put(Path.Combine(folder, "vortex.deployment.ron-ue4ss.json"), "\uFEFF{\"version\":1,\"files\":[{\"relPath\":\"other.txt\"},{\"relPath\":\"" + relPath + "\",\"source\":\"x\"}]}");

        Assert.Equal(Ue4ssOwner.Vortex, State().Owner);
        Assert.Contains("Vortex", Finding()!.Message);
    }

    [Theory, MemberData(nameof(Layouts))]
    public void A_vortex_record_about_other_files_leaves_it_to_the_player(Ue4ssLayout layout)
    {
        Install(layout);
        Put(Win64 + "/vortex.deployment.json", """{"files":[{"relPath":"ue4ss\\Mods\\Foo\\Scripts\\main.lua"}]}""");

        Assert.Equal(Ue4ssOwner.ByHand, State().Owner);
    }

    [Theory]
    [InlineData("")]
    [InlineData("not json")]
    [InlineData("[]")]
    [InlineData("""{"files":3}""")]
    [InlineData("""{"files":[7]}""")]
    public void A_vortex_record_that_makes_no_sense_counts_as_vortex(string text)
    {
        foreach (var layout in Enum.GetValues<Ue4ssLayout>())
        {
            Install(layout);
            Put(Win64 + "/vortex.deployment.json", text);
            Assert.Equal(Ue4ssOwner.Vortex, State().Owner);
        }
    }

    [Fact]
    public void Our_dll_is_ours_even_beside_a_vortex_record()
    {
        Install(Ue4ssLayout.New);
        ManageCore(Ue4ssLayout.New);
        Put(Win64 + "/vortex.deployment.json", "broken");

        Assert.Equal(Ue4ssOwner.Managed, State().Owner);
    }

    [Fact]
    public void A_broken_copy_of_vortex_is_to_be_cleared_there()
    {
        Install(Ue4ssLayout.New);
        File.Delete(Full(Dll(Ue4ssLayout.New)));
        Put(Win64 + "/vortex.deployment.json", """{"files":[{"relPath":"dwmapi.dll"}]}""");

        Assert.Equal((Ue4ssOwner.Vortex, Ue4ssProblem.Incomplete), (State().Owner, State().Problem));
        var message = Finding()!.Message;
        Assert.Contains("Purge", message);
        Assert.DoesNotContain("接管", message);
    }

    // ---------- problems ----------

    [Fact]
    public void Both_layouts_at_once_are_a_problem_and_everything_can_be_taken_over()
    {
        Install(Ue4ssLayout.New);
        Install(Ue4ssLayout.Old);
        Put(Mods(Ue4ssLayout.Old) + "/Foo/Scripts/main.lua");

        var state = State();
        Assert.Equal((Ue4ssOwner.ByHand, Ue4ssProblem.BothLayouts), (state.Owner, state.Problem));
        Assert.Null(state.Layout);
        Assert.Null(state.Version);
        Assert.Equal([Proxy, Win64 + "/ue4ss/", Mods(Ue4ssLayout.Old) + "/", Settings(Ue4ssLayout.Old), Dll(Ue4ssLayout.Old)], state.Files);
        Assert.True(new Ue4ssStatus(state, null, 0).CanTakeOver);
        var message = Finding()!.Message;
        Assert.Contains("新旧两种目录", message);
        Assert.Contains("先不装进游戏", message);
        Assert.Contains("接管", message);
    }

    [Theory, MemberData(nameof(Layouts))]
    public void A_second_copy_beside_ours_is_listed_without_our_files(Ue4ssLayout ours)
    {
        var theirs = ours == Ue4ssLayout.New ? Ue4ssLayout.Old : Ue4ssLayout.New;
        Install(theirs);
        Install(ours);
        ManageCore(ours);

        var state = State();
        Assert.Equal((Ue4ssOwner.Managed, Ue4ssProblem.BothLayouts), (state.Owner, state.Problem));
        string[] expected = theirs == Ue4ssLayout.New ? [Win64 + "/ue4ss/"] : [Settings(theirs), Dll(theirs)];
        Assert.Equal(expected, state.Files);
    }

    [Theory, MemberData(nameof(Layouts))]
    public void Each_missing_file_makes_it_incomplete(Ue4ssLayout layout)
    {
        foreach (var gone in new[] { Dll(layout), Proxy, Settings(layout) })
        {
            Install(layout);
            File.Delete(Full(gone));

            var state = State();
            Assert.Equal((Ue4ssOwner.ByHand, layout, Ue4ssProblem.Incomplete), (state.Owner, state.Layout!.Value, state.Problem));
            Assert.NotEmpty(state.Files);

            // Without the proxy nothing of it runs, so only the rows of script mods talk about it.
            if (gone == Proxy) Assert.Null(Finding());
            else Assert.Contains("缺少 " + Path.GetFileName(gone), Finding()!.Message);
        }
    }

    [Theory, MemberData(nameof(Layouts))]
    public void A_known_proxy_alone_is_an_incomplete_ue4ss(Ue4ssLayout layout)
    {
        PutSized(Proxy, Release(layout).ProxySize);

        Assert.Equal(Ue4ssProblem.Incomplete, State().Problem);
        Assert.Equal([Proxy], State().Files);
    }

    [Fact]
    public void The_proxy_of_the_old_release_does_not_fit_the_new_layout()
    {
        Install(Ue4ssLayout.New);
        PutSized(Proxy, Release(Ue4ssLayout.Old).ProxySize);

        Assert.Equal((Ue4ssLayout.New, Ue4ssProblem.ProxyDoesNotFit), (State().Layout!.Value, State().Problem));
        Assert.Contains("3.0.1", Finding()!.Message);

        // The new proxy looks in the old place too.
        Directory.Delete(Full(Win64 + "/ue4ss"), recursive: true);
        Install(Ue4ssLayout.Old);
        PutSized(Proxy, Release(Ue4ssLayout.New).ProxySize);
        Assert.True(State().Usable);
    }

    [Theory, MemberData(nameof(Layouts))]
    public void A_proxy_without_any_ue4ss_file_belongs_to_another_tool_and_is_never_listed(Ue4ssLayout layout)
    {
        Put(Proxy);
        PutOurs(Mods(layout) + "/Foo/Scripts/main.lua");

        var state = State();
        Assert.Equal((Ue4ssOwner.ByHand, Ue4ssProblem.ProxyOfOtherTool), (state.Owner, state.Problem));
        Assert.Null(state.Layout);
        Assert.Empty(state.Files);

        Put(Win64 + "/vortex.deployment.json", """{"files":[{"relPath":"dwmapi.dll"}]}""");
        Assert.Equal(Ue4ssOwner.Vortex, State().Owner);
    }

    [Theory, MemberData(nameof(Layouts))]
    public void Leftover_folders_scripts_and_logs_are_no_ue4ss(Ue4ssLayout layout)
    {
        Directory.CreateDirectory(Full(Win64 + "/ue4ss"));
        Assert.Equal(Ue4ssState.None, State());

        PutOurs(Mods(layout) + "/Ours/Scripts/main.lua");
        Put(Mods(layout) + "/Theirs/Scripts/main.lua");
        Put(Ue4ssPaths.Root(layout) + "/UE4SS.log");
        Assert.Equal(Ue4ssState.None, State());
        Assert.Null(Finding());
    }

    // ---------- BPModLoaderMod ----------

    [Theory, MemberData(nameof(Layouts))]
    public void The_blueprint_loader_is_missing_off_or_on(Ue4ssLayout layout)
    {
        var folder = Mods(layout) + "/BPModLoaderMod";
        var list = Mods(layout) + "/mods.txt";
        Install(layout);
        Assert.Equal(BpModLoaderState.Missing, State().BpModLoader);

        Put(list, "BPModLoaderMod : 1\r\n");
        Put(folder + "/enabled.txt");
        Assert.Equal(BpModLoaderState.Missing, State().BpModLoader);

        Put(folder + "/Scripts/main.lua");
        Put(list, "BPModLoaderMod : 0\r\n");
        Assert.Equal(BpModLoaderState.On, State().BpModLoader);

        File.Delete(Full(folder + "/enabled.txt"));
        Assert.Equal(BpModLoaderState.Off, State().BpModLoader);

        File.WriteAllText(Full(list), "BPModLoaderMod : 1\r\nKeybinds : 1\r\n", new UTF8Encoding(encoderShouldEmitUTF8Identifier: true));
        Assert.Equal(BpModLoaderState.On, State().BpModLoader);

        File.Delete(Full(list));
        Assert.Equal(BpModLoaderState.Off, State().BpModLoader);
    }

    // ---------- files for a take-over ----------

    [Fact]
    public void Beside_the_exe_only_files_of_ue4ss_are_listed()
    {
        Install(Ue4ssLayout.Old);
        foreach (var name in new[] { "UE4SS.log", "imgui.ini", "cache/a", "UE4SS_Signatures/a.lua", "VTableLayout.ini", "Mods/Foo/enabled.txt" }) Put(Win64 + "/" + name);
        foreach (var name in new[] { "version.dll", "ReShade.ini", "reshade-shaders/a.fx" }) Put(Win64 + "/" + name);

        string[] names = ["dwmapi.dll", "cache/", "imgui.ini", "Mods/", "UE4SS_Signatures/", "UE4SS.dll", "UE4SS.log", "UE4SS-settings.ini", "VTableLayout.ini"];
        Assert.Equal(names.Select(n => Win64 + "/" + n).Order(StringComparer.Ordinal), State().Files.Order(StringComparer.Ordinal));
    }

    [Theory, MemberData(nameof(Layouts))]
    public void A_folder_that_holds_a_file_of_ours_is_listed_in_parts(Ue4ssLayout layout)
    {
        Install(layout);
        PutOurs(Mods(layout) + "/Ours/Scripts/main.lua");
        PutOurs(Mods(layout) + "/BPModLoaderMod/enabled.txt");
        Put(Mods(layout) + "/BPModLoaderMod/Scripts/main.lua");
        Put(Mods(layout) + "/Theirs/Scripts/main.lua");
        Put(Mods(layout) + "/mods.txt");
        Directory.CreateDirectory(Full(Mods(layout) + "/Empty"));

        string[] expected = [Proxy, Dll(layout), Settings(layout), Mods(layout) + "/BPModLoaderMod/Scripts/", Mods(layout) + "/Theirs/", Mods(layout) + "/mods.txt"];
        Assert.Equal(expected.Order(StringComparer.Ordinal), State().Files.Order(StringComparer.Ordinal));
    }

    [Theory, MemberData(nameof(Layouts))]
    public void A_script_folder_of_ours_is_never_part_of_a_take_over(Ue4ssLayout layout)
    {
        Install(layout);
        File.Delete(Full(Proxy));
        PutOurs(Mods(layout) + "/Ours/Scripts/main.lua");
        foreach (var name in new[] { "config.ini", "Scripts/written.lua", "saves/a.bin" }) Put(Mods(layout) + "/Ours/" + name);
        Put(Mods(layout) + "/OursToo/a.txt");

        string[] expected = [Dll(layout), Settings(layout), Mods(layout) + "/OursToo/"];
        Assert.Equal(expected.Order(StringComparer.Ordinal), State().Files.Order(StringComparer.Ordinal));
    }

    [Theory, MemberData(nameof(Layouts))]
    public void Links_are_not_listed_and_not_entered(Ue4ssLayout layout)
    {
        Install(layout);
        Put(Mods(layout) + "/Theirs/Scripts/main.lua");
        var elsewhere = _temp.Folder("Elsewhere");
        TempFolder.Touch(elsewhere, "private.txt");
        var library = Path.Combine(elsewhere, "UE4SS.dll");
        File.Move(Full(Dll(layout)), library);
        try
        {
            Directory.CreateSymbolicLink(Full(Mods(layout) + "/Linked"), elsewhere);
            File.CreateSymbolicLink(Full(Dll(layout)), library);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Assert.Skip("这个系统不允许当前用户创建符号链接");
        }

        var state = State();

        // The game follows the link, so the DLL is there, with the size of the real file.
        Assert.True(state.Usable);
        Assert.Equal(Release(layout).Version, state.Version);
        string[] expected = [Proxy, Settings(layout), Mods(layout) + "/Theirs/"];
        Assert.Equal(expected.Order(StringComparer.Ordinal), state.Files.Order(StringComparer.Ordinal));
    }

    // ---------- folders that cannot be read ----------

    [Theory]
    [InlineData("ReadyOrNot/Binaries")]
    [InlineData(Win64)]
    [InlineData(Win64 + "/ue4ss")]
    [InlineData(Win64 + "/ue4ss/Mods")]
    public void What_cannot_be_read_is_a_problem_and_never_none(string locked)
    {
        Assert.SkipUnless(TempFolder.CanLock, "需要能用权限位锁住文件夹的系统");
        Install(Ue4ssLayout.New);
        Put(Mods(Ue4ssLayout.New) + "/Foo/enabled.txt");
        _temp.Lock(Full(locked));

        var report = Inspect();

        Assert.Equal((Ue4ssOwner.ByHand, Ue4ssProblem.Incomplete), (report.Ue4ss.Owner, report.Ue4ss.Problem));
        Assert.Empty(report.Ue4ss.Files);
        Assert.Contains(report.Findings, f => f.Kind == EnvironmentFindingKind.MissingFolder);
        if (report.Findings.SingleOrDefault(f => f.Kind == EnvironmentFindingKind.Ue4ssInstalled) is { } finding) Assert.Contains("打不开", finding.Message);

        ManageCore(Ue4ssLayout.New);
        Assert.Equal(Ue4ssOwner.Managed, State().Owner);
    }

    [Theory, MemberData(nameof(Layouts))]
    public void One_script_folder_that_cannot_be_read_does_not_break_the_rest(Ue4ssLayout layout)
    {
        Assert.SkipUnless(TempFolder.CanLock, "需要能用权限位锁住文件夹的系统");
        Install(layout);
        Put(Mods(layout) + "/Private/enabled.txt");
        Put(Mods(layout) + "/Theirs/enabled.txt");
        _temp.Lock(Full(Mods(layout) + "/Private"));

        var state = State();
        Assert.True(state.Usable);
        Assert.Contains(Mods(layout) + "/Theirs/", state.Files);
        Assert.DoesNotContain(state.Files, path => path.Contains("Private") || path == Mods(layout) + "/");
    }

    [Fact]
    public void Our_logic_mod_paks_are_not_foreign()
    {
        PutOurs(GameFolders.LogicMods + "/Ours.pak");
        PutOurs(GameFolders.LogicMods + "/Sub/Ours.pak");
        Put(GameFolders.LogicMods + "/Theirs.pak");

        Assert.Equal([GameFolders.LogicMods + "/Theirs.pak"], Inspect().ForeignPaks);
    }

    [Theory, MemberData(nameof(Layouts))]
    public void Looking_changes_nothing_on_disk(Ue4ssLayout layout)
    {
        Install(layout);
        Put(Mods(layout) + "/BPModLoaderMod/Scripts/main.lua");
        Put(Mods(layout) + "/mods.txt", "BPModLoaderMod : 0");
        Put(Win64 + "/vortex.deployment.json", """{"files":[]}""");

        var before = Snapshot();
        State();
        Assert.Equal(before, Snapshot());
    }

    // The time is asked for each path: what NTFS lists for a folder can still change a moment after it was written to.
    private string[] Snapshot() => new DirectoryInfo(_root)
        .EnumerateFileSystemInfos("*", SearchOption.AllDirectories)
        .Select(e => $"{e.FullName}|{(e as FileInfo)?.Length}|{File.GetLastWriteTimeUtc(e.FullName).Ticks}|{e.Attributes}")
        .Order(StringComparer.Ordinal).ToArray();
}
