using System.Text;
using RonMods.Contracts;

namespace RonMods.Archives.Tests;

/// <summary>A private temporary folder per test, removed afterwards.</summary>
internal sealed class Sandbox : IDisposable
{
    public string Root { get; } = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "RonModsArchivesTests", Guid.NewGuid().ToString("N"))).FullName;

    /// <summary>Not created: the service has to do that.</summary>
    public string Destination => Path.Combine(Root, "out");

    public string File(string name, byte[] data)
    {
        var path = Path.Combine(Root, "in", name);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        System.IO.File.WriteAllBytes(path, data);
        return path;
    }

    public void Dispose()
    {
        try { Directory.Delete(Root, recursive: true); }
        catch (IOException) { }
    }
}

internal sealed class RecordingProgress : IProgress<OperationProgress>
{
    public List<OperationProgress> Reports { get; } = [];
    public Action<OperationProgress>? OnReport { get; init; }

    public void Report(OperationProgress value)
    {
        lock (Reports) Reports.Add(value);
        OnReport?.Invoke(value);
    }
}

internal static class Run
{
    public static CancellationToken Ct => TestContext.Current.CancellationToken;

    public static Task<PackageListing> List(this ArchiveService service, params string[] paths) => service.ListAsync(paths, Ct);

    public static Task Extract(this ArchiveService service, string path, string destination, params string[] entries) =>
        service.ExtractAsync([path], entries.ToHashSet(), destination, null, Ct);

    /// <summary>Lists, extracts everything that was listed, and returns what is on disk afterwards.</summary>
    public static async Task<(PackageListing Listing, Dictionary<string, byte[]> Files)> RoundTrip(this ArchiveService service, string destination, params string[] paths)
    {
        var listing = await service.ListAsync(paths, Ct);
        await service.ExtractAsync(paths, listing.Entries.Select(e => e.Path).ToHashSet(), destination, null, Ct);
        return (listing, Tree(destination));
    }

    public static Dictionary<string, byte[]> Tree(string folder) =>
        Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories)
            .ToDictionary(f => Path.GetRelativePath(folder, f).Replace('\\', '/').Normalize(NormalizationForm.FormC), System.IO.File.ReadAllBytes);

    public static string[] Paths(this PackageListing listing) => listing.Entries.Select(e => e.Path).ToArray();

    public static async Task<ArchiveException> Fails(Func<Task> action) => await Assert.ThrowsAsync<ArchiveException>(action);

    /// <summary>Nothing of a failed extraction may stay behind, and nothing may appear next to the destination.</summary>
    public static void AssertNothingWritten(Sandbox sandbox)
    {
        Assert.False(Directory.Exists(sandbox.Destination), "the destination should have been removed");
        Assert.Equal(["in"], Directory.EnumerateFileSystemEntries(sandbox.Root).Select(Path.GetFileName));
    }
}

/// <summary>The content of the bsdtar-made archives in Fixtures (formulas in Fixtures/README.txt).</summary>
internal static class Fixture
{
    public static string PathOf(string name) => Path.Combine(AppContext.BaseDirectory, "Fixtures", name);

    public static Dictionary<string, byte[]> Expected(bool voiceOnly = false)
    {
        var files = new Dictionary<string, byte[]>();
        for (var i = 0; i < 60; i++)
        {
            var data = new byte[1000 + (i * 137)];
            for (var k = 0; k < data.Length; k++) data[k] = (byte)((i * 31) + (k * 7));
            files[$"Mods/VO/line_{i:000}.ogg"] = data;
        }
        files["说明/读我.txt"] = Encoding.UTF8.GetBytes("中文内容\n");
        if (voiceOnly) return files;
        var big = new byte[160000];
        long x = 12345;
        for (var k = 0; k < 40000; k++)
        {
            x = ((x * 1103515245) + 12345) & 0x7fffffff;
            big.AsSpan(k * 4, 4).Fill((byte)(x >> 16));
        }
        files["Mods/big.pak"] = big;
        files["empty.txt"] = [];
        return files;
    }
}
