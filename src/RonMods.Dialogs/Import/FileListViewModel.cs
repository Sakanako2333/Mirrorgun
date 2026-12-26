namespace RonMods.Dialogs.Import;

/// <param name="Source">Path inside the archive.</param>
/// <param name="Outcome">Where the file goes, or why it stays out.</param>
public sealed record FileListRow(string Source, string Outcome, bool Installed, string Size)
{
    // Read out by screen readers as the name of the list row.
    public override string ToString() => Trf($"{Source}，{Outcome}");
}

/// <summary>Every file of the archive with its destination; shown on demand.</summary>
public sealed class FileListViewModel(string summary, string? note, IReadOnlyList<FileListRow> rows)
{
    public string Summary { get; } = summary;
    public string? Note { get; } = note;
    public bool HasNote => !string.IsNullOrEmpty(Note);
    public IReadOnlyList<FileListRow> Rows { get; } = rows;
}
