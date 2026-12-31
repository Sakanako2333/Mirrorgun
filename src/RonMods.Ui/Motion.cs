using System.Runtime.InteropServices;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Interactivity;
using Avalonia.Threading;

namespace RonMods.Ui;

/// <summary>
/// Small movements that show what became of a click. They are all in Motion.axaml and only for windows with the class "motion",
/// so without it everything is where it belongs at once. Nothing waits for them: what is clicked works from the first moment.
/// </summary>
public static class Motion
{
    /// <summary>Off until the program asks for it, so that tests and pictures always see the finished window.</summary>
    public static bool IsOn { get; set; }

    /// <summary>What the player chose in Windows: Settings, Accessibility, Visual effects, Animation effects.</summary>
    public static bool IsWanted()
    {
        if (!OperatingSystem.IsWindows()) return true;
        var on = 1;
        return !SystemParametersInfo(GetClientAreaAnimation, 0, ref on, 0) || on != 0;
    }

    public static void Attach(Window window, bool isDialog = false)
    {
        if (!IsOn) return;
        window.Classes.Add("motion");
        if (isDialog) window.Classes.Add("dialog");
        window.AddHandler(Button.ClickEvent, OnClick, RoutingStrategies.Bubble, handledEventsToo: true);
    }

    /// <summary>A tick is drawn only where the player has just set it, and not in every row that scrolls into sight.</summary>
    private static void OnClick(object? sender, RoutedEventArgs e)
    {
        if (e.Source is not ToggleButton { IsChecked: true } box || !box.IsEffectivelyVisible) return;
        box.Classes.Remove("tapped");
        box.Classes.Add("tapped");
        DispatcherTimer.RunOnce(() => box.Classes.Remove("tapped"), TimeSpan.FromMilliseconds(300));
    }

    private const uint GetClientAreaAnimation = 0x1042;

    [DllImport("user32.dll", EntryPoint = "SystemParametersInfoW", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SystemParametersInfo(uint action, uint parameter, ref int value, uint change);
}
