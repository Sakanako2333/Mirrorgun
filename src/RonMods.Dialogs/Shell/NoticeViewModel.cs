using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace RonMods.Dialogs.Shell;

/// <summary>One message with its severity in words, and the files it is about on demand. Shown by <see cref="NoticeView"/>.</summary>
public partial class NoticeViewModel : ObservableObject
{
    /// <param name="paths">Already formatted for display.</param>
    /// <param name="previewLimit">Longer lists are cut; a message about 3,000 files must not push everything else away.</param>
    public NoticeViewModel(Tone tone, string label, string message, IReadOnlyList<string> paths, int previewLimit = 12)
    {
        Tone = tone;
        Label = label;
        Message = message;
        PathCount = paths.Count;
        PreviewPaths = paths.Take(previewLimit).ToList();
        MoreText = PathCount > previewLimit
            ? Trf($"这里只列出前 {Format.Count(previewLimit)} 个，其余 {Format.Count(PathCount - previewLimit)} 个没有列出。")
            : null;
    }

    public Tone Tone { get; }
    public string Label { get; }
    public string Message { get; }
    public bool IsDanger => Tone == Tone.Danger;
    public bool IsInfo => Tone is Tone.Info or Tone.Success;

    public int PathCount { get; }
    public bool HasPaths => PathCount > 0;
    public virtual string PathsLabel => Trf($"涉及 {Format.Files(PathCount)}");
    public IReadOnlyList<string> PreviewPaths { get; }
    public string? MoreText { get; }
    public bool HasMoreText => MoreText is not null;

    [ObservableProperty]
    private bool _isExpanded;

    [RelayCommand]
    private void Toggle() => IsExpanded = !IsExpanded;

    // Read out by screen readers as the name of a list row.
    public override string ToString() => Label + Message;
}
