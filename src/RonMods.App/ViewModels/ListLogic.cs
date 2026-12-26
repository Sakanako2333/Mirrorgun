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
            if (isDirectory(path) || ArchiveExtensions.Contains(Path.GetExtension(path), StringComparer.OrdinalIgnoreCase))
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
    /// </summary>
    public static void Apply<T>(ObservableCollection<T> current, IReadOnlyList<T> target) where T : class
    {
        var keep = new HashSet<T>(target, ReferenceEqualityComparer.Instance);
        for (var i = current.Count - 1; i >= 0; i--)
            if (!keep.Contains(current[i])) current.RemoveAt(i);

        for (var i = 0; i < target.Count; i++)
        {
            if (i < current.Count && ReferenceEquals(current[i], target[i])) continue;
            var from = -1;
            for (var j = i + 1; j < current.Count; j++)
                if (ReferenceEquals(current[j], target[i])) { from = j; break; }
            if (from >= 0) current.Move(from, i);
            else current.Insert(i, target[i]);
        }
    }
}
