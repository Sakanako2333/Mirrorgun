namespace RonMods.Contracts;

/// <param name="Library">Everything in its folder, also what is not installed.</param>
/// <param name="Game">What of it is in the game now, whether it is on or not.</param>
public sealed record ModSpace(Guid Id, string Name, bool Enabled, long Library, long Game)
{
    public long Total => Library + Game;
}

/// <param name="Root">As the player knows it, e.g. "D:\\".</param>
public sealed record DriveSpace(string Root, long Free);

/// <summary>Sizes of files in bytes. A drive needs a little more for them.</summary>
public sealed record SpaceUse(string LibraryRoot, IReadOnlyList<ModSpace> Mods)
{
    /// <summary>UE4SS, ronbank and ReShade: our copies, and what of them is in the game.</summary>
    public long ToolsInLibrary { get; init; }
    public long ToolsInGame { get; init; }
    /// <summary>Files of the game that a mod has replaced.</summary>
    public long Originals { get; init; }
    /// <summary>What was moved out of the way and stays until the player deletes it: <see cref="ManagerState.SetAside"/>, <see cref="ManagerState.Superseded"/> and <see cref="ManagerState.StoredPlayerFiles"/>.</summary>
    public long Kept { get; init; }
    /// <summary>In the library folder, and none of the above.</summary>
    public long Other { get; init; }
    /// <summary>Of the library and of the game; one when they are on the same drive.</summary>
    public IReadOnlyList<DriveSpace> Drives { get; init; } = [];
    /// <summary>Something could not be looked at, so it is more than this.</summary>
    public bool IsIncomplete { get; init; }

    public long InLibrary => Mods.Sum(m => m.Library) + ToolsInLibrary;
    public long InGame => Mods.Sum(m => m.Game) + ToolsInGame;
    public long Total => InLibrary + InGame + Originals + Kept + Other;
}
