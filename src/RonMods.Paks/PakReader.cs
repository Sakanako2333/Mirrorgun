using RonMods.Contracts;

namespace RonMods.Paks;

/// <summary>
/// Lists the files in an Unreal Engine pak. Only the footer and the index are read, so the size of the pak does
/// not matter. Safe to call from several threads.
/// </summary>
public sealed class PakReader : IPakReader
{
    public PakInfo Read(string filePath, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(filePath);
        ct.ThrowIfCancellationRequested();
        try
        {
            // Share everything: the game, Steam or a copy in progress may have the file open.
            using var file = File.OpenHandle(filePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, FileOptions.RandomAccess);
            return PakIndexParser.Parse(filePath, file, ct);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception)
        {
            // The contract is to report instead of throw. What reaches this point is the file system refusing
            // (missing, locked, no permission, a folder); content problems are handled without exceptions.
            return PakIndexParser.Fail(filePath, PakReadStatus.Damaged, 0, PakMessages.CannotRead);
        }
    }

    public IReadOnlyDictionary<long, PakMark> ReadMarks(string filePath, IReadOnlyCollection<long> offsets, CancellationToken ct)
    {
        try
        {
            using var file = File.OpenHandle(filePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, FileOptions.RandomAccess);
            return PakIndexParser.ReadMarks(file, offsets, ct);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception)
        {
            // As above. Without them it is not known whether two files are the same, and that is what is said then.
            return new Dictionary<long, PakMark>();
        }
    }
}
