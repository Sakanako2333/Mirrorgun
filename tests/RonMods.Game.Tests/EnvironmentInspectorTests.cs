using RonMods.Contracts;

namespace RonMods.Game.Tests;

public sealed class EnvironmentInspectorTests : IDisposable
{
    private const string PaksPrefix = "ReadyOrNot/Content/Paks/";

    private readonly TempFolder _temp = new();
    private readonly FakeHost _host = new();
    private readonly HashSet<InstallTarget> _managed = [];
    private readonly string _root;
    private readonly string _paks;
    private readonly string _win64;
    private readonly string _voice;
    private readonly string _local;
    private string _library;
    private string? _buildId = "13311200";
    private AppSettings _settings = new();

    public EnvironmentInspectorTests()
    {
        _root = SteamTree.CreateGame(_temp.Folder("Games", "Ready Or Not"));
        _paks = Path.Combine(_root, "ReadyOrNot", "Content", "Paks");
        _win64 = Path.Combine(_root, "ReadyOrNot", "Binaries", "Win64");
        _voice = Path.Combine(_root, "ReadyOrNot", "Content", "VO_MOD");
        _local = _temp.Folder("AppData", "Local", "ReadyOrNot");
        _library = Path.Combine(_temp.Root, "Mirrorgun", "Library");
    }

    public void Dispose() => _temp.Dispose();

    private EnvironmentReport Inspect() =>
        new EnvironmentInspector(_host).Inspect(new GameInstall(_root, _local, _buildId, null), _library, _settings, _managed);

    private void Manage(string gameRelativePath) => _managed.Add(InstallTarget.Create(TargetRoot.Game, gameRelativePath));

    private static EnvironmentFinding Only(EnvironmentReport report, EnvironmentFindingKind kind) =>
        Assert.Single(report.Findings, finding => finding.Kind == kind);

    private static void None(EnvironmentReport report, EnvironmentFindingKind kind) =>
        Assert.DoesNotContain(report.Findings, finding => finding.Kind == kind);

    [Fact]
    public void A_clean_install_has_nothing_to_report()
    {
        TempFolder.Touch(_paks, "pakchunk0optional-Windows.pak");
        TempFolder.Touch(_paks, "pakchunk2_s1-Windows.pak");
        TempFolder.Touch(_paks, "PAKCHUNK3-WINDOWS.PAK");
        TempFolder.Touch(_paks, "pakchunk0-Windows.sig");
        TempFolder.Touch(_paks, "readme.txt");
        Directory.CreateDirectory(Path.Combine(_paks, "~mods"));
        Directory.CreateDirectory(_voice);
        TempFolder.Touch(_root, "ReadyOrNot", "Content", "FMOD", "Desktop", "Weapons.bank");
        TempFolder.Touch(_local, "Saved", "SaveGames", "MetaGameProfile.sav");

        var report = Inspect();

        Assert.Empty(report.Findings);
        Assert.Empty(report.ForeignPaks);
    }

    [Fact]
    public void Paks_that_are_neither_the_games_nor_ours_are_foreign_wherever_they_sit()
    {
        var top = TempFolder.Touch(_paks, "pakchunk99-Mods_Cool_P.pak");
        var manual = TempFolder.Touch(_paks, "~mods", "manual_P.pak");
        var logic = TempFolder.Touch(_paks, "LogicMods", "blueprint.pak");
        var stockNameInFolder = TempFolder.Touch(_paks, "Backup", "pakchunk0-Windows.pak");
        TempFolder.Touch(_paks, "~mods", "0001-Ours", "ours_P.pak");
        TempFolder.Touch(_paks, "switched-off.pak.disabled");
        TempFolder.Touch(_paks, "~mods", "notes.txt");
        Manage(PaksPrefix + "~mods/0001-Ours/ours_P.pak");

        var report = Inspect();

        Assert.Equal(
            [
                PaksPrefix + "Backup/pakchunk0-Windows.pak",
                PaksPrefix + "LogicMods/blueprint.pak",
                PaksPrefix + "pakchunk99-Mods_Cool_P.pak",
                PaksPrefix + "~mods/manual_P.pak",
            ],
            report.ForeignPaks);
        var finding = Assert.Single(report.Findings);
        Assert.Equal(EnvironmentFindingKind.ForeignPak, finding.Kind);
        Assert.Equal(IssueSeverity.Info, finding.Severity);
        Assert.Equal([stockNameInFolder, logic, top, manual], finding.Paths);
        Assert.Contains("4 个", finding.Message);
    }

    [Fact]
    public void Our_own_paks_are_recognised_whatever_the_capitalisation()
    {
        TempFolder.Touch(_paks, "~mods", "0001-Night Map", "Night_Map.pak");
        Manage("readyornot/content/paks/~MODS/0001-night map/NIGHT_MAP.PAK");

        var report = Inspect();

        Assert.Empty(report.ForeignPaks);
        Assert.Empty(report.Findings);
    }

    [Fact]
    public void A_file_whose_name_could_never_be_ours_is_simply_foreign()
    {
        // The folder name ends with a dot, which no install target may have; this must not stop the inspection.
        TempFolder.Touch(_paks, "~mods", "odd.", "thing.pak");
        Manage(PaksPrefix + "~mods/0001-Ours/ours_P.pak");

        var report = Inspect();

        Assert.Single(report.ForeignPaks);
        Only(report, EnvironmentFindingKind.ForeignPak);
    }

    [Fact]
    public void Paks_in_the_folders_of_the_built_in_mod_browser_are_reported_apart_from_other_foreign_paks()
    {
        TempFolder.Touch(_paks, "mod.io", "3791", "mods", "123", "sub_P.pak");
        TempFolder.Touch(_paks, "Modio", "other.pak");
        Directory.CreateDirectory(Path.Combine(_paks, "mod.io", "3791", "metadata"));

        var report = Inspect();

        var finding = Assert.Single(report.Findings);
        Assert.Equal(EnvironmentFindingKind.ModIoFolder, finding.Kind);
        Assert.Equal(IssueSeverity.Info, finding.Severity);
        Assert.Equal(
            [Path.Combine(_paks, "mod.io"), Path.Combine(_paks, "Modio")],
            finding.Paths.Order(StringComparer.OrdinalIgnoreCase));
        Assert.Contains("2 个", finding.Message);

        // The engine still loads them, so conflict detection has to know about them.
        Assert.Equal(
            [PaksPrefix + "mod.io/3791/mods/123/sub_P.pak", PaksPrefix + "Modio/other.pak"],
            report.ForeignPaks);
    }

    [Fact]
    public void A_mods_folder_made_by_the_player_is_not_mistaken_for_the_built_in_mod_browser()
    {
        TempFolder.Touch(_paks, "mods", "third.pak");

        var report = Inspect();

        Only(report, EnvironmentFindingKind.ForeignPak);
        Assert.Equal([PaksPrefix + "mods/third.pak"], report.ForeignPaks);
    }

    [Fact]
    public void An_empty_mod_browser_folder_is_not_worth_mentioning()
    {
        Directory.CreateDirectory(Path.Combine(_paks, "mod.io", "3791", "mods"));
        TempFolder.Touch(_paks, "mod.io", "3791", "state.json");
        Directory.CreateDirectory(Path.Combine(_local, "Saved", "Paks"));

        Assert.Empty(Inspect().Findings);
    }

    [Fact]
    public void Mod_browser_downloads_outside_the_game_folder_are_found_too()
    {
        var shared = _temp.Folder("Users", "Public");
        TempFolder.Touch(shared, "mod.io", "3791", "mods", "55", "from_browser.pak");
        TempFolder.Touch(shared, "mod.io", "9999", "mods", "1", "another_game.pak");
        TempFolder.Touch(_local, "Saved", "Paks", "saved.pak");
        _host.Windows = true;
        _host.Variables["PUBLIC"] = shared;

        var report = Inspect();

        var finding = Only(report, EnvironmentFindingKind.ModIoFolder);
        Assert.Equal([Path.Combine(shared, "mod.io", "3791"), Path.Combine(_local, "Saved", "Paks")], finding.Paths);
        Assert.Contains("2 个", finding.Message);

        // ForeignPaks is relative to the game folder and cannot name these.
        Assert.Empty(report.ForeignPaks);
    }

    [Theory]
    [InlineData(HostSystem.GameVariable)]
    [InlineData(HostSystem.LocalAppDataVariable)]
    public void The_shared_folder_of_the_machine_is_left_alone_while_the_game_folders_are_redirected(string variable)
    {
        var shared = _temp.Folder("Users", "Public");
        TempFolder.Touch(shared, "mod.io", "3791", "mods", "55", "real_players_mod.pak");
        _host.Windows = true;
        _host.Variables["PUBLIC"] = shared;
        _host.Variables[variable] = _temp.Root;

        Assert.Empty(Inspect().Findings);
    }

    [Fact]
    public void Ue4ss_in_its_current_layout_is_reported_with_its_mods_folder()
    {
        var proxy = TempFolder.Touch(_win64, "dwmapi.dll");
        TempFolder.Touch(_win64, "ue4ss", "UE4SS.dll");
        var mods = Path.Combine(_win64, "ue4ss", "Mods");
        Directory.CreateDirectory(mods);

        var finding = Assert.Single(Inspect().Findings);

        Assert.Equal(EnvironmentFindingKind.Ue4ssInstalled, finding.Kind);
        Assert.Equal(IssueSeverity.Info, finding.Severity);
        Assert.Equal([proxy, Path.Combine(_win64, "ue4ss"), mods], finding.Paths);
        Assert.Contains(@"Win64\ue4ss\Mods", finding.Message);
    }

    [Fact]
    public void Ue4ss_in_its_old_layout_is_reported_with_the_old_mods_folder()
    {
        var proxy = TempFolder.Touch(_win64, "dwmapi.dll");
        var library = TempFolder.Touch(_win64, "UE4SS.dll");
        var mods = Path.Combine(_win64, "Mods");
        Directory.CreateDirectory(mods);

        var finding = Assert.Single(Inspect().Findings);

        Assert.Equal(EnvironmentFindingKind.Ue4ssInstalled, finding.Kind);
        Assert.Equal([proxy, library, mods], finding.Paths);
        Assert.Contains(@"Win64\Mods", finding.Message);
        Assert.DoesNotContain(@"ue4ss\Mods", finding.Message);
    }

    [Fact]
    public void A_proxy_dll_alone_or_ue4ss_files_without_the_proxy_do_not_count_as_ue4ss()
    {
        var proxy = TempFolder.Touch(_win64, "dwmapi.dll");
        Assert.Empty(Inspect().Findings);

        File.Delete(proxy);
        TempFolder.Touch(_win64, "ue4ss", "UE4SS.dll");
        TempFolder.Touch(_win64, "UE4SS.dll");
        Assert.Empty(Inspect().Findings);
    }

    [Fact]
    public void Vortex_deployment_records_anywhere_in_the_game_or_save_folders_are_a_warning()
    {
        var inPaks = TempFolder.Touch(_paks, "vortex.deployment.json");
        var inMods = TempFolder.Touch(_paks, "~mods", "vortex.deployment.ron-paks.json");
        var inBinaries = TempFolder.Touch(_win64, "vortex.deployment.ron-ue4ss.json");
        var inSaves = TempFolder.Touch(_local, "Saved", "SaveGames", "Vortex.Deployment.Saves.JSON");
        var inRoot = TempFolder.Touch(_root, "vortex.deployment.json");
        TempFolder.Touch(_win64, "vortex.deployment.json.bak");
        TempFolder.Touch(_win64, "not-vortex.deployment.json");

        var report = Inspect();

        var finding = Assert.Single(report.Findings);
        Assert.Equal(EnvironmentFindingKind.VortexManaged, finding.Kind);
        Assert.Contains("Mirrorgun-Bridge.zip", finding.Message);
        Assert.Contains(Language.IsEnglish ? "Enable Vortex compatibility" : "启用 Vortex 兼容", finding.Message);
        Assert.Contains("Purge", finding.Message);
        Assert.Equal(IssueSeverity.Warning, finding.Severity);
        Assert.Equal(
            new[] { inPaks, inMods, inBinaries, inSaves, inRoot }.Order(StringComparer.Ordinal),
            finding.Paths.Order(StringComparer.Ordinal));
    }

    [Fact]
    public void Io_store_containers_of_the_game_itself_are_a_warning()
    {
        var files = new[] { "global.ucas", "global.utoc", "pakchunk0-Windows.ucas", "pakchunk0-Windows.utoc" }
            .Select(name => TempFolder.Touch(_paks, name)).ToArray();

        var report = Inspect();

        var finding = Assert.Single(report.Findings);
        Assert.Equal(EnvironmentFindingKind.IoStoreGame, finding.Kind);
        Assert.Equal(IssueSeverity.Warning, finding.Severity);
        Assert.Equal(files, finding.Paths);
        Assert.Empty(report.ForeignPaks);
    }

    [Fact]
    public void A_mod_in_io_store_format_does_not_mean_that_the_game_uses_it()
    {
        TempFolder.Touch(_paks, "~mods", "big_map.pak");
        TempFolder.Touch(_paks, "~mods", "big_map.utoc");
        TempFolder.Touch(_paks, "~mods", "big_map.ucas");
        TempFolder.Touch(_paks, "~mods", "plain.pak");

        var report = Inspect();

        var finding = Assert.Single(report.Findings);
        Assert.Equal(EnvironmentFindingKind.ForeignPak, finding.Kind);
        Assert.Contains("其中 1 个", finding.Message);
        Assert.Contains(".utoc", finding.Message);
        Assert.Equal(2, report.ForeignPaks.Count);
    }

    [Fact]
    public void Loose_voice_files_that_are_not_ours_are_reported_by_character_folder()
    {
        TempFolder.Touch(_voice, "SWATJudge", "a.ogg");
        TempFolder.Touch(_voice, "SWATJudge", "Lines", "b.WAV");
        TempFolder.Touch(_voice, "TOC", "ours.ogg");
        TempFolder.Touch(_voice, "loose.ogg");
        TempFolder.Touch(_voice, "TOC", "readme.txt");
        Manage("ReadyOrNot/Content/VO_MOD/TOC/ours.ogg");

        var report = Inspect();

        var finding = Assert.Single(report.Findings);
        Assert.Equal(EnvironmentFindingKind.LooseVoiceFolder, finding.Kind);
        Assert.Equal(IssueSeverity.Info, finding.Severity);
        Assert.Equal(new[] { _voice, Path.Combine(_voice, "SWATJudge") }.Order(), finding.Paths.Order());
        Assert.Contains("3 个", finding.Message);
        Assert.Empty(report.ForeignPaks);
    }

    [Fact]
    public void Voice_files_we_installed_are_not_reported()
    {
        TempFolder.Touch(_voice, "SWATJudge", "a.ogg");
        TempFolder.Touch(_voice, "SWATJudge", "b.ogg");
        Manage("ReadyOrNot/Content/VO_MOD/SWATJudge/a.ogg");
        Manage("ReadyOrNot/Content/VO_MOD/SWATJudge/b.ogg");

        Assert.Empty(Inspect().Findings);
    }

    [Fact]
    public void A_game_folder_that_is_gone_blocks_and_nothing_else_is_guessed()
    {
        var report = new EnvironmentInspector(_host).Inspect(
            new GameInstall(Path.Combine(_temp.Root, "unplugged", "Ready Or Not"), Path.Combine(_temp.Root, "no-saves"), "1", null),
            _library, _settings, _managed);

        var finding = Assert.Single(report.Findings);
        Assert.Equal(EnvironmentFindingKind.MissingFolder, finding.Kind);
        Assert.Equal(IssueSeverity.Blocking, finding.Severity);
        Assert.Equal([Path.Combine(_temp.Root, "unplugged", "Ready Or Not")], finding.Paths);
        Assert.Empty(report.ForeignPaks);
    }

    [Theory]
    [InlineData("")]
    [InlineData("Ready Or Not")]
    [InlineData("bad\0path")]
    public void A_game_folder_that_is_not_a_usable_path_blocks_instead_of_failing(string root)
    {
        var report = new EnvironmentInspector(_host).Inspect(new GameInstall(root, string.Empty, null, null), string.Empty, _settings, _managed);

        Assert.Equal(IssueSeverity.Blocking, Only(report, EnvironmentFindingKind.MissingFolder).Severity);
    }

    [Fact]
    public void A_game_folder_without_its_paks_folder_blocks()
    {
        Directory.Delete(_paks, recursive: true);
        TempFolder.Touch(_win64, "dwmapi.dll");
        TempFolder.Touch(_win64, "UE4SS.dll");

        var report = Inspect();

        var missing = Only(report, EnvironmentFindingKind.MissingFolder);
        Assert.Equal(IssueSeverity.Blocking, missing.Severity);
        Assert.Equal([_paks], missing.Paths);

        // The rest of the folder is still looked at, and the most serious finding comes first.
        Only(report, EnvironmentFindingKind.Ue4ssInstalled);
        Assert.Same(missing, report.Findings[0]);
    }

    [Fact]
    public void A_save_folder_that_does_not_exist_yet_is_normal()
    {
        Directory.Delete(_local, recursive: true);

        Assert.Empty(Inspect().Findings);
    }

    [Fact]
    public void A_folder_that_may_not_be_read_is_reported_and_the_rest_is_still_inspected()
    {
        Assert.SkipUnless(TempFolder.CanLock, "需要能用权限位锁住文件夹的系统");
        var visible = TempFolder.Touch(_paks, "~mods", "visible_P.pak");
        TempFolder.Touch(_paks, "~mods", "private", "hidden_P.pak");
        TempFolder.Touch(_voice, "SWATJudge", "a.ogg");
        _temp.Lock(Path.Combine(_paks, "~mods", "private"));
        _temp.Lock(_voice);

        var report = Inspect();

        var unreadable = Only(report, EnvironmentFindingKind.MissingFolder);
        Assert.Equal(IssueSeverity.Warning, unreadable.Severity);
        Assert.Equal(new[] { Path.Combine(_paks, "~mods", "private"), _voice }.Order(), unreadable.Paths.Order());
        Assert.Contains("2 个", unreadable.Message);
        Assert.Equal([visible], Only(report, EnvironmentFindingKind.ForeignPak).Paths);
        Assert.Equal([PaksPrefix + "~mods/visible_P.pak"], report.ForeignPaks);
    }

    [Fact]
    public void A_paks_folder_that_may_not_be_read_at_all_is_reported_not_thrown()
    {
        Assert.SkipUnless(TempFolder.CanLock, "需要能用权限位锁住文件夹的系统");
        _temp.Lock(_paks);
        _temp.Lock(_win64);
        _temp.Lock(_local);

        var report = Inspect();

        var unreadable = Assert.Single(report.Findings);
        Assert.Equal(EnvironmentFindingKind.MissingFolder, unreadable.Kind);
        Assert.Equal(IssueSeverity.Warning, unreadable.Severity);
        Assert.Contains(_paks, unreadable.Paths);
    }

    [Fact]
    public void Links_are_followed_once_and_a_link_back_up_the_tree_does_not_loop()
    {
        var elsewhere = _temp.Folder("OtherDisk", "MyMods");
        TempFolder.Touch(elsewhere, "linked_P.pak");
        TempFolder.Touch(_paks, "~mods", "plain_P.pak");
        try
        {
            Directory.CreateSymbolicLink(Path.Combine(_paks, "~mods", "linked"), elsewhere);
            Directory.CreateSymbolicLink(Path.Combine(_paks, "~mods", "again"), elsewhere);
            Directory.CreateSymbolicLink(Path.Combine(_paks, "~mods", "loop"), _paks);
            Directory.CreateSymbolicLink(Path.Combine(elsewhere, "back"), Path.Combine(_paks, "~mods"));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Assert.Skip("这个系统不允许当前用户创建符号链接");
        }

        var report = Inspect();

        // "again" points at a folder that was already entered through another link, so its content is listed once.
        Assert.Equal(2, report.ForeignPaks.Count);
        Assert.Contains(PaksPrefix + "~mods/plain_P.pak", report.ForeignPaks);
        Assert.Single(report.ForeignPaks, pak => pak.EndsWith("/linked_P.pak", StringComparison.Ordinal));
        None(report, EnvironmentFindingKind.MissingFolder);
    }

    [Fact]
    public void A_library_on_another_volume_than_the_game_is_pointed_out()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "用的是 Unix 的挂载点；Windows 的规则见 VolumesTests");
        _host.Mounts.Add(Path.Combine(_temp.Root, "Games"));
        None(Inspect(), EnvironmentFindingKind.LibraryOnOtherDrive);

        _settings = new AppSettings { KeepSeparateCopies = false };
        var finding = Assert.Single(Inspect().Findings);

        Assert.Equal(EnvironmentFindingKind.LibraryOnOtherDrive, finding.Kind);
        Assert.Equal(IssueSeverity.Info, finding.Severity);
        Assert.Equal([_library, _root], finding.Paths);
        Assert.Contains(_library, finding.Message);
    }

    [Fact]
    public void A_library_on_the_games_volume_or_no_library_at_all_is_fine()
    {
        _host.Mounts.Add(Path.Combine(_temp.Root, "Games"));
        _library = Path.Combine(_temp.Root, "Games", "Mirrorgun", "Library");
        Assert.Empty(Inspect().Findings);

        _library = string.Empty;
        Assert.Empty(Inspect().Findings);
    }

    [Fact]
    public void Windows_drive_letters_decide_whether_library_and_game_share_a_volume()
    {
        _host.Windows = true;
        _settings = new AppSettings { KeepSeparateCopies = false };
        var inspector = new EnvironmentInspector(_host);
        var game = new GameInstall(@"D:\ronmods-no-such-library\Ready Or Not", @"C:\ronmods-no-such-profile\ReadyOrNot", null, null);

        var other = inspector.Inspect(game, @"C:\ronmods-no-such-profile\Mirrorgun\Library", _settings, _managed);
        var same = inspector.Inspect(game, @"d:\Mirrorgun\Library", _settings, _managed);

        Only(other, EnvironmentFindingKind.LibraryOnOtherDrive);
        None(same, EnvironmentFindingKind.LibraryOnOtherDrive);
    }

    [Fact]
    public void A_new_build_since_the_last_deployment_is_a_warning()
    {
        _settings = new AppSettings { LastDeployedBuildId = "13000000" };
        _buildId = "13311200";

        var finding = Assert.Single(Inspect().Findings);

        Assert.Equal(EnvironmentFindingKind.GameUpdated, finding.Kind);
        Assert.Equal(IssueSeverity.Warning, finding.Severity);
        Assert.Contains("13000000", finding.Message);
        Assert.Contains("13311200", finding.Message);
    }

    [Theory]
    [InlineData("13311200", "13311200")]
    [InlineData(" 13311200 ", "13311200")]
    [InlineData(null, "13311200")]
    [InlineData("13311200", null)]
    [InlineData("", "13311200")]
    public void The_same_build_or_an_unknown_one_is_no_update(string? deployed, string? current)
    {
        _settings = new AppSettings { LastDeployedBuildId = deployed };
        _buildId = current;

        Assert.Empty(Inspect().Findings);
    }

    [Fact]
    public void Everything_at_once_gives_one_finding_of_each_kind_in_order_of_severity_and_changes_nothing_on_disk()
    {
        TempFolder.Touch(_paks, "global.utoc");
        TempFolder.Touch(_paks, "~mods", "manual_P.pak");
        TempFolder.Touch(_paks, "mod.io", "sub.pak");
        TempFolder.Touch(_paks, "vortex.deployment.json");
        TempFolder.Touch(_win64, "dwmapi.dll");
        TempFolder.Touch(_win64, "ue4ss", "UE4SS.dll");
        TempFolder.Touch(_voice, "TOC", "a.ogg");
        _host.Mounts.Add(Path.Combine(_temp.Root, "Games"));
        _settings = new AppSettings { LastDeployedBuildId = "1", KeepSeparateCopies = false };
        if (TempFolder.CanLock)
        {
            Directory.CreateDirectory(Path.Combine(_paks, "private"));
            _temp.Lock(Path.Combine(_paks, "private"));
        }

        var before = Snapshot();
        var report = Inspect();
        var after = Snapshot();

        Assert.Equal(before, after);
        // Changed game files are noticed by StockFileWatch and reported by the manager.
        var expected = Enum.GetValues<EnvironmentFindingKind>().Where(kind => kind != EnvironmentFindingKind.GameFilesModified && (TempFolder.CanLock || kind != EnvironmentFindingKind.MissingFolder)
            && (!OperatingSystem.IsWindows() || kind != EnvironmentFindingKind.LibraryOnOtherDrive));
        Assert.Equal(expected.Order(), report.Findings.Select(finding => finding.Kind).Order());
        Assert.Equal(report.Findings.OrderByDescending(finding => finding.Severity), report.Findings);
        Assert.All(report.Findings, finding =>
        {
            Assert.DoesNotContain("!", finding.Message);
            Assert.DoesNotContain("！", finding.Message);
            Assert.Contains("。", finding.Message);
            Assert.All(finding.Paths, path => Assert.True(Path.IsPathFullyQualified(path), path));
        });
        Assert.All(
            report.Findings.Where(finding => finding.Kind is EnvironmentFindingKind.ForeignPak or EnvironmentFindingKind.ModIoFolder),
            finding => Assert.Equal(IssueSeverity.Info, finding.Severity));
    }

    [Fact]
    public void Missing_arguments_are_refused_up_front()
    {
        var inspector = new EnvironmentInspector(_host);
        var game = new GameInstall(_root, _local, null, null);

        Assert.Throws<ArgumentNullException>(() => inspector.Inspect(null!, _library, _settings, _managed));
        Assert.Throws<ArgumentNullException>(() => inspector.Inspect(game, _library, null!, _managed));
        Assert.Throws<ArgumentNullException>(() => inspector.Inspect(game, _library, _settings, null!));
        Assert.Empty(inspector.Inspect(game, null!, _settings, _managed).Findings);
    }

    /// <summary>Every file and folder with size and both time stamps: listing a folder must leave no trace.</summary>
    private string[] Snapshot() =>
        new DirectoryInfo(_temp.Root)
            .EnumerateFileSystemInfos("*", new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = 0, IgnoreInaccessible = true })
            .Select(entry => $"{entry.FullName}|{(entry as FileInfo)?.Length}|{File.GetLastWriteTimeUtc(entry.FullName).Ticks}|{entry.CreationTimeUtc.Ticks}|{entry.Attributes}")
            .Order(StringComparer.Ordinal)
            .ToArray();
}
