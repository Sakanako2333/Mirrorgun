using System.Net.Http.Json;
using System.Text.Json;
using RonMods.Analysis;
using RonMods.Contracts;
using RonMods.Nexus;

namespace RonMods.Online.Tests;

/// <summary>Nexus still answers the way the program expects, and what players download most is still recognised. Reads public lists; downloads no mod.</summary>
public sealed class NexusTests : IDisposable
{
    private const int Gunfighter = 3160;
    private readonly Folders _paths = new();
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public void Dispose() => _paths.Dispose();

    [Fact(DisplayName = "Nexus 接口还能查 mod 和它的文件")]
    public async Task The_api_answers()
    {
        var client = new NexusClient(_paths);
        var mod = await client.GetModAsync(Gunfighter, Ct);
        Assert.Contains("Gunfighter", mod!.Name);
        var files = await client.GetFilesAsync(Gunfighter, Ct);
        Assert.Contains(files, f => f.Category == NexusFileCategory.Main && f.Size > 0);
    }

    [Fact(DisplayName = "热门 mod 的主文件都认得出")]
    public async Task Popular_mods_are_recognised()
    {
        var packages = await PopularAsync(60);
        Assert.True(packages.Count >= 40, $"Only {packages.Count} lists could be read.");
        var analyzer = new PackageAnalyzer();
        var lost = new List<string>();
        foreach (var (mod, listing) in packages)
        {
            var result = analyzer.Analyze(listing);
            // Every pak and bank has to have a place in the game. A mod without any is one of the kinds that are only explained.
            var missed = result.Files.Where(f => f.Target is null && Path.GetExtension(f.SourcePath).ToLowerInvariant() is ".pak" or ".bank").Select(f => f.SourcePath).ToList();
            if (missed.Count > 0) lost.Add($"{mod} | {listing.SourceName}: {string.Join(", ", missed.Take(3))}");
            else if (!result.Files.Any(f => f.Target is not null)) lost.Add($"{mod} | {listing.SourceName}: nothing to install in {string.Join(", ", listing.Entries.Take(4).Select(e => e.Path))}");
        }
        Console.WriteLine($"Popular mods: {packages.Count} file lists looked at, {lost.Count} not recognised");
        Assert.True(lost.Count == 0, "Not recognised:\n" + string.Join("\n", lost));
    }

    private static async Task<List<(string Mod, PackageListing Listing)>> PopularAsync(int count)
    {
        using var http = new HttpClient { BaseAddress = new Uri("https://api.nexusmods.com/v2/graphql"), Timeout = TimeSpan.FromSeconds(30) };
        http.DefaultRequestHeaders.UserAgent.ParseAdd("Mirrorgun-tests/1.0");
        async Task<JsonElement> Ask(string query, object variables)
        {
            for (var attempt = 0; ; attempt++)
            {
                using var response = await http.PostAsJsonAsync("", new { query, variables }, Ct);
                if (response.IsSuccessStatusCode && (await response.Content.ReadFromJsonAsync<JsonElement>(Ct)).TryGetProperty("data", out var data) && data.ValueKind == JsonValueKind.Object) return data.Clone();
                if (attempt == 3) throw new HttpRequestException($"Nexus answers {(int)response.StatusCode} or without data");
                await Task.Delay(TimeSpan.FromSeconds(2 << attempt), Ct);
            }
        }

        var mods = (await Ask("query($f:ModsFilter,$s:[ModsSort!],$n:Int){ mods(filter:$f,sort:$s,count:$n){ nodes{ modId name } } }",
            new { f = new { gameDomainName = new[] { new { value = "readyornot", op = "EQUALS" } } }, s = new[] { new { downloads = new { direction = "DESC" } } }, n = count })).GetProperty("mods").GetProperty("nodes");
        var result = new List<(string, PackageListing)>();
        foreach (var mod in mods.EnumerateArray())
        {
            var files = (await Ask("query($i:ID!){ modFiles(gameId:\"4205\",modId:$i){ fileId name category } }", new { i = mod.GetProperty("modId").ToString() })).GetProperty("modFiles");
            foreach (var file in files.EnumerateArray().Where(f => f.GetProperty("category").GetString() == "MAIN").Take(1))
            {
                var content = (await Ask("query($f:ModFileContentSearchFilter){ modFileContents(filter:$f,count:500){ totalCount nodes{ filePath fileSize } } }",
                    new { f = new { gameId = new[] { new { value = 4205, op = "EQUALS" } }, fileId = new[] { new { value = file.GetProperty("fileId").GetInt64(), op = "EQUALS" } } } })).GetProperty("modFileContents");
                var entries = content.GetProperty("nodes").EnumerateArray().Select(e => new PackageEntry(e.GetProperty("filePath").GetString()!.Replace('\\', '/').TrimStart('/'), long.TryParse(e.GetProperty("fileSize").ToString(), out var size) ? size : 0)).ToList();
                // Nexus has no list for some files, and half a list says nothing.
                if (entries.Count > 0 && entries.Count == content.GetProperty("totalCount").GetInt32())
                    result.Add(($"{mod.GetProperty("modId")} {mod.GetProperty("name").GetString()}", new PackageListing(file.GetProperty("name").GetString() + ".zip", entries, [])));
            }
        }
        return result;
    }

    private sealed class Folders : IAppPaths, IDisposable
    {
        public string DataRoot { get; } = Directory.CreateTempSubdirectory("mirrorgun-online-").FullName;
        public string GameLocalAppData => Path.Combine(DataRoot, "ReadyOrNot");
        public string DefaultLibraryRoot(string? gameRoot) => Path.Combine(DataRoot, "Library");
        public void Dispose() => Directory.Delete(DataRoot, recursive: true);
    }
}
