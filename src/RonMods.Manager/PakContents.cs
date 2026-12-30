using RonMods.Contracts;

namespace RonMods.Manager;

/// <summary>
/// Remembers what was read of the contents of paks, and what is still wanted. Belongs to the queue, except for <see cref="Read"/>, which
/// touches nothing but the disk. Every question gets an answer that is kept, even when the file cannot be read, so nothing is read twice
/// while the file stays as it is.
/// </summary>
internal sealed class PakContents(IPakReader reader) : IPakContents
{
    public sealed record Question(IReadOnlyDictionary<string, long[]> Marks, IReadOnlyList<string> Hashes, IReadOnlyDictionary<string, (long, DateTime)> Stamps, int Age);
    public sealed record Answer(Question Asked, IReadOnlyDictionary<string, IReadOnlyDictionary<long, PakMark>> Marks, IReadOnlyList<string> Hashes);

    private readonly Dictionary<string, (long Size, DateTime Time)> _now = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, ((long, DateTime) Stamp, Dictionary<long, PakMark?> Marks)> _marks = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, ((long, DateTime) Stamp, string Hash)> _hashes = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, HashSet<long>> _wantedMarks = new(StringComparer.OrdinalIgnoreCase);
    /// <summary>Counts how often everything was forgotten. What was read before that is of no use after it.</summary>
    private int _age;
    private readonly HashSet<string> _wantedHashes = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>The paks of the next questions are as they are now.</summary>
    public void Saw(string path, long size, DateTime stamp) => _now[path] = (size, stamp);

    public void Lost(string path) => _now.Remove(path);

    /// <summary>What the state before wanted to know is of no use any more.</summary>
    public void StartAsking()
    {
        _wantedMarks.Clear();
        _wantedHashes.Clear();
    }

    public void Forget(Func<string, bool> isUsed)
    {
        foreach (var path in _now.Keys.Where(p => !isUsed(p)).ToArray()) _now.Remove(path);
        foreach (var path in _marks.Keys.Where(p => !isUsed(p)).ToArray()) _marks.Remove(path);
        foreach (var path in _hashes.Keys.Where(p => !isUsed(p)).ToArray()) _hashes.Remove(path);
    }

    /// <summary>Size and time of a file can be put back by whatever replaced it. When the player says "look again", it is looked at again.</summary>
    public void ForgetAll()
    {
        _age++;
        StartAsking();
        _marks.Clear();
        _hashes.Clear();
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

    public long SizeOf(PakInfo pak) => _now.TryGetValue(pak.FilePath, out var now) ? now.Size : -1;

    public string? HashOf(PakInfo pak)
    {
        if (!_now.TryGetValue(pak.FilePath, out var now)) return string.Empty;
        if (_hashes.TryGetValue(pak.FilePath, out var known) && known.Stamp == now) return known.Hash;
        _wantedHashes.Add(pak.FilePath);
        return null;
    }

    /// <summary>Null when everything is known.</summary>
    public Question? Take()
    {
        if (_wantedMarks.Count + _wantedHashes.Count == 0) return null;
        var question = new Question(_wantedMarks.ToDictionary(w => w.Key, w => w.Value.ToArray(), StringComparer.OrdinalIgnoreCase), [.. _wantedHashes], new Dictionary<string, (long, DateTime)>(_now, StringComparer.OrdinalIgnoreCase), _age);
        _wantedMarks.Clear();
        _wantedHashes.Clear();
        return question;
    }

    /// <param name="hashOf">Empty when the file cannot be read.</param>
    public Answer Read(Question question, Func<string, string> hashOf, CancellationToken ct) => new(question,
        question.Marks.ToDictionary(w => w.Key, w => reader.ReadMarks(w.Key, w.Value, ct), StringComparer.OrdinalIgnoreCase),
        [.. question.Hashes.Select(hashOf)]);

    public void Learn(Answer answer)
    {
        if (answer.Asked.Age != _age) return;
        foreach (var (path, offsets) in answer.Asked.Marks)
        {
            var stamp = answer.Asked.Stamps[path];
            if (!_marks.TryGetValue(path, out var known) || known.Stamp != stamp) _marks[path] = known = (stamp, []);
            foreach (var offset in offsets) known.Marks[offset] = answer.Marks[path].TryGetValue(offset, out var mark) ? mark : null;
        }

        foreach (var (path, hash) in answer.Asked.Hashes.Zip(answer.Hashes)) _hashes[path] = (answer.Asked.Stamps[path], hash);
    }
}
