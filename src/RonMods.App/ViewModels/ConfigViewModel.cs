using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using RonMods.Contracts;

namespace RonMods.App.ViewModels;

public sealed partial class ConfigOptionViewModel : ObservableObject
{
    [ObservableProperty] private bool _isPicked;

    internal ConfigOptionViewModel(ModOption option, string remark, Action<ConfigOptionViewModel> toggle)
    {
        Id = option.Id;
        Title = option.Title;
        Remark = remark;
        ToggleCommand = new RelayCommand(() => toggle(this));
    }

    public string Id { get; }
    public string Title { get; }
    /// <summary>What to know before picking it; empty for most.</summary>
    public string Remark { get; }
    public bool HasRemark => Remark.Length > 0;
    public IRelayCommand ToggleCommand { get; }

    // Read out by screen readers.
    public override string ToString() => Title;
}

/// <summary>One of <see cref="ModPackage.Choices"/> in the panel of a mod.</summary>
public sealed partial class ConfigViewModel : ObservableObject
{
    private readonly Func<string, IReadOnlyCollection<string>, Action, Task> _choose;
    private ConfigOptionViewModel? _selected;
    private int _running;

    /// <param name="choose">Id of the choice, ids of all options that are picked from now on, and what to call when that is done or failed, before the window shows the state again.</param>
    /// <param name="remark">For an option.</param>
    internal ConfigViewModel(ModChoice choice, Func<string, IReadOnlyCollection<string>, Action, Task> choose, Func<ModOption, string>? remark = null)
    {
        _choose = choose;
        Id = choice.Id;
        Title = choice.Title;
        IsSingle = choice.Mode == SelectionMode.ExactlyOne;
        Note = choice.LooksExclusive ? ModChoices.LooksExclusiveNote : string.Empty;
        Options = choice.Options.Select(o => new ConfigOptionViewModel(o, remark?.Invoke(o) ?? string.Empty, Toggle)).ToList();
        Show(choice);
    }

    public string Id { get; }
    public string Title { get; }
    public bool IsSingle { get; }
    public bool IsMany => !IsSingle;
    /// <summary>What to know before picking more than one; empty for most.</summary>
    public string Note { get; }
    public bool HasNote => Note.Length > 0;
    public IReadOnlyList<ConfigOptionViewModel> Options { get; }
    public string CountText => Trf($"用了 {Texts.Count(Options.Count(o => o.IsPicked))} / {Texts.Count(Options.Count)}");

    /// <summary>Of a choice of which exactly one is picked.</summary>
    public ConfigOptionViewModel? Selected
    {
        get => _selected;
        set
        {
            // The box empties itself while its list changes; that is no answer.
            if (value is null || ReferenceEquals(value, _selected)) return;
            foreach (var option in Options) option.IsPicked = ReferenceEquals(option, value);
            SetProperty(ref _selected, value);
            _ = SendAsync();
        }
    }

    private void Toggle(ConfigOptionViewModel option)
    {
        option.IsPicked = !option.IsPicked;
        OnPropertyChanged(nameof(CountText));
        _ = SendAsync();
    }

    private Task SendAsync()
    {
        _running++;
        return _choose(Id, Options.Where(o => o.IsPicked).Select(o => o.Id).ToList(), () => _running--);
    }

    internal bool IsFor(ModChoice choice) => Id == choice.Id && Options.Select(o => o.Id).SequenceEqual(choice.Options.Select(o => o.Id));

    /// <summary>While clicks are on their way to the manager, what it says is older than what the player sees.</summary>
    internal void Update(ModChoice choice)
    {
        if (_running == 0) Show(choice);
    }

    private void Show(ModChoice choice)
    {
        for (var i = 0; i < Options.Count; i++) Options[i].IsPicked = choice.Options[i].Picked;
        SetProperty(ref _selected, IsSingle ? Options.FirstOrDefault(o => o.IsPicked) : null, nameof(Selected));
        OnPropertyChanged(nameof(CountText));
    }
}
