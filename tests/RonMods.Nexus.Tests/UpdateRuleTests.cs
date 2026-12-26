using RonMods.Contracts;
using static RonMods.Nexus.Tests.FakeNexus;

namespace RonMods.Nexus.Tests;

public sealed class UpdateRuleTests : NexusTest
{
    private async Task<UpdateInfo> CheckAsync(ModPackage mod) => Assert.Single(await NewClient().CheckUpdatesAsync([mod], Ct));

    [Fact]
    public async Task Newer_main_file_of_the_same_group_is_an_update()
    {
        Server.Add(1, File(10, "Skin", "1.0", "ARCHIVED", 1000, 7), File(11, "Skin", "1.1", "MAIN", 2000, 7));
        var info = await CheckAsync(Mod(1, fileId: 10));
        Assert.Equal((UpdateStatus.UpdateAvailable, 10L, 11L), (info.Status, info.Current!.FileId, info.Candidate!.FileId));
    }

    [Fact]
    public async Task Renamed_only_successor_in_the_group_is_an_update()
    {
        Server.Add(1, File(10, "DLC2", "1.0", "ARCHIVED", 1000, 7), File(11, "TOC pak", "2.0", "MAIN", 2000, 7));
        Assert.Equal(11, (await CheckAsync(Mod(1, fileId: 10))).Candidate?.FileId);
    }

    // Mod 3234: two files uploaded within one minute, and the new download names give the minute only.
    [Theory]
    [InlineData("No Mercy 1 3.1 2026-12-17T06-14Z Ke2vOb8rk.zip", 34569L)]
    [InlineData("No Mercy - No FF 1 3.1 2026-12-17T06-14Z Ke2vOb8rk.zip", 34568L)]
    public async Task The_minute_in_a_new_name_finds_the_file_and_it_is_not_its_own_update(string archive, long file)
    {
        var minute = new DateTimeOffset(2026, 12, 17, 6, 14, 0, TimeSpan.Zero);
        var at = minute.ToUnixTimeSeconds();
        Server.Add(1, File(34569, "No Mercy", "3.1", "MAIN", at + 34, 1), File(34568, "No Mercy - No FF", "3.1", "MAIN", at + 22, 2), File(31194, "Maid", "3.0", "MAIN", at - 9000, 3));
        var mod = Mod(1);
        var info = await CheckAsync(mod with { Source = mod.Source with { OriginalFileName = archive, NexusUploadedAt = minute, NexusVersion = "3.1" } });
        Assert.Equal(file, info.Current?.FileId);
    }

    [Fact]
    public async Task Newest_file_is_up_to_date()
    {
        Server.Add(1, File(10, "Skin", "1.0", "OLD_VERSION", 1000, 7), File(11, "Skin", "1.1", "MAIN", 2000, 7));
        var info = await CheckAsync(Mod(1, fileId: 11));
        Assert.Equal((UpdateStatus.UpToDate, null), (info.Status, info.Candidate));
    }

    // Taken from mod 6924, which keeps both parts in one group.
    [Theory]
    [InlineData(20, UpdateStatus.UpdateAvailable, 22L)]
    [InlineData(21, UpdateStatus.UpdateAvailable, 23L)]
    [InlineData(22, UpdateStatus.MaybeNewer, null)]
    [InlineData(23, UpdateStatus.UpToDate, null)]
    public async Task Parts_in_one_group_are_not_mixed_up(long installed, UpdateStatus status, long? candidate)
    {
        Server.Add(1,
            File(20, "Meshes (Part 2 of the mod)", "3.52", "OLD_VERSION", 1000, 7), File(21, "Blueprints (Part 1 of the mod)", "3.52", "OLD_VERSION", 1100, 7),
            File(22, "Meshes (Part 2 of the mod)", "3.53", "MAIN", 2000, 7), File(23, "Blueprints (Part 1 of the mod)", "3.54", "MAIN", 3000, 7));
        var info = await CheckAsync(Mod(1, fileId: installed));
        Assert.Equal((status, candidate), (info.Status, info.Candidate?.FileId));
    }

    [Theory]
    [InlineData("Meshes (Part 2)", "Blueprints (Part 1)")]
    [InlineData("Harbor pt2", "Harbor Pt. 1")]
    [InlineData("Harbor Part II", "Harbor Part I")]
    [InlineData("Harbor 2 of 2", "Harbor 1 of 2")]
    [InlineData("海港 第二部分", "海港 第一部分")]
    [InlineData("Meshes (Part 2)", "Harbor")]
    [InlineData("Harbor", "Meshes (Part 2)")]
    public async Task Another_part_that_is_the_only_file_left_is_no_sure_update(string installed, string left)
    {
        Server.Add(1, File(20, installed, "1.0", "OLD_VERSION", 1000, 7), File(21, left, "1.1", "MAIN", 2000, 7));
        var info = await CheckAsync(Mod(1, fileId: 20));
        Assert.Equal((UpdateStatus.MaybeNewer, null), (info.Status, info.Candidate));
    }

    [Theory]
    [InlineData("Meshes (Part 2)", "New meshes, part 2")]
    [InlineData("Partial armor", "Party armor")]
    public async Task Renamed_successor_of_the_same_part_is_an_update(string installed, string left)
    {
        Server.Add(1, File(20, installed, "1.0", "OLD_VERSION", 1000, 7), File(21, left, "1.1", "MAIN", 2000, 7));
        Assert.Equal(21, (await CheckAsync(Mod(1, fileId: 20))).Candidate?.FileId);
    }

    [Fact]
    public async Task Old_file_with_one_successor_of_the_same_name_in_another_group_is_an_update()
    {
        Server.Add(1, File(10, "Skin v1.0", "1.0", "ARCHIVED", 1000, 7), File(11, "Skin 1.1", "1.1", "MAIN", 2000, 8), File(12, "Other", "1.1", "MAIN", 2100, 9));
        Assert.Equal(11, (await CheckAsync(Mod(1, fileId: 10))).Candidate?.FileId);
    }

    [Theory]
    [InlineData("ARCHIVED", "Skin Red", "MAIN", UpdateStatus.MaybeNewer)]
    [InlineData("MAIN", "Skin", "MAIN", UpdateStatus.MaybeNewer)]
    [InlineData("ARCHIVED", "Skin", "OPTIONAL", UpdateStatus.UpToDate)]
    [InlineData("MAIN", "Skin", "ARCHIVED", UpdateStatus.UpToDate)]
    public async Task Newer_file_of_another_group_is_at_most_a_hint(string category, string newName, string newCategory, UpdateStatus expected)
    {
        Server.Add(1, File(10, "Skin", "1.0", category, 1000, 7), File(11, newName, "1.1", newCategory, 2000, 8));
        var info = await CheckAsync(Mod(1, fileId: 10));
        Assert.Equal((expected, null), (info.Status, info.Candidate));
    }

    [Fact]
    public async Task Files_without_a_group_do_not_count_as_one_group()
    {
        Server.Add(1, File(10, "Skin", "1.0", "MAIN", 1000, null), File(11, "Skin", "1.1", "MAIN", 2000, null));
        Assert.Equal(UpdateStatus.MaybeNewer, (await CheckAsync(Mod(1, fileId: 10))).Status);
    }

    [Theory]
    [InlineData(1000, 10L)]
    [InlineData(1001, 10L)]
    [InlineData(1002, null)]
    public async Task Upload_time_finds_the_file_within_a_second(long uploaded, long? expected)
    {
        Server.Add(1, File(10, "Skin", "1.0", "MAIN", 1000, 7));
        var info = await CheckAsync(Mod(1, uploaded: uploaded));
        Assert.Equal((UpdateStatus.UpToDate, expected), (info.Status, info.Current?.FileId));
    }

    [Theory]
    [InlineData("1-0")]
    [InlineData("v1.0")]
    public async Task Version_finds_the_file(string version)
    {
        Server.Add(1, File(10, "Skin", "1.0", "ARCHIVED", 1000, 7), File(11, "Skin", "1.1", "MAIN", 2000, 7));
        Assert.Equal(UpdateStatus.UpdateAvailable, (await CheckAsync(Mod(1, version: version))).Status);
    }

    [Fact]
    public async Task Version_shared_by_variants_never_names_an_update()
    {
        Server.Add(1, File(10, "Red", "1.0", "ARCHIVED", 1000, 7), File(11, "Blue", "1.0", "MAIN", 1100, 8));
        Assert.Equal(UpdateStatus.UpToDate, (await CheckAsync(Mod(1, version: "1.0"))).Status);
        Clock.Now += TimeSpan.FromHours(1);
        Server.Add(1, File(10, "Red", "1.0", "ARCHIVED", 1000, 7), File(11, "Blue", "1.0", "MAIN", 1100, 8), File(12, "Red", "1.1", "MAIN", 2000, 7));
        var info = await CheckAsync(Mod(1, version: "1.0"));
        Assert.Equal((UpdateStatus.MaybeNewer, null, null), (info.Status, info.Current, info.Candidate));
    }

    [Theory]
    [InlineData(4000, UpdateStatus.UpToDate)]
    [InlineData(6000, UpdateStatus.MaybeNewer)]
    public async Task Unknown_file_is_compared_with_the_import_time(long uploaded, UpdateStatus expected)
    {
        Server.Add(1, File(10, "Skin", "2.0", "MAIN", uploaded, 7));
        Assert.Equal(expected, (await CheckAsync(Mod(1))).Status);
    }

    [Fact]
    public async Task Hidden_page_is_gone()
    {
        Server.Add(1, "hidden", File(10, "Skin", "1.0", "MAIN", 1000, 7));
        Assert.Equal(UpdateStatus.PageGone, (await CheckAsync(Mod(1, fileId: 10))).Status);
    }
}
