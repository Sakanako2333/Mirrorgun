namespace RonMods.EndToEnd.Tests;

/// <summary>Mods that have the same files in their paks. What is really the same is no conflict.</summary>
public sealed class SameContentScenarios
{
    private const string Mount = "../../../ReadyOrNot/Content/";
    private static byte[] Bytes(string text) => [.. Enumerable.Repeat(System.Text.Encoding.UTF8.GetBytes(text), 40).SelectMany(b => b)];

    private static ArchiveEntry Pak(string path, params (string Asset, string Content)[] files) =>
        new(path, PakWriter.Build(Mount, [.. files.Select((f, i) => new PakAsset($"{f.Asset}.uasset", Bytes(f.Content), Compress: i % 2 == 1))]), FileKind.Pak, Place.ManagedPak, Path.GetFileName(path));

    private static ModArchive Archive(string name, int id, params ArchiveEntry[] files) => new(name, $"{name}-{id}-1-0-1797480690.zip", "", files);

    private static (string, string)[] Files(string content, params string[] assets) => [.. assets.Select(a => (a, $"{a} {content}"))];

    /// <summary>The contents are read after the state is shown.</summary>
    private static async Task ComparedAsync(World world)
    {
        await World.Within(world.Manager.ComparingAsync(), "ComparingAsync");
        Assert.False(world.State.Conflicts.Comparing);
    }

    [Fact(DisplayName = "坏了的话：两个 mod 带着一样的内容也报“被覆盖”；或真的不一样却说一样")]
    public async Task Mods_with_the_same_files_do_not_cover_each_other()
    {
        await using var world = await World.CreateAsync();
        var one = await world.ImportAsync(Archive("One", 1, Pak("one_P.pak", Files("x", "A", "B", "C", "D"))));
        var twin = await world.ImportAsync(Archive("Twin", 2, Pak("twin_P.pak", Files("x", "A", "B"))));
        await world.EnableAsync(one, twin);
        await ComparedAsync(world);
        void AreAlike()
        {
            Assert.Equal((0, 0, twin.Name), (world.Row(one).OverriddenBy.Count, world.Row(one).Overrides.Count, Assert.Single(world.Row(one).SameAs)));
            Assert.Equal((0, 0, one.Name), (world.Row(twin).OverriddenBy.Count, world.Row(twin).Overrides.Count, Assert.Single(world.Row(twin).SameAs)));
            Assert.True(Assert.Single(world.State.Conflicts.Conflicts).IsSame);
            Assert.Empty(world.State.Conflicts.Worthwhile());
        }
        AreAlike();
        // Nobody is asked about their order either.
        Assert.Empty(world.Manager.PlanOrder([]).Pairs);
        // Both are installed as ever, and after a start it is found out again.
        await world.ApplyAsync();
        await world.RestartAppAsync();
        await ComparedAsync(world);
        AreAlike();
        Assert.False(world.State.Preview.NeedsApply);

        // A third one has one file that is different, one that is the same.
        var rival = await world.ImportAsync(Archive("Rival", 3, Pak("rival_P.pak", ("A", "A x"), ("B", "something else"))));
        await world.EnableAsync(rival);
        await ComparedAsync(world);
        Assert.Equal([rival.Name], world.Row(one).OverriddenBy);
        Assert.Equal([rival.Name], world.Row(twin).OverriddenBy);
        Assert.Equal([one.Name, twin.Name], world.Row(rival).Overrides);
        Assert.Empty(world.Row(rival).SameAs);
        Assert.Equal(["ReadyOrNot/Content/B.uasset"], world.State.Conflicts.Worthwhile().SelectMany(c => c.Items));
        // Two are asked about, each against the third.
        Assert.Equal(2, world.Manager.PlanOrder([]).Pairs.Count);
        Assert.All(world.Manager.PlanOrder([]).Pairs, p => Assert.Equal(1, p.Shared));
        await world.ApplyAsync();
        await world.RestoreAsync();
    }

    [Theory(DisplayName = "坏了的话：同一批 pak 手动放过一份，几乎每个 mod 都显示被覆盖（朋友 12 月 26 日的反馈）")]
    [InlineData("gun_P.pak", true), InlineData("gun_P (1).pak", false)]
    public async Task A_copy_put_into_the_game_by_hand_is_no_conflict(string name, bool wins)
    {
        await using var world = await World.CreateAsync();
        var pak = Pak("gun_P.pak", Files("x", "A", "B"));
        var mod = await world.ImportAsync(Archive("Gun", 1, pak));
        // Behind ours in the alphabet, so it wins when its name ends with _P too.
        var place = world.Sandbox.GameFile($"{GameFolders.Paks}/~mods/zz/{name}");
        FileTools.Write(place, pak.Data);
        await world.EnableAsync(mod);
        await World.Within(world.Manager.RefreshAsync(World.Ct), "RefreshAsync");
        await ComparedAsync(world);
        Assert.True(world.Row(mod) is { OverriddenBy.Count: 0, Overrides.Count: 0 });
        Assert.Equal([name], world.Row(mod).SameAs);

        // As soon as it is another one it counts, without a start in between.
        // Even when it is as long and has the time of the old one, as an archive tool leaves it: the player said "look again".
        FileTools.Write(place, Pak("gun_P.pak", Files("y", "A", "B")).Data, File.GetLastWriteTimeUtc(place));
        await World.Within(world.Manager.RefreshAsync(World.Ct), "RefreshAsync");
        await ComparedAsync(world);
        Assert.Equal([name], wins ? world.Row(mod).OverriddenBy : world.Row(mod).Overrides);
        Assert.Empty(world.Row(mod).SameAs);

        // Also when it has other files in it: the list of them is read again, too.
        FileTools.Write(place, Pak("gun_P.pak", Files("y", "C", "D")).Data, File.GetLastWriteTimeUtc(place));
        await World.Within(world.Manager.RefreshAsync(World.Ct), "RefreshAsync");
        await ComparedAsync(world);
        Assert.True(world.Row(mod) is { OverriddenBy.Count: 0, Overrides.Count: 0, SameAs.Count: 0 });
    }

    [Fact(DisplayName = "坏了的话：补丁里的 pak 和原来的完全一样，排在下面时仍提醒“补丁被盖住”")]
    public async Task A_patch_with_the_same_pak_has_lost_nothing()
    {
        await using var world = await World.CreateAsync();
        var pak = Pak("pakchunk99-Mods_Gun_P.pak", Files("x", "A", "B"));
        var patch = await world.ImportAsync(Archive("Gun Patch", 7, pak));
        var mod = await world.ImportAsync(Archive("Gun", 7, pak, Pak("pakchunk99-Mods_More_P.pak", Files("x", "C"))));
        await world.EnableAsync(patch, mod);
        await world.OrderLastAsync(patch, mod);
        await World.Within(world.Manager.RefreshAsync(World.Ct), "RefreshAsync");
        await ComparedAsync(world);
        Assert.Contains(world.State.Conflicts.Conflicts, c => c.PatchLost);
        Assert.Empty(world.Row(patch).CoveredByPatched);
        Assert.Equal([mod.Name], world.Row(patch).SameAs);
        var plan = world.Manager.PlanOrder([]);
        Assert.Empty(plan.Pairs);
        Assert.Equal(plan.Before, plan.Order);
    }

    [Fact(DisplayName = "坏了的话：补丁只带了原来的一部分，也说整个 pak 内容相同")]
    public async Task A_patch_with_only_a_part_of_the_pak_is_not_the_same()
    {
        await using var world = await World.CreateAsync();
        var patch = await world.ImportAsync(Archive("Gun Patch", 7, Pak("pakchunk99-Mods_Gun_P.pak", Files("x", "A"))));
        var mod = await world.ImportAsync(Archive("Gun", 7, Pak("pakchunk99-Mods_Gun_P.pak", Files("x", "A", "B")), Pak("pakchunk99-Mods_More_P.pak", Files("x", "C"))));
        await world.EnableAsync(patch, mod);
        await world.OrderLastAsync(patch, mod);
        await ComparedAsync(world);
        Assert.Contains(world.State.Conflicts.Conflicts, c => c.PatchLost && !c.IsSame);
        Assert.Empty(world.Row(patch).SameAs);
    }

    [Fact(DisplayName = "坏了的话：正在比较时做体检，体检把相同的算成冲突，或列表换成了体检看到的内容")]
    public async Task A_health_check_does_not_disturb_the_comparison()
    {
        await using var world = await World.CreateAsync();
        var one = await world.ImportAsync(Archive("One", 1, Pak("one_P.pak", Files("x", "A"))));
        var twin = await world.ImportAsync(Archive("Twin", 2, Pak("twin_P.pak", Files("x", "A"))));
        await world.EnableAsync(one, twin);
        // Put there behind the back of the program. Only the check sees it before the next refresh.
        FileTools.Write(world.Sandbox.GameFile($"{GameFolders.Paks}/~mods/zz/other_P.pak"), Pak("other_P.pak", Files("y", "A")).Data);
        var report = await World.Within(world.Manager.CheckHealthAsync(World.Ct), "CheckHealthAsync");
        Assert.Contains(report.Items, i => i.Message.Contains("有 1 处冲突", StringComparison.Ordinal));
        await ComparedAsync(world);
        Assert.Equal([twin.Name], world.Row(one).SameAs);
        Assert.Empty(world.Row(one).OverriddenBy);
        Assert.Empty(world.State.Conflicts.Worthwhile());

        File.Delete(world.Sandbox.GameFile($"{GameFolders.Paks}/~mods/zz/other_P.pak"));
        report = await World.Within(world.Manager.CheckHealthAsync(World.Ct), "CheckHealthAsync");
        Assert.DoesNotContain(report.Items, i => i.Message.Contains("处冲突", StringComparison.Ordinal));
    }

    [Fact(DisplayName = "坏了的话：比较内容时 mod 被删掉或文件读不了，程序一直在后台重读，或列表不再更新")]
    public async Task What_cannot_be_read_ends_the_comparison()
    {
        await using var world = await World.CreateAsync();
        var one = await world.ImportAsync(Archive("One", 1, Pak("one_P.pak", Files("x", "A"))));
        var twin = await world.ImportAsync(Archive("Twin", 2, Pak("twin_P.pak", Files("x", "A"))));
        await world.EnableAsync(one, twin);
        // Not waited for: the comparison is under way.
        await world.Manager.RemoveModAsync(twin.Id, World.Ct);
        await ComparedAsync(world);
        Assert.Empty(world.State.Conflicts.Conflicts);
        Assert.Empty(world.Row(one).SameAs);

        var states = 0;
        world.Manager.StateChanged += (_, _) => Interlocked.Increment(ref states);
        var again = await world.ImportAsync(Archive("Twin", 2, Pak("twin_P.pak", Files("x", "A"))));
        await world.EnableAsync(again);
        await ComparedAsync(world);
        var after = Volatile.Read(ref states);
        await Task.Delay(300, World.Ct);
        Assert.Equal(after, Volatile.Read(ref states));
        Assert.Equal([again.Name], world.Row(one).SameAs);
    }
}
