using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Text.Json;
using RonMods.Contracts;

namespace RonMods.Nexus;

/// <summary>
/// Downloads what the player chose on the web page. Nexus gives the address of a file only to somebody who is logged in,
/// and to members without Premium only together with the key in the link.
/// </summary>
public sealed class NexusDownloads : INexusDownloads
{
    private const string Api = "https://api.nexusmods.com/v1/games/readyornot/mods/";
    private const int MaxAnswerBytes = 4 * 1024 * 1024, MaxServers = 3;
    private static readonly TimeSpan AnswerTime = TimeSpan.FromSeconds(20);

    private readonly INexusLogins _logins;
    private readonly HttpClient _api, _files;
    private readonly TimeProvider _clock;
    private readonly TimeSpan _silence;
    private readonly Func<string, long?> _freeSpace;

    public NexusDownloads(INexusLogins logins)
        : this(logins, NexusApi.CreateHandler(), new SocketsHttpHandler { UseCookies = false, ConnectTimeout = TimeSpan.FromSeconds(10) }, TimeProvider.System, TimeSpan.FromSeconds(30), FreeSpace) { }

    /// <param name="silence">How long a server may send nothing during the download.</param>
    /// <param name="freeSpace">Free bytes on the disk of a folder, or null when unknown.</param>
    internal NexusDownloads(INexusLogins logins, HttpMessageHandler api, HttpMessageHandler files, TimeProvider clock, TimeSpan silence, Func<string, long?> freeSpace)
    {
        _api = new HttpClient(api) { Timeout = Timeout.InfiniteTimeSpan, MaxResponseContentBufferSize = MaxAnswerBytes };
        _files = new HttpClient(files) { Timeout = Timeout.InfiniteTimeSpan };
        (_logins, _clock, _silence, _freeSpace) = (logins, clock, silence, freeSpace);
    }

    public NxmLink? ParseLink(string? text) => Parse(text);
    public static NxmLink? Parse(string? text) => NxmParser.Parse(text);

    public async Task<string> FetchAsync(NxmLink link, string folder, IProgress<OperationProgress>? progress, CancellationToken ct)
    {
        var login = await _logins.GetAsync(ct).ConfigureAwait(false) ?? throw Errors.LoginNeeded();
        if (login.UserId is { } mine && link.UserId is { } theirs && mine != theirs) throw Errors.WrongAccount();

        progress?.Report(new OperationProgress(Tr("正在向 Nexus 询问下载地址…"), 0, 0));
        // First, because it is what fails when the link is too old or of somebody else.
        var servers = await GetServersAsync(link, login, ct).ConfigureAwait(false);
        var file = await GetFileAsync(link, login, servers[0], ct).ConfigureAwait(false);

        var own = Path.Combine(folder, string.Create(CultureInfo.InvariantCulture, $"{link.ModId}-{link.FileId}"));
        var (target, part) = (Path.Combine(own, file.Name), Path.Combine(own, file.Name + ".part"));
        var done = false;
        try
        {
            Directory.CreateDirectory(own);
            var free = _freeSpace(own) ?? long.MaxValue;
            if (file.Size > free) throw Errors.NoSpace(file.Name, file.Size);
            await SaveAsync(servers, part, file, free, progress, ct).ConfigureAwait(false);
            if (file.ExactSize is { } size && new FileInfo(part).Length != size) throw Errors.DownloadFailed(Tr("下载到的文件不完整"));
            File.Move(part, target, overwrite: true);
            done = true;
            return target;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { throw Errors.NotSaved(file.Name, e); }
        finally { if (!done) CleanUp(own, part); }
    }

    /// <summary>The next server is asked only while nothing has arrived: starting several gigabytes again is up to the player.</summary>
    private async Task SaveAsync(IReadOnlyList<Uri> servers, string part, RemoteFile file, long free, IProgress<OperationProgress>? progress, CancellationToken ct)
    {
        for (var i = 0; ; i++)
        {
            var arrived = false;
            void Report(long done, long total)
            {
                arrived = true;
                progress?.Report(new OperationProgress(Trf($"正在下载 {file.Name}…"), done, Math.Max(total > 0 ? total : file.Size, done)));
            }
            NexusException failure;
            try
            {
                if (await FileFetch.SaveAsync(_files, servers[i], part, Math.Min(file.MaxSize ?? free, free), _silence, Report, ct).ConfigureAwait(false)) return;
                if (file.MaxSize is not { } most || free < most) throw Errors.NoSpace(file.Name, Math.Max(file.Size, free));
                failure = Errors.DownloadFailed(Tr("下载服务器给的文件比 Nexus 标明的大，不是同一个文件"));
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested) { failure = Errors.DownloadFailed(Tr("Nexus 的下载服务器太久没有回应")); }
            catch (HttpRequestException e) { failure = Errors.DownloadFailed(e.StatusCode is { } code ? Trf($"Nexus 的下载服务器没有给出这个文件（{(int)code}）") : Tr("现在连不上 Nexus 的下载服务器"), e); }
            catch (IOException e) when (e is HttpIOException || e.InnerException is SocketException) { failure = Errors.DownloadFailed(Tr("下载到一半断开了"), e); }
            if (arrived || i + 1 >= servers.Count) throw failure;
        }
    }

    private static void CleanUp(string own, string part)
    {
        try
        {
            File.Delete(part);
            // An earlier download of the same file may still be there.
            if (Directory.Exists(own) && !Directory.EnumerateFileSystemEntries(own).Any()) Directory.Delete(own);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    // ---- questions to Nexus ---------------------------------------------------------------------------------

    /// <param name="Size">For the progress and the free space; Nexus rounds it. 0 when unknown.</param>
    private sealed record RemoteFile(string Name, long Size, long? ExactSize)
    {
        /// <summary>More than this is another file. The rounded size gets some room, so that the right file is never refused; null when Nexus names no size.</summary>
        public long? MaxSize => ExactSize ?? (Size > 0 ? Size + Size / 20 + (1 << 20) : null);
    }

    private async Task<IReadOnlyList<Uri>> GetServersAsync(NxmLink link, NexusLogin login, CancellationToken ct)
    {
        var query = link.Key is { } key ? string.Create(CultureInfo.InvariantCulture, $"?key={Uri.EscapeDataString(key)}&expires={link.Expires}") : string.Empty;
        using var answer = await AskAsync(string.Create(CultureInfo.InvariantCulture, $"{link.ModId}/files/{link.FileId}/download_link.json{query}"), link, login, ct).ConfigureAwait(false);
        if (answer.RootElement.ValueKind != JsonValueKind.Array) throw Errors.BadAnswer();
        // The one the player prefers comes first.
        var servers = answer.RootElement.EnumerateArray()
            .Select(s => Text(s, "URI") is { } text && Uri.TryCreate(text, UriKind.Absolute, out var uri) && uri.Scheme == Uri.UriSchemeHttps ? uri : null)
            .OfType<Uri>().Take(MaxServers).ToList();
        return servers.Count > 0 ? servers : throw Errors.BadAnswer();
    }

    private async Task<RemoteFile> GetFileAsync(NxmLink link, NexusLogin login, Uri server, CancellationToken ct)
    {
        using var answer = await AskAsync(string.Create(CultureInfo.InvariantCulture, $"{link.ModId}/files/{link.FileId}.json"), link, login, ct).ConfigureAwait(false);
        var root = answer.RootElement;
        if (root.ValueKind != JsonValueKind.Object) throw Errors.BadAnswer();
        var exact = Number(root, "size_in_bytes");
        // Nobody says whether a KB is 1000 or 1024 bytes; the bigger one is safe for the free space and the limit.
        return new RemoteFile(NameOf(Text(root, "file_name"), link, server), exact ?? (Number(root, "size_kb") ?? 0) * 1024, exact);
    }

    /// <summary>The name comes from outside and must not lead anywhere else.</summary>
    private static string NameOf(string? name, NxmLink link, Uri server)
    {
        if (SafePath.TryNormalize(name, out var safe, out _) && !safe.Contains('/') && safe.Length <= 200) return safe;
        var ending = Path.GetExtension(Uri.UnescapeDataString(server.AbsolutePath)).ToLowerInvariant();
        return string.Create(CultureInfo.InvariantCulture, $"nexus-{link.ModId}-{link.FileId}{(ending is ".zip" or ".7z" or ".rar" or ".pak" ? ending : ".zip")}");
    }

    private async Task<JsonDocument> AskAsync(string path, NxmLink link, NexusLogin login, CancellationToken ct)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(AnswerTime);
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, Api + path);
            NexusApi.Identify(request.Headers);
            if (login.IsPersonalKey) request.Headers.Add("apikey", login.Secret);
            else request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", login.Secret);
            using var response = await _api.SendAsync(request, limit.Token).ConfigureAwait(false);
            if (response.StatusCode != HttpStatusCode.OK) throw Refusal(response, link);
            try { return JsonDocument.Parse(await response.Content.ReadAsByteArrayAsync(limit.Token).ConfigureAwait(false)); }
            catch (JsonException) { throw Errors.BadAnswer(); }
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { throw Errors.Timeout(); }
        catch (Exception e) when (e is HttpRequestException or IOException) { throw Errors.Offline(e); }
    }

    /// <summary>What the codes mean is written in the description of the API.</summary>
    private NexusException Refusal(HttpResponseMessage response, NxmLink link) => response.StatusCode switch
    {
        HttpStatusCode.Unauthorized => Errors.LoginNeeded(),
        // "Provided key and expire time isn't correct for this user/file." The clock of the player may be wrong, so it only explains and never decides.
        HttpStatusCode.BadRequest => link.Expires < _clock.GetUtcNow().ToUnixTimeSeconds() ? Errors.LinkExpired() : Errors.WrongAccount(),
        HttpStatusCode.Forbidden => link.Key is null ? Errors.PremiumOnly() : Errors.Refused(),
        HttpStatusCode.NotFound => Errors.FileMissing(),
        HttpStatusCode.Gone => Errors.LinkExpired(),
        HttpStatusCode.TooManyRequests => Errors.RateLimited(NexusApi.RetryAfter(response, _clock) ?? NexusApi.DefaultBlock),
        >= HttpStatusCode.InternalServerError => Errors.Server(),
        _ => Errors.BadAnswer(),
    };

    private static string? Text(JsonElement of, string name) =>
        of.ValueKind == JsonValueKind.Object && of.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    private static long? Number(JsonElement of, string name) =>
        of.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Number && value.TryGetInt64(out var number) && number > 0 ? number : null;

    private static long? FreeSpace(string folder)
    {
        try { return new DriveInfo(OperatingSystem.IsWindows() ? Path.GetPathRoot(Path.GetFullPath(folder))! : folder).AvailableFreeSpace; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException) { return null; }
    }
}
