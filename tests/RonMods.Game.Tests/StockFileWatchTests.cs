using RonMods.Contracts;

namespace RonMods.Game.Tests;

public sealed class StockFileWatchTests : IDisposable
{
    private const string Pak = GameFolders.Paks + "/pakchunk0-Windows.pak";
    private const string Bank = GameFolders.Fmod + "/Weapons.bank";
    private const string Movie = GameFolders.Movies + "/Intro.mp4";
    private static readonly HashSet<InstallTarget> None = [];
    private static readonly DateTime Old = new(2026, 1, 2, 3, 4, 5, DateTimeKind.Utc);

    private readonly string _root = Directory.CreateTempSubdirectory("ronmods-watch-").FullName;
    private readonly GameInstall _game;
    private readonly Clock _clock = new();

    private sealed class Clock : TimeProvider
    {
        public DateTimeOffset Now = new(2026, 12, 1, 12, 0, 0, TimeSpan.Zero);
        public override DateTimeOffset GetUtcNow() => Now;
    }

    public StockFileWatchTests()
    {
        _game = new GameInstall(Path.Combine(_root, "game"), Path.Combine(_root, "local"), "100", null);
        Write(Pak, "pak");
        Write(Bank, "original");
        Write(Movie, "movie");
    }

    public void Dispose() => Directory.Delete(_root, true);

    private string Record => Path.Combine(_root, "data", "stock-files.json");

    // A new object each time, as after a restart.
    private StockFileWatch Watch() => new(new FakePaths(Path.Combine(_root, "data"), Path.Combine(_root, "local")), _clock);
    private IReadOnlyList<string> Check(params string[] managed) => Watch().Check(_game, Managed(managed));
    private static HashSet<InstallTarget> Managed(params string[] paths) => paths.Select(p => InstallTarget.Create(TargetRoot.Game, p)).ToHashSet();

    private void Write(string relative, string content, DateTime? time = null)
    {
        var path = Path.Combine(_game.RootPath, relative);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, content);
        File.SetLastWriteTimeUtc(path, time ?? Old);
    }

    private void Delete(string relative) => File.Delete(Path.Combine(_game.RootPath, relative));

    [Fact]
    public void Settings_of_the_game_are_watched_too_unless_a_mod_covers_them()
    {
        const string levels = GameConfigPaths.Root + "/AILevelData.ini", hard = GameConfigPaths.Root + "/Difficulties/HardDifficulty.ini";
        Write(levels, "levels");
        Write(hard, "hard");
        Assert.Empty(Check());
        Write(levels, "changed by a mod of ours");
        Write(hard, "changed by hand");
        Assert.Equal([hard], Check(levels));
    }

    [Fact]
    public void Overwritten_and_missing_files_are_reported_until_they_are_accepted()
    {
        Assert.Empty(Check());
        Assert.Empty(Check());
        Write(Pak, "somebody's mod");
        Write(Bank, "ORIGINAL", Old.AddHours(1));
        Delete(Movie);

        Assert.Equal([Bank, Movie, Pak], Check());
        Assert.Equal([Bank, Movie, Pak], Check());
        Watch().Accept(_game, None);
        Assert.Empty(Check());
    }

    [Fact]
    public void Added_files_and_other_paks_are_no_change()
    {
        Check();
        Write(GameFolders.Fmod + "/Extra.bank", "x");
        Write(GameFolders.Movies + "/Extra.mp4", "x");
        Write(GameFolders.Paks + "/pakchunk99-Mods_X_P.pak", "x");
        Write(GameFolders.ManagedPaks + "/pakchunk0-Windows.pak", "x");
        Assert.Empty(Check());
        Delete(GameFolders.Fmod + "/Extra.bank");
        Assert.Empty(Check());
    }

    [Fact]
    public void A_new_build_or_another_folder_starts_over()
    {
        Check();
        Write(Pak, "new version");
        var updated = _game with { BuildId = "101" };
        Assert.Empty(Watch().Check(updated, None));
        Write(Pak, "overwritten by hand");
        Assert.Equal([Pak], Watch().Check(updated, None));

        var other = updated with { RootPath = Path.Combine(_root, "other") };
        Directory.CreateDirectory(other.RootPath);
        Assert.Empty(Watch().Check(other, None));
        // The record of the first folder is still there.
        Assert.Equal([Pak], Watch().Check(updated, None));
    }

    [Fact]
    public void It_says_when_nothing_was_compared_and_why()
    {
        // The record made in this run says nothing about the time before, however often it is looked at in the same run.
        var first = Watch();
        Assert.Equal(StockNotCompared.FirstTime, first.Compare(_game, None).NotCompared);
        Assert.Equal(StockNotCompared.FirstTime, first.Compare(_game, None).NotCompared);
        Assert.Equal(StockNotCompared.No, Watch().Compare(_game, None).NotCompared);

        // Updated while the program is open.
        var updated = _game with { BuildId = "101" };
        var open = Watch();
        Assert.Equal(StockNotCompared.No, open.Compare(_game, None).NotCompared);
        Assert.Equal(StockNotCompared.GameUpdated, open.Compare(updated, None).NotCompared);
        Assert.Equal(StockNotCompared.GameUpdated, open.Compare(updated, None).NotCompared);
        // What changes after the record is still found.
        Write(Pak, "overwritten");
        Assert.Equal([Pak], open.Compare(updated, None).Changed);
        open.Accept(updated, None);
        Assert.Equal(StockNotCompared.No, open.Compare(updated, None).NotCompared);
        Assert.Equal(StockNotCompared.No, Watch().Compare(updated, None).NotCompared);

        Watch().RecordAgainLater(updated);
        Assert.Equal(StockNotCompared.SteamRepairs, Watch().Compare(updated, None).NotCompared);
        _clock.Now += TimeSpan.FromHours(11);
        Assert.Equal(StockNotCompared.SteamRepairs, Watch().Compare(updated, None).NotCompared);
        // The first look after the period records as well.
        _clock.Now += TimeSpan.FromHours(2);
        Assert.Equal(StockNotCompared.SteamRepairs, Watch().Compare(updated, None).NotCompared);
        Assert.Equal(StockNotCompared.No, Watch().Compare(updated, None).NotCompared);

        Assert.Equal(StockNotCompared.NoVersion, Watch().Compare(updated with { BuildId = null }, None).NotCompared);
        File.WriteAllText(Record, """{"format":99,"games":[]}""");
        Assert.Equal(StockNotCompared.Unreadable, Watch().Compare(updated, None).NotCompared);
    }

    [Fact]
    public void Our_own_file_and_the_restored_original_are_not_reported()
    {
        Check();
        Write(Bank, "our replacement", Old.AddDays(1));
        Assert.Empty(Check(Bank));
        // Put back by a copy between drives: same content, new time.
        Write(Bank, "original", Old.AddDays(2));
        Assert.Empty(Check());
        Assert.Empty(Check());
        Write(Bank, "original", Old.AddDays(3));
        Assert.Equal([Bank], Check());
    }

    [Fact]
    public void An_original_that_we_covered_at_the_first_run_is_recorded_when_it_is_back()
    {
        Write(Bank, "our replacement");
        Write(GameFolders.Fmod + "/Ours.bank", "added by us");
        Assert.Empty(Check(Bank, GameFolders.Fmod + "/Ours.bank"));
        Write(Bank, "original");
        Delete(GameFolders.Fmod + "/Ours.bank");
        Assert.Empty(Check());
        Write(Bank, "overwritten by hand");
        Assert.Equal([Bank], Check());
    }

    [Fact]
    public void Accepting_keeps_what_is_known_about_a_covered_original()
    {
        Check();
        Write(Bank, "our replacement");
        Watch().Accept(_game, Managed(Bank));
        Write(Bank, "not the original");
        Assert.Equal([Bank], Check());
    }

    [Fact]
    public void While_steam_repairs_every_check_records_silently_also_after_restarts()
    {
        Check();
        Write(Pak, "overwritten");
        Watch().RecordAgainLater(_game);
        // Looked at while Steam still works, then repaired.
        Assert.Empty(Check());
        _clock.Now += TimeSpan.FromHours(11);
        Write(Pak, "pak", Old.AddDays(1));
        Assert.Empty(Check());

        _clock.Now += TimeSpan.FromHours(1);
        Assert.Empty(Check());
        Write(Pak, "overwritten again");
        Assert.Equal([Pak], Check());
    }

    [Fact]
    public void The_first_check_after_a_repair_records_even_when_the_period_is_over()
    {
        Check();
        Watch().RecordAgainLater(_game);
        Write(Pak, "repaired");
        _clock.Now += TimeSpan.FromDays(3);
        Assert.Empty(Check());
        Write(Pak, "overwritten");
        Assert.Equal([Pak], Check());
    }

    [Fact]
    public void Looked_at_during_the_repair_and_opened_again_days_later_is_no_alarm()
    {
        Check();
        Write(Pak, "overwritten");
        Watch().RecordAgainLater(_game);
        Assert.Empty(Check());
        Write(Pak, "pak", Old.AddDays(1));
        _clock.Now += TimeSpan.FromDays(2);
        Assert.Empty(Check());
        Write(Pak, "overwritten again");
        Assert.Equal([Pak], Check());
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Accepting_or_a_clock_set_back_ends_the_period(bool accept)
    {
        Watch().RecordAgainLater(_game);
        Assert.Empty(Check());
        if (accept) Watch().Accept(_game, None);
        else
        {
            _clock.Now -= TimeSpan.FromMinutes(1);
            Assert.Empty(Check());
        }
        Write(Pak, "overwritten");
        Assert.Equal([Pak], Check());
        _clock.Now += TimeSpan.FromHours(1);
        Assert.Equal([Pak], Check());
    }

    [Fact]
    public void Without_a_build_id_or_a_game_folder_nothing_happens()
    {
        Assert.Empty(Watch().Check(_game with { BuildId = null }, None));
        Watch().Accept(_game with { BuildId = " " }, None);
        Assert.Empty(Watch().Check(_game with { RootPath = Path.Combine(_root, "gone") }, None));
        Assert.False(File.Exists(Record));
    }

    [Fact]
    public void A_damaged_record_starts_over_and_a_newer_one_is_left_alone()
    {
        Check();
        File.WriteAllText(Record, "{ broken");
        Write(Pak, "changed");
        Assert.Empty(Check());
        Write(Pak, "changed again");
        Assert.Equal([Pak], Check());

        const string newer = """{"format":2,"games":"other"}""";
        File.WriteAllText(Record, newer);
        Assert.Empty(Check());
        Watch().Accept(_game, None);
        Assert.Equal(newer, File.ReadAllText(Record));
        Assert.Equal([Record], Directory.GetFiles(Path.GetDirectoryName(Record)!));
    }

    [Fact]
    public void Accepting_says_so_when_it_cannot_be_saved()
    {
        File.WriteAllText(Path.Combine(_root, "data"), "a file where the folder should be");
        Assert.Empty(Check());
        Assert.Contains("没能保存", Assert.Throws<InvalidOperationException>(() => Watch().Accept(_game, None)).Message);
    }
}
