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

    public bool IsCustom => _custom.Count > 0;

    /// <summary>Null = everything as designed.</summary>
    public IReadOnlyDictionary<string, double>? ToSettings() => IsCustom
        ? _custom.Select(c => (Key: KeyOf(c.Key), c.Value)).Concat(_chosenIn is { } list ? [(ListKey, list)] : []).ToDictionary(c => c.Item1, c => c.Item2) : null;

    /// <summary>Takes over saved widths, until the player changes one. What makes no sense in them counts as not saved.</summary>
    public void Load(IReadOnlyDictionary<string, double>? saved)
    {
        if (_touched) return;
        var wanted = new Dictionary<ListColumn, double>();
        foreach (var column in Resizable)
            if (saved is not null && saved.TryGetValue(KeyOf(column), out var width) && double.IsFinite(width) && width > 0)
                wanted[column] = Math.Clamp(Math.Round(width), MinOf(column), Widest);
        double? list = saved is not null && saved.TryGetValue(ListKey, out var was) && was is > 0 and < Widest * 4 ? was : null;
        if ((list is null || list == _chosenIn) && wanted.Count == _custom.Count && wanted.All(w => _custom.TryGetValue(w.Key, out var width) && width == w.Value)) return;
        _custom.Clear();
        foreach (var (column, width) in wanted) _custom[column] = width;
        _chosenIn = list;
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
    /// Moves the separator to the right of a column. In this list the columns before and after it keep their width; only the last
    /// one gives or takes. That is why every other width on screen is pinned with the first move.
    /// </summary>
    public void Resize(ListColumn column, double width, double available)
    {
        if (!Resizable.Contains(column) || !IsShown(column, available) || !double.IsFinite(width)) return;
        var shown = Measure(available);
        var now = shown[(int)column];
        var most = now + Math.Max(0, shown[(int)ListColumn.Hint] - MinHint);
        width = Math.Clamp(Math.Round(width), MinOf(column), Math.Max(MinOf(column), Math.Floor(most)));
        if (width == now) return;
        foreach (var other in Resizable.Where(c => IsShown(c, available)))
        {
            var wanted = _custom.TryGetValue(other, out var chosen) ? chosen : other == ListColumn.Name ? double.NaN : DefaultOf(other);
            if (wanted != shown[(int)other]) _custom[other] = shown[(int)other];
        }
        _custom[column] = width;
        _chosenIn = available;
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
            if (_custom.Count == 0) return;
            _custom.Clear();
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
