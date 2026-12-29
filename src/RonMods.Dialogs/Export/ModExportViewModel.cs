using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using RonMods.Contracts;
using RonMods.Dialogs.Shell;

namespace RonMods.Dialogs.Export;

public sealed record ExportLanguage(string Code, string Name);

/// <summary>What the zip of one mod is, what is not in it, and what the other person needs. Only what applies to this mod is said.</summary>
public sealed partial class ModExportViewModel : ObservableObject
{
    public ModExportViewModel(ModPackage mod, ModExportPlan plan)
    {
        var size = plan.Languages.Count > 1 ? Trf($"最多 {Format.Size(plan.Size)}") : Format.Size(plan.Size);
        Message = Trf($"把“{mod.Name}”（{size}）存成普通的 zip。对方不用 Mirrorgun 也能用，解压到游戏文件夹就行，里面有一份安装说明。");

        Languages = plan.Languages.Select(l => new ExportLanguage(l, l == plan.CurrentLanguage ? Trf($"{ModLanguage.DisplayName(l)}（正在用）") : ModLanguage.DisplayName(l))).ToList();
        _language = Languages.FirstOrDefault(l => l.Code == plan.CurrentLanguage) ?? (Languages.Count == 1 ? Languages[0] : null);

        var left = new List<string>();
        if (!string.IsNullOrWhiteSpace(mod.Notes)) left.Add(Tr("你写的备注"));
        if (mod.Tags.Count > 0) left.Add(Tr("你加的标签"));
        if (mod.HasCode) left.Add(Tr("你改过的设置，对方拿到的是 Mod 原来的"));
        if (mod.InstallFiles.Any(f => f.Kind == FileKind.ReShadePreset)) left.Add(Tr("你在游戏里调过的画面参数，对方拿到的是 Mod 原来的"));
        if (plan.LeavesConfigsOut) left.Add(Tr("现在没有用的配置，zip 里只有这个方案正在用的"));
        if (plan.LeftOutOnImport) left.Add(Tr("导入时没有选的部分"));
        if (plan.LeavesRefusedOut) left.Add(Tr("不能安装的 dll。Mod 可能要有它才能用"));
        LeftOut = left;

        var needs = new List<string>();
        if (plan.IsPatch) needs.Add(Tr("原来的 Mod：这是补丁，单独用没有效果"));
        if (plan.NeedsUe4ss) needs.Add(Tr("UE4SS：没有它，这个 Mod 不能用"));
        if (plan.NeedsRonbank) needs.Add(Tr("ronbank：没有它，听不到 Mod 新增的声音"));
        if (plan.NeedsReShade) needs.Add(Tr("ReShade：没有它，看不到画面效果"));
        Needs = needs;
    }

    public string Message { get; }

    public IReadOnlyList<ExportLanguage> Languages { get; }
    /// <summary>With a single one there is nothing to choose; it is passed on all the same.</summary>
    public bool HasLanguages => Languages.Count > 1;

    /// <summary>Null until the player picked one, when it is not known which is in use.</summary>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(ConfirmCommand))]
    private ExportLanguage? _language;

    public bool MustChoose => HasLanguages && Language is null;

    public IReadOnlyList<string> LeftOut { get; }
    public bool HasLeftOut => LeftOut.Count > 0;
    public IReadOnlyList<string> Needs { get; }
    public bool HasNeeds => Needs.Count > 0;

    /// <summary>Null = cancelled.</summary>
    public event Action<ModExportDecision?>? CloseRequested;

    private bool CanConfirm() => !MustChoose;

    [RelayCommand(CanExecute = nameof(CanConfirm))]
    private void Confirm() => CloseRequested?.Invoke(new ModExportDecision(Language?.Code));

    [RelayCommand]
    private void Cancel() => CloseRequested?.Invoke(null);
}
