using RonMods.Contracts;

namespace RonMods.Manager;

/// <summary>
/// Remembers what was read of the contents of paks, and what is still wanted. Belongs to the queue, except for <see cref="Read"/>, which
/// touches nothing but the disk. Every question gets an answer that is kept, even when the file cannot be read, so nothing is read twice
/// while the file stays as it is.
/// </summary>
internal sealed class PakContents(IPakReader reader) : IPakContents
{
    public sealed record Question(IReadOnlyDictionary<string, long[]> Marks, IReadOnlyList<(string A, string B)> Pairs, IReadOnlyDictionary<string, (long, DateTime)> Stamps);
    public sealed record Answer(Question Asked, IReadOnlyDictionary<string, IReadOnlyDictionary<long, PakMark>> Marks, IReadOnlyList<bool> Same);

    private readonly Dictionary<string, (long, DateTime)> _now = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, ((long, DateTime) Stamp, Dictionary<long, PakMark?> Marks)> _marks = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<(string, string), ((long, DateTime) A, (long, DateTime) B, bool Same)> _same = [];
    private readonly Dictionary<string, HashSet<long>> _wantedMarks = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<(string, string)> _wantedPairs = [];

    /// <summary>The paks of the next questions are as they are now.</summary>
    public void Saw(string path, long size, DateTime stamp) => _now[path] = (size, stamp);

    public void Lost(string path) => _now.Remove(path);

    /// <summary>What the state before wanted to know is of no use any more.</summary>
    public void StartAsking()
    {
        _wantedMarks.Clear();
        _wantedPairs.Clear();
    }

    public void Forget(Func<string, bool> isUsed)
    {
        foreach (var path in _now.Keys.Where(p => !isUsed(p)).ToArray()) _now.Remove(path);
        foreach (var path in _marks.Keys.Where(p => !isUsed(p)).ToArray()) _marks.Remove(path);
        foreach (var pair in _same.Keys.Where(p => !isUsed(p.Item1) || !isUsed(p.Item2)).ToArray()) _same.Remove(pair);
    }

    public PakMark? MarkOf(PakInfo pak, int index)
    {
        // Not there, or could not be looked at.
        if (!_now.TryGetValue(pak.FilePath, out var now)) return default(PakMark);
        var offset = pak.Entries[index].Offset;
        if (_marks.TryGetValue(pak.FilePath, out var known) && known.Stamp == now && known.Marks.TryGetValue(offset, out var mark)) return mark ?? default(PakMark);
        if (!_wantedMarks.TryGetValue(pak.FilePath, out var wanted)) _wantedMarks[pak.FilePath] = wanted = [];
        wanted.Add(offset);
        return null;
    }

    public bool? AreSame(PakInfo a, PakInfo b)
    {
        if (!_now.TryGetValue(a.FilePath, out var one) || !_now.TryGetValue(b.FilePath, out var other) || one.Item1 != other.Item1) return false;
        if (_same.TryGetValue((a.FilePath, b.FilePath), out var known) && known.A == one && known.B == other) return known.Same;
        _wantedPairs.Add((a.FilePath, b.FilePath));
        return null;
    }

    /// <summary>Null when everything is known.</summary>
    public Question? Take()
    {
        if (_wantedMarks.Count + _wantedPairs.Count == 0) return null;
        var question = new Question(_wantedMarks.ToDictionary(w => w.Key, w => w.Value.ToArray(), StringComparer.OrdinalIgnoreCase), [.. _wantedPairs], new Dictionary<string, (long, DateTime)>(_now, StringComparer.OrdinalIgnoreCase));
        _wantedMarks.Clear();
        _wantedPairs.Clear();
        return question;
    }

    /// <param name="areSame">False when one of the files cannot be read.</param>
    public Answer Read(Question question, Func<string, string, bool> areSame, CancellationToken ct) => new(question,
        question.Marks.ToDictionary(w => w.Key, w => reader.ReadMarks(w.Key, w.Value, ct), StringComparer.OrdinalIgnoreCase),
        [.. question.Pairs.Select(p => areSame(p.A, p.B))]);

    public void Learn(Answer answer)
    {
        foreach (var (path, offsets) in answer.Asked.Marks)
        {
            var stamp = answer.Asked.Stamps[path];
            if (!_marks.TryGetValue(path, out var known) || known.Stamp != stamp) _marks[path] = known = (stamp, []);
            foreach (var offset in offsets) known.Marks[offset] = answer.Marks[path].TryGetValue(offset, out var mark) ? mark : null;
        }

        foreach (var ((a, b), same) in answer.Asked.Pairs.Zip(answer.Same)) _same[(a, b)] = (answer.Asked.Stamps[a], answer.Asked.Stamps[b], same);
    }
}
