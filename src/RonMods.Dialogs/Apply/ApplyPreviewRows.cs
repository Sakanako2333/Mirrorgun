using CommunityToolkit.Mvvm.ComponentModel;
using RonMods.Dialogs.Shell;

namespace RonMods.Dialogs.Apply;

/// <summary>One line of the preview. All lines are in one flat list so that thousands of files stay virtualised.</summary>
public abstract class PreviewRow : ObservableObject
{
    // The list and screen readers use this as the row's name.
    public abstract override string ToString();
}

/// <summary>Files that are not as we left them.</summary>
public sealed class NoticeRow(NoticeViewModel notice) : PreviewRow
{
    public NoticeViewModel Notice { get; } = notice;
    public override string ToString() => Notice.ToString();
}

/// <summary>Heading for one kind of change.</summary>
public sealed class SectionRow(string title, string? explanation) : PreviewRow
{
    public string Title { get; } = title;
    public string? Explanation { get; } = explanation;
    public bool HasExplanation => Explanation is not null;
    public override string ToString() => Title;
}

/// <summary>All changes of one kind for one mod.</summary>
public sealed partial class GroupRow(string name, IReadOnlyList<FileRow> files, long size) : PreviewRow
{
    public string Name { get; } = name;
    public IReadOnlyList<FileRow> Files { get; } = files;
    public string Detail { get; } = $"{Format.Files(files.Count)} · {Format.Size(size)}";

    [ObservableProperty]
    private bool _isExpanded;

    public override string ToString() => Trf($"{Name}，{Detail}");
}

public sealed class FileRow(string path, string size) : PreviewRow
{
    public string Path { get; } = path;
    public string Size { get; } = size;
    public override string ToString() => Path;
}
