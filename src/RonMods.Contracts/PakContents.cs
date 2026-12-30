namespace RonMods.Contracts;

/// <summary>Where a file is in a pak, from the index.</summary>
/// <param name="Offset">Of the record in front of its data; negative when the index does not say it in a way that is understood.</param>
/// <param name="Size">Without compression.</param>
public readonly record struct PakEntry(long Offset, long Size, bool Encrypted)
{
    public static readonly PakEntry Unknown = new(-1, 0, false);
}

/// <summary>What stands in front of the data of a file in a pak.</summary>
/// <param name="Sha1">Of the data as it is in the pak, so of the compressed data. Null when it is not known.</param>
/// <param name="Method">Name of the compression in small letters, empty for none.</param>
public readonly record struct PakMark(long Size, long PackedSize, string Method, string? Sha1);

/// <summary>How a file, or all files of an asset, compare with those that count in the game.</summary>
public enum AssetMatch
{
    Different,
    /// <summary>It cannot be told without unpacking. Treated like <see cref="Different"/>, so that nothing is kept from the player.</summary>
    Unsure,
    Same,
}

/// <summary>
/// What is known about the contents of paks. Asking for something that is not known yet has it read in the background; the answer is there
/// the next time.
/// </summary>
public interface IPakContents
{
    /// <summary>Null = not read yet.</summary>
    /// <param name="index">In <see cref="PakInfo.Entries"/>.</param>
    PakMark? MarkOf(PakInfo pak, int index);

    /// <summary>Whether two paks are the same byte for byte. Null = not compared yet.</summary>
    bool? AreSame(PakInfo a, PakInfo b);
}
