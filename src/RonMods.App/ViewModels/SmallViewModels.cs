using System.Windows.Input;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace RonMods.App.ViewModels;

public enum ModFilter { All, Enabled, Conflicts, NotApplied, Updates }

/// <summary>One choice of the filter beside the list, with the number of mods it would show.</summary>
public sealed partial class FilterOptionViewModel(ModFilter filter, string label) : ObservableObject
{
    [ObservableProperty] private int _count;

    public ModFilter Filter { get; } = filter;
    public string Label { get; } = label;
}

public sealed partial class ProfileItemViewModel(Guid id, string name) : ObservableObject
{
    [ObservableProperty] private string _name = name;

    public Guid Id { get; } = id;
}

public enum NoticeAction { None, Environment, Preview, GameFiles, LostBackup, Download, TakeOver, Blocked, OtherLibrary }

/// <summary>A new version of the program: a strip of its own, because among the notices it would hide behind the others.</summary>
/// <param name="Notes">What is new; may be empty.</param>
public sealed record UpdateBanner(string Key, string Title, string Notes, string Button, string Tip, ICommand Command)
{
    public bool HasNotes => Notes.Length > 0;
    /// <summary>The words without the marks of Markdown, for the one line there is.</summary>
    public string Line { get; } = string.Join("  ", Reading.MarkdownText.Beginning(Notes).Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
}

/// <summary>Something the player can do about a notice.</summary>
public sealed record NoticeLink(string Text, string Tip, ICommand Command);

/// <summary>A line above the list, once the notices are opened. <see cref="Key"/> identifies it so a dismissed notice stays dismissed.</summary>
public sealed partial class NoticeViewModel : ObservableObject
{
    private const int MaxFiles = 100;

    /// <summary>The files the notice is about, on demand.</summary>
    [ObservableProperty] private bool _showFiles;

    internal NoticeViewModel(string key, string text, bool serious, Action<NoticeViewModel> dismiss, IReadOnlyList<string>? files = null)
    {
        Key = key;
        Text = text;
        Serious = serious;
        Files = files is { Count: > MaxFiles } ? [.. files.Take(MaxFiles), Trf($"……共 {Texts.Count(files.Count)} 个")] : files ?? [];
        DismissCommand = new RelayCommand(() => dismiss(this));
    }

    public string Key { get; }
    public string Text { get; }
    /// <summary>Markdown, below the text. Empty for nearly all.</summary>
    public string Notes { get; internal init; } = string.Empty;
    public bool HasNotes => Notes.Length > 0;
    /// <summary>Something is wrong, as opposed to something worth knowing.</summary>
    public bool Serious { get; }
    /// <summary>Opens the notices when it is new.</summary>
    public bool Urgent { get; internal init; }
    public IReadOnlyList<string> Files { get; }
    public IReadOnlyList<NoticeLink> Links { get; internal set; } = [];
    public IRelayCommand DismissCommand { get; }
}
