using CommunityToolkit.Mvvm.ComponentModel;
using RonMods.Contracts;

namespace RonMods.Dialogs.Import;

/// <summary>A mod in the library that the files may replace.</summary>
public sealed record UpdateTarget(ModPackage Mod)
{
    public string Title { get; } = TitleOf(Mod);

    /// <summary>With the version, unless the name has it already.</summary>
    internal static string TitleOf(ModPackage mod) =>
        string.IsNullOrWhiteSpace(mod.Version) || mod.Name.Contains(mod.Version, StringComparison.OrdinalIgnoreCase) ? mod.Name : Trf($"{mod.Name}（版本 {mod.Version}）");

    // Read out by screen readers.
    public override string ToString() => Title;
}

/// <summary>A mod in the library that the files may be a patch for.</summary>
public sealed partial class PatchTargetViewModel(ModPackage mod, Action<PatchTargetViewModel> picked) : ObservableObject
{
    public ModPackage Mod { get; } = mod;
    public string Title { get; } = UpdateTarget.TitleOf(mod);

    private bool _isPicked;
    /// <summary>Set by the player.</summary>
    public bool IsPicked
    {
        get => _isPicked;
        set { if (SetProperty(ref _isPicked, value)) picked(this); }
    }

    /// <summary>Follows what else was answered, as long as the player did not pick themselves.</summary>
    internal void Follow(bool value) => SetProperty(ref _isPicked, value, nameof(IsPicked));
}
