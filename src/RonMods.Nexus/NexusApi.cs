using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using RonMods.Contracts;

namespace RonMods.Nexus;

/// <summary>Sends GraphQL queries to Nexus and turns every failure into a <see cref="NexusException"/>.</summary>
internal sealed class NexusApi(HttpMessageHandler handler, TimeProvider clock, Func<TimeSpan, CancellationToken, Task> delay)
{
    private const string Address = "https://api.nexusmods.com/v2/graphql";
    private const int MaxAnswerBytes = 64 * 1024 * 1024;
    // Many players cannot reach Nexus at all, often without an error: the answer has to come soon or not at all.
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(20);
    private static readonly TimeSpan LongestWait = TimeSpan.FromSeconds(10);
    internal static readonly TimeSpan DefaultBlock = TimeSpan.FromMinutes(1);
    private static readonly TimeSpan LongestBlock = TimeSpan.FromDays(1);

    private readonly HttpClient _http = new(handler) { Timeout = System.Threading.Timeout.InfiniteTimeSpan };
    private readonly SemaphoreSlim _slots = new(2);
    private long _blockedUntilTicks;

    public static HttpMessageHandler CreateHandler() => new SocketsHttpHandler
    {
        AllowAutoRedirect = false,
        UseCookies = false,
        AutomaticDecompression = DecompressionMethods.All,
        ConnectTimeout = TimeSpan.FromSeconds(8),
        PooledConnectionLifetime = TimeSpan.FromMinutes(5),
    };

    public async Task<JsonDocument> QueryAsync(string query, CancellationToken ct)
    {
        var body = JsonSerializer.Serialize(new Dictionary<string, string> { ["query"] = query });
        await _slots.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            for (var attempt = 0; ; attempt++)
            {
                ThrowIfBlocked();
                var (status, wait, answer) = await SendAsync(body, ct).ConfigureAwait(false);
                if (answer is not null) return answer;
                if (status == HttpStatusCode.TooManyRequests)
                {
                    var pause = wait ?? DefaultBlock;
                    if (attempt == 0 && pause <= LongestWait) { await delay(pause, ct).ConfigureAwait(false); continue; }
                    Interlocked.Exchange(ref _blockedUntilTicks, (clock.GetUtcNow() + pause).UtcTicks);
                    throw Errors.RateLimited(pause);
                }
                if ((int)status < 500)
                {
                    throw status switch
                    {
                        HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden => Errors.Refused(),
                        HttpStatusCode.NotFound or HttpStatusCode.Gone => Errors.AddressGone(),
                        _ => Errors.BadAnswer(),
                    };
                }
                if (attempt > 0 || wait > LongestWait) throw Errors.Server();
                await delay(wait ?? TimeSpan.FromSeconds(1), ct).ConfigureAwait(false);
            }
        }
        finally { _slots.Release(); }
    }

    private void ThrowIfBlocked()
    {
        var left = new DateTimeOffset(Interlocked.Read(ref _blockedUntilTicks), TimeSpan.Zero) - clock.GetUtcNow();
        if (left > TimeSpan.Zero) throw Errors.RateLimited(left);
    }

    private async Task<(HttpStatusCode Status, TimeSpan? Wait, JsonDocument? Answer)> SendAsync(string body, CancellationToken ct)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(Timeout);
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, Address) { Content = new StringContent(body, Encoding.UTF8, "application/json") };
            Identify(request.Headers);
            using var response = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, limit.Token).ConfigureAwait(false);
            if (response.StatusCode != HttpStatusCode.OK) return (response.StatusCode, RetryAfter(response), null);
            await response.Content.LoadIntoBufferAsync(MaxAnswerBytes, limit.Token).ConfigureAwait(false);
            var bytes = await response.Content.ReadAsByteArrayAsync(limit.Token).ConfigureAwait(false);
            try { return (HttpStatusCode.OK, null, JsonDocument.Parse(bytes)); }
            catch (JsonException) { throw Errors.BadAnswer(); }
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { throw Errors.Timeout(); }
        catch (Exception e) when (e is HttpRequestException or IOException) { throw Errors.Offline(e); }
    }

    /// <summary>The Nexus API policy asks every app to name itself with these two headers.</summary>
    internal static void Identify(HttpRequestHeaders headers)
    {
        var version = typeof(NexusApi).Assembly.GetName().Version?.ToString(3) ?? "0.0.0";
        headers.UserAgent.Add(new ProductInfoHeaderValue("Mirrorgun", version));
        headers.Add("Application-Name", "Mirrorgun");
        headers.Add("Application-Version", version);
    }

    private TimeSpan? RetryAfter(HttpResponseMessage response) => RetryAfter(response, clock);

    internal static TimeSpan? RetryAfter(HttpResponseMessage response, TimeProvider clock)
    {
        var header = response.Headers.RetryAfter;
        var wait = header?.Delta ?? (header?.Date is { } date ? date - clock.GetUtcNow() : null);
        return wait is not { } value ? null : value < TimeSpan.Zero ? TimeSpan.Zero : value > LongestBlock ? LongestBlock : value;
    }
}
