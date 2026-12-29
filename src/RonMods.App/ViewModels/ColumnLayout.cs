using RonMods.Contracts;

namespace RonMods.App.ViewModels;

/// <summary>The columns of the main list, from left to right.</summary>
public enum ListColumn { Grip, Switch, Name, Type, Size, Status, Hint }

/// <summary>
/// Widths of the columns, shared by the captions and every row, so that they cannot drift apart. The list never
/// scrolls sideways. What the player drags counts as a proportion: when the list gets wider or narrower, most often because
/// the detail panel opens beside it, the name and the hint, which are cut off first, grow and shrink together. Type, size and
/// status hold short words and keep their width as long as there is room. In a narrow list type and size are left out
/// altogether: the panel says both, and what happens between the mods needs the room more.
/// </summary>
public sealed class ColumnLayout
{
    private const double Grip = 24, Switch = 34, MinHint = 64, Widest = 4000;
    /// <summary>Name and hint give way down to this first, then the narrow columns shrink, and only then these two again.</summary>
    private const double ReadableName = 200, ReadableHint = 80;

    /// <summary>A list narrower than this leaves the column out.</summary>
    private const double RoomForType = 680, RoomForSize = 600;

    private static readonly ListColumn[] Resizable = [ListColumn.Name, ListColumn.Type, ListColumn.Size, ListColumn.Status];
    private static readonly ListColumn[] Narrow = [ListColumn.Type, ListColumn.Size, ListColumn.Status];
    /// <summary>Beside the widths in the settings: how wide the list was.</summary>
    private const string ListKey = "list";

    private readonly Dictionary<ListColumn, double> _custom = [];
    /// <summary>How wide the list was when the widths were chosen.</summary>
    private double? _chosenIn;
    private bool _touched, _unsettled;

    /// <summary>The widths are different now; the captions and rows have to be laid out again.</summary>
    public event Action? Changed;

    /// <summary>The player let go of a separator after changing something, which is the moment to save.</summary>
    public event Action? Settled;

    public bool IsCustom => _custom.Count > 0 || _detail is not null;

    /// <summary>Null = everything as designed.</summary>
    public IReadOnlyDictionary<string, double>? ToSettings() => IsCustom
        ? _custom.Select(c => (Key: KeyOf(c.Key), c.Value)).Concat(_chosenIn is { } list ? [(ListKey, list)] : []).Concat(_detail is { } share ? [(DetailKey, share)] : []).ToDictionary(c => c.Item1, c => c.Item2) : null;

    /// <summary>Takes over saved widths, until the player changes one. What makes no sense in them counts as not saved.</summary>
    public void Load(IReadOnlyDictionary<string, double>? saved)
    {
        if (_touched) return;
        var wanted = new Dictionary<ListColumn, double>();
        foreach (var column in Resizable)
            if (saved is not null && saved.TryGetValue(KeyOf(column), out var width) && double.IsFinite(width) && width > 0)
                wanted[column] = Math.Clamp(Math.Round(width), MinOf(column), Widest);
        double? list = saved is not null && saved.TryGetValue(ListKey, out var was) && was is > 0 and < Widest * 4 ? was : null;
        double? detail = saved is not null && saved.TryGetValue(DetailKey, out var part) && part is > 0 and < 1 ? part : null;
        if (detail == _detail && (list is null || list == _chosenIn) && wanted.Count == _custom.Count && wanted.All(w => _custom.TryGetValue(w.Key, out var width) && width == w.Value)) return;
        _custom.Clear();
        foreach (var (column, width) in wanted) _custom[column] = width;
        _chosenIn = list;
        _detail = detail;
        Changed?.Invoke();
    }

    /// <summary>Width of every column, in the order of <see cref="ListColumn"/>, for a list as wide as <paramref name="available"/>.</summary>
    public double[] Measure(double available)
    {
        var room = (double.IsFinite(available) ? available : 0) - Grip - Switch;
        // Widths from a version that did not say how wide the list was: they count for the first one that is shown.
        if (_custom.ContainsKey(ListColumn.Name) && _chosenIn is null && room > 0) _chosenIn = available;

        var widths = new double[7];
        widths[(int)ListColumn.Grip] = Grip;
        widths[(int)ListColumn.Switch] = Switch;
        foreach (var column in Narrow) widths[(int)column] = IsShown(column, available) ? Wanted(column) : 0;

        var (nameShare, hintShare) = Shares();
        var (readableName, readableHint) = (Math.Min(ReadableName, nameShare), Math.Min(ReadableHint, hintShare));
        var missing = readableName + readableHint - (room - Narrow.Sum(c => widths[(int)c]));
        if (missing > 0)
        {
            var slack = Narrow.Where(c => IsShown(c, available)).Sum(c => widths[(int)c] - MinOf(c));
            foreach (var column in Narrow.Where(c => IsShown(c, available)))
            {
                var spare = widths[(int)column] - MinOf(column);
                if (slack > 0) missing -= Shrink(ref widths[(int)column], MinOf(column), Math.Ceiling(missing * spare / slack));
                slack -= spare;
            }
        }
        // What is left belongs to the name and the hint, in the proportion the player gave them.
        var rest = room - Narrow.Sum(c => widths[(int)c]);
        var name = Math.Round(rest * nameShare / (nameShare + hintShare));
        name = Math.Min(Math.Max(name, readableName), rest - readableHint);
        widths[(int)ListColumn.Name] = Math.Max(MinOf(ListColumn.Name), Math.Min(name, rest - MinHint));
        widths[(int)ListColumn.Hint] = Math.Max(MinHint, rest - widths[(int)ListColumn.Name]);
        return widths;
    }

    private double Wanted(ListColumn column) => _custom.TryGetValue(column, out var chosen) ? chosen : DefaultOf(column);

    /// <summary>As designed three to two; otherwise as they were in the list in which the player moved a separator.</summary>
    private (double Name, double Hint) Shares()
    {
        if (!_custom.TryGetValue(ListColumn.Name, out var name) || _chosenIn is not { } list) return (600, 400);
        return (name, Math.Max(MinHint, list - Grip - Switch - name - Narrow.Where(c => IsShown(c, list)).Sum(Wanted)));
    }

    /// <summary>Whether a list as wide as <paramref name="available"/> has room for the column.</summary>
    public static bool IsShown(ListColumn column, double available) => column switch
    {
        ListColumn.Type => available >= RoomForType,
        ListColumn.Size => available >= RoomForSize,
        _ => true,
    };

    private static double Shrink(ref double width, double floor, double by)
    {
        var taken = Math.Clamp(Math.Ceiling(by), 0, Math.Max(0, width - floor));
        width -= taken;
        return taken;
    }

    /// <summary>
    /// Moves the separator to the right of a column. The columns on both sides of it take part, by what is in them, as in the tables of web pages:
    /// the side that loses room first gives what is empty, then every column gives in proportion to what it has above its smallest width;
    /// the side that gains first shows what was cut off, and the rest goes to the name or the hint. So type, size and status never
    /// become wider than their words. A drag is many small moves, each from the widths the last one led to.
    /// </summary>
    /// <param name="from">The widths now: <see cref="Measure"/> when the drag begins, then what the last move returned.</param>
    /// <param name="content">What each column needs to show everything in it, in the order of <see cref="ListColumn"/>.</param>
    /// <returns>
    /// The widths before they were rounded to whole pixels. Going on from rounded ones would give a move of one pixel to a single column,
    /// and the proportions would be lost.
    /// </returns>
    public double[] Drag(ListColumn column, double by, double[] from, IReadOnlyList<double> content, double available)
    {
        if (!Resizable.Contains(column) || !IsShown(column, available) || !double.IsFinite(by)) return from;
        var shown = Resizable.Append(ListColumn.Hint).Where(c => IsShown(c, available)).ToList();
        var (before, behind) = (shown.Where(c => c <= column).ToList(), shown.Where(c => c > column).ToList());
        double Spare(List<ListColumn> side) => side.Sum(c => Math.Max(0, from[(int)c] - MinOf(c)));
        by = Math.Clamp(by, -Spare(before), Spare(behind));
        double[] exact = [.. from];
        double Needed(ListColumn c) => Math.Max(MinOf(c), content[(int)c]);
        var (losing, gaining, room) = (by > 0 ? behind : before, by > 0 ? before : behind, Math.Abs(by));
        var left = room - Share(losing, room, c => exact[(int)c] - Needed(c), -1, exact);
        Share(losing, left, c => exact[(int)c] - MinOf(c), -1, exact);
        left = room - Share(gaining, room, c => Needed(c) - exact[(int)c], 1, exact);
        exact[(int)(by > 0 ? ListColumn.Name : ListColumn.Hint)] += left;
        // The separators are rounded, not the widths, so that each of them only ever moves the way the mouse does.
        double[] whole = [.. exact];
        var (edge, last) = (0.0, 0.0);
        for (var i = 0; i < whole.Length - 1; i++)
        {
            edge += exact[i];
            var at = Math.Floor(edge + 0.5 + 1e-6);
            (whole[i], last) = (at - last, at);
        }
        whole[^1] = edge + exact[^1] - last;
        Take(whole, available);
        return exact;
    }

    /// <summary>Divides the room among the columns in proportion to the part each has in it, and gives no column more than that part.</summary>
    /// <returns>How much of the room was used.</returns>
    private static double Share(List<ListColumn> side, double room, Func<ListColumn, double> part, int sign, double[] widths)
    {
        var parts = side.Select(c => Math.Max(0, part(c))).ToList();
        var total = parts.Sum();
        if (total <= 0 || room <= 0) return 0;
        var used = Math.Min(room, total);
        for (var i = 0; i < side.Count; i++) widths[(int)side[i]] += sign * used * parts[i] / total;
        return used;
    }

    /// <summary>
    /// Gives one column a certain width. The hint gives and takes; when it is down to what can be read, the columns behind the
    /// separator give way, the nearest first.
    /// </summary>
    public void Resize(ListColumn column, double width, double available)
    {
        if (!Resizable.Contains(column) || !IsShown(column, available) || !double.IsFinite(width)) return;
        var widths = Measure(available);
        var by = Math.Max(MinOf(column), Math.Round(width)) - widths[(int)column];
        double Give(ListColumn from, double floor, double wanted)
        {
            var given = Math.Clamp(wanted, 0, Math.Max(0, widths[(int)from] - floor));
            widths[(int)from] -= given;
            return given;
        }
        if (by > 0)
        {
            var got = Give(ListColumn.Hint, Math.Min(ReadableHint, widths[(int)ListColumn.Hint]), by);
            foreach (var other in Narrow.Where(c => c > column && IsShown(c, available))) got += Give(other, MinOf(other), by - got);
            got += Give(ListColumn.Hint, MinHint, by - got);
            widths[(int)column] += got;
        }
        else
        {
            widths[(int)column] += by;
            widths[(int)ListColumn.Hint] -= by;
        }
        Take(widths, available);
    }

    private void Take(double[] widths, double available)
    {
        if (widths.SequenceEqual(Measure(available))) return;
        foreach (var each in Resizable.Where(c => IsShown(c, available)))
            // An untouched column stays as designed, whatever that is in a later version.
            if (each == ListColumn.Name || _custom.ContainsKey(each) || widths[(int)each] != DefaultOf(each)) _custom[each] = widths[(int)each];
        _chosenIn = available;
        Touch();
    }

    // ---- the detail panel beside the list ----

    private const double NarrowestDetail = 290, NarrowestList = 480, BesideThem = 88;
    private const string DetailKey = "detail";
    /// <summary>Part of the window, so that it grows with it. Null = as designed.</summary>
    private double? _detail;

    public double DetailWidth(double window) => _detail is { } share
        ? Math.Clamp(Math.Round(window * share), NarrowestDetail, Math.Max(NarrowestDetail, window - BesideThem - NarrowestList))
        : Math.Clamp(Math.Round(window * 0.27), NarrowestDetail, 400);

    /// <param name="width">Null = back to the designed one.</param>
    public void ResizeDetail(double? width, double window)
    {
        if (width is { } w && (!double.IsFinite(w) || !(window > 0))) return;
        var (before, share) = (DetailWidth(window), _detail);
        _detail = width is { } wanted ? wanted / window : null;
        // No further than it goes, or coming back would first have to make up for it.
        if (_detail is not null) _detail = DetailWidth(window) / window;
        if (DetailWidth(window) == before && (_detail is null) == (share is null)) { _detail = share; return; }
        Touch();
    }

    /// <summary>Back to the designed width; null = all columns.</summary>
    public void Reset(ListColumn? column = null)
    {
        if (column is { } one)
        {
            if (!_custom.Remove(one)) return;
        }
        else
        {
            if (!IsCustom) return;
            _custom.Clear();
            _detail = null;
        }
        if (!_custom.ContainsKey(ListColumn.Name)) _chosenIn = null;
        Touch();
    }

    /// <summary>Says that a change is complete. Without a change it does nothing.</summary>
    public void Settle()
    {
        if (!_unsettled) return;
        _unsettled = false;
        Settled?.Invoke();
    }

    private void Touch()
    {
        _touched = _unsettled = true;
        Changed?.Invoke();
    }

    public static double MinOf(ListColumn column) => column switch
    {
        ListColumn.Name => 160,
        ListColumn.Type => 60,
        ListColumn.Size => 62,
        ListColumn.Status => Language.IsEnglish ? 92 : 72,
        ListColumn.Hint => MinHint,
        ListColumn.Switch => Switch,
        _ => Grip,
    };

    // The status is a longer word in English.
    private static double DefaultOf(ListColumn column) => column switch
    {
        ListColumn.Type => Language.IsEnglish ? 108 : 110,
        ListColumn.Size => 66,
        ListColumn.Status => Language.IsEnglish ? 110 : 78,
        _ => MinOf(column),
    };

    // Written to the settings file, so these names stay as they are.
    private static string KeyOf(ListColumn column) => column switch
    {
        ListColumn.Name => "name",
        ListColumn.Type => "type",
        ListColumn.Size => "size",
        _ => "status",
    };
}
