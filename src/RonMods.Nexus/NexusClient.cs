using System.Globalization;
using RonMods.Contracts;

namespace RonMods.Nexus;

public sealed class NexusClient : INexusClient
{
    private readonly TimeProvider _clock;
    private readonly PageReader _reader;
    private readonly PageStore _pages;

    public NexusClient(IAppPaths paths) : this(paths, NexusApi.CreateHandler(), TimeProvider.System, Task.Delay) { }

    internal NexusClient(IAppPaths paths, HttpMessageHandler handler, TimeProvider clock, Func<TimeSpan, CancellationToken, Task> delay)
    {
        _clock = clock;
        _reader = new PageReader(new NexusApi(handler, clock, delay), clock);
        _pages = new PageStore(paths.DataRoot, clock);
    }

    public NexusLink? ParseLink(string text) => LinkParser.Parse(text);

    public Uri GetFilePage(int modId, long? fileId) => new(string.Create(CultureInfo.InvariantCulture,
        $"https://www.nexusmods.com/readyornot/mods/{modId}?tab=files{(fileId is { } id ? $"&file_id={id}" : string.Empty)}"));

    public async Task<NexusMod?> GetModAsync(int modId, CancellationToken ct) => (await GetPageAsync(modId, ct).ConfigureAwait(false)).Mod;

    public async Task<IReadOnlyList<NexusFile>> GetFilesAsync(int modId, CancellationToken ct)
    {
        var page = await GetPageAsync(modId, ct).ConfigureAwait(false);
        return page.Mod is null ? throw Errors.ModMissing() : page.Files;
    }

    private async Task<Page> GetPageAsync(int modId, CancellationToken ct)
    {
        if (_pages.FindFresh(modId) is { } known) return known;
        var pages = await _reader.ReadAsync([modId], ct).ConfigureAwait(false);
        _pages.Put(pages);
        return pages.Count == 1 ? pages[0] : throw Errors.Refused();
    }

    /// <summary>
    /// When Nexus cannot be reached, mods checked earlier keep their last result with its old <see cref="UpdateInfo.CheckedAt"/>,
    /// and mods never checked are left out. Throws only when there is no result for any linked mod.
    /// </summary>
    public async Task<IReadOnlyList<UpdateInfo>> CheckUpdatesAsync(IReadOnlyList<ModPackage> mods, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var stale = mods.Select(m => m.Source.NexusModId).OfType<int>().Where(id => id > 0 && _pages.FindFresh(id) is null).Distinct().ToList();
        NexusException? failure = null;
        await Parallel.ForEachAsync(stale.Chunk(PageReader.BatchSize), new ParallelOptions { MaxDegreeOfParallelism = 2, CancellationToken = ct }, async (batch, token) =>
        {
            // Being offline or rate limited would hit every other batch as well, so the rest is not tried.
            if (Volatile.Read(ref failure) is not null) return;
            try { _pages.Put(await _reader.ReadAsync(batch, token).ConfigureAwait(false)); }
            catch (NexusException e) { Volatile.Write(ref failure, e); }
        }).ConfigureAwait(false);

        var result = new List<UpdateInfo>(mods.Count);
        var (linked, answered) = (0, 0);
        foreach (var mod in mods)
        {
            if (mod.Source.NexusModId is not (> 0 and var id))
            {
                result.Add(new UpdateInfo(mod.Id, UpdateStatus.NotLinked, null, null, _clock.GetUtcNow()));
                continue;
            }
            linked++;
            if (_pages.Find(id) is not { } page) continue;
            answered++;
            result.Add(UpdateRules.Compare(mod, page));
        }
        return linked > 0 && answered == 0 ? throw failure ?? Errors.Refused() : result;
    }

    public IReadOnlyList<UpdateInfo> GetKnownUpdates(IReadOnlyList<ModPackage> mods) =>
        mods.Where(m => m.Source.NexusModId is > 0).Select(m => _pages.Find(m.Source.NexusModId!.Value) is { } page ? UpdateRules.Compare(m, page) : null)
            .OfType<UpdateInfo>().ToList();
}
