using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using RonMods.Contracts;
using RonMods.Ui;

namespace RonMods.Dialogs.Nexus;

public sealed class LinkCandidate(ModPackage mod)
{
    public Guid Id { get; } = mod.Id;
    public string Name { get; } = mod.Name;

    // Read out by screen readers, and what typing in the closed box searches.
    public override string ToString() => Name;
}

/// <summary>
/// The page behind a pasted address. All text from Nexus is written by strangers and only ever shown as plain text.
/// </summary>
public sealed partial class NexusModViewModel : ObservableObject
{
    private const int MaxSummaryLength = 600;

    public NexusModViewModel(NexusLookup lookup, IReadOnlyList<ModPackage> linkable)
    {
        var mod = lookup.Mod;
        Name = OneLine(mod.Name) is { Length: > 0 } name ? name : Trf($"编号 {mod.ModId.ToString(CultureInfo.InvariantCulture)}");
        var facts = new List<string>();
        if (OneLine(mod.Version) is { Length: > 0 } version) facts.Add(Trf($"版本 {version}"));
        if (OneLine(mod.Author) is { Length: > 0 } author) facts.Add(Trf($"作者 {author}"));
        facts.Add(Trf($"更新于 {mod.UpdatedAt.ToLocalTime().ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)}"));
        Facts = string.Join(" · ", facts);
        Summary = (mod.Summary ?? string.Empty).Trim();
        if (Summary.Length > MaxSummaryLength) Summary = Summary[..MaxSummaryLength].TrimEnd() + "…";
        IsAvailable = mod.Available;

        // Linked already means there is nothing to offer; found without a link means it is the obvious one to offer.
        var inLibrary = lookup.InLibrary;
        var linked = inLibrary is { Source.NexusModId: not null };
        LibraryText = linked
            ? Trf($"mod 库里已经有“{inLibrary!.Name}”{(string.IsNullOrWhiteSpace(inLibrary.Version) ? string.Empty : Trf($"，版本 {inLibrary.Version}"))}。")
            : null;
        DownloadText = linked
            ? Tr("想更新的话，在浏览器里下载新的压缩包，再把它拖进本管理器的窗口，不用解压。")
            : Tr("在浏览器里下载，然后把下载好的压缩包拖进本管理器的窗口，不用解压。");

        Candidates = linked ? [] : linkable.Select(m => new LinkCandidate(m)).OrderBy(c => c.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
        _selectedCandidate = Candidates.FirstOrDefault(c => c.Id == inLibrary?.Id)
            ?? Candidates.FirstOrDefault(c => Plain(c.Name).Length > 0 && string.Equals(Plain(c.Name), Plain(mod.Name), StringComparison.Ordinal));
        LikelyInstalled = _selectedCandidate is not null;
    }

    public string Name { get; }
    public string Facts { get; }
    public string Summary { get; }
    public bool HasSummary => Summary.Length > 0;
    public bool IsAvailable { get; }
    public string? LibraryText { get; }
    public bool HasLibraryText => LibraryText is not null;
    public string DownloadText { get; }

    public IReadOnlyList<LinkCandidate> Candidates { get; }
    public bool CanOfferLink => IsAvailable && Candidates.Count > 0;

    /// <summary>A mod of the library has the same name, so linking is probably what the player came for.</summary>
    public bool LikelyInstalled { get; }

    public string LinkTitle => LikelyInstalled ? Tr("mod 库里好像已经有它了") : Tr("已经装过这个 mod？");

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(LinkCommand))]
    private LinkCandidate? _selectedCandidate;

    /// <summary>Null = closed.</summary>
    public event Action<NexusDecision?>? CloseRequested;

    [RelayCommand(CanExecute = nameof(IsAvailable))]
    private void OpenPage() => CloseRequested?.Invoke(new NexusDecision(NexusAction.OpenPage, null));

    private bool CanLink() => CanOfferLink && SelectedCandidate is not null;

    [RelayCommand(CanExecute = nameof(CanLink))]
    private void Link() => CloseRequested?.Invoke(new NexusDecision(NexusAction.Link, SelectedCandidate!.Id));

    [RelayCommand]
    private void Cancel() => CloseRequested?.Invoke(null);

    private static string OneLine(string? text) => string.Join(' ', (text ?? string.Empty).Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));

    private static string Plain(string? text) => new string((text ?? string.Empty).Where(char.IsLetterOrDigit).ToArray()).ToUpperInvariant();
}
