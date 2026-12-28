using RonMods.Contracts;

namespace RonMods.App.ViewModels;

/// <summary>The columns of the main list, from left to right.</summary>
public enum ListColumn { Grip, Switch, Name, Type, Size, Status, Hint }

/// <summary>
/// Widths of the columns, shared by the captions and every row, so that they cannot drift apart. The list never
/// scrolls sideways: the last column takes what is left, and when the window is too narrow for the chosen widths they
/// are squeezed on screen only. In a wider window they are back. In a narrow list, usually beside the detail panel, type and
/// size are left out altogether: the panel says both, and what happens between the mods needs the room more.
/// </summary>
public sealed class ColumnLayout
{
    private const double Grip = 24, Switch = 34, MinHint = 64, Widest = 4000;
    /// <summary>The name gives way down to this first, then the narrow columns shrink, and only then the name again.</summary>
    private const double ReadableName = 200;

    /// <summary>A list narrower than this leaves the column out.</summary>
    private const double RoomForType = 680, RoomForSize = 600;

    private static readonly ListColumn[] Resizable = [ListColumn.Name, ListColumn.Type, ListColumn.Size, ListColumn.Status];

    private readonly Dictionary<ListColumn, double> _custom = [];
    private bool _touched, _unsettled;

    /// <summary>The widths are different now; the captions and rows have to be laid out again.</summary>
    public event Action? Changed;

    /// <summary>The player let go of a separator after changing something, which is the moment to save.</summary>
    public event Action? Settled;

    public bool IsCustom => _custom.Count > 0;

    /// <summary>Null = everything as designed.</summary>
    public IReadOnlyDictionary<string, double>? ToSettings() => IsCustom ? _custom.ToDictionary(c => KeyOf(c.Key), c => c.Value) : null;

    /// <summary>Takes over saved widths, until the player changes one. What makes no sense in them counts as not saved.</summary>
    public void Load(IReadOnlyDictionary<string, double>? saved)
    {
        if (_touched) return;
        var wanted = new Dictionary<ListColumn, double>();
        foreach (var column in Resizable)
            if (saved is not null && saved.TryGetValue(KeyOf(column), out var width) && double.IsFinite(width) && width > 0)
                wanted[column] = Math.Clamp(Math.Round(width), MinOf(column), Widest);
        if (wanted.Count == _custom.Count && wanted.All(w => _custom.TryGetValue(w.Key, out var width) && width == w.Value)) return;
        _custom.Clear();
        foreach (var (column, width) in wanted) _custom[column] = width;
        Changed?.Invoke();
    }

    /// <summary>Width of every column, in the order of <see cref="ListColumn"/>, for a list as wide as <paramref name="available"/>.</summary>
    public double[] Measure(double available)
    {
        var room = (double.IsFinite(available) ? available : 0) - Grip - Switch;
        var widths = new double[7];
        widths[(int)ListColumn.Grip] = Grip;
        widths[(int)ListColumn.Switch] = Switch;
        foreach (var column in Resizable.Skip(1)) widths[(int)column] = !IsShown(column, available) ? 0 : _custom.TryGetValue(column, out var chosen) ? chosen : DefaultOf(column);
        var narrow = widths[(int)ListColumn.Type] + widths[(int)ListColumn.Size] + widths[(int)ListColumn.Status];
        ref var name = ref widths[(int)ListColumn.Name];
        // As designed, the name and the hint share the rest three to two.
        name = _custom.TryGetValue(ListColumn.Name, out var own) ? own : Math.Max(MinOf(ListColumn.Name), Math.Floor((room - narrow) * 0.6));

        var missing = MinHint - (room - narrow - name);
        if (missing > 0) missing -= Shrink(ref name, ReadableName, missing);
        if (missing > 0)
        {
            var narrowed = Resizable.Skip(1).Where(c => IsShown(c, available)).ToList();
            var slack = narrowed.Sum(c => widths[(int)c] - MinOf(c));
            foreach (var column in narrowed)
            {
                var spare = widths[(int)column] - MinOf(column);
                if (slack > 0) missing -= Shrink(ref widths[(int)column], MinOf(column), Math.Ceiling(missing * spare / slack));
                slack -= spare;
            }
        }
        if (missing > 0) Shrink(ref name, MinOf(ListColumn.Name), missing);
        widths[(int)ListColumn.Hint] = Math.Max(MinHint, room - Resizable.Sum(c => widths[(int)c]));
        return widths;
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
    /// Moves the separator to the right of a column. The columns before and after it keep their width; only the last one
    /// gives or takes. That is why every other width on screen is pinned with the first move.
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
