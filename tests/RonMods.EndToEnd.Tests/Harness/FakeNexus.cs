using System.Collections.Concurrent;
using System.Text.RegularExpressions;

namespace RonMods.EndToEnd.Tests;

/// <summary>Stands in for nexusmods.com. Holds pages in memory and never opens a connection.</summary>
internal sealed partial class FakeNexus(string dataRoot) : INexusClient
{
    // Plays the client's answers saved in DataRoot, which outlive a restart of the app.
    private static readonly ConcurrentDictionary<string, IReadOnlyList<UpdateInfo>> Saved = new();

    public ConcurrentDictionary<int, (NexusMod Mod, IReadOnlyList<NexusFile> Files)> Pages { get; } = new();
    public bool Offline { get; set; }
    public int Requests { get; private set; }

    public void AddPage(int modId, string name, params (long FileId, string Version)[] files) =>
        Pages[modId] = (
            new NexusMod(modId, name, files[^1].Version, "someone", "", DateTimeOffset.UnixEpoch.AddDays(20000), true),
            [.. files.Select((f, i) => new NexusFile(f.FileId, modId, name, f.Version, i == files.Length - 1 ? NexusFileCategory.Main : NexusFileCategory.Old, DateTimeOffset.UnixEpoch.AddDays(19990 + i), 1000, 1, null))]);

    [GeneratedRegex(@"^https://www\.nexusmods\.com/(?:games/)?readyornot/mods/(\d+)(?:\?.*?file_id=(\d+))?")]
    private static partial Regex Address();

    public NexusLink? ParseLink(string text)
    {
        var match = Address().Match(text);
        return match.Success ? new NexusLink(int.Parse(match.Groups[1].Value), match.Groups[2].Success ? long.Parse(match.Groups[2].Value) : null) : null;
    }

    public Task<NexusMod?> GetModAsync(int modId, CancellationToken ct)
    {
        Request();
        return Task.FromResult(Pages.TryGetValue(modId, out var page) ? page.Mod : null);
    }

    public Task<IReadOnlyList<NexusFile>> GetFilesAsync(int modId, CancellationToken ct)
    {
        Request();
        return Task.FromResult(Pages.TryGetValue(modId, out var page) ? page.Files : []);
    }

    public Task<IReadOnlyList<UpdateInfo>> CheckUpdatesAsync(IReadOnlyList<ModPackage> mods, CancellationToken ct)
    {
        Request();
        return Task.FromResult(Saved[dataRoot] = [.. mods.Select(mod =>
        {
            if (mod.Source.NexusModId is not { } id) return new UpdateInfo(mod.Id, UpdateStatus.NotLinked, null, null, DateTimeOffset.UtcNow);
            if (!Pages.TryGetValue(id, out var page)) return new UpdateInfo(mod.Id, UpdateStatus.PageGone, null, null, DateTimeOffset.UtcNow);
            var installed = mod.Source.NexusVersion ?? mod.Version;
            var current = page.Files.FirstOrDefault(f => f.FileId == mod.Source.NexusFileId) ?? page.Files.FirstOrDefault(f => f.Version == installed);
            var newest = page.Files[^1];
            return current == newest
                ? new UpdateInfo(mod.Id, UpdateStatus.UpToDate, current, null, DateTimeOffset.UtcNow)
                : new UpdateInfo(mod.Id, UpdateStatus.UpdateAvailable, current, newest, DateTimeOffset.UtcNow);
        })]);
    }

    public IReadOnlyList<UpdateInfo> GetKnownUpdates(IReadOnlyList<ModPackage> mods) =>
        [.. Saved.GetValueOrDefault(dataRoot, []).Where(u => mods.Any(m => m.Id == u.ModId))];

    public Uri GetFilePage(int modId, long? fileId) =>
        new($"https://www.nexusmods.com/readyornot/mods/{modId}?tab=files" + (fileId is null ? "" : $"&file_id={fileId}"));

    private void Request()
    {
        Requests++;
        if (Offline) throw new NexusException(NexusError.Offline, "连不上 Nexus，请检查网络。");
    }
}
