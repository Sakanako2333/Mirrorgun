using Avalonia.Collections;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using RonMods.Contracts;
using RonMods.Dialogs.Shell;

namespace RonMods.Dialogs.Apply;

/// <summary>What applying will do to the game folder. Has no reference to any window.</summary>
public sealed partial class ApplyPreviewViewModel : ObservableObject
{
    /// <summary>Replaced game files are the part worth reading, so a short list of them starts open.</summary>
    private const int OpenBackupsUpTo = 6;

    private const string Ue4ss = "UE4SS";
    private const string Ronbank = "ronbank";
    private const string ReShade = "ReShade";
    private static string UnknownMod => Tr("不属于现有 Mod 的文件");

    public ApplyPreviewViewModel(DeploymentPreview preview)
    {
        CanApply = preview.NeedsApply;
        AddDrift(preview.Drifted);
        if (preview.Unrecorded > 0)
        {
            Rows.Add(new NoticeRow(new NoticeViewModel(Tone.Info, Tr("说明："),
                Trf($"有 {Format.Files(preview.Unrecorded)}已经在游戏里，内容也对，只是缺少记录。应用时只补上记录，不会改动它们；有了记录，以后才能移除。"), [])));
        }

        AddPlayerFiles(preview.PlayerFiles);

        var preset = preview.NextPreset is { } next ? Path.GetFileNameWithoutExtension(next) : null;
        if (preset is not null)
            Rows.Add(new NoticeRow(new NoticeViewModel(Tone.Info, Tr("说明："), Trf($"默认的画面预设会换成“{preset}”。进游戏按 Home 键，随时可以换成别的。"), [])));

        var backups = preview.Steps.Where(s => s.BacksUpOriginal).ToList();
        var (rest, moved, rewritten) = FindMoves(preview.Steps.Where(s => !s.BacksUpOriginal).ToList());
        var parts = new List<string>();

        // Beside the game's exe there is nothing of the game that a mod may replace, so what lies there was put in by hand.
        var byHand = backups.Where(s => s.Target.Root == TargetRoot.Game && s.Target.RelativePath.StartsWith(GameFolders.Binaries + "/", StringComparison.OrdinalIgnoreCase)).ToList();
        var folders = byHand.Select(s => Ue4ssPaths.ModFolder(s.Target)).OfType<string>().Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        backups = [.. backups.Except(byHand)];
        AddSection(byHand, Tr("替换游戏里已有的文件"), Tr("这些文件不是管理器放的，可能是你手动放的。它们会先移到 Mod 库的备份文件夹，停用 Mod 后换回来。只换同名的，其他文件留在原处。"),
            n => Trf($"替换 {n} 个已有的文件（先备份）"), parts, open: byHand.Count <= OpenBackupsUpTo);
        if (folders.Count > 0)
            Rows.Add(new NoticeRow(new NoticeViewModel(Tone.Warning, Tr("注意："), Trf($"脚本文件夹 {string.Join(Tr("、"), folders.Take(4))} 里原来就有脚本。你自己放的其他文件会留在里面，和 Mod 的混在一起可能运行不起来。出问题的话，停用这个 Mod 就会换回原来的。"), [])));
        AddSection(backups, Tr("替换游戏原文件"), Tr("游戏原文件会先移到 Mod 库的备份文件夹，停用 Mod 或还原游戏时再放回。"),
            n => Trf($"替换 {n} 个游戏原文件（先备份）"), parts, open: backups.Count <= OpenBackupsUpTo);
        AddSection(rest.Where(s => s.Action == DeployAction.Add).ToList(), Tr("新增"), null, n => Trf($"新增 {n} 个"), parts);
        AddSection([.. rest.Where(s => s.Action is DeployAction.Update or DeployAction.Replace), .. rewritten], Tr("更新"),
            Tr("这些文件之前就由 Mod 放进了游戏，会重新放一遍。Mod 有了新内容，或者改过“装进游戏的 Mod 文件怎么放”，就会这样。"), n => Trf($"更新 {n} 个"), parts);
        AddSection(moved, Tr("调整顺序"), Tr("文件的内容不变，只是换到新的顺序编号下面。"), n => Trf($"调整 {n} 个的顺序"), parts);
        AddSection(rest.Where(s => s.Action == DeployAction.Remove).ToList(), Tr("移除"), Tr("只从游戏里移除，不影响 Mod 库。"), n => Trf($"移除 {n} 个"), parts);
        AddSection(rest.Where(s => s.Action == DeployAction.RestoreOriginal).ToList(), Tr("放回游戏原文件"),
            Tr("移除 Mod 的文件，并把备份的游戏原文件放回原位。"), n => Trf($"放回 {n} 个游戏原文件"), parts);

        // A moved file is one file, although it takes two steps.
        var count = byHand.Count + backups.Count + rest.Count + moved.Count + rewritten.Count;
        Summary = preview.HasChanges
            ? Trf($"将改动 {Format.Files(count)}：{string.Join(Tr("，"), parts)}。")
            : preset is not null && preview.Unrecorded == 0 && !preview.Drifted.Any(d => d.FixedByApply) ? Tr("不会复制或移除任何 Mod 文件，只改 ReShade 的设置。")
            : preview.NeedsApply ? Tr("不会复制或移除任何文件，只更新本工具的记录，让它和游戏里现在的样子一致。")
            : Tr("游戏里的文件已经和当前设置一致，没有需要应用的改动。");
    }

    /// <summary>Also true when only the records are out of date, or only the preset is another one.</summary>
    public bool CanApply { get; }
    public string Summary { get; }
    public string CancelText => CanApply ? Tr("取消") : Tr("关闭");
    public AvaloniaList<PreviewRow> Rows { get; } = [];
    public bool HasRows => Rows.Count > 0;

    public event Action<bool>? CloseRequested;

    [RelayCommand(CanExecute = nameof(CanApply))]
    private void Apply() => CloseRequested?.Invoke(true);

    [RelayCommand]
    private void Cancel() => CloseRequested?.Invoke(false);

    /// <summary>Shows or hides the files behind a row. Returns false when the row has no details.</summary>
    public bool Toggle(PreviewRow row)
    {
        switch (row)
        {
            case GroupRow group:
                SetExpanded(group, !group.IsExpanded);
                return true;
            case NoticeRow { Notice.HasPaths: true } notice:
                notice.Notice.IsExpanded = !notice.Notice.IsExpanded;
                return true;
            default:
                return false;
        }
    }

    public void SetExpanded(GroupRow group, bool expanded)
    {
        if (group.IsExpanded == expanded) return;
        var index = Rows.IndexOf(group);
        if (index < 0) return;
        group.IsExpanded = expanded;
        if (expanded) Rows.InsertRange(index + 1, group.Files);
        else Rows.RemoveRange(index + 1, group.Files.Count);
    }

    /// <summary>
    /// A new place in the load order arrives as "remove" and "add" of the same pak, because its numbered folder
    /// changes. To the player that is one thing that moved, or was updated when its content changed as well.
    /// </summary>
    private static (List<DeployStep> Others, List<DeployStep> Moved, List<DeployStep> Rewritten) FindMoves(List<DeployStep> steps)
    {
        var removed = steps
            .Where(s => s.Action == DeployAction.Remove && MoveKey(s) is not null)
            .GroupBy(s => MoveKey(s)!.Value)
            .ToDictionary(g => g.Key, g => new Queue<DeployStep>(g));
        var paired = new HashSet<DeployStep>(ReferenceEqualityComparer.Instance);
        List<DeployStep> moved = [], rewritten = [];
        foreach (var step in steps.Where(s => s.Action == DeployAction.Add))
        {
            if (MoveKey(step) is not { } key || !removed.TryGetValue(key, out var candidates) || !candidates.TryDequeue(out var old)) continue;
            paired.Add(old);
            paired.Add(step);
            (old.Size == step.Size ? moved : rewritten).Add(step);
        }
        return (steps.Where(s => !paired.Contains(s)).ToList(), moved, rewritten);
    }

    /// <summary>Owner and path below the numbered folder; null for files that have no numbered folder.</summary>
    private static (Guid Mod, string Path)? MoveKey(DeployStep step)
    {
        const string managed = GameFolders.ManagedPaks + "/";
        var path = step.Target.RelativePath;
        if (step.ModId is not { } mod || step.Target.Root != TargetRoot.Game || !path.StartsWith(managed, StringComparison.OrdinalIgnoreCase)) return null;
        var slash = path.IndexOf('/', managed.Length);
        return slash < 0 ? null : (mod, path[(slash + 1)..].ToUpperInvariant());
    }

    private void AddSection(List<DeployStep> steps, string title, string? explanation, Func<string, string> summary, List<string> summaryParts, bool open = false)
    {
        if (steps.Count == 0) return;
        summaryParts.Add(summary(Format.Count(steps.Count)));
        Rows.Add(new SectionRow(Trf($"{title}（{Format.Files(steps.Count)}）"), explanation));
        var groups = steps
            .GroupBy(OwnerName)
            .OrderBy(g => g.Key is null)
            .ThenBy(g => g.Key, StringComparer.CurrentCultureIgnoreCase);
        foreach (var steps1 in groups)
        {
            var files = steps1
                .Select(s => new FileRow(Format.TargetPath(s.Target), Format.Size(s.Size)))
                .OrderBy(f => f.Path, StringComparer.OrdinalIgnoreCase)
                .ToList();
            var group = new GroupRow(steps1.Key ?? UnknownMod, files, steps1.Sum(s => s.Size));
            Rows.Add(group);
            if (open) SetExpanded(group, true);
        }
    }

    private static string? OwnerName(DeployStep step) =>
        step.ModId == IModStore.LoaderId ? Ue4ss
        : step.ModId == IModStore.BankLoaderId ? Ronbank
        : step.ModId == IModStore.ReShadeId ? ReShade
        : !string.IsNullOrWhiteSpace(step.ModName) ? step.ModName
        : step.ModId is null && Ue4ssPaths.Fits(FileKind.Ue4ssCore, step.Target) ? Ue4ss
        : step.ModId is null && (RonbankPaths.Fits(step.Target) || Is(step.Target, RonbankPaths.Log)) ? Ronbank
        : step.ModId is null && (ReShadePaths.Fits(step.Target) || Is(step.Target, ReShadePaths.Log)) ? ReShade : null;

    private static bool Is(InstallTarget target, string path) => target.Root == TargetRoot.Game && target.RelativePath.Equals(path, StringComparison.OrdinalIgnoreCase);

    /// <summary>What happens to files the player changed. Changed code that gives way to a new version is said apart: there is something to do about it.</summary>
    private void AddPlayerFiles(IReadOnlyList<PlayerFileStep> files)
    {
        var outdated = files.Where(f => f.Action == PlayerFileAction.Outdated).ToList();
        if (outdated.Count > 0)
        {
            Rows.Add(new NoticeRow(new NoticeViewModel(Tone.Warning, Tr("注意："),
                Trf($"你改过的 {Format.Files(outdated.Count)}会换成新版。改过的那份不会丢，会单独保管；需要的话，应用后照着它重新改一遍。"), Paths(outdated, false))));
        }
        var deleted = files.Where(f => f.Action == PlayerFileAction.Delete).ToList();
        if (deleted.Count > 0)
            Rows.Add(new NoticeRow(new NoticeViewModel(Tone.Warning, Tr("注意："), Trf($"Mod 更新后会换成作者新版的设置，你改过的 {Format.Files(deleted.Count)}会删掉，不能恢复。"), Paths(deleted, false))));
        var kept = files.Where(f => f.Action is not (PlayerFileAction.Outdated or PlayerFileAction.Delete)).ToList();
        if (kept.Count > 0)
        {
            Rows.Add(new NoticeRow(new NoticeViewModel(Tone.Info, Tr("说明："),
                Trf($"会保留你改过的 {Format.Files(kept.Count)}，包括 Mod 自己生成的。"), Paths(kept, true))));
        }

        static List<string> Paths(IEnumerable<PlayerFileStep> steps, bool withAction) => steps
            .Select(f => $"{Format.KeptFolder(f.Folder)}/{f.Path}".Replace('/', '\\') + (withAction ? f.Action switch
            {
                PlayerFileAction.Store => Tr("（随 Mod 移出，单独保管）"),
                PlayerFileAction.PutBack => Tr("（放回游戏）"),
                _ => Tr("（留在原处）"),
            } : string.Empty))
            .Order(StringComparer.OrdinalIgnoreCase).ToList();
    }

    private void AddDrift(IReadOnlyList<DriftedFile> drifted)
    {
        // The unrecoverable case first.
        foreach (var kind in new[] { DriftKind.BackupMissing, DriftKind.Changed, DriftKind.Missing })
        {
            var files = drifted.Where(d => d.Kind == kind).ToList();
            if (files.Count == 0) continue;
            var paths = files
                .Select(f => Format.TargetPath(f.Target) + (string.IsNullOrWhiteSpace(f.ModName) ? string.Empty : Trf($"（{f.ModName}）")))
                .Order(StringComparer.OrdinalIgnoreCase)
                .ToList();
            Rows.Add(new NoticeRow(new NoticeViewModel(kind == DriftKind.BackupMissing ? Tone.Danger : Tone.Warning, Tr("注意："), Explain(kind, files.Count), paths)));
        }
    }

    private static string Explain(DriftKind kind, int count)
    {
        var these = count == 1 ? Tr("这个文件") : Trf($"这 {Format.Count(count)} 个文件");
        return kind switch
        {
            DriftKind.Changed => Trf($"{these}被 Steam 更新过，或被别的程序改过，已经不是当初由 Mod 放进去的内容。应用时如果要替换，会先备份现在的文件。"),
            DriftKind.Missing => Trf($"{these}原来由 Mod 放进游戏，现在不见了，可能是被手动删除或被 Steam 清理。如果 Mod 还启用着，应用时会重新放回去。"),
            _ => Trf($"{these}的原版备份不见了，还原时没法放回。需要原版的话，可以在 Steam 里右键游戏，选“属性 → 已安装文件 → 验证游戏文件的完整性”。"),
        };
    }
}
