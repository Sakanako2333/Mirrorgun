using System.Text.Encodings.Web;
using System.Text.Json;
using RonMods.Contracts;

namespace RonMods.Groups;

/// <summary>Groups in &lt;DataRoot&gt;/groups.json. A change is kept in memory only after it is safely on disk.</summary>
public sealed class GroupStore(IAppPaths paths) : IGroupStore
{
    internal const int FormatVersion = 1;
    private const int MaxNameLength = 100;

    private static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    private readonly Lock _gate = new();
    private IReadOnlyList<ModGroup> _groups = [];
    private IReadOnlyList<string> _warnings = [];

    /// <summary>Exact content of groups.json as this instance last saw it; null when there was no file.</summary>
    private byte[]? _seen;
    private Func<Exception>? _writeRefusal;

    private string Folder => paths.DataRoot;
    private string MainFile => Path.Combine(Folder, "groups.json");
    private string BackupFile => Path.Combine(Folder, "groups.json.bak");

    public IReadOnlyList<ModGroup> Groups { get { lock (_gate) return _groups; } }
    public IReadOnlyList<string> LoadWarnings { get { lock (_gate) return _warnings; } }

    public void Load(IReadOnlySet<Guid> knownMods)
    {
        lock (_gate)
        {
            _groups = [];
            _seen = null;
            _writeRefusal = null;
            var warnings = new List<string>();
            try
            {
                if (Directory.Exists(Folder))
                {
                    using var fileLock = AcquireLock();
                    _groups = [.. ReadFromDisk(warnings).Select(g => g with { ModIds = [.. g.ModIds.Where(knownMods.Contains)] })];
                }
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                // The file may be perfectly fine, so it must not be replaced by an empty list later.
                _writeRefusal = () => new IOException(Tr("分组文件没有读取成功，为避免覆盖原有分组，这次修改没有保存。请关闭其他正在使用它的程序，然后重新打开本软件。"), e).ForPlayer();
                warnings.Add(Trf($"分组文件暂时无法读取，分组没有显示，文件未改动。请关闭其他正在使用它的程序，然后重新打开本软件。（{e.Message}）"));
            }
            _warnings = warnings;
        }
    }

    public ModGroup Create(string name, IReadOnlyList<Guid> modIds)
    {
        lock (_gate)
        {
            var ids = modIds.Distinct().ToArray();
            var group = new ModGroup(Guid.NewGuid(), CheckName(name, null), ids);
            Save([.. Without(_groups, ids), group]);
            return group;
        }
    }

    public void Rename(Guid groupId, string name)
    {
        lock (_gate)
        {
            var group = Find(groupId);
            var checkedName = CheckName(name, groupId);
            if (group.Name == checkedName) return;
            Save([.. _groups.Select(g => g.Id == groupId ? g with { Name = checkedName } : g)]);
        }
    }

    public void AddMods(Guid groupId, IReadOnlyCollection<Guid> modIds)
    {
        lock (_gate)
        {
            var added = modIds.Distinct().Except(Find(groupId).ModIds).ToArray();
            if (added.Length == 0) return;
            Save([.. Without(_groups, added).Select(g => g.Id == groupId ? g with { ModIds = [.. g.ModIds, .. added] } : g)]);
        }
    }

    public void RemoveMods(IReadOnlyCollection<Guid> modIds)
    {
        lock (_gate)
        {
            if (!_groups.Any(g => g.ModIds.Any(modIds.Contains))) return;
            Save([.. Without(_groups, modIds)]);
        }
    }

    public void Delete(Guid groupId)
    {
        lock (_gate)
        {
            Find(groupId);
            Save([.. _groups.Where(g => g.Id != groupId)]);
        }
    }

    private ModGroup Find(Guid id) => _groups.FirstOrDefault(g => g.Id == id)
        ?? throw new KeyNotFoundException(Tr("这个分组已经不存在，没有做任何修改。")).ForPlayer();

    private static IEnumerable<ModGroup> Without(IEnumerable<ModGroup> groups, IReadOnlyCollection<Guid> modIds) =>
        groups.Select(g => g.ModIds.Any(modIds.Contains) ? g with { ModIds = [.. g.ModIds.Where(id => !modIds.Contains(id))] } : g);

    private string CheckName(string name, Guid? self)
    {
        var trimmed = name?.Trim() ?? "";
        if (trimmed.Length == 0) throw new ArgumentException(Tr("分组名称不能为空。")).ForPlayer();
        if (trimmed.Length > MaxNameLength) throw new ArgumentException(Trf($"分组名称太长，最多 {MaxNameLength} 个字。")).ForPlayer();
        if (trimmed.Any(char.IsControl)) throw new ArgumentException(Tr("分组名称里有换行等无法显示的字符，请删掉后再试。")).ForPlayer();
        if (_groups.Any(g => g.Id != self && string.Equals(g.Name, trimmed, StringComparison.OrdinalIgnoreCase)))
            throw new ArgumentException(Trf($"已经有名为“{trimmed}”的分组，请换一个名称。")).ForPlayer();
        return trimmed;
    }

    // ---- disk ----

    private sealed record FileModel(int Version, List<GroupModel?>? Groups);
    private sealed record GroupModel(Guid Id, string? Name, List<Guid>? Mods);

    private enum Content { Ok, Damaged, Newer }

    private IReadOnlyList<ModGroup> ReadFromDisk(List<string> warnings)
    {
        var main = File.Exists(MainFile) ? File.ReadAllBytes(MainFile) : null;
        if (main is not null)
        {
            switch (Parse(main, out var groups))
            {
                case Content.Ok:
                    _seen = main;
                    return groups;
                case Content.Newer:
                    RefuseNewer(warnings);
                    return [];
            }
        }

        var backup = File.Exists(BackupFile) ? File.ReadAllBytes(BackupFile) : null;
        if (main is null && backup is null) return [];

        var state = Content.Damaged;
        IReadOnlyList<ModGroup> restored = [];
        if (backup is not null) state = Parse(backup, out restored);

        var aside = main is null ? null : SetAside(MainFile);
        var problem = aside is null ? Tr("分组文件不见了") : Trf($"分组文件已损坏，原文件改名为 {aside} 保留");
        switch (state)
        {
            case Content.Ok:
                WriteAtomically(MainFile, backup!);
                _seen = backup;
                warnings.Add(Trf($"{problem}。已恢复到上一次保存的分组，最近一次修改可能丢失，请检查分组内容。"));
                return restored;
            case Content.Newer:
                RefuseNewer(warnings);
                return [];
            default:
                if (backup is not null) SetAside(BackupFile);
                warnings.Add(Trf($"{problem}，也没有可用的备份。分组现在是空的，mod 本身不受影响，需要时请重新分组。"));
                return [];
        }
    }

    private void RefuseNewer(List<string> warnings)
    {
        var message = Tr("分组文件由更新版本的本软件保存，当前版本无法读取。文件没有改动，请升级本软件后再使用分组。");
        warnings.Add(message);
        _writeRefusal = () => new NotSupportedException(message).ForPlayer();
    }

    private static Content Parse(byte[] bytes, out IReadOnlyList<ModGroup> groups)
    {
        groups = [];
        try
        {
            // The version is read on its own first: the rest of a newer file may have another shape.
            using (var document = JsonDocument.Parse(bytes))
            {
                if (document.RootElement.ValueKind != JsonValueKind.Object
                    || !document.RootElement.TryGetProperty("version", out var version)
                    || !version.TryGetInt32(out var number) || number < 1) return Content.Damaged;
                if (number > FormatVersion) return Content.Newer;
            }
            var model = JsonSerializer.Deserialize<FileModel>(bytes, Json);
            if (model?.Groups is null) return Content.Damaged;
            groups = Repair(model.Groups);
            return Content.Ok;
        }
        catch (Exception e) when (e is JsonException or InvalidOperationException or FormatException)
        {
            return Content.Damaged;
        }
    }

    /// <summary>Restores the rules (unique names and ids, one group per mod) after an edit by hand.</summary>
    private static List<ModGroup> Repair(List<GroupModel?> models)
    {
        var result = new List<ModGroup>();
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var ids = new HashSet<Guid> { Guid.Empty };
        var mods = new HashSet<Guid>();
        foreach (var model in models)
        {
            if (model is null) continue;
            var id = ids.Add(model.Id) ? model.Id : Guid.NewGuid();
            var wanted = string.IsNullOrWhiteSpace(model.Name) ? Tr("未命名分组") : model.Name.Trim();
            var name = wanted;
            for (var i = 2; !names.Add(name); i++) name = $"{wanted} ({i})";
            result.Add(new ModGroup(id, name, [.. (model.Mods ?? []).Where(mods.Add)]));
        }
        return result;
    }

    private void Save(IReadOnlyList<ModGroup> groups)
    {
        if (_writeRefusal is not null) throw _writeRefusal();
        var bytes = JsonSerializer.SerializeToUtf8Bytes(
            new FileModel(FormatVersion, [.. groups.Select(g => new GroupModel(g.Id, g.Name, [.. g.ModIds]))]), Json);

        Directory.CreateDirectory(Folder);
        using (AcquireLock())
        {
            var current = File.Exists(MainFile) ? File.ReadAllBytes(MainFile) : null;
            if (!(current is null ? _seen is null : _seen is not null && current.AsSpan().SequenceEqual(_seen)))
                throw new IOException(Tr("分组已在另一个窗口中修改，为避免覆盖，这次修改没有保存。请关闭多余的窗口，然后重新打开本软件再试。")).ForPlayer();
            if (current is not null) WriteAtomically(BackupFile, current);
            WriteAtomically(MainFile, bytes);
        }
        _seen = bytes;
        _groups = groups;
    }

    /// <summary>Makes "compare, then replace" one step for all windows. The empty lock file stays on disk.</summary>
    private FileStream AcquireLock()
    {
        for (var attempt = 0; ; attempt++)
        {
            try
            {
                return new FileStream(Path.Combine(Folder, "groups.lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
            }
            catch (IOException) when (attempt < 20)
            {
                Thread.Sleep(50);
            }
            catch (IOException e)
            {
                throw new IOException(Tr("分组文件正被另一个窗口使用，这次操作没有完成，文件没有改动。请稍后再试。"), e).ForPlayer();
            }
        }
    }

    private string SetAside(string file)
    {
        var stamp = DateTime.Now.ToString("yyyyMMdd-HHmmss", System.Globalization.CultureInfo.InvariantCulture);
        for (var i = 1; ; i++)
        {
            var name = $"{Path.GetFileName(file)}.damaged-{stamp}{(i == 1 ? "" : $"-{i}")}";
            var target = Path.Combine(Path.GetDirectoryName(file)!, name);
            if (File.Exists(target)) continue;
            MoveWithRetry(file, target, overwrite: false);
            return name;
        }
    }

    /// <summary>Test hooks: whether to retry (Windows only by default), how to wait, and a call before every move attempt.</summary>
    internal bool RetryWhenFileIsBusy { get; set; } = OperatingSystem.IsWindows();
    internal Action<int> Wait { get; set; } = Thread.Sleep;
    internal Action? BeforeMove { get; set; }

    /// <summary>
    /// On Windows a virus scanner or the indexer may have the target or the fresh temp file open for a moment; the
    /// move then fails with access denied (5), sharing violation (32) or lock violation (33). Tried again for about
    /// two seconds before giving up. Other errors are reported at once.
    /// </summary>
    private void MoveWithRetry(string from, string to, bool overwrite)
    {
        var waited = 0;
        for (var delay = 50; ; delay = Math.Min(delay * 2, 400))
        {
            try
            {
                BeforeMove?.Invoke();
                File.Move(from, to, overwrite);
                return;
            }
            catch (Exception e) when (RetryWhenFileIsBusy && waited < 2000 && IsBusy(e))
            {
                Wait(delay);
                waited += delay;
            }
        }
    }

    private static bool IsBusy(Exception e) =>
        e is UnauthorizedAccessException || (e is IOException && ((e.HResult >> 16) & 0x1FFF) == 7 && (e.HResult & 0xFFFF) is 5 or 32 or 33);

    private void WriteAtomically(string file, byte[] bytes)
    {
        var temporary = $"{file}.{Guid.NewGuid():N}.tmp";
        try
        {
            using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                stream.Write(bytes);
                stream.Flush(flushToDisk: true);
            }
            MoveWithRetry(temporary, file, overwrite: true);
        }
        catch
        {
            try { File.Delete(temporary); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
            throw;
        }
    }
}
