using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using RonMods.Contracts;
using RonMods.Ui;

namespace RonMods.App.Demo;

/// <summary>Plain stand-ins for the real dialogs, enough to walk through every flow of the main window with --demo.</summary>
public sealed class DemoDialogs : IDialogs
{
    public async Task<ImportDecision?> ShowImportAsync(Window owner, IImportSession session)
    {
        var analysis = session.Analysis;
        var text = Trf($"{analysis.SuggestedName}\n共 {analysis.Files.Count} 个文件，{ViewModels.Texts.Size(analysis.Files.Sum(f => f.Size))}。");
        var existing = session.Relation == ExistingRelation.SameMod ? session.ExistingMod : null;
        if (existing is not null) text += Trf($"\nMod 库里已经有“{existing.Name}”，会用新的文件替换它。");
        if (analysis.IsLoaderOnly)
            text = Trf($"UE4SS {analysis.Loader?.Version}\n运行脚本 Mod 的工具，会存进 Mod 库。") + (session.CurrentLoader is { } old ? Trf($"\n现在的版本是 {old.Version}，会换成这个。") : string.Empty);
        var unknown = (analysis.IsBankLoaderOnly && session.Ronbank is not { IsKnown: true }) || (analysis.IsReShadeOnly && session.ReShade is not { IsKnown: true });
        if (analysis.IsBankLoaderOnly)
            text = Tr("ronbank 让游戏加载 Mod 新增的声音，会存进 Mod 库。");
        if (analysis.IsReShadeOnly)
            text = Tr("ReShade 用来改变游戏画面，会存进 Mod 库。");
        if (unknown)
            text += Tr("\n没有核对过这个版本，它会在游戏里运行代码。点“导入”表示你信任它。");
        return await AskAsync(owner, analysis.IsLoaderOnly ? Tr("导入 UE4SS") : analysis.IsBankLoaderOnly ? Tr("导入 ronbank") : analysis.IsReShadeOnly ? Tr("导入 ReShade") : Tr("导入 Mod"), text, Tr("导入"), unknown)
            ? new ImportDecision(ImportChoices.Defaults(analysis) with { TrustBankLoader = unknown && analysis.IsBankLoaderOnly, TrustReShade = unknown && analysis.IsReShadeOnly }, existing?.Id)
            : null;
    }

    public async Task<PackDecision?> ShowPackImportAsync(Window owner, PackPreview pack, string groupName, bool enable, Func<string, string?> validateName)
    {
        var mods = string.Join(Tr("、"), pack.Mods.Select(m => m.Mod.Name));
        var name = await PromptAsync(owner, Tr("导入分组"), Trf($"里面有：{mods}\n分组名称"), groupName, Tr("导入分组"), validateName);
        return name is null ? null : new PackDecision(name.Trim(), enable);
    }

    public async Task<NexusDecision?> ShowNexusModAsync(Window owner, NexusLookup lookup, IReadOnlyList<ModPackage> linkable) =>
        await AskAsync(owner, Tr("Nexus 上的 Mod"), Trf($"{lookup.Mod.Name}\n{lookup.Mod.Summary}\n下载好后，把压缩包拖进本管理器的窗口。"), Tr("打开下载页"), false)
            ? new NexusDecision(NexusAction.OpenPage, null)
            : null;

    public Task<bool> ShowApplyPreviewAsync(Window owner, DeploymentPreview preview)
    {
        const int max = 12;
        var steps = preview.Steps.OrderByDescending(s => s.BacksUpOriginal).ToList();
        var lines = steps.Take(max).Select(s => Trf($"{Verb(s)}：{ViewModels.Texts.FileName(s.Target.RelativePath)}（{s.ModName}）")).ToList();
        if (steps.Count > max) lines.Add(Trf($"……共 {steps.Count} 个文件"));
        return AskAsync(owner, Tr("应用改动"), string.Join('\n', lines), Tr("应用"), false);

        static string Verb(DeployStep step) => step.BacksUpOriginal ? Tr("先备份原文件，再替换") : step.Action switch
        {
            DeployAction.Remove => Tr("移除"),
            DeployAction.RestoreOriginal => Tr("还原原文件"),
            DeployAction.Update => Tr("更新"),
            _ => Tr("新增"),
        };
    }

    public Task ShowSettingsAsync(Window owner, IModManager manager, Func<Uri, Task<bool>>? openPage = null, INexusLinks? links = null, IProgramLogs? logs = null) =>
        AskAsync(owner, Tr("设置"), Trf($"游戏目录：{manager.State?.Game?.RootPath ?? Tr("没有找到")}\nMod 库：{manager.State?.LibraryRoot}\n演示模式里不能修改设置。"), Tr("关闭"), false, cancel: false);

    public async Task<FullResetResult?> ShowFullResetAsync(Window owner, IModManager manager)
    {
        var plan = await manager.PlanFullResetAsync(CancellationToken.None);
        var text = Trf($"会移除本工具装进游戏的 {plan.OurFiles} 个文件，删掉不属于原版的 {plan.ExtraFiles.Count} 个文件，再让 Steam 验证游戏文件。");
        if (!await AskAsync(owner, Tr("还原成原版"), text, Tr("还原成原版"), true)) return null;
        var result = await manager.FullResetAsync(plan.ExtraFiles, null, CancellationToken.None);
        await AskAsync(owner, Tr("还原成原版"), Tr("已经让 Steam 开始验证游戏文件（演示里没有真的启动 Steam）。"), Tr("关闭"), false, cancel: false);
        return result;
    }

    public Task<IReadOnlyList<string>?> ShowVortexAsync(Window owner, VortexDownloads found, Func<string, Task<VortexDownloads>> look) => new RonMods.Dialogs.Dialogs().ShowVortexAsync(owner, found, look);
    public Task<IReadOnlyList<TakeOverMod>?> ShowTakeOverAsync(Window owner, TakeOverPlan plan) => new RonMods.Dialogs.Dialogs().ShowTakeOverAsync(owner, plan);

    public Task<FolderDecision?> ShowFolderAsync(Window owner, FolderParts found) => new RonMods.Dialogs.Dialogs().ShowFolderAsync(owner, found);

    public Task ShowEnvironmentAsync(Window owner, EnvironmentReport report) =>
        AskAsync(owner, Tr("检查游戏目录"), report.Findings.Count == 0 ? Tr("没有发现问题。") : string.Join("\n\n", report.Findings.Select(f => f.Message)), Tr("关闭"), false, cancel: false);

    public Task<bool> ConfirmAsync(Window owner, string title, string message, string confirmText, bool destructive) =>
        AskAsync(owner, title, message, confirmText, destructive);

    public Task<bool> ConfirmAsync(Window owner, string title, string message, string confirmText, bool destructive, Control details) =>
        new RonMods.Dialogs.Dialogs().ConfirmAsync(owner, title, message, confirmText, destructive, details);

    public async Task<bool?> ConfirmWithOptionAsync(Window owner, string title, string message, string confirmText, bool destructive, string option, string note)
    {
        var box = new CheckBox { Content = option };
        var body = new StackPanel { Spacing = 8, Children = { new TextBlock { Text = message, TextWrapping = TextWrapping.Wrap }, box, new TextBlock { Text = note, TextWrapping = TextWrapping.Wrap } } };
        return await ShowAsync(owner, title, body, confirmText, destructive, true) ? box.IsChecked == true : null;
    }

    public Task<Answer?> AskAsync(Window owner, Question question) => new RonMods.Dialogs.Dialogs().AskAsync(owner, question);

    /// <summary>The real window: the plain one has no second button, and the demo could not be closed without applying.</summary>
    public Task<bool?> ChooseAsync(Window owner, string title, string message, string first, string second) =>
        new RonMods.Dialogs.Dialogs().ChooseAsync(owner, title, message, first, second);

    public Task ShowErrorAsync(Window owner, string title, string message) => AskAsync(owner, title, message, Tr("关闭"), false, cancel: false);

    public async Task<string?> PromptAsync(Window owner, string title, string label, string initial, string confirmText, Func<string, string?> validate)
    {
        var box = new TextBox { Text = initial };
        var error = new TextBlock { TextWrapping = TextWrapping.Wrap };
        var ok = await ShowAsync(owner, title, new StackPanel { Spacing = 6, Children = { new TextBlock { Text = label }, box, error } }, confirmText, false, true, confirm =>
        {
            void Check()
            {
                error.Text = validate(box.Text ?? string.Empty);
                confirm.IsEnabled = string.IsNullOrEmpty(error.Text);
            }
            box.TextChanged += (_, _) => Check();
            Check();
        });
        return ok ? box.Text : null;
    }

    private static Task<bool> AskAsync(Window owner, string title, string text, string confirmText, bool destructive, bool cancel = true) =>
        ShowAsync(owner, title, new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap }, confirmText, destructive, cancel);

    private static Task<bool> ShowAsync(Window owner, string title, Control body, string confirmText, bool destructive, bool cancel, Action<Button>? prepare = null)
    {
        var window = new Window { Title = title, Width = 460, SizeToContent = SizeToContent.Height, MaxHeight = 560, CanResize = false, ShowInTaskbar = false, WindowStartupLocation = WindowStartupLocation.CenterOwner };
        var confirm = new Button { Content = confirmText, IsDefault = !destructive, IsCancel = !cancel };
        confirm.Classes.Add(destructive ? "danger" : "primary");
        confirm.Click += (_, _) => window.Close(true);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 20, 0, 0) };
        if (cancel)
        {
            var dismiss = new Button { Content = Tr("取消"), IsCancel = true };
            dismiss.Click += (_, _) => window.Close(false);
            buttons.Children.Add(dismiss);
        }
        buttons.Children.Add(confirm);
        DockPanel.SetDock(buttons, Dock.Bottom);
        window.Content = new DockPanel { Margin = new Thickness(20), Children = { buttons, new ScrollViewer { Content = body } } };
        prepare?.Invoke(confirm);
        return window.ShowDialog<bool>(owner);
    }
}
