using RonMods.Contracts;

namespace RonMods.Dialogs;

/// <param name="Proposal">What the player saw last.</param>
/// <param name="Choices">The answers it was made with.</param>
public sealed record SortDecision(OrderProposal Proposal, IReadOnlyList<OrderChoice> Choices);
