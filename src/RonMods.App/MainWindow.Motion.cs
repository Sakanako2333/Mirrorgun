using System.Collections.Specialized;
using Avalonia.Animation;
using Avalonia.Animation.Easings;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Styling;
using RonMods.App.ViewModels;
using RonMods.Ui;

namespace RonMods.App;

// Rows glide to their new place when the order changes, so the eye can follow which mod went where.
public sealed partial class MainWindow
{
    private readonly Dictionary<object, int> _rowPlaces = [];
    private readonly Dictionary<Control, CancellationTokenSource> _gliding = [];
    private bool _rowsMoved, _rowsCameOrWent, _rowsDropped;

    private void InitializeMotion()
    {
        if (!Motion.IsOn) return;
        Motion.Attach(this);
        _model.Rows.CollectionChanged += (_, e) =>
        {
            if (e.Action == NotifyCollectionChangedAction.Move) _rowsMoved = true;
            else _rowsCameOrWent = true;
        };
        ModList.LayoutUpdated += (_, _) => FollowRows();
    }

    private void FollowRows()
    {
        // A search or a filter changes most of the list; that is no order to follow.
        var glide = _rowsMoved && !_rowsCameOrWent;
        // By their number: the list only estimates where a row is while rows above it are not built.
        var rows = ModList.GetRealizedContainers().Where(c => c.IsVisible && c.DataContext is ModRowViewModel).Select(c => (Row: c, Place: ModList.IndexFromContainer(c))).ToList();
        if (glide)
            foreach (var (row, place) in rows)
            {
                if (!_rowPlaces.TryGetValue(row.DataContext!, out var before) || before == place) continue;
                // What was dragged is already where the player let go of it.
                var isMoved = row is ListBoxItem { IsSelected: true };
                if (!(_rowsDropped && isMoved)) _ = GlideAsync(row, (before - place) * row.Bounds.Height, isMoved);
            }
        _rowPlaces.Clear();
        foreach (var (row, place) in rows) _rowPlaces[row.DataContext!] = place;
        _rowsMoved = _rowsCameOrWent = false;
    }

    private async Task DropRowsAsync(int index)
    {
        _rowsDropped = true;
        try { await _model.MoveSelectionToAsync(index); }
        finally { _rowsDropped = false; }
    }

    private async Task GlideAsync(Control row, double from, bool onTop)
    {
        if (_gliding.Remove(row, out var earlier)) earlier.Cancel();
        using var stop = _gliding[row] = new CancellationTokenSource();
        row.ZIndex = onTop ? 1 : 0;
        try
        {
            await new Animation
            {
                Duration = TimeSpan.FromMilliseconds(200),
                Easing = new CubicEaseOut(),
                Children =
                {
                    new KeyFrame { Cue = new Cue(0), Setters = { new Setter(TranslateTransform.YProperty, from) } },
                    new KeyFrame { Cue = new Cue(1), Setters = { new Setter(TranslateTransform.YProperty, 0.0) } },
                },
            }.RunAsync(row, stop.Token);
        }
        catch (OperationCanceledException) { }
        // Another one may have begun meanwhile.
        if (_gliding.GetValueOrDefault(row) != stop) return;
        _gliding.Remove(row);
        row.ZIndex = 0;
    }
}
