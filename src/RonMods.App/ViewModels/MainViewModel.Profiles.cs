using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using RonMods.Contracts;

namespace RonMods.App.ViewModels;

// Profiles ("方案") and the notices above the list.
public sealed partial class MainViewModel
{
    private const int MaxProfileNameLength = 40;

    private readonly Dictionary<Guid, ProfileItemViewModel> _profilesById = [];
    private readonly List<string> _managerNotices = [];
    private ProfileItemViewModel? _selectedProfile;
    private bool _syncingProfiles;
    /// <summary>Picked last and not answered by the manager yet.</summary>
    private (Guid Id, long Seq)? _profileOverride;
    /// <summary>Notices that are only true while the library cannot be read.</summary>
    private readonly HashSet<string> _libraryNotices = new(StringComparer.Ordinal);

    [ObservableProperty, NotifyPropertyChangedFor(nameof(ShowNoticesPanel))] private bool _hasNotices;
    [ObservableProperty] private bool _hasSeriousNotice;
    [ObservableProperty] private string _noticesText = string.Empty;
    /// <summary>Opened by the player, and by news that should not wait behind a number.</summary>
    [ObservableProperty, NotifyPropertyChangedFor(nameof(ShowNoticesPanel))] private bool _noticesExpanded;

    public bool ShowNoticesPanel => HasNotices && NoticesExpanded;

    public ObservableCollection<ProfileItemViewModel> Profiles { get; } = [];

    /// <summary>Everything worth telling that has not been dismissed. The window shows how many there are and opens them on demand.</summary>
    public ObservableCollection<NoticeViewModel> Notices { get; } = [];

    /// <summary>Bound to the profile box. Picking another profile switches to it; the box follows the manager, not the click.</summary>
    public ProfileItemViewModel? SelectedProfile
    {
        get => _selectedProfile;
        set
        {
            if (_syncingProfiles)
            {
                SetProperty(ref _selectedProfile, value);
                return;
            }
            if (value is null || ReferenceEquals(value, _selectedProfile)) return;
            if (!CanEdit || State is null)
            {
                _post(() => OnPropertyChanged());
                return;
            }
            SetProperty(ref _selectedProfile, value);
            if (value.Id == (_profileOverride?.Id ?? State.ActiveProfile.Id)) return;
            var seq = ++_seq;
            _profileOverride = (value.Id, seq);
            _ = RunLightAsync(() => _manager.SwitchProfileAsync(value.Id), Tr("没有切换成功"), () =>
            {
                if (_profileOverride?.Seq == seq) _profileOverride = null;
            });
        }
    }

    private void SyncProfiles(ManagerState state)
    {
        var target = new List<ProfileItemViewModel>(state.Profiles.Count);
        foreach (var profile in state.Profiles)
        {
            if (!_profilesById.TryGetValue(profile.Id, out var item)) _profilesById[profile.Id] = item = new ProfileItemViewModel(profile.Id, profile.Name);
            item.Name = profile.Name;
            if (!target.Contains(item)) target.Add(item);
        }
        foreach (var gone in _profilesById.Keys.Where(id => state.Profiles.All(p => p.Id != id)).ToList()) _profilesById.Remove(gone);

        _syncingProfiles = true;
        try
        {
            ListSync.Apply(Profiles, target);
            SelectedProfile = _profilesById.GetValueOrDefault(_profileOverride?.Id ?? state.ActiveProfile.Id) ?? _profilesById.GetValueOrDefault(state.ActiveProfile.Id);
        }
        finally
        {
            _syncingProfiles = false;
        }
    }

    private string? ValidateProfileName(string text, Guid? renaming)
    {
        var name = text.Trim();
        if (name.Length == 0) return Tr("方案名称不能为空。");
        if (name.Length > MaxProfileNameLength) return Trf($"方案名称太长了，最多 {MaxProfileNameLength} 个字。");
        var taken = State?.Profiles.Any(p => p.Id != renaming && string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase)) ?? false;
        return taken ? Tr("已经有同名的方案了，换一个名称。") : null;
    }

    private string FreeProfileName(string wanted)
    {
        var name = wanted;
        for (var i = 2; ValidateProfileName(name, null) is not null && i < 1000; i++) name = $"{wanted} {i}";
        return name;
    }

    private bool CanEditProfiles() => CanEdit;
    private bool CanDeleteProfile() => CanEdit && Profiles.Count > 1;

    [RelayCommand(CanExecute = nameof(CanEditProfiles))]
    private Task NewProfileAsync() => CreateProfileAsync(copyCurrent: false);

    [RelayCommand(CanExecute = nameof(CanEditProfiles))]
    private Task CopyProfileAsync() => CreateProfileAsync(copyCurrent: true);

    private Task CreateProfileAsync(bool copyCurrent) => ExclusiveAsync(async () =>
    {
        if (State is not { } state) return;
        var title = copyCurrent ? Tr("复制当前方案") : Tr("新建空白方案");
        var suggestion = FreeProfileName(copyCurrent ? Trf($"{state.ActiveProfile.Name} 副本") : Tr("新方案"));
        var name = await _shell.PromptAsync(title, Tr("方案名称"), suggestion, copyCurrent ? Tr("复制") : Tr("新建"), text => ValidateProfileName(text, null));
        if (name is null) return;
        await GuardAsync(Tr("没有建成方案"), async () =>
        {
            var profile = await _manager.CreateProfileAsync(name.Trim(), copyCurrent);
            // Whoever makes a profile wants to work in it.
            if (_manager.State?.ActiveProfile.Id != profile.Id) await _manager.SwitchProfileAsync(profile.Id);
        });
    });

    [RelayCommand(CanExecute = nameof(CanEditProfiles))]
    private Task RenameProfileAsync() => ExclusiveAsync(async () =>
    {
        if (State is not { } state) return;
        var profile = state.ActiveProfile;
        var name = await _shell.PromptAsync(Tr("重命名方案"), Tr("方案名称"), profile.Name, Tr("重命名"), text => ValidateProfileName(text, profile.Id));
        if (name is null || name.Trim() == profile.Name) return;
        await GuardAsync(Tr("没有重命名成功"), () => _manager.RenameProfileAsync(profile.Id, name.Trim()));
    });

    [RelayCommand(CanExecute = nameof(CanDeleteProfile))]
    private Task DeleteProfileAsync() => ExclusiveAsync(async () =>
    {
        if (State is not { Profiles.Count: > 1 } state) return;
        var profile = state.ActiveProfile;
        var message = Trf($"删除方案“{profile.Name}”？\n只删除这个方案记下的启用状态和顺序，Mod 文件都保留。删除后会切换到另一个方案。");
        if (!await _shell.ConfirmAsync(Tr("删除方案"), message, Tr("删除"), destructive: true)) return;
        await GuardAsync(Tr("没有删除成功"), () => _manager.DeleteProfileAsync(profile.Id));
    });

    [RelayCommand]
    private Task AdoptLibraryAsync() => ExclusiveAsync(async () =>
    {
        if (State is not { OtherLibraryFound: true } state) return;
        var message = Trf($"以后使用 {state.LibraryRoot} 里现在的 Mod 库？\n列表里原来的 Mod 如果不在这个库里，会显示找不到文件。原来那块硬盘上的文件不会动。");
        if (!await _shell.ConfirmAsync(Tr("改用这个 Mod 库"), message, Tr("改用"), destructive: false)) return;
        await GuardAsync(Tr("没有改成"), () => _manager.AdoptLibraryAsync());
    });

    // ---- notices --------------------------------------------------------------------------------------------

    private void SyncNotices(ManagerState state)
    {
        if (state.RestoreWarning is null)
        {
            // The library is back. When it goes missing again that is news, also after this was dismissed.
            foreach (var text in _libraryNotices)
            {
                _managerNotices.Remove(text);
                Undismiss($"note|{text}");
            }
            _libraryNotices.Clear();
        }
        // The manager may mention something in one state only; it stays here until the player has dismissed it.
        foreach (var text in state.Notices)
        {
            if (string.IsNullOrWhiteSpace(text)) continue;
            if (state.RestoreWarning is not null && text.Contains(state.LibraryRoot, StringComparison.Ordinal)) _libraryNotices.Add(text);
            if (!_managerNotices.Contains(text)) _managerNotices.Add(text);
        }

        LoadDismissed(state.Settings);
        _standingNotices.Clear();
        var wanted = new List<NoticeViewModel>();
        void Add(string key, string text, bool serious, NoticeAction action, IReadOnlyList<string>? files = null, IReadOnlyList<HelperTool>? downloads = null, string notes = "")
        {
            if (IsDismissed(key) || wanted.Any(n => n.Key == key)) return;
            wanted.Add(Notices.FirstOrDefault(n => n.Key == key && n.Text == text) ?? CreateNotice(key, text, serious, action, files, downloads, notes));
        }

        foreach (var finding in state.Environment.Findings.Where(f => f.Severity == IssueSeverity.Blocking && f.Kind != EnvironmentFindingKind.GameFilesModified))
            Add($"env|{finding.Kind}|{finding.Message}", finding.Message, true, NoticeAction.Environment);
        // Before the rest and whatever its severity: it is the only place where these files can be accepted.
        foreach (var finding in state.Environment.Findings.Where(f => f.Kind == EnvironmentFindingKind.GameFilesModified))
        {
            var files = finding.Paths.Select(path => BelowGame(path, state.Game?.RootPath)).ToList();
            // Files that change later are news again, also after this notice was dismissed.
            Add($"env|{finding.Kind}|{string.Join('|', files)}", finding.Message, true, NoticeAction.GameFiles, files);
        }
        ShowUpdateBanner();
        foreach (var (key, text, serious, notes) in UpdateNotices())
            Add(key, text, serious, NoticeAction.None, notes: notes);
        foreach (var (key, text, action, downloads) in ToolNotices(state))
            Add(key, text, false, action, downloads: downloads);
        if (NexusLinksWereTaken)
            Add("nexus-links", Tr("“Mod Manager Download”现在由另一个程序接收，点了不会再下载到这里。想改回来，在“设置”里重新打开；如果是 Vortex，打开以后再到它的 Settings → Downloads 里关掉“Handle Nexus Links”。"), false, NoticeAction.None);
        foreach (var text in _managerNotices)
            Add($"note|{text}", text, false, state.OtherLibraryFound && _libraryNotices.Contains(text) ? NoticeAction.OtherLibrary : NoticeAction.None);
        foreach (var finding in state.Environment.Findings.Where(f => f.Severity == IssueSeverity.Warning && f.Kind != EnvironmentFindingKind.GameFilesModified
            // The main page says it already, with what to do.
            && !(IsVortexLocked && f.Kind == EnvironmentFindingKind.VortexManaged)))
            // The message names the versions as well, but in the language of this run.
            Add(finding.Kind == EnvironmentFindingKind.GameUpdated ? $"env|{finding.Kind}|{state.Settings.LastDeployedBuildId}|{state.Game?.BuildId}" : $"env|{finding.Kind}|{finding.Message}",
                finding.Message, false, NoticeAction.Environment);
        // Gone as soon as the order is another one. The same patch below another mod is news.
        foreach (var row in state.Mods.Where(r => r.CoveredByPatched.Count > 0))
            Add($"patch-below|{row.Mod.Id}|{string.Join('|', row.CoveredByPatched)}", CoveredPatch(row), false, NoticeAction.None);
        // A changed pak that only a new import repairs is told at the mod (ModRow.Blocked).
        var lost = state.Preview.Drifted.Where(d => d is { FixedByApply: false, Kind: not DriftKind.Changed }).Select(d => d.Target.RelativePath.Replace('/', '\\')).ToList();
        if (lost.Count > 0)
        {
            Add($"backup|{string.Join('|', lost)}", Trf($"有 {Texts.Count(lost.Count)} 个游戏原文件的备份不见了，移除 Mod 时放不回去。需要原文件时，在 Steam 里右键游戏，选“属性 → 已安装文件 → 验证游戏文件的完整性”。"),
                false, NoticeAction.LostBackup, lost);
        }
        var drifted = state.Preview.Drifted.Where(d => d.FixedByApply).Select(d => $"{d.Kind} {d.Target.RelativePath}").Order(StringComparer.Ordinal).ToList();
        if (drifted.Count > 0)
            Add($"drift|{string.Join('|', drifted)}", Trf($"有 {Texts.Count(drifted.Count)} 个已经装进游戏的文件被改动或删除了，可能是 Steam 更新或验证了游戏。{(state.Preview.HasChanges ? Tr("应用后会重新写入。") : Tr("应用后会更新记录。"))}"), false, NoticeAction.Preview);
        if (state.Conflicts.Unreadable.Count > 0)
            Add($"unreadable|{string.Join('|', state.Conflicts.Unreadable.Select(p => p.FilePath).Order(StringComparer.Ordinal))}", Trf($"有 {Texts.Count(state.Conflicts.Unreadable.Count)} 个 pak 读不出内容，它们和别的 Mod 有没有冲突查不出来。"), false, NoticeAction.None, [.. UnreadPak.In(state).Select(p => p.Line)]);

        ForgetSettledNotices(state);
        var news = wanted.Any(n => n.Urgent && Notices.All(old => old.Key != n.Key));
        ListSync.Apply(Notices, wanted);
        HasNotices = Notices.Count > 0;
        HasSeriousNotice = Notices.Any(n => n.Serious);
        NoticesText = Trf($"{Texts.Count(Notices.Count)} 条提示");
        if (news) NoticesExpanded = true;
        else if (!HasNotices) NoticesExpanded = false;
    }

    private void DismissNotice(NoticeViewModel notice)
    {
        Dismiss(notice);
        _managerNotices.Remove(notice.Text);
        if (State is { } state) SyncNotices(state);
        _ = SaveDismissedAsync();
    }

    partial void OnNoticesExpandedChanged(bool value)
    {
        if (value) return;
        foreach (var notice in Notices) notice.ShowFiles = false;
    }

    [RelayCommand]
    private void CollapseNotices() => NoticesExpanded = false;

    [RelayCommand]
    private void DismissAllNotices()
    {
        foreach (var notice in Notices) Dismiss(notice);
        _managerNotices.Clear();
        if (State is { } state) SyncNotices(state);
        _ = SaveDismissedAsync();
    }

    private NoticeViewModel CreateNotice(string key, string text, bool serious, NoticeAction action, IReadOnlyList<string>? files, IReadOnlyList<HelperTool>? downloads, string notes)
    {
        // Mods that do not work until something is downloaded are worth interrupting for, too.
        var notice = new NoticeViewModel(key, text, serious, DismissNotice, files) { Notes = notes, Urgent = serious || action == NoticeAction.Download || key.StartsWith("patch-below|", StringComparison.Ordinal) };
        var showFiles = new NoticeLink(Tr("查看文件"), Tr("看看是哪些文件"), new RelayCommand(() => notice.ShowFiles = !notice.ShowFiles));
        notice.Links = action switch
        {
            NoticeAction.LostBackup => [showFiles],
            NoticeAction.Environment => [new NoticeLink(Tr("查看"), Tr("看看在游戏目录里发现了什么"), OpenEnvironmentCommand)],
            NoticeAction.Preview => [new NoticeLink(Tr("查看"), Tr("看看应用时会改动哪些文件"), ReviewPendingCommand)],
            NoticeAction.Download => [.. (downloads ?? []).Select(DownloadLink)],
            NoticeAction.TakeOver => [new NoticeLink(Tr("由管理器接管…"), Tr("把游戏里现在的 UE4SS 移到一边，换成 Mod 库里的那份"), TakeOverUe4ssCommand)],
            NoticeAction.OtherLibrary => [new NoticeLink(Tr("改用这个库…"), Tr("以后就用现在这个文件夹里的 Mod 库"), AdoptLibraryCommand)],
            NoticeAction.Blocked => [new NoticeLink(Tr("查看"), Tr("在列表里只看还没有装进游戏的 Mod"), ShowBlockedCommand)],
            NoticeAction.GameFiles =>
            [
                showFiles,
                new NoticeLink(Tr("还原成原版…"), Tr("把游戏恢复成 Steam 刚装好的样子，先看说明再决定"), FullResetCommand),
                new NoticeLink(Tr("没问题"), Tr("是你自己改的，或者已经在 Steam 里验证过，就点这里，以后不再提示"), AcceptGameFilesCommand),
            ],
            _ => [],
        };
        return notice;
    }

    /// <summary>The path as it is below the game folder; the folder itself is long and always the same.</summary>
    private static string BelowGame(string path, string? root)
    {
        var plain = path.Replace('/', '\\');
        var start = (root ?? string.Empty).Replace('/', '\\').TrimEnd('\\') + "\\";
        return start.Length > 1 && plain.StartsWith(start, StringComparison.OrdinalIgnoreCase) ? plain[start.Length..] : plain;
    }
}
