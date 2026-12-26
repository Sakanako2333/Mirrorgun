using System.Net;
using System.Net.Http.Headers;
using RonMods.Contracts;
using static RonMods.Nexus.Tests.FakeNexus;

namespace RonMods.Nexus.Tests;

public sealed class ClientTests : NexusTest
{
    private static Func<HttpResponseMessage> Status(HttpStatusCode code, int? retryAfter = null) => () =>
    {
        var response = new HttpResponseMessage(code);
        if (retryAfter is { } seconds) response.Headers.RetryAfter = new RetryConditionHeaderValue(TimeSpan.FromSeconds(seconds));
        return response;
    };

    [Fact]
    public async Task Reads_mod_and_files_with_one_request_that_names_the_app()
    {
        Server.Add(1, File(10, "Skin", "1.0", "MAIN", 1737978823, 7, "2409626", "Skin-1-1-0-1737978823.zip"), File(11, "New", "1.1", "SOMETHING", 1737978824, null, null));
        var client = NewClient();
        var mod = await client.GetModAsync(1, Ct);
        var files = await client.GetFilesAsync(1, Ct);
        Assert.Equal(new NexusMod(1, "Mod 1", "1.0", "someone", "text", new DateTimeOffset(2026, 9, 6, 12, 56, 43, TimeSpan.Zero), true), mod);
        Assert.Equal(new NexusFile(10, 1, "Skin", "1.0", NexusFileCategory.Main, DateTimeOffset.FromUnixTimeSeconds(1737978823), 2409626, 7, "Skin-1-1-0-1737978823.zip"), files[0]);
        Assert.Equal((NexusFileCategory.Unknown, 0L, null, null), (files[1].Category, files[1].Size, files[1].GroupId, files[1].FileName));
        var (request, _) = Assert.Single(Server.Requests);
        Assert.Equal("https://api.nexusmods.com/v2/graphql", request.RequestUri!.AbsoluteUri);
        Assert.Equal("Mirrorgun", Assert.Single(request.Headers.GetValues("Application-Name")));
        Assert.Matches(@"^\d+\.\d+\.\d+$", Assert.Single(request.Headers.GetValues("Application-Version")));
        Assert.False(request.Headers.Contains("apikey"));
    }

    [Fact]
    public async Task Missing_mod_is_null_and_has_no_files()
    {
        var client = NewClient();
        Assert.Null(await client.GetModAsync(9, Ct));
        Assert.Equal(NexusError.NotFound, (await Assert.ThrowsAsync<NexusException>(() => client.GetFilesAsync(9, Ct))).Error);
    }

    [Fact]
    public async Task Missing_mods_do_not_hide_the_others()
    {
        Server.Add(1, File(10, "Skin", "1.0", "MAIN", 1000, 7));
        Server.ErrorCodes[4] = "FORBIDDEN";
        var result = await NewClient().CheckUpdatesAsync([Mod(1, 10), Mod(2), Mod(null), Mod(3), Mod(4)], Ct);
        // Nothing certain is known about mod 4, so it gets no result instead of a wrong "page gone".
        Assert.Equal([UpdateStatus.UpToDate, UpdateStatus.PageGone, UpdateStatus.NotLinked, UpdateStatus.PageGone], result.Select(r => r.Status));
        Assert.Equal(2, Server.Requests.Count);
        Assert.Equal([1], Server.Requests.Last().Ids);
    }

    [Fact]
    public async Task Many_mods_need_few_requests_and_at_most_two_at_once()
    {
        for (var id = 1; id <= 70; id++) Server.Add(id);
        Server.Pause = TimeSpan.FromMilliseconds(30);
        var client = NewClient();
        var mods = Enumerable.Range(1, 70).SelectMany(id => new[] { Mod(id), Mod(id) }).ToList();
        Assert.Equal(mods.Select(m => m.Id), (await client.CheckUpdatesAsync(mods, Ct)).Select(r => r.ModId));
        Assert.Equal(5, Server.Requests.Count);
        Assert.Equal(70, Server.Requests.Sum(r => r.Ids.Length));
        Assert.InRange(Server.MostAtOnce, 1, 2);
        await client.CheckUpdatesAsync(mods, Ct);
        Assert.Equal(5, Server.Requests.Count);
    }

    [Fact]
    public async Task Without_linked_mods_nothing_is_sent()
    {
        Assert.Equal(UpdateStatus.NotLinked, Assert.Single(await NewClient().CheckUpdatesAsync([Mod(null)], Ct)).Status);
        Assert.Empty(Server.Requests);
    }

    [Fact]
    public async Task Known_results_are_read_after_a_restart_without_a_request()
    {
        Server.Add(1, File(10, "Skin", "1.0", "OLD_VERSION", 1000, 7), File(11, "Skin", "1.1", "MAIN", 2000, 7));
        var mod = Mod(1, 10);
        Assert.Empty(NewClient().GetKnownUpdates([mod]));
        await NewClient().CheckUpdatesAsync([mod], Ct);
        var (checkedAt, requests) = (Clock.Now, Server.Requests.Count);
        Clock.Now += TimeSpan.FromDays(3);

        var known = Assert.Single(NewClient().GetKnownUpdates([mod, Mod(2), Mod(null)]));

        Assert.Equal((mod.Id, UpdateStatus.UpdateAvailable, checkedAt), (known.ModId, known.Status, known.CheckedAt));
        Assert.Equal(requests, Server.Requests.Count);
    }

    [Fact]
    public async Task Offline_keeps_the_last_result_after_a_restart()
    {
        Server.Add(1, File(10, "Skin", "1.0", "OLD_VERSION", 1000, 7), File(11, "Skin", "1.1", "MAIN", 2000, 7));
        await NewClient().CheckUpdatesAsync([Mod(1, 10)], Ct);
        var checkedAt = Clock.Now;
        Clock.Now += TimeSpan.FromHours(5);
        Server.Next.Enqueue(() => throw new HttpRequestException("no network"));
        var result = await NewClient().CheckUpdatesAsync([Mod(1, 10), Mod(2)], Ct);
        var info = Assert.Single(result);
        Assert.Equal((UpdateStatus.UpdateAvailable, checkedAt), (info.Status, info.CheckedAt));
    }

    [Fact]
    public async Task Old_result_is_asked_again()
    {
        Server.Add(1);
        var client = NewClient();
        await client.GetModAsync(1, Ct);
        Clock.Now += TimeSpan.FromMinutes(11);
        await client.GetModAsync(1, Ct);
        Assert.Equal(2, Server.Requests.Count);
    }

    [Theory]
    [InlineData("{ not json")]
    [InlineData("null")]
    [InlineData("""{"Format":1,"Pages":[null,{"ModId":1,"Mod":null,"Files":null}]}""")]
    public async Task Damaged_cache_is_ignored(string content)
    {
        Directory.CreateDirectory(DataRoot);
        await System.IO.File.WriteAllTextAsync(Path.Combine(DataRoot, "nexus-cache.json"), content, Ct);
        Server.Add(1);
        Assert.NotNull(await NewClient().GetModAsync(1, Ct));
    }

    [Fact]
    public async Task Offline_without_any_result_is_an_error_and_stops_further_requests()
    {
        for (var i = 0; i < 10; i++) Server.Next.Enqueue(() => throw new HttpRequestException("no network"));
        var error = await Assert.ThrowsAsync<NexusException>(() => NewClient().CheckUpdatesAsync([.. Enumerable.Range(1, 100).Select(id => Mod(id))], Ct));
        Assert.Equal(NexusError.Offline, error.Error);
        Assert.InRange(Server.Requests.Count, 1, 2);
    }

    [Theory]
    [InlineData(HttpStatusCode.Unauthorized, NexusError.Server, 1)]
    [InlineData(HttpStatusCode.Forbidden, NexusError.Server, 1)]
    [InlineData(HttpStatusCode.NotFound, NexusError.Server, 1)]
    [InlineData(HttpStatusCode.Redirect, NexusError.Server, 1)]
    [InlineData(HttpStatusCode.BadGateway, NexusError.Server, 2)]
    [InlineData(HttpStatusCode.TooManyRequests, NexusError.RateLimited, 1)]
    public async Task Refused_requests_give_a_chinese_message(HttpStatusCode code, NexusError expected, int requests)
    {
        for (var i = 0; i < 5; i++) Server.Next.Enqueue(Status(code));
        var error = await Assert.ThrowsAsync<NexusException>(() => NewClient().GetModAsync(1, Ct));
        Assert.Equal(expected, error.Error);
        Assert.Matches(@"\p{IsCJKUnifiedIdeographs}", error.Message);
        Assert.Equal(requests, Server.Requests.Count);
    }

    [Theory]
    [InlineData("<html>blocked</html>")]
    [InlineData("[]")]
    [InlineData("""{"data":{}}""")]
    [InlineData("""{"data":{"m1":{"name":5},"f1":[]}}""")]
    [InlineData("""{"errors":[{"path":["query","m1"]}]}""")]
    [InlineData("""{"errors":[{"message":"x"}],"data":null}""")]
    public async Task Unreadable_answer_is_an_error(string text)
    {
        Server.Next.Enqueue(() => Text(text));
        Assert.Equal(NexusError.Server, (await Assert.ThrowsAsync<NexusException>(() => NewClient().GetModAsync(1, Ct))).Error);
    }

    [Fact]
    public async Task Short_rate_limit_is_waited_for_once()
    {
        Server.Add(1);
        Server.Next.Enqueue(Status(HttpStatusCode.TooManyRequests, 3));
        Assert.NotNull(await NewClient().GetModAsync(1, Ct));
        Assert.Equal([TimeSpan.FromSeconds(3)], Waits);
    }

    [Fact]
    public async Task Long_rate_limit_blocks_until_it_is_over()
    {
        Server.Add(1);
        Server.Next.Enqueue(Status(HttpStatusCode.TooManyRequests, 600));
        var client = NewClient();
        Assert.Contains("10 分钟", (await Assert.ThrowsAsync<NexusException>(() => client.GetModAsync(1, Ct))).Message);
        await Assert.ThrowsAsync<NexusException>(() => client.GetModAsync(1, Ct));
        Assert.Single(Server.Requests);
        Clock.Now += TimeSpan.FromSeconds(601);
        Assert.NotNull(await client.GetModAsync(1, Ct));
    }

    [Fact]
    public async Task Timeout_is_offline_but_cancelling_is_not_an_error_message()
    {
        Server.Next.Enqueue(() => throw new TaskCanceledException());
        Assert.Equal(NexusError.Offline, (await Assert.ThrowsAsync<NexusException>(() => NewClient().GetModAsync(1, Ct))).Error);

        Server.Pause = TimeSpan.FromSeconds(20);
        using var cancel = new CancellationTokenSource(50);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => NewClient().CheckUpdatesAsync([Mod(1)], cancel.Token));
    }
}
