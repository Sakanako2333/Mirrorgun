using System.Text.Json;
using RonMods.Contracts;

namespace RonMods.Nexus;

/// <param name="Mod">Null when Nexus says that the mod does not exist.</param>
internal sealed record Page(int ModId, NexusMod? Mod, IReadOnlyList<NexusFile> Files, DateTimeOffset FetchedAt);

/// <summary>Last answer for each mod page, in memory and on disk. The file is only a cache: when it is unreadable we start empty.</summary>
internal sealed class PageStore(string folder, TimeProvider clock)
{
    private const int Format = 1;
    private static readonly TimeSpan Fresh = TimeSpan.FromMinutes(10);
    private static readonly TimeSpan Forget = TimeSpan.FromDays(90);

    private sealed record Saved(int Format, IReadOnlyList<Page> Pages);

    private readonly Lock _gate = new();
    private readonly string _file = Path.Combine(folder, "nexus-cache.json");
    private Dictionary<int, Page>? _pages;

    public Page? Find(int modId)
    {
        lock (_gate) return Load().GetValueOrDefault(modId);
    }

    public Page? FindFresh(int modId)
    {
        if (Find(modId) is not { } page) return null;
        var age = clock.GetUtcNow() - page.FetchedAt;
        // A negative age means the PC clock was set back; such an entry would otherwise stay fresh for too long.
        return age >= TimeSpan.Zero && age < Fresh ? page : null;
    }

    public void Put(IReadOnlyCollection<Page> pages)
    {
        if (pages.Count == 0) return;
        lock (_gate)
        {
            var all = Load();
            foreach (var page in pages) all[page.ModId] = page;
            var oldest = clock.GetUtcNow() - Forget;
            foreach (var id in all.Values.Where(p => p.FetchedAt < oldest).Select(p => p.ModId).ToList()) all.Remove(id);
            var temporary = _file + ".tmp";
            try
            {
                Directory.CreateDirectory(folder);
                File.WriteAllBytes(temporary, JsonSerializer.SerializeToUtf8Bytes(new Saved(Format, [.. all.Values])));
                File.Move(temporary, _file, overwrite: true);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
    }

    private Dictionary<int, Page> Load()
    {
        if (_pages is not null) return _pages;
        _pages = [];
        try
        {
            var saved = JsonSerializer.Deserialize<Saved>(File.ReadAllBytes(_file));
            if (saved is { Format: Format, Pages: not null })
                foreach (var page in saved.Pages.Where(p => p?.Files is not null && p.Files.All(f => f?.Name is not null))) _pages[page.ModId] = page;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException or NotSupportedException) { }
        return _pages;
    }
}
