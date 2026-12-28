namespace RonMods.Contracts;

/// <summary>The player's answer for two mods that change the same files.</summary>
public sealed record OrderChoice(Guid Loser, Guid Winner);

/// <summary>The stronger reason first.</summary>
public enum OrderReason
{
    /// <summary>The winner is a patch for the loser.</summary>
    Patch,
    /// <summary>Nearly everything in the winner is in the loser too: below it the winner would do nothing.</summary>
    Hidden,
    /// <summary>This way round less is covered: a smaller part of the loser, or fewer mods.</summary>
    LessCovered,
    /// <summary>The player chose it.</summary>
    Chosen,
}

/// <summary>Two enabled mods whose order in the list decides which one the game uses for the files both have.</summary>
/// <param name="Reason">Why this way round. Null = nothing speaks for either, so it is as it was, or another pair needs it like this.</param>
/// <param name="Shared">Files both have.</param>
/// <param name="LoserFiles">Files the loser has in all; 0 = not known.</param>
/// <param name="Turned">It is the other way round now.</param>
/// <param name="Examples">A few of the shared files.</param>
public sealed record OrderPair(Guid Loser, Guid Winner, OrderReason? Reason, int Shared, int LoserFiles, bool Turned, IReadOnlyList<string> Examples);

/// <summary>What sorting would do to the active profile. Only mods that change the same files are looked at; the others keep their places.</summary>
/// <param name="Before">The order it was made from.</param>
/// <param name="Order">All mods, lowest priority first.</param>
/// <param name="Pairs">All of them, as they are in <paramref name="Order"/>.</param>
public sealed record OrderProposal(Guid ProfileId, IReadOnlyList<Guid> Before, IReadOnlyList<Guid> Order, IReadOnlyList<OrderPair> Pairs)
{
    /// <summary>Choices that cannot be followed because earlier ones in the list say the opposite.</summary>
    public IReadOnlyList<OrderChoice> Unmet { get; init; } = [];
}
