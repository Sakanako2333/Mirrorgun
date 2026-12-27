using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace RonMods.Dialogs.About;

/// <summary>What this program is and where it comes from. Requests nothing itself.</summary>
public sealed partial class AboutViewModel(AboutInfo info, Func<Uri, Task<bool>> openPage) : ObservableObject
{
    public string Version { get; } = Trf($"版本 {info.Version}");
    public string ReleaseAddress { get; } = info.ReleasePage.AbsoluteUri;
    public string SourceAddress { get; } = info.SourcePage.AbsoluteUri;
    /// <summary>They are not part of the program, so they are not in its list of licences.</summary>
    public string Tools { get; } = Tr("下面这些不在程序里，点了下载才会从它们自己的网站取来，版权归各自的作者：")
        + "\n· UE4SS (MIT)\n· ronbank (MIT)\n· ReShade (BSD-3-Clause, © Patrick Mours)";
    public bool CanCheckUpdates { get; } = info.CanCheckUpdates;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasProblem))]
    private string _problem = string.Empty;

    public bool HasProblem => Problem.Length > 0;

    /// <summary>True = look for a new version of the program now. The main window does that and shows how it goes.</summary>
    public event Action<bool>? CloseRequested;

    [RelayCommand]
    private async Task OpenReleasesAsync() =>
        Problem = await openPage(info.ReleasePage) ? string.Empty : Tr("没能打开浏览器。可以复制上面的地址，自己在浏览器里打开。");

    [RelayCommand]
    private void CheckUpdates() => CloseRequested?.Invoke(true);

    [RelayCommand]
    private void Close() => CloseRequested?.Invoke(false);
}
