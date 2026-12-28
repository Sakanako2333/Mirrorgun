using RonMods.Contracts;

namespace RonMods.Manager;

public sealed partial class ModManager
{
    /// <summary>A result only counts for the file and link it was made for.</summary>
    private sealed record KnownUpdate(UpdateInfo Info, ModSource Source, DateTimeOffset ImportedAt)
    {
        public bool Fits(ModPackage mod) => mod.Source == Source && mod.ImportedAt == ImportedAt;
    }

    // Only touched from inside a queued operation.
    private readonly Dictionary<Guid, KnownUpdate> _updates = [];

    /// <summary>The latest link request per mod wins, however long each request took. Lock before use.</summary>
    private readonly Dictionary<Guid, long> _linkRequests = [];
    private long _linkCounter;

    [System.Text.RegularExpressions.GeneratedRegex(@"\d\d-\d\dT\d\d-\d\dZ ")]
    private static partial System.Text.RegularExpressions.Regex DateOfDownloadName();

    /// <summary>
    /// Up to 0.3.0 the newer download names of Nexus were not understood: such a mod is called like the whole file and has
    /// no page. Only a name nobody has touched since is put right, so a link the player removed does not come back.
    /// </summary>
    private void FillInDownloadNames()
    {
        try
        {
            if (store.LibraryProblem is not null) return;
            foreach (var mod in store.Mods.Where(m => m.Source is { NexusModId: null, OriginalFileName: { } file } && file.Contains(m.Name, StringComparison.Ordinal) && DateOfDownloadName().IsMatch(m.Name)).ToArray())
            {
                var read = analyzer.Analyze(new PackageListing(mod.Source.OriginalFileName!, [], []));
                if (read.Source.NexusModId is null) continue;
                store.UpdateMod(mod with { Name = read.SuggestedName, Version = mod.Version ?? read.SuggestedVersion, Source = read.Source with { Sha256 = mod.Source.Sha256 } });
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException) { /* only nicer names; the mods work without */ }
    }

    /// <summary>Shows the results of an earlier run right away. They are a convenience: any problem with them is ignored.</summary>
    private void LoadKnownUpdates()
    {
        try
        {
            var mods = store.Mods.ToDictionary(m => m.Id);
            foreach (var info in nexus.GetKnownUpdates(store.Mods))
                if (mods.TryGetValue(info.ModId, out var mod)) _updates[mod.Id] = new KnownUpdate(info, mod.Source, mod.ImportedAt);
        }
        catch (Exception ex) when (ex is not OperationCanceledException) { }
    }

    private Dictionary<Guid, UpdateInfo> CurrentUpdates(IReadOnlyList<ModPackage> mods)
    {
        var result = new Dictionary<Guid, UpdateInfo>();
        foreach (var mod in mods)
            if (_updates.TryGetValue(mod.Id, out var known) && known.Fits(mod)) result[mod.Id] = known.Info;
        foreach (var id in _updates.Keys.Where(id => !result.ContainsKey(id)).ToArray()) _updates.Remove(id);
        return result;
    }

    private ManagerState RequireState() => _state ?? throw new ManagerException(Tr("程序还没有完成启动，稍等一下再试。什么都没有改动。"));

    private NexusLink ParseAddress(string? address) =>
        (string.IsNullOrWhiteSpace(address) ? null : nexus.ParseLink(address.Trim()))
        ?? throw new ManagerException(Tr("这不是 Ready or Not 的 Nexus mod 地址，什么都没有改动。请从浏览器复制 mod 页面的完整地址，例如 https://www.nexusmods.com/readyornot/mods/123。"));

    private async Task<NexusMod> ReadPage(int modId, CancellationToken ct) =>
        await nexus.GetModAsync(modId, ct).ConfigureAwait(false)
        ?? throw new ManagerException(Tr("Nexus 上没有这个 mod 页面，什么都没有改动。请检查地址有没有复制完整。"));

    public async Task<NexusLookup> LookupNexusAsync(string address, CancellationToken ct)
    {
        RequireState();
        var link = ParseAddress(address);
        var page = await Outside(Tr("读取 Nexus 页面"), ct, () => ReadPage(link.ModId, ct)).ConfigureAwait(false);
        var inLibrary = RequireState().Mods.Select(r => r.Mod).Where(m => m.Source.NexusModId == link.ModId)
            .OrderByDescending(m => link.FileId is not null && m.Source.NexusFileId == link.FileId).ThenByDescending(m => m.ImportedAt).FirstOrDefault();
        return new NexusLookup(link, page, inLibrary, nexus.GetFilePage(link.ModId, link.FileId));
    }

    public async Task LinkNexusAsync(Guid modId, string? address, CancellationToken ct)
    {
        var context = SynchronizationContext.Current;
        RequireState();
        var link = address is null ? null : ParseAddress(address);
        long request;
        lock (_linkRequests) _linkRequests[modId] = request = ++_linkCounter;
        var isChecked = link is null || await Outside(Tr("读取 Nexus 页面"), ct, async () =>
        {
            NexusMod page;
            try { page = await ReadPage(link.ModId, ct).ConfigureAwait(false); }
            // The player copied the address from a browser. Not reaching Nexus from here is no reason to refuse it.
            catch (NexusException ex) when (ex.Error != NexusError.NotFound) { return false; }
            return page.Available ? true : throw new ManagerException(Trf($"“{page.Name}”的 Nexus 页面已经被隐藏或删除，没有关联。"));
        }).ConfigureAwait(false);
        await EnqueueFrom(context, Tr("关联 Nexus 页面"), ct, op =>
        {
            lock (_linkRequests)
                if (_linkRequests[modId] != request) return Task.FromResult(true);
            var mod = FindMod(modId);
            if (!isChecked) op.Notices.Add(Trf($"“{mod.Name}”的 Nexus 地址已经记下，但现在连不上 Nexus，没有核对这个页面。能连上时会再检查更新，不影响使用。"));
            var source = mod.Source;
            // File, version and upload time describe a file of one page and mean nothing on another.
            if (source.NexusModId != link?.ModId) source = source with { NexusModId = link?.ModId, NexusVersion = null, NexusUploadedAt = null, NexusFileId = null };
            if (link?.FileId is { } file) source = source with { NexusFileId = file };
            if (source == mod.Source) return Task.FromResult(true);
            op.Mutated = true;
            store.UpdateMod(mod with { Source = source });
            return Task.FromResult(true);
        }).ConfigureAwait(false);
    }

    public Task<IReadOnlyList<UpdateInfo>> CheckExternalUpdatesAsync(IReadOnlyList<ModPackage> mods, CancellationToken ct) =>
        Outside(Tr("检查更新"), ct, () => nexus.CheckUpdatesAsync(mods, ct));

    public async Task CheckUpdatesAsync(CancellationToken ct)
    {
        var context = SynchronizationContext.Current;
        var asked = RequireState().Mods.Select(r => r.Mod).Where(m => m.Source.NexusModId is not null).ToDictionary(m => m.Id);
        if (asked.Count == 0) return;
        var results = await Outside(Tr("检查更新"), ct, () => nexus.CheckUpdatesAsync(asked.Values.ToArray(), ct)).ConfigureAwait(false);
        await EnqueueFrom(context, Tr("保存检查结果"), ct, op =>
        {
            var now = store.Mods.ToDictionary(m => m.Id);
            foreach (var info in results)
            {
                // Removed, linked to another page or updated while the check was running.
                if (!asked.TryGetValue(info.ModId, out var mod) || !now.TryGetValue(info.ModId, out var current)) continue;
                var known = new KnownUpdate(info, mod.Source, mod.ImportedAt);
                if (known.Fits(current)) _updates[mod.Id] = known;
            }
            // Nothing else changed. Building a whole new state would wipe notices the user may not have read yet.
            op.Final = _state! with { Updates = CurrentUpdates(store.Mods) };
            return Task.FromResult(true);
        }).ConfigureAwait(false);
    }

    public Uri? GetNexusPage(Guid modId)
    {
        if (_state is not { } state || state.Mods.FirstOrDefault(r => r.Mod.Id == modId)?.Mod.Source.NexusModId is not { } page) return null;
        return nexus.GetFilePage(page, state.Updates.GetValueOrDefault(modId)?.Candidate?.FileId);
    }

    /// <summary>Source of a mod after an update by import. An archive without Nexus data in its name must not lose the link.</summary>
    private static ModSource KeepLink(ModSource old, ModSource next)
    {
        next = next with { IsPatch = old.IsPatch };
        var sameArchive = next.Sha256 is not null && string.Equals(next.Sha256, old.Sha256, StringComparison.OrdinalIgnoreCase);
        if (next.NexusModId is not null && next.NexusModId != old.NexusModId) return next;
        next = next with { NexusModId = old.NexusModId };
        return !sameArchive ? next : next with
        {
            NexusFileId = next.NexusFileId ?? old.NexusFileId,
            NexusVersion = next.NexusVersion ?? old.NexusVersion,
            NexusUploadedAt = next.NexusUploadedAt ?? old.NexusUploadedAt,
        };
    }
}
