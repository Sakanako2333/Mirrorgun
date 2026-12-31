using System.Collections.ObjectModel;

namespace RonMods.App.ViewModels;

/// <summary>Reordering of the load order. All functions keep the relative order of the moved items.</summary>
public static class OrderMoves
{
    /// <summary>Every selected item swaps with the unselected item above it; a block already at the top stays.</summary>
    public static List<Guid> Up(IReadOnlyList<Guid> order, IReadOnlySet<Guid> selected)
    {
        var result = order.ToList();
        for (var i = 1; i < result.Count; i++)
            if (selected.Contains(result[i]) && !selected.Contains(result[i - 1])) (result[i - 1], result[i]) = (result[i], result[i - 1]);
        return result;
    }

    public static List<Guid> Down(IReadOnlyList<Guid> order, IReadOnlySet<Guid> selected)
    {
        var result = order.ToList();
        for (var i = result.Count - 2; i >= 0; i--)
            if (selected.Contains(result[i]) && !selected.Contains(result[i + 1])) (result[i + 1], result[i]) = (result[i], result[i + 1]);
        return result;
    }

    public static List<Guid> ToTop(IReadOnlyList<Guid> order, IReadOnlySet<Guid> selected) => To(order, selected, 0);

    public static List<Guid> ToBottom(IReadOnlyList<Guid> order, IReadOnlySet<Guid> selected) => To(order, selected, order.Count);

    /// <param name="insertIndex">Gap in the ORIGINAL list the block is dropped into: 0 = before everything, Count = after everything.</param>
    public static List<Guid> To(IReadOnlyList<Guid> order, IReadOnlySet<Guid> selected, int insertIndex)
    {
        insertIndex = Math.Clamp(insertIndex, 0, order.Count);
        var result = new List<Guid>(order.Count);
        for (var i = 0; i < insertIndex; i++) if (!selected.Contains(order[i])) result.Add(order[i]);
        result.AddRange(order.Where(selected.Contains));
        for (var i = insertIndex; i < order.Count; i++) if (!selected.Contains(order[i])) result.Add(order[i]);
        return result;
    }

    /// <summary>Moves one item directly below another one.</summary>
    public static List<Guid> Below(IReadOnlyList<Guid> order, Guid item, Guid anchor)
    {
        var result = order.Where(id => id != item).ToList();
        var index = result.IndexOf(anchor);
        result.Insert(index < 0 ? result.Count : index + 1, item);
        return result;
    }
}

/// <summary>Turns a drop of several paths into separate imports.</summary>
public static class ImportGrouping
{
    private static readonly string[] ArchiveExtensions = [".zip", ".7z", ".rar", MainViewModel.PackExtension];

    public static bool IsArchive(string name) => ArchiveExtensions.Contains(Path.GetExtension(name), StringComparer.OrdinalIgnoreCase) || IsReShadeSetup(name);

    /// <summary>The installer of ReShade. It is read like an archive and never run; every other program stays a loose file that is refused.</summary>
    public const string ReShadeSetupPattern = "ReShade_Setup_*.exe";

    private static bool IsReShadeSetup(string path) => System.IO.Enumeration.FileSystemName.MatchesSimpleExpression(ReShadeSetupPattern, Texts.FileName(path));

    /// <summary>
    /// Every archive and every folder is a mod of its own. Loose files dropped together are one mod at first, because that
    /// is how a mod looks after the player unpacked it by hand; for several paks the player is asked.
    /// </summary>
    public static IReadOnlyList<IReadOnlyList<string>> Group(IEnumerable<string> paths, Func<string, bool> isDirectory)
    {
        var groups = new List<IReadOnlyList<string>>();
        List<string>? loose = null;
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var path in paths)
        {
            if (string.IsNullOrWhiteSpace(path) || !seen.Add(path)) continue;
            if (isDirectory(path) || IsArchive(path))
            {
                groups.Add([path]);
                continue;
            }
            if (loose is null) groups.Add(loose = []);
            loose.Add(path);
        }
        return groups;
    }

    /// <summary>Only paks: anything else beside them (a cache, a voice file) says that they belong together.</summary>
    public static bool MayBeSeveralMods(IReadOnlyList<string> group) =>
        group.Count > 1 && group.All(p => Path.GetExtension(p).Equals(".pak", StringComparison.OrdinalIgnoreCase));

    public static string DisplayName(IReadOnlyList<string> group)
    {
        var first = Texts.FileName(group[0].TrimEnd('/', '\\'));
        return group.Count == 1 ? first : Trf($"{first} 等 {group.Count} 个文件");
    }
}

internal static class ListSync
{
    /// <summary>
    /// Makes <paramref name="current"/> equal to <paramref name="target"/> with removes, moves and inserts only.
    /// A Reset would make the list control drop its selection and scroll back to the top.
    /// As few rows as possible are moved: the list control holds on to the first row on screen, so when a row that is dragged
    /// down stayed and all the others stepped over it, the whole picture would travel along with it.
    /// </summary>
    public static void Apply<T>(ObservableCollection<T> current, IReadOnlyList<T> target) where T : class
    {
        var place = new Dictionary<T, int>(ReferenceEqualityComparer.Instance);
        for (var i = 0; i < target.Count; i++) place[target[i]] = i;
        for (var i = current.Count - 1; i >= 0; i--)
            if (!place.ContainsKey(current[i])) current.RemoveAt(i);

        var staying = InOrder(current.Select(r => place[r]).ToList());
        for (var i = 0; i < target.Count; i++)
        {
            if (staying.Contains(i)) continue;
            var to = i == 0 ? 0 : current.IndexOf(target[i - 1]) + 1;
            var from = current.IndexOf(target[i]);
            if (from < 0) current.Insert(to, target[i]);
            else if (from < to - 1) current.Move(from, to - 1);
            else if (from > to) current.Move(from, to);
        }
    }

    /// <summary>The longest run of values that are in rising order already, gaps allowed.</summary>
    private static HashSet<int> InOrder(List<int> values)
    {
        var ends = new List<int>(); // index of the smallest last value of a run of each length
        var before = new int[values.Count];
        for (var i = 0; i < values.Count; i++)
        {
            int low = 0, high = ends.Count;
            while (low < high)
            {
                var middle = (low + high) / 2;
                if (values[ends[middle]] < values[i]) low = middle + 1; else high = middle;
            }
            before[i] = low == 0 ? -1 : ends[low - 1];
            if (low == ends.Count) ends.Add(i); else ends[low] = i;
        }
        var result = new HashSet<int>();
        for (var i = ends.Count == 0 ? -1 : ends[^1]; i >= 0; i = before[i]) result.Add(values[i]);
        return result;
    }
}
