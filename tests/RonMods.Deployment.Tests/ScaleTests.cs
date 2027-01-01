using System.Diagnostics;
using RonMods.Contracts;

namespace RonMods.Deployment.Tests;

public class ScaleTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static bool Writes(string line) =>
        line.StartsWith("copy ", StringComparison.Ordinal) || line.StartsWith("link ", StringComparison.Ordinal);

    [Fact]
    public async Task Preview_of_ten_thousand_installed_files_is_fast_and_reads_no_content()
    {
        using var box = new Sandbox();
        var wanted = new List<DesiredFile>();
        for (var i = 0; i < 10_000; i++) wanted.Add(box.Voice("BigVoicePack", $"Character{i % 40:00}", $"line{i:00000}.ogg", "x"));
        await box.Engine().ApplyAsync(wanted, null, Ct);
        var hashing = new CountingFs(Sandbox.NewFs());
        var engine = new DeploymentEngineFactory(box.State, hashing).Create(box.Install, box.Library);

        var watch = Stopwatch.StartNew();
        var preview = engine.Preview(wanted);
        var drift = engine.CheckDrift();
        watch.Stop();

        Assert.False(preview.HasChanges);
        Assert.Empty(drift);
        Assert.Equal(0, hashing.Hashes);
        var patience = int.TryParse(Environment.GetEnvironmentVariable("RONMODS_PATIENCE"), out var times) ? Math.Clamp(times, 1, 100) : 1;
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(3 * patience), $"took {watch.Elapsed}");

        var one = wanted[1234];
        Sandbox.Outside(box.Install.Resolve(one.Target), "y");
        Assert.Equal(one.Target, Assert.Single(box.Engine().Preview(wanted).Drifted).Target);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Inserting_a_mod_at_the_top_renames_the_paks_behind_it_instead_of_writing_them_again(bool otherVolume)
    {
        using var box = new Sandbox();
        var mods = Enumerable.Range(0, 300).Select(i => $"Mod{i:000}").ToList();
        if (otherVolume) box.SplitVolumes();
        await box.Engine().ApplyAsync(mods.Select((m, i) => box.Pak(i + 1, m)).ToList(), null, Ct);
        mods.Insert(0, "NewFirst");
        var next = mods.Select((m, i) => box.Pak(i + 1, m)).ToList();

        var preview = box.Engine().Preview(next);
        Assert.Equal(301, preview.Steps.Count(s => s.Action == DeployAction.Add));
        Assert.Equal(300, preview.Steps.Count(s => s.Action == DeployAction.Remove));
        var engine = box.Engine();
        await engine.ApplyAsync(next, null, Ct);

        var written = Assert.Single(box.Fs.Log, Writes);
        Assert.Contains("0001-NewFirst", written);
        Assert.Equal(301, Directory.GetDirectories(box.G(GameFolders.ManagedPaks)).Length);
        foreach (var file in next) Assert.Equal(File.ReadAllText(file.SourcePath), File.ReadAllText(box.Install.Resolve(file.Target)));
        Assert.False(box.Engine().Preview(next).HasChanges);
    }

    [Fact]
    public async Task Swapping_two_paks_into_each_others_place_works_and_rolls_back()
    {
        using var box = new Sandbox();
        // Same folder and file name on purpose, so each file moves exactly into the other's place.
        DesiredFile At(string mod, int slot) => box.Want(mod, "x.pak", FileKind.Pak, $"{GameFolders.ManagedPaks}/{slot:0000}-slot/x.pak");
        DesiredFile[] first = [At("A", 2), At("B", 3), At("C", 4)];
        DesiredFile[] rotated = [At("A", 3), At("B", 4), At("C", 2)];
        await box.Engine().ApplyAsync(first, null, Ct);
        var before = box.Snapshot();

        var failing = box.Engine();
        var renames = 0;
        box.Fs.Fail = (operation, path) => operation == "rename" && path.EndsWith("x.pak", StringComparison.Ordinal) && ++renames == 2 ? Errors.SharingViolation() : null;
        await Assert.ThrowsAsync<DeploymentException>(() => failing.ApplyAsync(rotated, null, Ct));
        Assert.Equal(before, box.Snapshot());

        var engine = box.Engine();
        await engine.ApplyAsync(rotated, null, Ct);
        Assert.DoesNotContain(box.Fs.Log, Writes);
        foreach (var file in rotated) Assert.Equal($"MOD {file.ModName}/x.pak", File.ReadAllText(box.Install.Resolve(file.Target)));
        Assert.Equal(rotated.ToDictionary(f => f.Target, f => f.ModId), box.Engine().ManagedOwners);

        await box.Engine().RestoreAllAsync(null, Ct);
        Assert.False(Directory.Exists(box.G(GameFolders.ManagedPaks)));
    }

    private sealed class CountingFs(IFileSystem inner) : IFileSystem
    {
        public int Hashes;
        public string Hash(string path, CancellationToken ct) { Hashes++; return inner.Hash(path, ct); }
        public FileStat? Stat(string path) => inner.Stat(path);
        public bool SameFile(string a, string b) => inner.SameFile(a, b);
        public bool IsSameFile(string a, string b) => inner.IsSameFile(a, b);
        public bool CanRead(string path, bool patient) => inner.CanRead(path, patient);
        public bool SameVolume(string a, string b) => inner.SameVolume(a, b);
        public bool VolumeIsThere(string path) => inner.VolumeIsThere(path);
        public long FreeSpace(string directory) => inner.FreeSpace(directory);
        public IReadOnlyList<string> ListFiles(string directory) => inner.ListFiles(directory);
        public bool IsDirectoryEmpty(string directory) => inner.IsDirectoryEmpty(directory);
        public byte[]? ReadAll(string path) => inner.ReadAll(path);
        public bool MayBeInUse(string path) => inner.MayBeInUse(path);
        public void Write(string path, byte[] data) => inner.Write(path, data);
        public void CreateDirectory(string path) => inner.CreateDirectory(path);
        public void RemoveDirectory(string path) => inner.RemoveDirectory(path);
        public void Rename(string from, string to) => inner.Rename(from, to);
        public void Delete(string path) => inner.Delete(path);
        public bool DeleteUnchanged(string path, long size, long mtimeTicks, long? change) => inner.DeleteUnchanged(path, size, mtimeTicks, change);
        public void HardLink(string existing, string newPath) => inner.HardLink(existing, newPath);
        public string Copy(string from, string to, CancellationToken ct, Action<long>? progress = null) => inner.Copy(from, to, ct, progress);
        public IReadOnlyList<string> ListChildren(string directory) => inner.ListChildren(directory);
        public void RenameOver(string from, string to) => inner.RenameOver(from, to);
        public void WriteAtomic(string path, byte[] data) => inner.WriteAtomic(path, data);
        public void Append(string path, string line, bool durable) => inner.Append(path, line, durable);
    }
}
