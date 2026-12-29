using CommunityToolkit.Mvvm.ComponentModel;
using RonMods.Contracts;
using RonMods.Dialogs.Import;

namespace RonMods.App.ViewModels;

/// <summary>One of <see cref="ModPackage.Voices"/> in the panel of a mod. The question is the one of the import window, with "do not install" as one more answer.</summary>
public sealed partial class VoiceConfigViewModel : ObservableObject
{
    private readonly Func<string, IReadOnlyCollection<string>, Action, Task> _choose;
    private readonly string _id;
    private readonly IReadOnlyList<string> _files;
    /// <summary>The answer in use; empty for none.</summary>
    private string _shown = string.Empty;
    private bool _typed;
    private int _running;

    public static string None => Tr("不装");

    /// <param name="choose">As for <see cref="ConfigViewModel"/>.</param>
    internal VoiceConfigViewModel(VoiceGroup group, bool isAsked, Func<string, IReadOnlyCollection<string>, Action, Task> choose)
    {
        (_choose, _id, _files) = (choose, group.Id, group.Files);
        Question = new VoiceQuestionViewModel(new VoiceFolderQuestion(group.Id, group.SourceFolder, group.Files, group.Suggestions) { Before = group.Folder ?? string.Empty });
        Choices = [None, .. group.Suggestions];
        Show(group, isAsked);
    }

    public VoiceQuestionViewModel Question { get; }
    public IReadOnlyList<string> Choices { get; }

    /// <summary>What stands in the box, also while the player is typing.</summary>
    public string Text
    {
        get => Question.IsEmpty ? None : Question.Folder!;
        set
        {
            var folder = value is null || value.Trim() == None ? string.Empty : value;
            if (folder == Question.Folder) return;
            Question.Folder = folder;
            _typed = true;
            OnPropertyChanged();
        }
    }

    /// <summary>The player is done with the box. What cannot be a folder stays there with the reason beside it.</summary>
    public Task CommitAsync()
    {
        if (!_typed || Question.Error is not null) return Task.CompletedTask;
        _typed = false;
        if (Question.NormalizedFolder == _shown) return Task.CompletedTask;
        _shown = Question.NormalizedFolder;
        _running++;
        return _choose(_id, _shown.Length == 0 ? [] : [_shown], () => _running--);
    }

    internal bool IsFor(VoiceGroup group) => _id == group.Id && _files.SequenceEqual(group.Files);

    /// <summary>What is being typed is not overwritten, and neither is an answer on its way to the manager.</summary>
    internal void Update(VoiceGroup group, bool isAsked)
    {
        if (_running == 0 && !_typed) Show(group, isAsked);
        else Question.IsApplicable = isAsked;
    }

    private void Show(VoiceGroup group, bool isAsked)
    {
        _shown = group.Folder ?? string.Empty;
        Question.Folder = _shown;
        Question.IsApplicable = isAsked;
        OnPropertyChanged(nameof(Text));
    }
}
