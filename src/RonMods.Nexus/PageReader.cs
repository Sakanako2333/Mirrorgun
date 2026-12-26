using System.Globalization;
using System.Text;
using System.Text.Json;
using RonMods.Contracts;

namespace RonMods.Nexus;

/// <summary>Reads several mod pages with one GraphQL request.</summary>
internal sealed class PageReader(NexusApi api, TimeProvider clock)
{
    private const string GameId = "4205";
    /// <summary>Popular pages list more than 1000 files, so a batch must stay small enough to arrive before the timeout.</summary>
    public const int BatchSize = 15;
    private const int MaxRounds = 3;

    /// <summary>Pages that the server refused for another reason than "not found" are left out of the result.</summary>
    public async Task<IReadOnlyList<Page>> ReadAsync(IReadOnlyList<int> modIds, CancellationToken ct)
    {
        var open = modIds.Distinct().ToList();
        var pages = new List<Page>();
        // One missing mod empties the whole answer. The errors name all missing ones, so a second round is normally enough.
        for (var round = 0; open.Count > 0; round++)
        {
            if (round == MaxRounds) throw Errors.BadAnswer();
            using var answer = await api.QueryAsync(BuildQuery(open), ct).ConfigureAwait(false);
            var root = answer.RootElement;
            if (root.ValueKind != JsonValueKind.Object) throw Errors.BadAnswer();
            var failed = ReadErrors(root);
            if (failed.Count == 0)
            {
                if (!root.TryGetProperty("data", out var data) || data.ValueKind != JsonValueKind.Object) throw Errors.BadAnswer();
                pages.AddRange(open.Select(id => ReadPage(data, id)));
                break;
            }
            foreach (var (id, missing) in failed)
            {
                if (!open.Remove(id)) throw Errors.BadAnswer();
                if (missing) pages.Add(new Page(id, null, [], clock.GetUtcNow()));
            }
        }
        return pages;
    }

    private static string BuildQuery(IEnumerable<int> ids)
    {
        var query = new StringBuilder("{");
        foreach (var id in ids)
            query.Append(CultureInfo.InvariantCulture, $" m{id}:mod(gameId:\"{GameId}\",modId:\"{id}\"){{name version status updatedAt author summary}}")
                 .Append(CultureInfo.InvariantCulture, $" f{id}:modFiles(gameId:\"{GameId}\",modId:\"{id}\"){{fileId name version category date sizeInBytes groupId uri}}");
        return query.Append(" }").ToString();
    }

    /// <summary>Mod id and whether it is missing. Errors that do not belong to a single mod fail the whole request.</summary>
    private static Dictionary<int, bool> ReadErrors(JsonElement root)
    {
        var failed = new Dictionary<int, bool>();
        if (!root.TryGetProperty("errors", out var errors) || errors.ValueKind != JsonValueKind.Array) return failed;
        foreach (var error in errors.EnumerateArray())
        {
            if (error.ValueKind != JsonValueKind.Object || !error.TryGetProperty("path", out var path) || path.ValueKind != JsonValueKind.Array || path.GetArrayLength() == 0
                || path[0].ValueKind != JsonValueKind.String || path[0].GetString() is not { Length: > 1 } alias || alias[0] is not ('m' or 'f')
                || !int.TryParse(alias.AsSpan(1), NumberStyles.None, CultureInfo.InvariantCulture, out var id)) throw Errors.BadAnswer();
            var missing = error.TryGetProperty("extensions", out var extensions) && extensions.ValueKind == JsonValueKind.Object
                && Text(extensions, "code") == "NOT_FOUND";
            failed[id] = failed.GetValueOrDefault(id) || missing;
        }
        return failed;
    }

    private Page ReadPage(JsonElement data, int id)
    {
        try
        {
            var mod = data.GetProperty($"m{id}");
            var info = new NexusMod(id, mod.GetProperty("name").GetString() ?? string.Empty, Text(mod, "version"), Text(mod, "author"), Text(mod, "summary"),
                mod.GetProperty("updatedAt").GetDateTimeOffset(), Text(mod, "status") == "published");
            return new Page(id, info, [.. data.GetProperty($"f{id}").EnumerateArray().Select(f => ReadFile(f, id))], clock.GetUtcNow());
        }
        catch (Exception e) when (e is KeyNotFoundException or InvalidOperationException or FormatException or ArgumentOutOfRangeException) { throw Errors.BadAnswer(); }
    }

    private static NexusFile ReadFile(JsonElement file, int modId)
    {
        var uri = Text(file, "uri");
        return new NexusFile(
            file.GetProperty("fileId").GetInt64(), modId, file.GetProperty("name").GetString() ?? string.Empty, Text(file, "version"),
            Text(file, "category") switch
            {
                "MAIN" => NexusFileCategory.Main,
                "UPDATE" => NexusFileCategory.Update,
                "OPTIONAL" => NexusFileCategory.Optional,
                "MISCELLANEOUS" => NexusFileCategory.Miscellaneous,
                "OLD_VERSION" => NexusFileCategory.Old,
                "ARCHIVED" => NexusFileCategory.Archived,
                "REMOVED" => NexusFileCategory.Removed,
                _ => NexusFileCategory.Unknown,
            },
            DateTimeOffset.FromUnixTimeSeconds(file.GetProperty("date").GetInt64()),
            // Null for a few files on Nexus; 0 means unknown from here on.
            long.TryParse(Text(file, "sizeInBytes"), NumberStyles.None, CultureInfo.InvariantCulture, out var size) ? size : 0,
            file.TryGetProperty("groupId", out var group) && group.ValueKind == JsonValueKind.Number ? group.GetInt64() : null,
            // Newer uploads have a storage id such as "2a/e9/6b/<guid>" here instead of a name.
            uri is not null && !uri.Contains('/') && Path.HasExtension(uri) ? uri : null);
    }

    private static string? Text(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;
}
