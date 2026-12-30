namespace RonMods.Dialogs.Shell;

/// <summary>A notice whose list has something else in it than files, or is counted in another way.</summary>
/// <param name="title">What to click on to see the list.</param>
internal sealed class ListOf(Tone tone, string label, string message, IReadOnlyList<string> items, string title) : NoticeViewModel(tone, label, message, items, 200)
{
    public override string PathsLabel => title;
}
