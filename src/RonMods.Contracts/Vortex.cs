namespace RonMods.Contracts;

/// <summary>An archive in the download folder of Vortex.</summary>
/// <param name="InUse">Files of the mod that was installed from it are in the game now.</param>
/// <param name="MayBeInLibrary">A mod in the library came from a file of this name. Only its content tells whether it is the same.</param>
public sealed record VortexArchive(string Path, long Size, bool InUse, bool MayBeInLibrary)
{
    /// <summary>Of a kind that cannot be looked into here. It is kept as it is, and nothing of it can be installed.</summary>
    public bool IsClosed { get; init; }
}

/// <summary>What Vortex has downloaded for this game. Nothing of it is ever changed.</summary>
/// <param name="Folder">Null: not found, the player has to pick it.</param>
/// <param name="WithoutArchive">Mods that Vortex has in the game and whose archive is not in the folder.</param>
public sealed record VortexDownloads(string? Folder, IReadOnlyList<VortexArchive> Archives, IReadOnlyList<string> WithoutArchive)
{
    /// <summary>Not every record of Vortex could be read, so some that are in use may not be marked.</summary>
    public bool MarksMayBeMissing { get; init; }
    /// <summary>Where the archives should be according to the settings of Vortex. It cannot be reached, and <see cref="Folder"/> is another one.</summary>
    public string? MissingFolder { get; init; }
    /// <summary>The folder is there, but could not be read.</summary>
    public string? Problem { get; init; }
}
