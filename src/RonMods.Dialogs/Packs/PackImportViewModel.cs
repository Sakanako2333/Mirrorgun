using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using RonMods.Contracts;
using RonMods.Dialogs.Shell;
using RonMods.Ui;

namespace RonMods.Dialogs.Packs;

/// <summary>One mod of the pack and what importing does with it.</summary>
public sealed class PackModRow(PackModPreview preview)
{
    public string Name { get; } = preview.Mod.Name;
    public string Version { get; } = string.IsNullOrWhiteSpace(preview.Mod.Version) ? string.Empty : Trf($"版本 {preview.Mod.Version}");
    public bool HasVersion => Version.Length > 0;
    public string Size { get; } = Format.Size(preview.Mod.Files.Where(f => f.Selected).Sum(f => f.Size));

    public string Status { get; } = preview.Status switch
    {
        PackModStatus.AlreadyInLibrary => Tr("已有，直接使用"),
        PackModStatus.OtherVersionInLibrary => Tr("已有其他版本，会另外添加"),
        _ => Tr("新增"),
    };

    public bool HasCode { get; } = preview.Mod.HasCode;
    public string CodeText { get; } = preview.Mod.Files.Any(f => f.Selected && f.Kind == FileKind.GameDll) ? Tr("含 dll") : Tr("含脚本");

    public string StatusTip { get; } = Append((preview.Status, preview.Existing) switch
    {
        (PackModStatus.AlreadyInLibrary, { } name) => Trf($"Mod 库里的“{name}”和它的文件完全一样，不会再存一份。"),
        (PackModStatus.OtherVersionInLibrary, { } name) => Trf($"Mod 库里已经有“{name}”。它保持不变，这个版本会作为另一个 Mod 添加。"),
        (PackModStatus.New, _) => Tr("会放进 Mod 库。"),
        _ => string.Empty,
    }, preview.Mod.Settings.Count > 0 ? Tr("它带了自己的 UE4SS 设置，启用后会用它的。") : string.Empty);

    // Read out by screen readers as the name of the list row.
    public override string ToString() => Trf($"{Name}，{(HasCode ? CodeText + Tr("，") : string.Empty)}{Size}，{Status}");
}

/// <summary>State of the dialog that imports a group file.</summary>
public sealed partial class PackImportViewModel : ObservableObject
{
    private readonly Func<string, string?> _validateName;

    public PackImportViewModel(PackPreview pack, string groupName, bool enable, Func<string, string?> validateName)
    {
        _validateName = validateName;
        _groupName = groupName;
        _enable = enable;
        NameError = Check(groupName);
        Rows = pack.Mods.Select(m => new PackModRow(m)).ToList();

        var path = pack.FilePath.TrimEnd('/', '\\');
        SourceLine = Trf($"来自 {path[(path.LastIndexOfAny(['/', '\\']) + 1)..]}");
        ModsLabel = Trf($"里面的 Mod（{Format.Count(Rows.Count)} 个，共 {Format.Size(pack.Contents.TotalSize)}）");
        OtherVersionNote = pack.Mods.Any(m => m.Status == PackModStatus.OtherVersionInLibrary)
            ? Tr("另外添加的 Mod 会和你原来的版本同时在列表里。两个都启用时可能互相冲突，可以停用其中一个。")
            : null;
        var code = pack.Mods.Count(m => m.NeedsTrust);
        AsksForTrust = code > 0;
        TrustNote = Trf($"这次要启用的 Mod 里有 {Format.Count(code)} 个含脚本或 dll，会在你的电脑上运行代码。不勾选时，它们只留在 Mod 库里，先不启用。")
            + (pack.Mods.Any(m => m.NeedsTrust && m.Mod.Files.Any(f => f.Kind == FileKind.GameDll)) ? Tr("带 dll 的，以后第一次启用时会再问。") : string.Empty);
    }

    public string SourceLine { get; }
    public string ModsLabel { get; }
    public IReadOnlyList<PackModRow> Rows { get; }
    public string? OtherVersionNote { get; }
    public bool HasOtherVersionNote => OtherVersionNote is not null;

    [ObservableProperty]
    private string _groupName;

    [ObservableProperty]
    private bool _enable;

    /// <summary>Importing would switch on mods with code: new ones, and ones in the library that are off now.</summary>
    public bool AsksForTrust { get; }
    public string TrustNote { get; }

    /// <summary>Always starts off: the player has to say it.</summary>
    [ObservableProperty]
    private bool _trustCode;

    public string? NameError { get; private set; }
    public bool HasNameError => NameError is not null;

    /// <summary>Null = cancelled.</summary>
    public event Action<PackDecision?>? CloseRequested;

    private bool CanImport() => NameError is null;

    [RelayCommand(CanExecute = nameof(CanImport))]
    private void Import() => CloseRequested?.Invoke(new PackDecision(GroupName.Trim(), Enable) { TrustCode = AsksForTrust && Enable && TrustCode });

    [RelayCommand]
    private void Cancel() => CloseRequested?.Invoke(null);

    partial void OnGroupNameChanged(string value)
    {
        NameError = Check(value);
        OnPropertyChanged(nameof(NameError));
        OnPropertyChanged(nameof(HasNameError));
        ImportCommand.NotifyCanExecuteChanged();
    }

    private string? Check(string? name)
    {
        var error = _validateName((name ?? string.Empty).Trim());
        return string.IsNullOrWhiteSpace(error) ? null : error;
    }
}
