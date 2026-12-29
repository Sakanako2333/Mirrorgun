using Avalonia;
using Avalonia.Controls;
using Avalonia.Threading;
using RonMods.Contracts;

namespace RonMods.App;

// The window opens again as big as it was, or maximised. Where it was is not remembered: that screen may be gone.
public sealed partial class MainWindow
{
    private readonly DispatcherTimer _resized = new() { Interval = TimeSpan.FromMilliseconds(600) };
    /// <summary>What is remembered, or what the window opened with when it was never changed.</summary>
    private WindowSize? _size;

    private void InitializeSize(WindowSize? saved)
    {
        if (saved is { IsUsable: true })
        {
            (Width, Height) = (Math.Max(MinWidth, saved.Width), Math.Max(MinHeight, saved.Height));
            if (saved.Maximized) WindowState = WindowState.Maximized;
        }
        _resized.Tick += (_, _) => KeepSize();
        Closed += (_, _) => _resized.Stop();
    }

    /// <summary>From here on a change is the player's. The start size may have been made smaller for this screen, which is no choice.</summary>
    private void WatchSize() => _size = Now(new WindowSize(Width, Height, false));

    private void OnSizeChanged()
    {
        if (_size is null) return;
        // Only when the edge has come to rest.
        _resized.Stop();
        _resized.Start();
    }

    private void KeepSize()
    {
        _resized.Stop();
        if (_size is not { } last || Now(last) is not { } now || now == last) return;
        _size = now;
        _model.KeepWindowSize(now);
    }

    /// <summary>While it is maximised, the size it goes back to stays the last one.</summary>
    private WindowSize? Now(WindowSize last) => WindowState switch
    {
        WindowState.Normal => new WindowSize(Math.Round(ClientSize.Width), Math.Round(ClientSize.Height), false),
        WindowState.Maximized => last with { Maximized = true },
        _ => last,
    };
}
