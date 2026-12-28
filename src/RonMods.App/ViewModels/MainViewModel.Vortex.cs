using System.IO.Compression;
using CommunityToolkit.Mvvm.ComponentModel;

using RonMods.Contracts;

namespace RonMods.App.ViewModels;

public sealed partial class MainViewModel
{
    internal Action? LaunchViaSteam { get; init; }
    internal VortexClient? Vortex { get; init; }
    private VortexSnapshot? _snapshot;
    private bool _polling;
    internal bool WaitingForVortex { get; private set; }
    private int _generation;
    private readonly Dictionary<Guid, VortexMod> _external = [];

    [ObservableProperty] private bool _vortexDisconnected;
    [ObservableProperty] private bool _usingVortex;
    [ObservableProperty] private bool _showDisconnected;
    [ObservableProperty] private string _vortexProfile = "Vortex";
    [ObservableProperty] private string _vortexHint = "";
    private readonly Dictionary<Guid, UpdateInfo> _externalUpdates = [];
    private bool CanChangeVortex => UsingVortex && HasGame && !_exclusive && _snapshot != null && State?.CanDelegateDeployment == true;

    private void ConfigureVortex(ManagerState state)
    {
        var enabled = state.Settings.VortexCompatibility && Vortex != null && state.Game != null;
        if (enabled == UsingVortex) return;
        _generation++;
        UsingVortex = enabled;
        _snapshot = null;
        _external.Clear();
        _externalUpdates.Clear();
        _catalog = null;
        _files.Clear();
        _report = null;
        VortexHint = "";
        ShowAll();
        if (enabled)
        {
            Filters.Add(new(ModFilter.Disabled, Tr("已停用")));
        }
        else if (Filters.FirstOrDefault(f => f.Filter == ModFilter.Disabled) is { } disabled)
            Filters.Remove(disabled);
    }

    internal async Task PollVortexAsync()
    {
        if (!UsingVortex || _disposed || _exclusive || _polling || _lightCount != 0) return;
        _polling = true;
        try { await ReadVortexAsync(); }
        finally { _polling = false; }
    }

    private async Task ReadVortexAsync()
    {
        if (!UsingVortex) return;
        var revision = ++_generation;
        VortexSnapshot? next = null;
        string? error = null;
        try { next = await Vortex!.ListAsync(); }
        catch (Exception ex) { error = ex.Message; }
        if (_disposed || revision != _generation) return;
        if (next == null && _snapshot == null && error == VortexHint) return;
        if (!_exclusive && _snapshot != null && next != null && next.Staging == _snapshot.Staging && next.Protocol == _snapshot.Protocol && next.Profile == _snapshot.Profile &&
            next.Name == _snapshot.Name && next.Mods.SequenceEqual(_snapshot.Mods)) return;
        // Metadata and profile changes do not require rereading every pak index. F5 forces a full scan.
        var sameFiles = !_exclusive && _snapshot != null && next != null && next.Staging == _snapshot.Staging
            && next.Mods.Length == _snapshot.Mods.Length && next.Mods.All(m =>
                _snapshot.Mods.Any(b => b.Id == m.Id && b.Folder == m.Folder && b.Size == m.Size && b.Version == m.Version));
        var files = sameFiles ? _files : next == null ? [] : await Task.Run(() => VortexFiles.Scan(next));
        if (_disposed || revision != _generation) return;
        _files = files;
        _snapshot = next;
        VortexHint = error ?? "";
        SyncFromManager();
    }

    // Match individual files only. Different downloads on one Nexus page may be independent mods.
    private static bool SameFile(ModPackage local, ModSource source, string externalId)
    {
        if (externalId.EndsWith(" [mg-" + local.Id.ToString("N") + "]", StringComparison.OrdinalIgnoreCase)) return true;
        if (source.NexusModId == null || local.Source.NexusModId != source.NexusModId) return false;
        if (source.NexusFileId != null && local.Source.NexusFileId != null)
            return source.NexusFileId == local.Source.NexusFileId;
        return local.Source.OriginalFileName is { } file &&
            string.Equals(Path.GetFileNameWithoutExtension(file), externalId, StringComparison.OrdinalIgnoreCase);
    }

    [ObservableProperty] private bool _canManage;
    private ManagerState? _sharedState;
    private VortexCatalog? _catalog;
    private Dictionary<string, VortexFiles> _files = [];
    private ConflictReport? _report;
    private VortexSnapshot? _reported;
    private Guid[] _reportedIds = [];
    private readonly SemaphoreSlim _edits = new(1, 1);

    private async Task EditVortexAsync(Guid id, string op, object? value = null)
    {
        var profile = _snapshot?.Profile;
        await _edits.WaitAsync();
        try
        {
            if (_snapshot is not { Protocol: >= 3 } current || current.Profile != profile ||
                State?.CanDelegateDeployment != true || !_external.TryGetValue(id, out var mod))
                throw new ManagerException(Tr("无法确定安装结果，请在 Vortex 中检查。"));
            ++_generation;
            _snapshot = await Vortex!.EditAsync(current.Profile, op, mod.Id, value);
        }
        finally { _edits.Release(); }
    }

    private ManagerState ProjectVortex(ManagerState state)
    {
        _catalog ??= new(Vortex!.CatalogPath, state);
        VortexProfile = _snapshot?.Name ?? Tr("未连接到 Vortex");
        _external.Clear();
        List<ModRow> rows = [];
        var remaining = state.Mods.OrderBy(r => r.Order).Select(r => r.Mod).ToList();
        void Add(ModPackage package, VortexMod? mod)
        {
            var id = package.Id;
            if (_rowsById.TryGetValue(id, out var vm) && vm.Row.Mod.Source != package.Source) _externalUpdates.Remove(id);
            if (mod != null) _external[id] = mod;
            rows.Add(new(package with { Tags = _catalog.Tags(package) }, mod?.Enabled == true, rows.Count, false, [], []));
        }
        foreach (var mod in _snapshot?.Mods ?? [])
        {
            var source = mod.Source();
            var match = remaining.FirstOrDefault(m => SameFile(m, source, mod.Id));
            if (match != null) remaining.Remove(match);
            var id = match?.Id ?? new Guid(System.Security.Cryptography.SHA256.HashData(
                System.Text.Encoding.UTF8.GetBytes("vortex:readyornot:" + mod.Id)).AsSpan(0, 16));
            var files = _files.GetValueOrDefault(mod.Id)?.Files ?? match?.Files ?? [];
            Add(new ModPackage(id, mod.Name, "", mod.Version ?? source.NexusVersion ?? match?.Version,
                !mod.Unlinked && source.NexusModId == null && match != null ? match.Source : source,
                default, files, mod.Notes), mod);
        }
        foreach (var local in remaining) Add(local, null);
        if (_report == null || _reported != _snapshot || !_reportedIds.SequenceEqual(rows.Select(r => r.Mod.Id)))
        {
            _report = VortexFiles.Conflicts(rows, _external, _files);
            _reported = _snapshot;
            _reportedIds = rows.Select(r => r.Mod.Id).ToArray();
        }
        foreach (var conflict in _report.Conflicts)
        {
            if (conflict.Participants.Count < 2 || conflict.Participants[^1].ModId is not { } winner) continue;
            var losers = conflict.Participants.SkipLast(1).Select(p => p.ModId).ToHashSet();
            var name = conflict.Participants[^1].DisplayName;
            for (var i = 0; i < rows.Count; i++)
            {
                var row = rows[i];
                if (row.Mod.Id == winner)
                    rows[i] = row with { Overrides = row.Overrides.Concat(conflict.Participants.SkipLast(1).Select(p => p.DisplayName)).Distinct().ToArray() };
                else if (losers.Contains(row.Mod.Id))
                    rows[i] = row with { OverriddenBy = row.OverriddenBy.Append(name).Distinct().ToArray() };
            }
        }
        if (_snapshot != null)
        {
            VortexHint = !state.CanDelegateDeployment ? Tr("只读。请先在 Mirrorgun 中移除已部署的 mod，再用 Vortex 管理。")
                : _snapshot.Protocol < 3 ? Tr("请更新 Mirrorgun 扩展至 0.3.0 并重启 Vortex，以启用编辑和排序。")
                : Tr("由 Vortex 部署。仅支持调整可排序模组的顺序，冲突为暂存文件分析结果。");
            if (_snapshot.Protocol >= 3 && (_report.Unreadable.Count > 0 || _files.Count < _snapshot.Mods.Length))
                VortexHint += Tr("部分文件无法读取，冲突检测可能不完整。");
            if (_catalog.Damaged) VortexHint += Tr("无法读取兼容模式的分组和标签，已保留原文件。");
        }
        return state with { Mods = rows, Groups = _catalog.Groups.Select(g => new GroupRow(g, GroupSwitch.Off, 0)).ToList(),
            Conflicts = _report, Updates = _externalUpdates, Preview = new([], []) };
    }

    private Task ChangeVortexEnabledAsync(List<Guid> ids, bool enabled) => ExclusiveAsync(() =>
        VortexOperationAsync(async profile =>
        {
            foreach (var id in ids)
            {
                if (!_external.TryGetValue(id, out var mod))
                {
                    if (!enabled) continue;
                    var local = _rowsById[id].Row.Mod;
                    var plan = await ReadInBackgroundAsync(() => _manager.PlanModExport(id), CancellationToken.None);
                    if (await _shell.ShowModExportAsync(local, plan) is not { } decision) return;
                    using var temp = new TemporaryFolder();
                    var stem = Path.GetFileNameWithoutExtension(plan.FileName);
                    var file = Path.Combine(temp.Path, $"{stem} [mg-{id:N}].zip");
                    await _manager.ExportModAsync(id, decision.Language, file, null, CancellationToken.None);
                    _snapshot = await Vortex!.InstallAsync(profile, file);
                    mod = _snapshot.Mods.FirstOrDefault(m => m.Id == _snapshot.Installed || m.Id == Path.GetFileNameWithoutExtension(file))
                        ?? throw new IOException(Tr("无法确定安装结果，请在 Vortex 中检查。"));
                }
                if (mod.Enabled != enabled) _snapshot = await Vortex!.ToggleAsync(profile, mod);
            }
        }));

    private async Task VortexOperationAsync(Func<string, Task> work)
    {
        if (State?.CanDelegateDeployment != true || _snapshot == null) return;
        _generation++;
        var profile = _snapshot.Profile;
        ResultText = Tr("等待 Vortex，请查看它的窗口…");
        WaitingForVortex = true;
        try
        {
            var before = _snapshot;
            await work(profile);
            if (_snapshot != null && (_snapshot.Installed != null || _snapshot.Mods.Any(m => !before.Mods.Any(b => b.Id == m.Id && b.Folder == m.Folder))))
                _files = await Task.Run(() => VortexFiles.Scan(_snapshot));
            ResultText = "";
        }
        catch (Exception ex)
        {
            ResultText = ex.Message;
            await _shell.ShowErrorAsync("Vortex", ex.Message);
            await ReadVortexAsync();
        }
        finally { WaitingForVortex = false; SyncFromManager(); }
    }

    private Task ImportVortexAsync(IReadOnlyList<string> files) => VortexOperationAsync(async profile =>
    {
        foreach (var file in files)
        {
            if (!File.Exists(file) || Path.GetExtension(file).ToLowerInvariant() is not (".zip" or ".7z" or ".rar" or ".pak"))
                throw new IOException(Tr("Vortex 只接受本地 zip、7z、rar 或 pak 文件。"));
            ResultText = Trf($"正在交给 Vortex 安装：{Path.GetFileName(file)}");
            if (!Path.GetExtension(file).Equals(".pak", StringComparison.OrdinalIgnoreCase))
            {
                _snapshot = await Vortex!.InstallAsync(profile, file);
                continue;
            }
            using var temp = new TemporaryFolder();
            var archive = Path.Combine(temp.Path, Path.GetFileNameWithoutExtension(file) + ".zip");
            await Task.Run(() =>
            {
                using var zip = ZipFile.Open(archive, ZipArchiveMode.Create);
                zip.CreateEntryFromFile(file, Path.GetFileName(file), CompressionLevel.NoCompression);
            });
            _snapshot = await Vortex!.InstallAsync(profile, archive);
        }
    });
    private sealed class TemporaryFolder : IDisposable
    {
        public string Path { get; } = Directory.CreateTempSubdirectory("Mirrorgun-").FullName;
        public void Dispose()
        {
            try { Directory.Delete(Path, true); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
    }
}
