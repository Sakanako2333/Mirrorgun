using System.Text.Json;
using RonMods.Contracts;

namespace RonMods.Deployment.Tests;

public class RonbankTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public static TheoryData<string> Ways => new("apply", "remove", "restore");

    private static string Read(string path) => File.ReadAllText(path);

    private static void Write(string path, string content) => Sandbox.Outside(path, content);

    // ---------- in and out ----------

    [Theory, MemberData(nameof(Ways))]
    public async Task It_is_installed_as_a_copy_and_leaves_nothing_behind(string how)
    {
        using var box = new RonbankBox();
        DesiredFile[] all = [.. box.Loader(), box.Sound()];
        var untouched = box.Box.Snapshot();

        var result = await box.Apply(all);
        Assert.Empty(result.Warnings);
        Assert.Equal(RonbankBox.DllText(), Read(box.Dll));
        Assert.Equal("[ronbank] 1", Read(box.Ini));
        Assert.False(new RealFileSystem().SameFile(box.Dll, all[0].SourcePath));
        var engine = box.Box.Engine();
        Assert.Contains(all[0].Target, engine.ManagedTargets);
        Assert.Equal(IModStore.BankLoaderId, engine.ManagedOwners[all[0].Target]);
        Assert.False(engine.Preview(all).NeedsApply);
        Assert.Empty(engine.CheckDrift());

        await box.Leave(how);
        Assert.False(File.Exists(box.Dll) || File.Exists(box.Ini));
        Assert.Equal(how != "restore", File.Exists(box.Box.G(box.Sound().Target.RelativePath)));
        await box.Restore();
        Assert.Equal(untouched, box.Box.Snapshot());
        Assert.Empty(box.Box.Engine().StoredPlayerFiles);
    }

    [Theory]
    [InlineData("ReadyOrNot/Binaries/Win64/dxgi.dll")]
    [InlineData("ReadyOrNot/Binaries/Win64/sub/dsound.dll")]
    [InlineData("dsound.dll")]
    [InlineData("ReadyOrNot/Binaries/Win64/ronbank.log")]
    public async Task No_other_place_is_written_to(string target)
    {
        using var box = new RonbankBox();
        var file = box.Loader()[0] with { Target = InstallTarget.Create(TargetRoot.Game, target) };
        var before = box.Box.Snapshot();
        Assert.Contains("ronbank", (await Assert.ThrowsAsync<DeploymentException>(() => box.Apply(file, box.Sound()))).Message);
        await Assert.ThrowsAsync<DeploymentException>(() => box.Apply(file with { Target = InstallTarget.Create(TargetRoot.LocalAppData, RonbankPaths.Dll) }));
        Assert.Equal(before.Split('\n').Where(l => !l.Contains("Gun")), box.Box.Snapshot().Split('\n').Where(l => !l.Contains("Gun")));
    }

    [Fact]
    public async Task An_update_replaces_both_files()
    {
        using var box = new RonbankBox();
        await box.Apply(box.Loader());
        await box.Apply(box.Loader("2"));
        Assert.Equal(RonbankBox.DllText("2"), Read(box.Dll));
        Assert.Equal("[ronbank] 2", Read(box.Ini));
        Assert.False(box.Box.Engine().Preview(box.Loader("2")).NeedsApply);
        Assert.Empty(box.Box.Engine().StoredPlayerFiles);
    }

    [Fact]
    public void A_game_folder_that_is_too_long_is_reported_under_the_id_of_ronbank()
    {
        using var box = new RonbankBox();
        box.Box.MaxPath = box.Dll.Length + 5;
        var refused = Assert.Single(box.Box.Engine().FindTooLong(box.Loader()));
        Assert.Equal(IModStore.BankLoaderId, refused.ModId);
        Assert.Contains(box.Ini, refused.Message); // the longest of its paths
    }

    // ---------- a dsound.dll of somebody else ----------

    /// <summary>The same bytes as ours prove nothing either: the player may have put in the same version.</summary>
    [Theory]
    [InlineData("other tool", "PLAYER ini")]
    [InlineData("other tool", null)]
    [InlineData("same", "PLAYER ini")]
    [InlineData("same", "[ronbank] 1")]
    [InlineData("same", null)]
    public async Task A_dll_that_is_not_ours_is_never_touched_and_the_sounds_are_installed(string content, string? settings)
    {
        using var box = new RonbankBox();
        DesiredFile[] all = [.. box.Loader(), box.Sound(), box.Pak()];
        Write(box.Dll, content == "same" ? RonbankBox.DllText() : content);
        if (settings is not null) Write(box.Ini, settings);
        Write(box.Log, "their log");
        var untouched = box.Box.Snapshot();
        var time = File.GetLastWriteTimeUtc(box.Dll);

        var skipped = Assert.Single(box.Box.Engine().Preview(all).Skipped);
        Assert.Equal((all[0].Target, IModStore.BankLoaderId), (skipped.Target, skipped.ModId));
        Assert.Contains(box.Dll, skipped.Reason);
        var result = await box.Apply(all);
        Assert.Contains(result.Warnings, w => w.Contains(box.Dll));
        Assert.True(File.Exists(box.Box.G(all[2].Target.RelativePath)) && File.Exists(box.Box.G(all[3].Target.RelativePath)));
        Assert.Equal(settings is not null, File.Exists(box.Ini));
        Assert.Equal([all[2].Target, all[3].Target], box.Box.Engine().ManagedTargets.OrderBy(t => t.RelativePath.Contains("~mods")));
        Assert.False(box.Box.Engine().Preview(all).NeedsApply);
        Assert.False(Directory.Exists(box.Box.Originals));

        await box.Remove();
        await box.Restore();
        Assert.Equal(untouched, box.Box.Snapshot());
        Assert.Equal(time, File.GetLastWriteTimeUtc(box.Dll));
        Assert.Empty(box.Box.Engine().SetAside);
        Assert.Empty(box.Box.Engine().StoredPlayerFiles);
    }

    [Fact]
    public async Task A_folder_or_link_in_the_place_of_the_dll_does_not_stop_the_other_mods()
    {
        using var box = new RonbankBox();
        DesiredFile[] all = [.. box.Loader(), box.Sound()];
        Directory.CreateDirectory(box.Dll);
        await box.Apply(all);
        Assert.True(File.Exists(box.Box.G(all[2].Target.RelativePath)) && !File.Exists(box.Ini));
        Directory.Delete(box.Dll);

        var elsewhere = Path.Combine(box.Box.Root, "elsewhere.dll");
        Write(elsewhere, "of another manager");
        if (!TryLink(box.Dll, elsewhere)) Assert.Skip("这个系统不允许当前用户创建符号链接");
        await box.Apply(all);
        await box.Restore();
        Assert.Equal("of another manager", Read(box.Dll));

        // Ours was installed and then replaced by a link.
        File.Delete(box.Dll);
        await box.Apply(box.Loader());
        File.Delete(box.Dll);
        TryLink(box.Dll, elsewhere);
        Assert.Contains((await box.Apply(all)).Warnings, w => w.Contains(box.Dll) && w.Contains("别的程序换掉了"));
        Assert.True(File.Exists(box.Box.G(all[2].Target.RelativePath)));
        await box.Restore();
        Assert.Equal("of another manager", Read(box.Dll));
        Assert.Equal("of another manager", Read(elsewhere));
    }

    private static bool TryLink(string path, string to)
    {
        try
        {
            File.CreateSymbolicLink(path, to);
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    [Theory]
    [InlineData("copy")]
    [InlineData("rename")]
    public async Task A_dll_that_appears_during_the_run_stays_and_everything_is_undone(string at)
    {
        using var box = new RonbankBox();
        DesiredFile[] all = [box.Pak(), .. box.Loader(), box.Sound()];
        var untouched = box.Box.Snapshot();
        var engine = box.Box.Engine();
        box.Box.Fs.Fail = (operation, path) =>
        {
            if (operation == at && path.StartsWith(box.Dll, StringComparison.Ordinal) && !File.Exists(box.Dll)) Write(box.Dll, "other tool");
            return null;
        };
        await Assert.ThrowsAsync<DeploymentException>(() => engine.ApplyAsync(all, null, Ct));
        Assert.Equal("other tool", Read(box.Dll));
        File.Delete(box.Dll);
        Assert.Equal(untouched, box.Box.Snapshot());
    }

    /// <summary>The program stops in the middle, and before it is started again another tool puts its dll there.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Recovering_leaves_a_dll_that_came_after_the_crash(bool removing)
    {
        for (var crashAt = 0; ; crashAt++)
        {
            using var box = new RonbankBox();
            DesiredFile[] all = [.. box.Loader(), box.Sound(), box.Pak()];
            if (removing) await box.Apply(all);
            var engine = box.Box.Engine();
            box.Box.Fs.CrashAt = crashAt;
            try
            {
                await engine.ApplyAsync(removing ? [] : all, null, Ct);
                Assert.True(crashAt > 10);
                return;
            }
            catch (Exception) when (box.Box.Fs.Dead)
            {
            }
            Write(box.Dll, "other tool");
            await box.Box.Engine().RecoverAsync(Ct);
            Assert.Equal("other tool", Read(box.Dll));

            // Whether our records still list a dll or not, the file of the other tool is somewhere at the end.
            await box.Apply(all);
            Assert.Equal("other tool", Read(box.Dll));
            await box.Restore();
            Assert.Single(box.Scripts.Places("other tool"));
            Assert.False(Directory.Exists(box.Box.Originals), $"crash at {crashAt}");
        }
    }

    [Fact]
    public async Task With_lost_records_a_dll_in_the_game_counts_as_somebody_elses()
    {
        using var box = new RonbankBox();
        DesiredFile[] all = [.. box.Loader(), box.Pak()];
        await box.Apply(all);
        File.WriteAllText(box.Box.ManifestFile, "{ broken");
        await box.Apply(all);
        Assert.DoesNotContain(all[0].Target, box.Box.Engine().ManagedTargets);
        await box.Restore();
        Assert.Equal(RonbankBox.DllText(), Read(box.Dll));
    }

    // ---------- what the player changed ----------

    [Theory, MemberData(nameof(Ways))]
    public async Task Changed_settings_leave_with_ronbank_and_come_back_with_it(string how)
    {
        using var box = new RonbankBox();
        DesiredFile[] all = [.. box.Loader(), box.Sound()];
        await box.Apply(all);
        Write(box.Ini, "PLAYER ini");
        Assert.Empty(box.Box.Engine().CheckDrift());
        Assert.False(box.Box.Engine().Preview(all).NeedsApply);

        var result = await box.Leave(how);
        Assert.False(File.Exists(box.Dll) || File.Exists(box.Ini));
        Assert.Equal("PLAYER ini", Read(box.StoredIni));
        Assert.Contains(result.Warnings, w => w.Contains("ronbank.ini") && w.Contains(box.Store));
        Assert.Equal(("ronbank-loader", "ronbank.ini"), box.Box.Engine().StoredPlayerFiles.Select(s => (s.Folder, Assert.Single(s.Files))).Single());
        Assert.Equal((PlayerFileAction.PutBack, "ronbank.ini"), box.Box.Engine().Preview(all).PlayerFiles.Select(f => (f.Action, f.Path)).Single());

        await box.Apply(all);
        Assert.Equal("PLAYER ini", Read(box.Ini));
        Assert.Empty(box.Box.Engine().StoredPlayerFiles);
        Assert.False(box.Box.Engine().Preview(all).NeedsApply);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Changed_settings_survive_an_update(bool switchedOffBetween)
    {
        using var box = new RonbankBox();
        await box.Apply(box.Loader());
        Write(box.Ini, "PLAYER ini");
        if (switchedOffBetween) await box.Apply();
        await box.Apply(box.Loader("2"));
        Assert.Equal((RonbankBox.DllText("2"), "PLAYER ini"), (Read(box.Dll), Read(box.Ini)));
        Assert.False(box.Box.Engine().Preview(box.Loader("2")).NeedsApply);
        await box.Restore();
        Assert.Single(box.Scripts.Places("PLAYER ini"));
    }

    [Fact]
    public async Task Settings_are_kept_whichever_version_brings_a_settings_file()
    {
        using var box = new RonbankBox();
        // Written by the player beside a ronbank that came without one.
        await box.Apply(box.Loader("1", settings: false));
        Write(box.Ini, "PLAYER ini");
        Assert.False(box.Box.Engine().Preview(box.Loader("1", settings: false)).NeedsApply);
        await box.Apply();
        Assert.Equal("PLAYER ini", Read(box.StoredIni));
        await box.Apply(box.Loader("1", settings: false));
        Assert.Equal("PLAYER ini", Read(box.Ini));

        // The next version has one, the one after it has none again.
        await box.Apply(box.Loader("2"));
        Assert.Equal((RonbankBox.DllText("2"), "PLAYER ini"), (Read(box.Dll), Read(box.Ini)));
        await box.Apply(box.Loader("3", settings: false));
        Assert.Equal((RonbankBox.DllText("3"), "PLAYER ini"), (Read(box.Dll), Read(box.Ini)));
        await box.Restore();
        Assert.False(File.Exists(box.Ini));
        Assert.Equal("PLAYER ini", Read(box.StoredIni));
        Assert.Single(box.Scripts.Places("PLAYER ini"));
    }

    /// <summary>What is not what we installed is not ours, whatever happens to ronbank afterwards. The settings beside it are used by it now.</summary>
    [Theory]
    [InlineData("apply")]
    [InlineData("remove")]
    [InlineData("restore")]
    [InlineData("update")]
    [InlineData("same")]
    public async Task A_dll_put_over_ours_is_no_longer_ours_and_stays(string how)
    {
        using var box = new RonbankBox();
        box.Loader("2");
        DesiredFile[] all = [.. box.Loader(), box.Sound()];
        await box.Apply(all);
        Write(box.Dll, "other tool");
        Write(box.Ini, "PLAYER ini");
        Write(box.Log, "log 1");
        var time = File.GetLastWriteTimeUtc(box.Dll);
        // At once, before any run: nothing may take it for ours.
        var engine = box.Box.Engine();
        Assert.DoesNotContain(all[0].Target, engine.ManagedTargets);
        Assert.DoesNotContain(all[0].Target, engine.ManagedOwners.Keys);
        Assert.DoesNotContain(all[1].Target, engine.ManagedTargets);
        Assert.Contains(all[2].Target, engine.ManagedTargets);
        // With nothing else to do, this alone makes the player apply, which ends the record.
        foreach (var wanted in new DesiredFile[][] { all, all[2..], [] })
        {
            var preview = engine.Preview(wanted);
            var drift = Assert.Single(preview.Drifted);
            Assert.Equal((all[0].Target, DriftKind.Changed, true), (drift.Target, drift.Kind, preview.NeedsApply));
        }
        // It is no file that applying would put back.
        Assert.Empty(engine.CheckDrift());

        var result = how switch { "update" => await box.Apply([.. box.Loader("2"), box.Sound()]), "same" => await box.Apply(all), _ => await box.Leave(how) };
        Assert.Single(result.Warnings, w => w.Contains(box.Dll));
        Assert.Contains("别的程序换掉了", result.Warnings.Single(w => w.Contains(box.Dll)));
        Assert.Equal(("other tool", time), (Read(box.Dll), File.GetLastWriteTimeUtc(box.Dll)));
        Assert.Equal(("log 1", "PLAYER ini"), (Read(box.Log), Read(box.Ini)));
        Assert.Empty(box.Box.Engine().StoredPlayerFiles);
        Assert.DoesNotContain("BankLoader", Read(box.Box.ManifestFile));

        // Said once; and it stays through everything that comes later.
        Assert.False(box.Box.Engine().Preview(box.Sound() is var sound && how != "restore" ? [sound] : []).NeedsApply);
        Assert.DoesNotContain((await box.Apply(box.Sound(), box.Pak())).Warnings, w => w.Contains("dsound.dll"));
        await box.Apply([.. box.Loader("2"), box.Sound()]);
        await box.Restore();
        Assert.Equal(("other tool", time), (Read(box.Dll), File.GetLastWriteTimeUtc(box.Dll)));
        Assert.Equal("PLAYER ini", Read(box.Ini));
        Assert.False(File.Exists(Path.Combine(box.Store, "dsound.dll")));
        Assert.False(Directory.Exists(box.Box.Originals));

        // Out of the way, the library's copy comes back. The settings of the other one wait in the backups.
        File.Delete(box.Dll);
        await box.Apply(all);
        Assert.Equal((RonbankBox.DllText(), "[ronbank] 1"), (Read(box.Dll), Read(box.Ini)));
        await box.Restore();
        Assert.Equal("PLAYER ini", Read(box.Ini));
    }

    [Fact]
    public async Task Moving_other_files_drops_the_record_of_a_replaced_dll_too()
    {
        using var box = new RonbankBox();
        await box.Apply(box.Loader("1", settings: false));
        Write(box.Dll, "other tool");
        var entry = await box.Box.Engine().SetAsideAsync([InstallTarget.Create(TargetRoot.Game, RonbankPaths.Dll)], null, Ct);
        Assert.Empty(box.Box.Engine().ManagedTargets);
        Assert.Empty(box.Box.Engine().CheckDrift());
        Assert.Empty((await box.Box.Engine().PutBackAsync(entry.Id, null, Ct)).Warnings);
        Assert.Equal("other tool", Read(box.Dll));
    }

    /// <summary>The player agreed to the dll in the library, not to one that lies among the kept files.</summary>
    [Fact]
    public async Task Only_the_dll_of_the_library_ever_goes_into_the_game()
    {
        using var box = new RonbankBox();
        foreach (var place in new[] { "dsound.dll", "_旧版/2026-12-27/dsound.dll" }) Write(Path.Combine(box.Store, place), "PLAYER dll");
        using (var sha = System.Security.Cryptography.SHA256.Create())
        {
            var original = Convert.ToHexString(sha.ComputeHash(File.ReadAllBytes(box.Loader()[0].SourcePath)));
            File.WriteAllText(Path.Combine(box.Store, "index.json"), JsonSerializer.Serialize(new { Version = 1, Files = new[] { "dsound.dll", "_旧版/2026-12-27/dsound.dll" }.Select(p => new { Path = p, Original = original, Loader = (string?)null }) }));
        }
        foreach (var version in new[] { "2", "1" })
        {
            await box.Apply(box.Loader(version));
            Assert.Equal(RonbankBox.DllText(version), Read(box.Dll));
        }
        Assert.Equal(2, box.Scripts.Places("PLAYER dll").Length);
    }

    /// <summary>It comes between the first look and the one the plan is made from.</summary>
    [Theory]
    [InlineData("other tool")]
    [InlineData("same")]
    public async Task A_dll_that_appears_while_planning_is_left_alone(string content)
    {
        using var box = new RonbankBox();
        DesiredFile[] all = [.. box.Loader(), box.Sound()];
        var text = content == "same" ? RonbankBox.DllText() : content;
        var engine = box.Box.Engine();
        var looks = 0;
        box.Box.Fs.OnStat = path =>
        {
            // The second and third look are for a link in the way and for the plan itself.
            if (path == box.Dll && ++looks == 3) Write(box.Dll, text);
        };
        await engine.ApplyAsync(all, null, Ct);
        Assert.True(looks >= 3);
        Assert.Equal(text, Read(box.Dll));
        Assert.Equal([all[2].Target], box.Box.Engine().ManagedTargets);
        Assert.False(File.Exists(box.Ini) || Directory.Exists(box.Box.Originals));
        await box.Restore();
        Assert.Equal(text, Read(box.Dll));
    }

    [Fact]
    public async Task A_folder_or_link_in_the_place_of_the_settings_leaves_out_only_them()
    {
        using var box = new RonbankBox();
        DesiredFile[] all = [.. box.Loader(), box.Sound()];
        Directory.CreateDirectory(box.Ini);
        Assert.Equal(all[1].Target, Assert.Single(box.Box.Engine().Preview(all).Skipped).Target);
        Assert.Contains((await box.Apply(all)).Warnings, w => w.Contains(box.Ini));
        Assert.True(File.Exists(box.Dll) && File.Exists(box.Box.G(all[2].Target.RelativePath)));
        Assert.False(box.Box.Engine().Preview(all).NeedsApply);
        await box.Restore();
        Assert.True(Directory.Exists(box.Ini) && !File.Exists(box.Dll));
        Directory.Delete(box.Ini);

        // Ours was replaced by a link, and settings of the player are waiting.
        await box.Apply(all);
        Write(box.Ini, "PLAYER ini");
        await box.Apply();
        await box.Apply(box.Loader());
        var elsewhere = Path.Combine(box.Box.Root, "elsewhere.ini");
        File.Move(box.Ini, elsewhere);
        if (!TryLink(box.Ini, elsewhere)) Assert.Skip("这个系统不允许当前用户创建符号链接");
        await box.Apply(all);
        Assert.True(File.Exists(box.Box.G(all[2].Target.RelativePath)));
        await box.Restore();
        Assert.Equal("PLAYER ini", Read(elsewhere));
        Assert.False(File.Exists(box.Dll));
    }

    [Fact]
    public async Task Script_mods_with_the_names_used_here_keep_their_own_files()
    {
        using var box = new RonbankBox();
        DesiredFile[] mods = [.. box.Loader(), Script("ronbank"), Script("ronbank-loader")];
        DesiredFile Script(string folder) => box.Scripts.Script(folder, "v1", $"{folder}/ronbank.ini", $"MOD {folder}");
        await box.Apply(mods);
        Write(box.Ini, "PLAYER loader");
        Write(box.Scripts.InMods("ronbank/ronbank.ini"), "PLAYER script 1");
        Write(box.Scripts.InMods("ronbank-loader/ronbank.ini"), "PLAYER script 2");

        // Only ronbank itself comes back, then only the script mods.
        await box.Apply();
        Assert.Equal("PLAYER script 1", Read(box.Scripts.Stored("ronbank/ronbank.ini")));
        await box.Apply(mods[..2]);
        Assert.Equal("PLAYER loader", Read(box.Ini));
        Assert.False(Directory.Exists(box.Scripts.InMods("ronbank")) || Directory.Exists(box.Scripts.InMods("ronbank-loader")));
        await box.Apply(mods[2..]);
        Assert.False(File.Exists(box.Ini));
        Assert.Equal("PLAYER script 1", Read(box.Scripts.InMods("ronbank/ronbank.ini")));
        Assert.Equal("PLAYER script 2", Read(box.Scripts.InMods("ronbank-loader/ronbank.ini")));
        box.Scripts.AssertOnce("end", "PLAYER loader", "PLAYER script 1", "PLAYER script 2");
    }

    [Fact]
    public async Task Kept_settings_can_be_deleted_by_the_player()
    {
        using var box = new RonbankBox();
        await box.Apply(box.Loader());
        Write(box.Ini, "PLAYER ini");
        await box.Apply();
        await box.Box.Engine().DeletePlayerFilesAsync("ronbank-loader", Ct);
        Assert.Empty(box.Box.Engine().StoredPlayerFiles);
        await box.Apply(box.Loader());
        Assert.Equal("[ronbank] 1", Read(box.Ini));
    }

    // ---------- the log, and files from before ----------

    [Theory, MemberData(nameof(Ways))]
    public async Task The_log_leaves_with_our_dll_and_only_then(string how)
    {
        using var box = new RonbankBox();
        await box.Apply([.. box.Loader(), box.Sound()]);
        Write(box.Log, "log 1");
        await box.Apply([.. box.Loader("2"), box.Sound()]);
        Assert.Equal("log 1", Read(box.Log));
        await box.Leave(how);
        Assert.False(File.Exists(box.Log));
        Assert.Equal("log 1", Read(box.StoredLog));

        // Only the last one is kept.
        await box.Apply([.. box.Loader(), box.Sound()]);
        Assert.False(File.Exists(box.Log));
        Write(box.Log, "log 2");
        await box.Leave(how);
        Assert.Equal("log 2", Read(box.StoredLog));
        Assert.Empty(box.Scripts.Places("log 1"));
    }

    [Fact]
    public async Task The_log_leaves_also_when_the_dll_is_already_gone()
    {
        using var box = new RonbankBox();
        await box.Apply(box.Loader());
        Write(box.Log, "log 1");
        File.Delete(box.Dll);
        await box.Apply();
        Assert.False(File.Exists(box.Log) || File.Exists(box.Ini));
    }

    [Fact]
    public async Task What_an_earlier_ronbank_left_is_there_again_afterwards()
    {
        using var box = new RonbankBox();
        box.Loader(); box.Loader("2", settings: false);
        Write(box.Ini, "old ini");
        Write(box.Log, "old log");
        var untouched = box.Box.Snapshot();
        await box.Apply(box.Loader());
        Assert.Equal("[ronbank] 1", Read(box.Ini));
        Assert.Contains(InstallTarget.Create(TargetRoot.Game, RonbankPaths.Log), box.Box.Engine().StayingFiles);
        await box.Apply(box.Loader());
        await box.Restore();
        Assert.Equal(untouched, box.Box.Snapshot());

        // A ronbank without settings of its own uses the file that is there.
        await box.Apply(box.Loader("2", settings: false));
        Assert.Equal(2, box.Box.Engine().StayingFiles.Count);
        await box.Apply(box.Loader("2", settings: false));
        await box.Restore();
        Assert.Equal(untouched, box.Box.Snapshot());
        Assert.Empty(box.Box.Engine().StoredPlayerFiles);
    }

    // ---------- the virus scanner ----------

    [Fact]
    public async Task A_dll_that_disappeared_is_missing_and_comes_back_or_is_forgotten()
    {
        using var box = new RonbankBox();
        DesiredFile[] all = [.. box.Loader(), box.Sound()];
        var untouched = box.Box.Snapshot();
        await box.Apply(all);
        File.Delete(box.Dll);
        var drift = Assert.Single(box.Box.Engine().CheckDrift());
        Assert.Equal((DriftKind.Missing, all[0].Target, "ronbank"), (drift.Kind, drift.Target, drift.ModName));
        Assert.True(box.Box.Engine().Preview(all).NeedsApply);
        await box.Apply(all);
        Assert.Equal(RonbankBox.DllText(), Read(box.Dll));

        // The library copy is gone as well: the manager no longer asks for it.
        File.Delete(box.Dll);
        File.Delete(all[0].SourcePath);
        await box.Apply(all[2]);
        Assert.False(File.Exists(box.Dll) || File.Exists(box.Ini));
        Assert.Empty(box.Box.Engine().CheckDrift());
        Write(all[0].SourcePath, RonbankBox.DllText());
        await box.Restore();
        Assert.Equal(untouched, box.Box.Snapshot());
    }

    public static TheoryData<string> Scanners => new("gone", "gone later", "denied", "infected", "library");

    /// <summary>Everything else is installed as usual, and the next run tries ronbank again.</summary>
    [Theory, MemberData(nameof(Scanners))]
    public async Task A_dll_that_is_taken_away_at_once_does_not_keep_the_rest_out(string how)
    {
        using var box = new RonbankBox();
        DesiredFile[] all = [box.Pak(), .. box.Loader(), box.Sound()];
        var untouched = box.Box.Snapshot();
        var dll = Read(all[1].SourcePath);
        var engine = box.Box.Engine();
        box.Box.Fs.Fail = (operation, path) =>
        {
            var last = path == box.Box.G(all[3].Target.RelativePath);
            if (how == "gone" && path != box.Dll || how == "gone later" && last) File.Delete(box.Dll);
            if (how == "library" && operation == "mkdir") File.Delete(all[1].SourcePath);
            return !path.StartsWith(box.Dll, StringComparison.Ordinal) || operation != "copy" ? null
                : how == "denied" ? new UnauthorizedAccessException() : how == "infected" ? new IOException("virus", unchecked((int)0x800700E1)) : null;
        };
        var result = await engine.ApplyAsync(all, null, Ct);
        Assert.Contains("杀毒软件", Assert.Single(result.Warnings));
        Assert.Contains(how == "denied" ? "没有写入权限" : "没能留在游戏里", result.Warnings[0]);
        Assert.Contains("dsound.dll", result.Warnings[0]);
        Assert.True(File.Exists(box.Box.G(all[0].Target.RelativePath)) && File.Exists(box.Box.G(all[3].Target.RelativePath)));
        Assert.False(File.Exists(box.Dll) || File.Exists(box.Ini) || box.Box.HasJournal);
        Assert.Equal(2, box.Box.Engine().ManagedTargets.Count);

        if (how == "library") Write(all[1].SourcePath, dll);
        Assert.True(box.Box.Engine().Preview(all).NeedsApply);
        await box.Apply(all);
        Assert.Equal(dll, Read(box.Dll));
        await box.Restore();
        Assert.Equal(untouched, box.Box.Snapshot());
    }

    [Fact]
    public async Task It_is_tried_once_more_only_and_other_failures_still_undo_everything()
    {
        using var box = new RonbankBox();
        DesiredFile[] all = [box.Pak(), .. box.Loader(), box.Sound()];
        var untouched = box.Box.Snapshot();
        var sound = box.Box.G(all[3].Target.RelativePath);

        // The second run fails for a reason of its own.
        var runs = 0;
        var engine = box.Box.Engine();
        box.Box.Fs.Fail = (operation, path) =>
        {
            if (operation == "write" && path.EndsWith("journal.json", StringComparison.Ordinal)) runs++;
            return operation == "copy" && (path.StartsWith(box.Dll, StringComparison.Ordinal) || path.StartsWith(sound, StringComparison.Ordinal)) ? new UnauthorizedAccessException() : null;
        };
        var error = await Assert.ThrowsAsync<DeploymentException>(() => engine.ApplyAsync(all, null, Ct));
        Assert.Contains(sound, error.Message);
        Assert.Equal(2, runs);
        Assert.Equal(untouched, box.Box.Snapshot());

        foreach (var failure in new Exception[] { Errors.SharingViolation(), Errors.DiskFull(), new OperationCanceledException() })
        {
            runs = 0;
            engine = box.Box.Engine();
            box.Box.Fs.Fail = (operation, path) =>
            {
                if (operation == "write" && path.EndsWith("journal.json", StringComparison.Ordinal)) runs++;
                return operation == "copy" && path.StartsWith(box.Dll, StringComparison.Ordinal) ? failure : null;
            };
            await Assert.ThrowsAnyAsync<Exception>(() => engine.ApplyAsync(all, null, Ct));
            Assert.Equal(1, runs);
            Assert.Equal(untouched, box.Box.Snapshot());
        }
    }

    [Fact]
    public async Task A_dll_the_running_game_holds_stays_and_so_does_everything_else()
    {
        using var box = new RonbankBox();
        await box.Apply([.. box.Loader(), box.Sound()]);
        Write(box.Ini, "PLAYER ini");
        Write(box.Log, "log 1");
        var before = box.Scripts.Snapshot();
        var engine = box.Box.Engine();
        box.Box.Fs.Fail = (_, path) => path.StartsWith(box.Dll, StringComparison.Ordinal) ? Errors.SharingViolation() : null;
        Assert.Contains("占用", (await Assert.ThrowsAsync<DeploymentException>(() => engine.RestoreAllAsync(null, Ct))).Message);
        Assert.Equal(before, box.Scripts.Snapshot());
    }

    // ---------- set aside ----------

    [Fact]
    public async Task One_put_in_by_hand_can_be_set_aside_and_only_comes_back_when_ours_is_gone()
    {
        using var box = new RonbankBox();
        box.Loader();
        Write(box.Dll, "by hand");
        Write(box.Ini, "PLAYER ini");
        Write(box.Log, "their log");
        var untouched = box.Box.Snapshot();
        InstallTarget[] files = [.. new[] { RonbankPaths.Dll, RonbankPaths.Settings, RonbankPaths.Log }.Select(p => InstallTarget.Create(TargetRoot.Game, p))];
        var entry = await box.Box.Engine().SetAsideAsync(files, null, Ct);
        Assert.Equal(3, entry.Files.Count);
        Assert.False(File.Exists(box.Dll) || File.Exists(box.Ini) || File.Exists(box.Log));

        await box.Apply(box.Loader("1", settings: false));
        await Assert.ThrowsAsync<DeploymentException>(() => box.Box.Engine().SetAsideAsync([files[0]], null, Ct));
        // Also while ours is missing: the place is recorded as ours.
        File.Delete(box.Dll);
        var held = await box.Box.Engine().PutBackAsync(entry.Id, null, Ct);
        Assert.Contains("需要 ronbank 的 Mod", Assert.Single(held.Warnings));
        Assert.False(File.Exists(box.Dll) || File.Exists(box.Ini) || File.Exists(box.Log));

        await box.Apply();
        Assert.Empty((await box.Box.Engine().PutBackAsync(entry.Id, null, Ct)).Warnings);
        Assert.Equal(untouched, box.Box.Snapshot());
        Assert.Empty(box.Box.Engine().SetAside);
    }

    // ---------- records ----------

    private static int VersionOf(string json) => JsonDocument.Parse(json).RootElement.GetProperty("Version").GetInt32();

    /// <summary>
    /// The version before 0.7.0 reads the whole file first and then looks at the version. A kind it does not know among
    /// the entries would make it say "damaged" and forget everything that is installed.
    /// </summary>
    [Fact]
    public async Task Records_have_version_2_only_with_ronbank_and_nothing_an_older_program_stumbles_over()
    {
        using var box = new RonbankBox();
        await box.Apply(box.Sound());
        Assert.Equal(1, VersionOf(Read(box.Box.ManifestFile)));
        Assert.DoesNotContain("BankLoader", Read(box.Box.ManifestFile));

        await box.Apply([.. box.Loader(), box.Sound()]);
        var text = Read(box.Box.ManifestFile);
        Assert.Equal(2, VersionOf(text));
        using (var json = JsonDocument.Parse(text))
        {
            Assert.Equal("FmodBank", Assert.Single(json.RootElement.GetProperty("Entries").EnumerateArray()).GetProperty("Kind").GetString());
            Assert.Equal(2, json.RootElement.GetProperty("BankLoader").GetArrayLength());
        }
        Assert.Equal(3, box.Box.Engine().ManagedTargets.Count);

        await box.Apply(box.Sound());
        Assert.Equal(1, VersionOf(Read(box.Box.ManifestFile)));
        await box.Apply([.. box.Loader(), box.Sound()]);
        File.WriteAllText(box.Box.ManifestFile, Read(box.Box.ManifestFile).Replace("\"Version\": 2", "\"Version\": 9"));
        Assert.Contains("更新版本", Assert.Throws<DeploymentException>(() => box.Box.Engine().ManagedTargets).Message);
        Assert.Contains("更新版本", (await Assert.ThrowsAsync<DeploymentException>(() => box.Apply())).Message);
    }

    [Fact]
    public async Task The_journal_has_version_2_when_ronbank_comes_or_leaves()
    {
        using var box = new RonbankBox();
        async Task<int> JournalVersion(params DesiredFile[] files)
        {
            var engine = box.Box.Engine();
            var version = 0;
            box.Box.Fs.Fail = (operation, path) =>
            {
                if (version == 0 && operation == "append") version = VersionOf(Read(Path.Combine(Path.GetDirectoryName(path)!, "journal.json")));
                return null;
            };
            await engine.ApplyAsync(files, null, Ct);
            return version;
        }
        Assert.Equal(1, await JournalVersion(box.Sound()));
        Assert.Equal(2, await JournalVersion([.. box.Loader(), box.Sound()]));
        Assert.Equal(2, await JournalVersion([.. box.Loader(), box.Sound(), box.Pak()]));
        Assert.Equal(2, await JournalVersion(box.Sound()));
        Assert.Equal(1, await JournalVersion());
    }

    [Fact]
    public async Task Records_follow_a_moved_library_and_a_moved_game()
    {
        using var box = new RonbankBox();
        await box.Apply([.. box.Loader(), box.Sound()]);
        Write(box.Ini, "PLAYER ini");
        var factory = new DeploymentEngineFactory(box.Box.State, Sandbox.NewFs());
        var library = Path.Combine(box.Box.Root, "library 2");
        Directory.Move(box.Box.Library, library);
        factory.FollowMovedLibrary(box.Box.Library, library, copied: false);
        DesiredFile Moved(DesiredFile file) => file with { SourcePath = Path.Combine(library, Path.GetRelativePath(box.Box.Library, file.SourcePath)) };
        Directory.CreateDirectory(box.Box.Library);
        var game = Path.Combine(box.Box.Root, "game 2");
        Directory.Move(box.Box.Game, game);
        var install = box.Box.Install with { RootPath = game };
        Assert.True(factory.TryFollowMovedGame(box.Box.Game, install, library));

        var engine = factory.Create(install, library);
        Assert.Equal(3, engine.ManagedTargets.Count);
        // Only to get the wanted files again; they are the ones that were moved.
        var source = Path.Combine(library, "ronbank", "1", "dsound.dll");
        var target = InstallTarget.Create(TargetRoot.Game, RonbankPaths.Dll);
        var dll = Moved(new DesiredFile(IModStore.BankLoaderId, "ronbank", Path.Combine(box.Box.Library, "ronbank", "1", "dsound.dll"), target, FileKind.BankLoader, new FileInfo(source).Length));
        Assert.DoesNotContain(engine.Preview([dll]).Steps, s => s.Target.Equals(target));
        await engine.RestoreAllAsync(null, Ct);
        Assert.False(File.Exists(install.Resolve(target)));
        Assert.Equal("PLAYER ini", Read(box.StoredIni));
    }
}
