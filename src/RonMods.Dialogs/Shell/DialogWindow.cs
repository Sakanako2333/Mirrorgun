using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Platform;
using Avalonia.Interactivity;
using Avalonia.Threading;
using RonMods.Ui;

namespace RonMods.Dialogs.Shell;

/// <summary>
/// Base for all dialogs: Esc cancels, Enter runs the default action, the first field gets focus, and the window
/// never grows past the screen so that its buttons stay reachable.
/// </summary>
public abstract class DialogWindow : Window
{
    // Title bar and frame are not part of the client size; this much is kept free for them.
    private const double ChromeHeight = 44;
    private const double ChromeWidth = 20;
    private bool _opened;

    protected DialogWindow()
    {
        ThemeBridge.Attach(this);
        Styles.Add(new DialogStyles());
        Motion.Attach(this, isDialog: true);
        Icon = new WindowIcon(AssetLoader.Open(new Uri("avares://RonMods.Ui/Assets/Mirrorgun.ico")));
        ShowInTaskbar = false;
        CanMinimize = false;
        CanMaximize = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        AddHandler(KeyDownEvent, OnTunnelKeyDown, RoutingStrategies.Tunnel);
    }

    /// <summary>The control that has focus when the dialog opens.</summary>
    protected virtual Control? InitialFocus => null;

    /// <summary>Enter was pressed where it does not belong to a focused button or an open drop-down.</summary>
    protected virtual void OnEnter()
    {
    }

    protected virtual void OnEscape() => Close();

    /// <summary>Takes icon and screen limits from the owner. Call before showing.</summary>
    internal void PrepareFor(Window owner)
    {
        Icon ??= owner.Icon;
        var screen = owner.Screens.ScreenFromWindow(owner) ?? owner.Screens.Primary;
        if (screen is null || screen.Scaling <= 0) return;
        LimitTo(new Size(screen.WorkingArea.Width / screen.Scaling, screen.WorkingArea.Height / screen.Scaling));
    }

    /// <summary>Shrinks the size limits (and a fixed size) so that the whole window fits a work area given in DIPs.</summary>
    internal void LimitTo(Size workArea)
    {
        var maxWidth = Math.Max(240, workArea.Width - ChromeWidth);
        var maxHeight = Math.Max(160, workArea.Height - ChromeHeight);
        if (MaxWidth > maxWidth) MaxWidth = maxWidth;
        if (MaxHeight > maxHeight) MaxHeight = maxHeight;
        if (MinWidth > MaxWidth) MinWidth = MaxWidth;
        if (MinHeight > MaxHeight) MinHeight = MaxHeight;
        if (!double.IsNaN(Width) && Width > MaxWidth) Width = MaxWidth;
        if (!double.IsNaN(Height) && Height > MaxHeight) Height = MaxHeight;
    }

    /// <summary>Where a window of this size has to be so that all of it is inside the work area (all in pixels).</summary>
    internal static PixelPoint PlaceInside(PixelPoint position, PixelSize size, PixelRect workArea)
    {
        var x = Math.Min(position.X, workArea.Right - size.Width);
        var y = Math.Min(position.Y, workArea.Bottom - size.Height);
        // Top-left wins when the window is larger than the area: the title bar must stay reachable.
        return new PixelPoint(Math.Max(x, workArea.X), Math.Max(y, workArea.Y));
    }

    protected override void OnOpened(EventArgs e)
    {
        base.OnOpened(e);
        _opened = true;
        KeepOnScreen();
        // Focus set before the window is active is re-applied on activation without the keyboard focus ring.
        if (IsActive) FocusInitial();
        else Activated += OnFirstActivated;
    }

    private void OnFirstActivated(object? sender, EventArgs e)
    {
        Activated -= OnFirstActivated;
        Dispatcher.UIThread.Post(FocusInitial);
    }

    private void FocusInitial()
    {
        // A focused button shows its ring right away, so it is clear what Enter and Space will do.
        if (InitialFocus is { } target)
            target.Focus(target is Button ? NavigationMethod.Tab : NavigationMethod.Unspecified);
        OnInitialFocus();
    }

    /// <summary>Runs once, after the first control has received focus.</summary>
    protected virtual void OnInitialFocus()
    {
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        // A dialog that sizes to its content grows downwards when a message appears; pull it back up if needed.
        if (_opened && change.Property == ClientSizeProperty) KeepOnScreen();
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (e.Handled || e.KeyModifiers != KeyModifiers.None) return;
        if (e.Key == Key.Escape)
        {
            e.Handled = true;
            OnEscape();
        }
        else if (e.Key == Key.Enter)
        {
            e.Handled = true;
            OnEnter();
        }
    }

    private void OnTunnelKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Handled || e.Key != Key.Enter || e.KeyModifiers != KeyModifiers.None) return;
        // These would use Enter to toggle or select. In a dialog Enter belongs to the default button, as on Windows.
        if (e.Source is CheckBox or RadioButton || (e.Source is ListBoxItem && e.Source is not ComboBoxItem))
        {
            e.Handled = true;
            OnEnter();
        }
    }

    private void KeepOnScreen()
    {
        var screen = Screens.ScreenFromWindow(this);
        if (screen is null) return;
        var frame = FrameSize ?? ClientSize;
        var size = new PixelSize((int)Math.Ceiling(frame.Width * DesktopScaling), (int)Math.Ceiling(frame.Height * DesktopScaling));
        var target = PlaceInside(Position, size, screen.WorkingArea);
        if (target != Position) Position = target;
    }
}
