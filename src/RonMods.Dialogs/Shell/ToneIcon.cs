using Avalonia;
using Avalonia.Controls;
using Path = Avalonia.Controls.Shapes.Path;

namespace RonMods.Dialogs.Shell;

/// <summary>Small severity glyph. The shape and brush for each tone come from DialogStyles.</summary>
public sealed class ToneIcon : Path
{
    public static readonly StyledProperty<Tone> ToneProperty = AvaloniaProperty.Register<ToneIcon, Tone>(nameof(Tone));

    static ToneIcon() => ToneProperty.Changed.AddClassHandler<ToneIcon>((icon, _) => icon.UpdateTone());

    public ToneIcon() => UpdateTone();

    public Tone Tone
    {
        get => GetValue(ToneProperty);
        set => SetValue(ToneProperty, value);
    }

    protected override Type StyleKeyOverride => typeof(ToneIcon);

    private void UpdateTone()
    {
        var tone = Tone;
        PseudoClasses.Set(":info", tone == Tone.Info);
        PseudoClasses.Set(":warning", tone == Tone.Warning);
        PseudoClasses.Set(":danger", tone == Tone.Danger);
        PseudoClasses.Set(":success", tone == Tone.Success);
        IsVisible = tone != Tone.None;
    }
}
