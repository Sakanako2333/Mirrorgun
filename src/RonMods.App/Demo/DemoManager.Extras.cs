using System.Globalization;
using System.Text.RegularExpressions;
using RonMods.Contracts;

namespace RonMods.App.Demo;

// Groups, group files and Nexus, made up like the rest. No file is written and nothing is requested.
public sealed partial class DemoManager
{
    private readonly List<ModGroup> _groups = [];
    private readonly Dictionary<Guid, UpdateInfo> _updates = [];

    private static GroupRow GroupRowOf(ModGroup group, Profile profile)
    {
        var on = group.ModIds.Count(profile.Enabled.Contains);
        var state = group.ModIds.Count == 0 ? GroupSwitch.Empty : on == 0 ? GroupSwitch.Off : on == group.ModIds.Count ? GroupSwitch.On : GroupSwitch.Partial;
        return new GroupRow(group, state, on);
    }

    private void LeaveGroups(IReadOnlyCollection<Guid> mods)
    {
        for (var i = 0; i < _groups.Count; i++)
            if (_groups[i].ModIds.Any(mods.Contains)) _groups[i] = _groups[i] with { ModIds = _groups[i].ModIds.Where(id => !mods.Contains(id)).ToList() };
    }

    private int IndexOfGroup(Guid id) => _groups.FindIndex(g => g.Id == id) is >= 0 and var index ? index : throw new ManagerException(Tr("这个分组已经不存在，没有做任何修改。"));

    public async Task<ModGroup> CreateGroupAsync(string name, IReadOnlyList<Guid> modIds)
    {
        var group = new ModGroup(Guid.NewGuid(), name, modIds.ToList());
        await RunAsync(_options.QuickDelay, default, () =>
        {
            LeaveGroups(modIds.ToHashSet());
            _groups.Add(group);
        });
        return group;
    }

    public Task RenameGroupAsync(Guid groupId, string name) => RunAsync(_options.QuickDelay, default, () =>
    {
        var index = IndexOfGroup(groupId);
        _groups[index] = _groups[index] with { Name = name };
    });

    public Task DeleteGroupAsync(Guid groupId) => RunAsync(_options.QuickDelay, default, () => _groups.RemoveAt(IndexOfGroup(groupId)));

    public Task AddToGroupAsync(Guid groupId, IReadOnlyCollection<Guid> modIds) => RunAsync(_options.QuickDelay, default, () =>
    {
        var index = IndexOfGroup(groupId);
        LeaveGroups(modIds);
        _groups[index] = _groups[index] with { ModIds = [.. _groups[index].ModIds, .. modIds] };
    });

    public Task RemoveFromGroupAsync(IReadOnlyCollection<Guid> modIds) => RunAsync(_options.QuickDelay, default, () => LeaveGroups(modIds));

    public Task SetGroupEnabledAsync(Guid groupId, bool enabled) => RunAsync(_options.QuickDelay, default, () =>
    {
        var set = Active.Enabled.ToHashSet();
        foreach (var id in _groups[IndexOfGroup(groupId)].ModIds)
            if (enabled) set.Add(id); else set.Remove(id);
        Replace(Active with { Enabled = set });
    });

    public Task ExportGroupAsync(Guid groupId, string destination, IProgress<OperationProgress>? progress, CancellationToken ct, bool withNotes) =>
        WorkAsync(Tr("正在写入分组文件"), progress, ct, () => IndexOfGroup(groupId));

    public async Task<IReadOnlyList<string>> ExportProfileAsync(Guid profileId, string destination, IProgress<OperationProgress>? progress, CancellationToken ct, bool withNotes)
    {
        await WorkAsync(Tr("正在写入分组文件"), progress, ct, () => { });
        return [];
    }

    public bool IsPack(string path) => path.EndsWith(".ronpack", StringComparison.OrdinalIgnoreCase);

    /// <summary>Whatever the file is called: one mod that is there already, one in another version, two new ones.</summary>
    public async Task<PackPreview> ReadPackAsync(string path, CancellationToken ct)
    {
        await Task.Delay(_options.WorkDuration / 6, ct);
        var known = _mods.Values.Take(2).ToList();
        var mods = known.Select((m, i) => new PackModPreview(new PackMod(m.Name, i == 0 ? m.Version : "9.0", m.Source, m.Notes, m.Files),
            i == 0 ? PackModStatus.AlreadyInLibrary : PackModStatus.OtherVersionInLibrary, m.Name)).ToList();
        foreach (var name in new[] { Tr("沙漠迷彩头盔"), Tr("短枪托套件") })
        {
            var files = new[] { DemoData.Pak($"pakchunk99-Shared{mods.Count}_P.pak", 60) };
            mods.Add(new PackModPreview(new PackMod(name, "1.0", new ModSource(null, null, null, null, null), null, files), PackModStatus.New, null));
        }
        if (_options.Ue4ss != DemoUe4ss.NoScripts)
            mods.Add(new PackModPreview(new PackMod(Tr("命中反馈"), "1.2", new ModSource(null, null, null, null, null), null, DemoData.Script("HitMarker", ("Scripts/main.lua", 14), ("enabled.txt", 0))), PackModStatus.New, null) { NeedsTrust = true });
        var contents = new PackContents(System.IO.Path.GetFileNameWithoutExtension(path), mods.Select(m => m.Mod).ToList(), null, DateTimeOffset.Now, mods.Sum(m => m.Mod.Files.Sum(f => f.Size)));
        return new PackPreview(path, contents, mods);
    }

    public async Task<PackImportResult> ImportPackAsync(PackPreview pack, string groupName, bool enable, bool trustCode, IProgress<OperationProgress>? progress, CancellationToken ct)
    {
        PackImportResult? result = null;
        await WorkAsync(Tr("正在把文件放进 Mod 库"), progress, ct, () =>
        {
            var members = new List<Guid>();
            var held = new HashSet<Guid>();
            var warnings = new List<string>();
            var added = 0;
            foreach (var item in pack.Mods)
            {
                if (item.Status == PackModStatus.AlreadyInLibrary && _mods.Values.FirstOrDefault(m => m.Name == item.Existing) is { } existing)
                {
                    if (_groups.FirstOrDefault(g => g.ModIds.Contains(existing.Id)) is { } other) warnings.Add(Trf($"“{existing.Name}”已经在分组“{other.Name}”里，留在原来的分组。"));
                    else members.Add(existing.Id);
                    if (item.NeedsTrust && !trustCode) held.Add(existing.Id);
                    continue;
                }
                var mod = new ModPackage(Guid.NewGuid(), item.Mod.Name, $"Pack{++_imports}", item.Mod.Version, item.Mod.Source, DateTimeOffset.Now, item.Mod.Files, item.Mod.Notes);
                _mods[mod.Id] = mod;
                _traits[mod.Id] = new DemoData.Entry(mod, false, false, []);
                for (var i = 0; i < _profiles.Count; i++) _profiles[i] = _profiles[i] with { Order = [.. _profiles[i].Order, mod.Id] };
                members.Add(mod.Id);
                if (item.NeedsTrust && !trustCode) held.Add(mod.Id);
                added++;
            }
            if (enable) Replace(Active with { Enabled = Active.Enabled.Concat(members.Except(held)).ToHashSet() });
            var group = new ModGroup(Guid.NewGuid(), groupName, members);
            _groups.Add(group);
            result = new PackImportResult(group, added, pack.Mods.Count - added, warnings);
        });
        return result!;
    }

    // ---- back to the original game --------------------------------------------------------------------------

    private readonly List<SetAsideEntry> _setAside = [];
    private bool _gameFilesChanged;
    private bool _foreignAside;
    private string? _unreachable;

    public Task<SpaceUse> MeasureSpaceAsync(CancellationToken ct) => Task.FromResult(new SpaceUse(State!.LibraryRoot, [.. State.Mods.Select(m => new ModSpace(m.Mod.Id, m.Mod.Name, m.Enabled, m.Mod.LibrarySize, m.Applied ? m.Mod.TotalSize : 0))])
    {
        ToolsInLibrary = 38_000_000, ToolsInGame = 38_000_000, Originals = 412_000_000, Drives = [new(@"D:\", 186_000_000_000)],
    });

    public Task<FullResetPlan> PlanFullResetAsync(CancellationToken ct) => Task.FromResult(new FullResetPlan(
        _inGame.Count,
        _foreignAside ? [] : [DemoData.ForeignPak],
        _gameFilesChanged ? DemoData.ChangedGameFiles : [],
        [Tr("游戏内置 mod.io 的 Mod 由游戏自己管理，不会改动。")]) { Entries = _foreignAside ? [] : [new(DemoData.ForeignPak, 1, 48L << 20)], KnowsOriginals = true });

    public async Task<FullResetResult> FullResetAsync(IReadOnlyList<string> shown, IProgress<OperationProgress>? progress, CancellationToken ct)
    {
        await WorkAsync(Tr("正在把 Mod 移出游戏"), progress, ct, () =>
        {
            _inGame.Clear();
            _foreignAside = true;
            _gameFilesChanged = false;
            UseVanilla();
        });
        return new FullResetResult(shown.Count, true, []);
    }

    /// <summary>Otherwise the next launch would install everything again.</summary>
    private void UseVanilla()
    {
        var vanilla = _profiles.FirstOrDefault(p => p.Name == IModManager.VanillaProfileName);
        if (vanilla is null) _profiles.Add(vanilla = new Profile(Guid.NewGuid(), IModManager.VanillaProfileName, Active.Order, new HashSet<Guid>()));
        Replace(vanilla with { Enabled = new HashSet<Guid>() });
        if (_activeProfile == vanilla.Id) return;
        _notices.Add(Trf($"已切换到方案“{IModManager.VanillaProfileName}”。原来的方案“{Active.Name}”没有变，切回去就能重新启用 Mod。"));
        _activeProfile = vanilla.Id;
    }

    public Task PutBackAsync(string setAsideId, IProgress<OperationProgress>? progress, CancellationToken ct) => WorkAsync(Tr("正在放回游戏"), progress, ct, () =>
    {
        if (_setAside.RemoveAll(e => e.Id == setAsideId) > 0) _foreignAside = false;
    });

    public Task AcceptGameFilesAsync() => RunAsync(_options.QuickDelay, default, () => _gameFilesChanged = false);

    // ---- Nexus ----------------------------------------------------------------------------------------------

    private async Task PretendRequestAsync(CancellationToken ct)
    {
        await Task.Delay(_options.QuickDelay * 6, ct);
        if (_options.Offline) throw new ManagerException(Tr("连不上 Nexus，请检查网络后再试。Mod 库和游戏都没有改动。"));
    }

    private static int ParseAddress(string address) =>
        ModAddress().Match(address) is { Success: true } match && int.TryParse(match.Groups[1].Value, NumberStyles.None, CultureInfo.InvariantCulture, out var id)
            ? id : throw new ManagerException(Tr("这不是 Ready or Not 的 Mod 页面。请打开 Mod 的页面，再复制浏览器地址栏里的地址。"));

    [GeneratedRegex("/readyornot/mods/([0-9]+)", RegexOptions.IgnoreCase)]
    private static partial Regex ModAddress();

    public async Task<NexusLookup> LookupNexusAsync(string address, CancellationToken ct)
    {
        var id = ParseAddress(address);
        await PretendRequestAsync(ct);
        var here = _mods.Values.FirstOrDefault(m => m.Source.NexusModId == id);
        var mod = new NexusMod(id, here?.Name ?? "Minimal HUD", "2.2", "Kestrel", "A clean HUD that shows only what you need: ammo, stance and team orders.", new DateTimeOffset(2026, 12, 11, 12, 0, 0, TimeSpan.Zero), true);
        return new NexusLookup(new NexusLink(id, null), mod, here, FilePage(id, null));
    }

    public async Task LinkNexusAsync(Guid modId, string? address, CancellationToken ct)
    {
        int? id = address is null ? null : ParseAddress(address);
        if (id is not null) await PretendRequestAsync(ct);
        await RunAsync(TimeSpan.Zero, ct, () =>
        {
            if (_mods.TryGetValue(modId, out var mod)) _mods[modId] = mod with { Source = mod.Source with { NexusModId = id, NexusFileId = null } };
            _updates.Remove(modId);
        });
    }

    public async Task CheckUpdatesAsync(CancellationToken ct)
    {
        await PretendRequestAsync(ct);
        await RunAsync(TimeSpan.Zero, ct, () =>
        {
            foreach (var mod in _mods.Values.Where(m => m.Source.NexusModId is not null)) _updates[mod.Id] = DemoData.Update(mod, DateTimeOffset.Now);
        });
    }

    public Uri? GetNexusPage(Guid modId) =>
        _mods.TryGetValue(modId, out var mod) && mod.Source.NexusModId is { } id ? FilePage(id, _updates.GetValueOrDefault(modId)?.Candidate?.FileId) : null;

    private static Uri FilePage(int mod, long? file) => new($"https://www.nexusmods.com/readyornot/mods/{mod}?tab=files{(file is { } id ? $"&file_id={id}" : string.Empty)}");
}

/// <summary>Pretends that the page was opened.</summary>
public sealed class DemoPageOpener : ViewModels.IPageOpener
{
    public Task<bool> OpenAsync(Uri page) => Task.FromResult(true);
    public Task<bool> OpenTextAsync(string file) => Task.FromResult(true);
}
