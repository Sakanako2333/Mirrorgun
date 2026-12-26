using System.Collections.Concurrent;
using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using RonMods.Contracts;

namespace RonMods.Nexus.Tests;

internal sealed class ManualClock : TimeProvider
{
    public DateTimeOffset Now { get; set; } = new(2026, 12, 23, 12, 0, 0, TimeSpan.Zero);
    public override DateTimeOffset GetUtcNow() => Now;
}

/// <summary>Answers like the real server: one missing mod empties the data of the whole request.</summary>
internal sealed partial class FakeNexus : HttpMessageHandler
{
    private int _running;
    public Dictionary<int, object> Mods { get; } = [];
    public Dictionary<int, object[]> Files { get; } = [];
    public Dictionary<int, string> ErrorCodes { get; } = [];
    public ConcurrentQueue<(HttpRequestMessage Request, int[] Ids)> Requests { get; } = new();
    /// <summary>Taken first; when empty the normal answer is given.</summary>
    public ConcurrentQueue<Func<HttpResponseMessage>> Next { get; } = new();
    public TimeSpan Pause { get; set; }
    public int MostAtOnce { get; private set; }

    public void Add(int id, params object[] files) => Add(id, "published", files);
    public void Add(int id, string status, params object[] files)
    {
        Mods[id] = new { name = $"Mod {id}", version = "1.0", status, updatedAt = "2026-09-06T12:56:43Z", author = "someone", summary = "text" };
        Files[id] = files;
    }

    public static object File(long id, string name, string version, string category, long date, long? group, string? size = "1000", string uri = "2a/e9/6b/2ae96b8f") =>
        new { fileId = id, name, version, category, date, sizeInBytes = size, groupId = group, uri };

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        lock (Mods) MostAtOnce = Math.Max(MostAtOnce, ++_running);
        try
        {
            var body = await request.Content!.ReadAsStringAsync(ct);
            var ids = Alias().Matches(body).Select(m => int.Parse(m.Groups[1].Value)).ToArray();
            Requests.Enqueue((request, ids));
            if (Pause > TimeSpan.Zero) await Task.Delay(Pause, ct);
            if (Next.TryDequeue(out var next)) return next();
            var errors = ids.Where(id => ErrorCodes.ContainsKey(id) || !Mods.ContainsKey(id))
                .Select(id => new { message = "x", path = new[] { $"m{id}" }, extensions = new { code = ErrorCodes.GetValueOrDefault(id, "NOT_FOUND") } }).ToList();
            if (errors.Count > 0) return Json(new { errors, data = (object?)null });
            var data = ids.SelectMany(id => new[] { KeyValuePair.Create($"m{id}", Mods[id]), KeyValuePair.Create($"f{id}", (object)Files[id]) }).ToDictionary();
            return Json(new { data });
        }
        finally { lock (Mods) _running--; }
    }

    private static HttpResponseMessage Json(object value) => Text(JsonSerializer.Serialize(value));
    public static HttpResponseMessage Text(string text) => new(HttpStatusCode.OK) { Content = new StringContent(text, Encoding.UTF8, "application/json") };

    [GeneratedRegex(@"m(\d+):mod\(")]
    private static partial Regex Alias();
}

public abstract class NexusTest : IDisposable, IAppPaths
{
    internal static readonly DateTimeOffset Imported = DateTimeOffset.FromUnixTimeSeconds(5000);
    internal FakeNexus Server { get; } = new();
    internal ManualClock Clock { get; } = new();
    internal List<TimeSpan> Waits { get; } = [];
    public string DataRoot { get; } = Path.Combine(Path.GetTempPath(), "ronmods-nexus-" + Guid.NewGuid().ToString("N"));
    public string GameLocalAppData => throw new NotSupportedException();
    public string DefaultLibraryRoot(string? gameRoot) => throw new NotSupportedException();

    protected static CancellationToken Ct => TestContext.Current.CancellationToken;

    protected NexusClient NewClient() => new(this, Server, Clock, (time, _) => { Waits.Add(time); return Task.CompletedTask; });

    protected static ModPackage Mod(int? nexusId, long? fileId = null, long? uploaded = null, string? version = null) =>
        new(Guid.NewGuid(), "Name", "name", null, new ModSource(null, null, nexusId, version, uploaded is { } u ? DateTimeOffset.FromUnixTimeSeconds(u) : null) { NexusFileId = fileId },
            Imported, [], null);

    public void Dispose()
    {
        if (Directory.Exists(DataRoot)) Directory.Delete(DataRoot, recursive: true);
        GC.SuppressFinalize(this);
    }
}
