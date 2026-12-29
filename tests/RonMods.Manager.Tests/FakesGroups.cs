using RonMods.Contracts;

namespace RonMods.Manager.Tests;

/// <summary>Same rules and exceptions as the real store, without a file.</summary>
public sealed class FakeGroups(Probe probe) : IGroupStore
{
    /// <summary>What another run saved; ids that are not known stay here, like on disk.</summary>
    public List<ModGroup> Disk { get; } = [];
    private List<ModGroup> _groups = [];

    public IReadOnlyList<ModGroup> Groups => _groups.ToArray();
    public IReadOnlyList<string> LoadWarnings { get; set; } = [];
    public IReadOnlySet<Guid> LastKnown = new HashSet<Guid>();

    public void Load(IReadOnlySet<Guid> knownMods)
    {
        probe.Hit("groups.Load");
        LastKnown = knownMods;
        _groups = Disk.Select(g => g with { ModIds = g.ModIds.Where(knownMods.Contains).ToArray() }).ToList();
    }

    private void Save(string call, IEnumerable<ModGroup> next)
    {
        var list = next.ToList();
        using var _ = probe.Exclusive();
        probe.Hit(call);
        _groups = list;
        Disk.Clear();
        Disk.AddRange(list);
    }

    private ModGroup Find(Guid id) => _groups.FirstOrDefault(g => g.Id == id) ?? throw new KeyNotFoundException("这个分组已经不存在。");
    private static ModGroup Without(ModGroup g, IEnumerable<Guid> ids) => g with { ModIds = g.ModIds.Except(ids).ToArray() };

    private void Check(string name, Guid? self)
    {
        if (string.IsNullOrWhiteSpace(name)) throw new ArgumentException("分组名称不能为空。");
        if (_groups.Any(g => g.Id != self && string.Equals(g.Name, name, StringComparison.OrdinalIgnoreCase))) throw new ArgumentException($"已经有名为“{name}”的分组。");
    }

    public ModGroup Create(string name, IReadOnlyList<Guid> modIds)
    {
        Check(name, null);
        var group = new ModGroup(Guid.NewGuid(), name, modIds.Distinct().ToArray());
        Save("groups.Create", _groups.Select(g => Without(g, modIds)).Append(group));
        return group;
    }

    public void Rename(Guid groupId, string name)
    {
        Check(name, groupId);
        Save("groups.Rename", _groups.Select(g => g.Id == groupId ? g with { Name = name } : g));
    }

    public void AddMods(Guid groupId, IReadOnlyCollection<Guid> modIds)
    {
        Find(groupId);
        Save("groups.AddMods", _groups.Select(g => g.Id == groupId ? g with { ModIds = g.ModIds.Union(modIds).ToArray() } : Without(g, modIds)));
    }

    public void RemoveMods(IReadOnlyCollection<Guid> modIds) => Save("groups.RemoveMods", _groups.Select(g => Without(g, modIds)));

    public void Delete(Guid groupId)
    {
        Find(groupId);
        Save("groups.Delete", _groups.Where(g => g.Id != groupId));
    }
}

/// <summary>Packs live in memory: contents plus the text of every file, per mod.</summary>
public sealed class FakePacks(Probe probe) : IModPackService
{
    public Dictionary<string, (PackContents Contents, List<Dictionary<string, string>> Files)> ByPath { get; } = [];
    public List<int> Extracted { get; } = [];
    public Action<int>? OnExtract;
    /// <summary>When set, an export waits for it before it reads the files.</summary>
    public TaskCompletionSource? HoldExport;
    public TaskCompletionSource ExportStarted { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    public (string Group, string[] Mods, string? Build, string[] Contents) Exported;
    public bool? WithNotes;

    public string Add(string root, string group, params (string Name, int? NexusId, (string Path, string Content)[] Files)[] mods)
    {
        var path = Path.Combine(root, group + ".ronpack");
        var list = mods.Select(m => new PackMod(m.Name, "2.0", new ModSource(null, null, m.NexusId, null, null), "note " + m.Name,
            m.Files.Select(f => new ModFile(f.Path, FakeAnalyzer.Classify(f.Path).Kind, FakeAnalyzer.Classify(f.Path).Target, f.Content.Length, true)).ToArray())).ToArray();
        ByPath[path] = (new PackContents(group, list, "99", DateTimeOffset.UtcNow, list.Sum(m => m.Files.Sum(f => f.Size))),
            mods.Select(m => m.Files.ToDictionary(f => f.Path, f => f.Content)).ToList());
        return path;
    }

    public async Task ExportAsync(string groupName, IReadOnlyList<ModPackage> modsInOrder, Func<ModPackage, ModFile, string> sourcePath, string? gameBuildId,
        string destination, IProgress<OperationProgress>? progress, CancellationToken ct, bool withNotes)
    {
        probe.Hit("packs.Export");
        WithNotes = withNotes;
        ExportStarted.TrySetResult();
        if (HoldExport is { } hold) await hold.Task.WaitAsync(ct);
        Exported = (groupName, modsInOrder.Select(m => m.Name).ToArray(), gameBuildId, modsInOrder.SelectMany(m => m.InstallFiles.Select(f => File.ReadAllText(sourcePath(m, f)))).ToArray());
    }

    public (string Mod, string? Language, string Destination, string[] Contents) ExportedZip;

    public async Task ExportZipAsync(ModPackage mod, string? language, Func<ModFile, string> sourcePath, string destination, IProgress<OperationProgress>? progress, CancellationToken ct)
    {
        probe.Hit("packs.ExportZip");
        ExportStarted.TrySetResult();
        if (HoldExport is { } hold) await hold.Task.WaitAsync(ct);
        ExportedZip = (mod.Name, language, destination, mod.InstallFiles.Where(f => language is null || f.Language is null || f.Language.Language == language).Select(f => File.ReadAllText(sourcePath(f))).ToArray());
    }

    public bool IsPack(string path) => ByPath.ContainsKey(path);

    public Task<PackContents> ReadAsync(string packPath, CancellationToken ct)
    {
        probe.Hit("packs.Read");
        return Task.FromResult(ByPath.TryGetValue(packPath, out var pack) ? pack.Contents : throw new ArchiveException("这个分组文件已损坏。"));
    }

    public Task ExtractModAsync(string packPath, int modIndex, string destination, IProgress<OperationProgress>? progress, CancellationToken ct)
    {
        Extracted.Add(modIndex);
        foreach (var (path, content) in ByPath[packPath].Files[modIndex])
        {
            var full = Path.Combine(destination, path);
            Directory.CreateDirectory(Path.GetDirectoryName(full)!);
            File.WriteAllText(full, content);
        }
        probe.Hit("packs.Extract");
        progress?.Report(new OperationProgress("解压", ByPath[packPath].Contents.Mods[modIndex].Files.Sum(f => f.Size), 0));
        OnExtract?.Invoke(modIndex);
        ct.ThrowIfCancellationRequested();
        return Task.CompletedTask;
    }
}

public sealed class FakeNexus : INexusClient
{
    public Dictionary<int, NexusMod> Pages { get; } = [];
    public Func<IReadOnlyList<ModPackage>, IReadOnlyList<UpdateInfo>> Check = _ => [];
    /// <summary>When set, requests wait for it.</summary>
    public TaskCompletionSource? Hold;
    public TaskCompletionSource Asked { get; set; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    public Exception? Failure;
    public int Checks;

    public void AddPage(int id, bool available = true) => Pages[id] = new NexusMod(id, "Page " + id, "1", null, null, DateTimeOffset.UtcNow, available);

    public NexusLink? ParseLink(string text)
    {
        var parts = text.Split('/');
        return parts[0] != "nexus" ? null : new NexusLink(int.Parse(parts[1]), parts.Length > 2 ? long.Parse(parts[2]) : null);
    }

    private async Task Wait(CancellationToken ct)
    {
        var hold = Hold;
        Asked.TrySetResult();
        if (hold is not null) await hold.Task.WaitAsync(ct);
        if (Failure is not null) throw Failure;
    }

    public async Task<NexusMod?> GetModAsync(int modId, CancellationToken ct)
    {
        await Wait(ct);
        return Pages.GetValueOrDefault(modId);
    }

    public Task<IReadOnlyList<NexusFile>> GetFilesAsync(int modId, CancellationToken ct) => Task.FromResult<IReadOnlyList<NexusFile>>([]);

    public async Task<IReadOnlyList<UpdateInfo>> CheckUpdatesAsync(IReadOnlyList<ModPackage> mods, CancellationToken ct)
    {
        Checks++;
        await Wait(ct);
        return Check(mods);
    }

    public Uri GetFilePage(int modId, long? fileId) => new($"https://nexus.test/{modId}/{fileId}");
}
