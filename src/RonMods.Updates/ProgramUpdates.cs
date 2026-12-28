using System.Net;
using System.Net.Http.Headers;
using RonMods.Contracts;

namespace RonMods.Updates;

/// <summary>
/// Looks for a new version on GitHub, without the API and without an account: the newest release always answers at one
/// address. A new version is only
/// downloaded when the player asks for it, and checked against the author's signature.
/// </summary>
public sealed class ProgramUpdates : IProgramUpdates
{
    internal const string Releases = "https://github.com/Sakanako2333/Mirrorgun/releases";
    private static readonly TimeSpan Interval = TimeSpan.FromDays(1);

    private readonly UpdateFolder _folder;
    private readonly HttpClient _http;
    private readonly string _base;
    private readonly string _publicKey;
    private readonly string? _programFolder;
    private readonly TimeProvider _clock;
    private readonly TimeSpan _silence;
    private readonly Version _current;

    /// <param name="programFolder">Null when this is not the published program (tests, development); then nothing is replaced.</param>
    public ProgramUpdates(string dataRoot, string? programFolder, UpdateStart start)
        : this(dataRoot, programFolder, start, new SocketsHttpHandler { UseCookies = false, ConnectTimeout = TimeSpan.FromSeconds(10) },
            Environment.GetEnvironmentVariable("RONMODS_UPDATE_URL") ?? Releases, ReleaseInfo.PublicKey, OwnVersion, TimeProvider.System, TimeSpan.FromSeconds(20)) { }

    internal ProgramUpdates(string dataRoot, string? programFolder, UpdateStart start, HttpMessageHandler handler, string address, string publicKey, Version current, TimeProvider clock, TimeSpan silence)
    {
        _folder = new UpdateFolder(Path.Combine(dataRoot, "update"), publicKey);
        _http = new HttpClient(handler) { Timeout = Timeout.InfiniteTimeSpan };
        _http.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("Mirrorgun", current.ToString(3)));
        (_base, _publicKey, _programFolder, _current, _clock, _silence) = (address.TrimEnd('/'), publicKey, programFolder, current, clock, silence);
        JustInstalled = start.Installed;
        TakenBack = start.TakenBack;
        _ready = Newer(_folder.ReadReady())?.ToRelease();
        _found = Newer(_folder.ReadFound());
    }

    private ReleaseInfo? _found;
    private ProgramRelease? _ready;

    internal static Version OwnVersion => typeof(ProgramUpdates).Assembly.GetName().Version is { } v ? new Version(v.Major, v.Minor, v.Build) : new Version(0, 0, 0);

    public string CurrentVersion => _current.ToString(3);
    /// <summary>
    /// Not one that did not start: it may still lie there because it could not be deleted, or another window tried it since
    /// this one was opened. It would only be refused.
    /// </summary>
    public ProgramRelease? Ready => _ready is { } ready && _folder.Memory.Failed != ready.Version ? ready : null;
    public ProgramRelease? Available => _found is { } found && _folder.Memory.Failed != found.Version ? found.ToRelease() : null;
    public ProgramRelease? JustInstalled { get; }
    public string? TakenBack { get; }
    public bool InstallAfterExit { get; set; }
    public bool IsCheckDue => _programFolder is not null && (_folder.Memory.CheckedAt is not { } last || last > _clock.GetUtcNow() || _clock.GetUtcNow() - last >= Interval);

    public string? CannotReplace
    {
        get
        {
            if (_programFolder is null) return Tr("这不是正式发布的程序，不能自动更新。");
            try
            {
                var probe = Path.Combine(_programFolder, $".mirrorgun-{Guid.NewGuid():N}.tmp");
                using (File.Create(probe, 1, FileOptions.DeleteOnClose)) { }
                return null;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                return Trf($"程序所在的文件夹不能写入（{_programFolder}），所以不能自动更新。可以把整个文件夹移到别处，例如 D:\\Mirrorgun，再打开。");
            }
        }
    }

    private ReleaseInfo? Newer(ReleaseInfo? info) => info is not null && info.Number > _current ? info : null;

    public Task<ProgramRelease?> CheckAsync(CancellationToken ct) => ReportingAsync(async () =>
    {
        var json = await SmallAsync(ReleaseInfo.FileName, ct).ConfigureAwait(false);
        var signature = await SmallAsync(ReleaseInfo.SignatureName, ct).ConfigureAwait(false);
        if (ReleaseInfo.Read(json, signature, _publicKey) is not { } info) throw Failed(Tr("GitHub 上的更新信息没有通过签名核对"));
        _folder.Memory = _folder.Memory with { CheckedAt = _clock.GetUtcNow() };
        _found = Newer(info);
        // Remembered, because the next check may be a day away and the program is started more often than that.
        _folder.WriteFound(_found is null ? null : (json, signature));
        return _found?.ToRelease();
    }, ct);

    public Task<ProgramRelease> DownloadAsync(IProgress<OperationProgress>? progress, CancellationToken ct) => ReportingAsync(async () =>
    {
        if (_found is not { } info) throw Failed(Tr("还没有找到新版本"));
        TryAgain(info);
        if (Newer(_folder.ReadReady()) is { } waiting && waiting.Sha256 == info.Sha256) return _ready = waiting.ToRelease();
        try
        {
            Directory.CreateDirectory(_folder.Incoming);
            var zip = Path.Combine(_folder.Incoming, info.PackageName);
            await FetchAsync($"{_base}/download/v{info.Version}/{info.PackageName}", zip, info, progress, ct).ConfigureAwait(false);
            return await TakeAsync(zip, info, ct).ConfigureAwait(false);
        }
        finally { _folder.ClearIncoming(); }
    }, ct);

    /// <summary>One that did not start here before is tried again: the player wants it. Asking for another one does not bring it back.</summary>
    private void TryAgain(ReleaseInfo info)
    {
        if (_folder.Memory is var memory && memory.Failed == info.Version) _folder.Memory = memory with { Failed = null };
    }

    private static async Task<T> ReportingAsync<T>(Func<Task<T>> work, CancellationToken ct)
    {
        try { return await work().ConfigureAwait(false); }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { throw Failed(Tr("GitHub 太久没有回应")); }
        catch (HttpRequestException e) { throw Failed(e.StatusCode is { } code ? Trf($"GitHub 没有给出更新文件（{(int)code}）") : Tr("现在连不上 GitHub"), e); }
        catch (HttpIOException e) { throw Failed(Tr("下载到一半断开了"), e); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { throw Failed(Trf($"保存更新文件时出错：{e.Message}"), e); }
    }

    public bool IsPackage(string path) =>
        path.EndsWith(".zip", StringComparison.OrdinalIgnoreCase) && Path.GetFileName(path).StartsWith("Mirrorgun", StringComparison.OrdinalIgnoreCase) && _folder.ReadPackage(path) is not null;

    public async Task<ProgramRelease?> TakePackageAsync(string path, CancellationToken ct)
    {
        if (_folder.ReadPackage(path) is not { } info) throw Failed(Tr("这个压缩包没有通过签名核对，不是正式发布的 Mirrorgun"));
        if (Newer(info) is null) return null;
        TryAgain(info);
        try { return await TakeAsync(path, info, ct).ConfigureAwait(false); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException) { throw Failed(Trf($"保存更新文件时出错：{e.Message}"), e); }
        finally { _folder.ClearIncoming(); }
    }

    private async Task<ProgramRelease> TakeAsync(string zip, ReleaseInfo info, CancellationToken ct)
    {
        bool right;
        try { right = await Task.Run(() => _folder.Take(zip, info, ct), ct).ConfigureAwait(false); }
        catch (InvalidDataException) { right = false; }
        if (!right) throw Failed(Tr("更新文件和作者发布的不一致，已经丢掉"));
        return _ready = info.ToRelease();
    }

    private async Task<byte[]> SmallAsync(string name, CancellationToken ct)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(_silence);
        using var response = await _http.GetAsync($"{_base}/latest/download/{name}", HttpCompletionOption.ResponseHeadersRead, limit.Token).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        await using var stream = await response.Content.ReadAsStreamAsync(limit.Token).ConfigureAwait(false);
        var buffer = new byte[ReleaseInfo.MaxBytes + 1];
        var length = await stream.ReadAtLeastAsync(buffer, buffer.Length, throwOnEndOfStream: false, limit.Token).ConfigureAwait(false);
        return length > ReleaseInfo.MaxBytes ? throw Failed(Tr("GitHub 上的更新信息没有通过签名核对")) : buffer[..length];
    }

    private async Task FetchAsync(string address, string target, ReleaseInfo info, IProgress<OperationProgress>? progress, CancellationToken ct)
    {
        var expected = info.PackageSize;
        var most = expected > 0 ? expected : info.Size + (16 << 20);
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(_silence);
        using var response = await _http.GetAsync(address, HttpCompletionOption.ResponseHeadersRead, limit.Token).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        await using var input = await response.Content.ReadAsStreamAsync(limit.Token).ConfigureAwait(false);
        await using var output = new FileStream(target, FileMode.Create, FileAccess.Write, FileShare.None);
        var buffer = new byte[1 << 16];
        for (long done = 0; ;)
        {
            limit.CancelAfter(_silence);
            var read = await input.ReadAsync(buffer, limit.Token).ConfigureAwait(false);
            if (read == 0) return;
            if ((done += read) > most) throw Failed(Tr("更新文件和作者发布的不一致，已经丢掉"));
            await output.WriteAsync(buffer.AsMemory(0, read), ct).ConfigureAwait(false);
            progress?.Report(new OperationProgress(Trf($"正在下载新版本 {info.Version}…"), done, most));
        }
    }

    private static ManagerException Failed(string why, Exception? inner = null) => new(Trf($"{why}。程序没有变化，可以以后再试。"), inner);
}
